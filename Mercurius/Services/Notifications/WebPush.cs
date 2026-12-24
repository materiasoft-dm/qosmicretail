using System.Buffers.Binary;
using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Org.BouncyCastle.Asn1.X9;
using Org.BouncyCastle.Crypto.Agreement;
using Org.BouncyCastle.Crypto.Digests;
using Org.BouncyCastle.Crypto.Parameters;
using Org.BouncyCastle.Crypto.Signers;
using Org.BouncyCastle.Security;
using Org.BouncyCastle.Utilities;
using BigInteger = Org.BouncyCastle.Math.BigInteger;

namespace Mercurius.Services.Notifications
{
    /// <summary>
    /// What Web Push asks of the sender: the message encrypted so that only the device can read it, not the push service carrying it (RFC 8291),
    /// and each request signed with the sender's own key (VAPID, RFC 8292). Keys are the plain numbers: 32 bytes private, 65 bytes public.
    /// The curve work is BouncyCastle's: on Windows .NET's own goes through the key storage of the user profile, and the live site's process has none.
    /// </summary>
    internal static class WebPush
    {
        private const int SaltLength = 16;
        private const int TagLength = 16;
        private const int PublicKeyLength = 65;
        private const int RecordSize = 4096;

        /// <summary>The longest message a push service takes, encrypted, is 4096 bytes.</summary>
        public const int MaxMessageLength = RecordSize - SaltLength - sizeof(uint) - 1 - PublicKeyLength - TagLength - 1;

        private static readonly ECDomainParameters Curve = new(ECNamedCurveTable.GetByName("P-256"));

        public static byte[] NewPrivateKey()
        {
            var random = new SecureRandom();
            BigInteger key;
            do key = new BigInteger(Curve.N.BitLength, random);
            while (key.SignValue == 0 || key.CompareTo(Curve.N) >= 0);
            return BigIntegers.AsUnsignedByteArray(32, key);
        }

        public static byte[] PublicKeyOf(byte[] privateKey) => Curve.G.Multiply(new BigInteger(1, privateKey)).Normalize().GetEncoded(false);

        /// <summary>A public key as devices send them: a point that is really on the curve.</summary>
        public static bool IsPublicKey(byte[] key)
        {
            if (key.Length != PublicKeyLength) return false;
            try
            {
                return !Curve.Curve.DecodePoint(key).IsInfinity;
            }
            catch (ArgumentException)
            {
                return false;
            }
        }

        /// <param name="devicePublicKey">The device's "p256dh".</param>
        /// <param name="deviceSecret">The device's "auth".</param>
        public static byte[] Encrypt(byte[] message, byte[] devicePublicKey, byte[] deviceSecret) =>
            Encrypt(message, devicePublicKey, deviceSecret, NewPrivateKey(), RandomNumberGenerator.GetBytes(SaltLength));

        // The key pair and salt are new for each message; only a test chooses them.
        internal static byte[] Encrypt(byte[] message, byte[] devicePublicKey, byte[] deviceSecret, byte[] privateKey, byte[] salt)
        {
            if (message.Length > MaxMessageLength) throw new ArgumentException($"A notification can be at most {MaxMessageLength} bytes.", nameof(message));

            var publicKey = PublicKeyOf(privateKey);
            var agreement = new ECDHBasicAgreement();
            agreement.Init(new ECPrivateKeyParameters(new BigInteger(1, privateKey), Curve));
            var shared = BigIntegers.AsUnsignedByteArray(32, agreement.CalculateAgreement(new ECPublicKeyParameters(Curve.Curve.DecodePoint(devicePublicKey), Curve)));

            var keyInfo = (byte[])[.. "WebPush: info\0"u8, .. devicePublicKey, .. publicKey];
            var secret = HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 32, deviceSecret, keyInfo);
            var key = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 16, salt, "Content-Encoding: aes128gcm\0"u8.ToArray());
            var nonce = HKDF.DeriveKey(HashAlgorithmName.SHA256, secret, 12, salt, "Content-Encoding: nonce\0"u8.ToArray());

            var recordSize = new byte[sizeof(uint)];
            BinaryPrimitives.WriteUInt32BigEndian(recordSize, RecordSize);
            var record = (byte[])[.. message, 2]; // 2 marks the last record
            var encrypted = new byte[record.Length];
            var tag = new byte[TagLength];
            using (var aes = new AesGcm(key, TagLength)) aes.Encrypt(nonce, record, encrypted, tag);
            return [.. salt, .. recordSize, PublicKeyLength, .. publicKey, .. encrypted, .. tag];
        }

        /// <summary>The Authorization header for one push service: who is sending, until when.</summary>
        public static string Authorization(string pushService, string sender, byte[] privateKey, DateTimeOffset expires)
        {
            var claims = JsonSerializer.SerializeToUtf8Bytes(new { aud = pushService, exp = expires.ToUnixTimeSeconds(), sub = sender });
            var token = $"{Base64Url.EncodeToString("""{"typ":"JWT","alg":"ES256"}"""u8)}.{Base64Url.EncodeToString(claims)}";
            var signer = new ECDsaSigner(new HMacDsaKCalculator(new Sha256Digest()));
            signer.Init(true, new ECPrivateKeyParameters(new BigInteger(1, privateKey), Curve));
            var signature = signer.GenerateSignature(SHA256.HashData(Encoding.ASCII.GetBytes(token)));
            var signed = (byte[])[.. BigIntegers.AsUnsignedByteArray(32, signature[0]), .. BigIntegers.AsUnsignedByteArray(32, signature[1])];
            return $"vapid t={token}.{Base64Url.EncodeToString(signed)}, k={Base64Url.EncodeToString(PublicKeyOf(privateKey))}";
        }
    }
}
