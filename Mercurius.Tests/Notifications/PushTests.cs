using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Mercurius.Services.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Mercurius.Tests.Notifications
{
    /// <summary>What push services and phones check: the encryption, the signature, and that the server only ever calls real push services.</summary>
    public class PushTests
    {
        private static byte[] Bytes(string text) => Base64Url.DecodeFromChars(text);

        // The worked example in the standard (RFC 8291, section 5 and appendix A).
        [Fact]
        public void Encrypt_GivesTheExampleOfTheStandard()
        {
            var message = WebPush.Encrypt("When I grow up, I want to be a watermelon"u8.ToArray(),
                devicePublicKey: Bytes("BCVxsr7N_eNgVRqvHtD0zTZsEc6-VV-JvLexhqUzORcxaOzi6-AYWXvTBHm4bjyPjs7Vd8pZGH6SRpkNtoIAiw4"),
                deviceSecret: Bytes("BTBZMqHH6r4Tts7J_aSIgg"),
                privateKey: Bytes("yfWPiYE-n46HLnH0KqZOF1fJJU3MYrct3AELtAQ-oRw"),
                salt: Bytes("DGv6ra1nlYgDCS1FRnbzlw"));

            Assert.Equal("DGv6ra1nlYgDCS1FRnbzlwAAEABBBP4z9KsN6nGRTbVYI_c7VJSPQTBtkgcy27mlmlMoZIIgDll6e3vCYLocInmYWAmS6TlzAC8wEqKK6PBru3jl7A_yl95bQpu6"
                + "cVPTpK4Mqgkf1CXztLVBSt2Ks3oZwbuwXPXLWyouBWLVWGNWQexSgSxsj_Qulcy4a-fN", Base64Url.EncodeToString(message));
        }

        [Fact]
        public void Encrypt_TakesTheLongestMessageAPushServiceDoes()
        {
            var device = WebPush.PublicKeyOf(WebPush.NewPrivateKey());
            Assert.Equal(4096, WebPush.Encrypt(new byte[WebPush.MaxMessageLength], device, new byte[16]).Length);
            Assert.Throws<ArgumentException>(() => WebPush.Encrypt(new byte[WebPush.MaxMessageLength + 1], device, new byte[16]));
        }

        [Fact]
        public void Authorization_IsSignedWithTheKeyItNames_ForOneServiceAndTime()
        {
            var key = WebPush.NewPrivateKey();
            var header = WebPush.Authorization("https://web.push.apple.com", "https://shop.example", key, DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));

            var parts = Regex.Match(header, "^vapid t=(?<signed>[^.]+\\.(?<claims>[^.]+))\\.(?<signature>[^,]+), k=(?<key>.+)$").Groups;
            var publicKey = Bytes(parts["key"].Value);
            Assert.Equal(WebPush.PublicKeyOf(key), publicKey);
            using var checker = ECDsa.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..] } });
            Assert.True(checker.VerifyData(Encoding.ASCII.GetBytes(parts["signed"].Value), Bytes(parts["signature"].Value), HashAlgorithmName.SHA256));

            var claims = JsonDocument.Parse(Bytes(parts["claims"].Value)).RootElement;
            Assert.Equal("https://web.push.apple.com", claims.GetProperty("aud").GetString());
            Assert.Equal("https://shop.example", claims.GetProperty("sub").GetString());
            Assert.Equal(1_800_000_000, claims.GetProperty("exp").GetInt64());
        }

        [Fact]
        public void IsPublicKey_RefusesWhatIsNotAPointOnTheCurve()
        {
            var key = WebPush.PublicKeyOf(WebPush.NewPrivateKey());
            Assert.True(WebPush.IsPublicKey(key));
            Assert.False(WebPush.IsPublicKey(key[..64]));
            key[64] ^= 1;
            Assert.False(WebPush.IsPublicKey(key));
        }

        [Theory]
        [InlineData("https://web.push.apple.com/QGuQyavXutnMH", true)]
        [InlineData("https://fcm.googleapis.com/fcm/send/abc:def", true)]
        [InlineData("https://updates.push.services.mozilla.com/wpush/v2/gAAAA", true)]
        [InlineData("https://wns2-par02p.notify.windows.com/w/?token=BQYAAAC", true)]
        [InlineData("http://web.push.apple.com/QGuQyavXutnMH", false)]
        [InlineData("https://web.push.apple.com:8443/x", false)]
        [InlineData("https://web.push.apple.com.example.net/x", false)]
        [InlineData("https://notpush.apple.com/x", false)]
        [InlineData("https://127.0.0.1/x", false)]
        [InlineData("http://localhost:5094/api/sales", false)]
        [InlineData("web.push.apple.com", false)]
        public void OnlyRealPushServicesAreCalled(string address, bool allowed)
        {
            var client = new PushClient(null!, null!, new ConfigurationBuilder().Build(), NullLogger<PushClient>.Instance);
            Assert.Equal(allowed, client.IsPushService(address));
        }

        [Fact]
        public void Alerts_TheFirstAtOnce_ThoseThatFollowTogether()
        {
            var at = new DateTime(2026, 12, 24, 8, 0, 0, DateTimeKind.Utc);
            var times = new AlertTimes(TimeSpan.FromMinutes(5));
            times.Asked(1, at);
            Assert.Equal([1], times.Take(at));

            // Nine more within a minute are one alert, five minutes after the first. Another business has its own time.
            for (var i = 1; i <= 9; i++) times.Asked(1, at.AddSeconds(i * 6));
            times.Asked(2, at.AddMinutes(1));
            Assert.Equal([2], times.Take(at.AddMinutes(1)));
            Assert.Equal(at.AddMinutes(5), times.Next);
            Assert.Empty(times.Take(at.AddMinutes(4)));
            Assert.Equal([1], times.Take(at.AddMinutes(5)));
            Assert.Null(times.Next);

            times.Asked(1, at.AddHours(1));
            Assert.Equal([1], times.Take(at.AddHours(1)));
        }
    }
}
