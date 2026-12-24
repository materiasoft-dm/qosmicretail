using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Playwright;

namespace Mercurius.E2ETests.Infrastructure;

/// <summary>
/// A stand-in for the service that delivers notifications to phones (Apple's, Google's): it keeps what the app sends and, holding the phone's
/// keys, reads it as the phone would. <see cref="GivePhoneAsync"/> makes a page believe that it runs on such a phone.
/// The app may send here because of the Notifications__TestService setting.
/// </summary>
public sealed class FakePushService : IDisposable
{
    public sealed record Notification(string Phone, string Title, string Text, string Opens);

    private readonly HttpListener _listener = new();
    private readonly ECDiffieHellman _key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _secret = RandomNumberGenerator.GetBytes(16);
    private readonly HashSet<string> _removed = new();
    private readonly List<Notification> _received = new();
    public string BaseUrl { get; }

    public FakePushService()
    {
        var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        BaseUrl = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}";
        probe.Stop();
        _listener.Prefixes.Add(BaseUrl + "/");
        _listener.Start();
        _ = Task.Run(Loop);
    }

    public List<Notification> ReceivedOn(string phone)
    {
        lock (_received) return _received.Where(n => n.Phone == phone).ToList();
    }

    /// <summary>As when Mercurius was removed from the phone: the service answers "gone" from now on.</summary>
    public void Remove(string phone)
    {
        lock (_received) _removed.Add(phone);
    }

    /// <summary>
    /// From now on pages of this browser get their address for notifications from here instead of from the browser's maker, and whoever is
    /// asked says yes. Headless Chromium refuses both.
    /// </summary>
    public Task GivePhoneAsync(IBrowserContext context, string phone) => context.AddInitScriptAsync($$"""
        (() => {
            const saved = 'fake-push', bytes = text => Uint8Array.from(atob(text), c => c.charCodeAt(0)).buffer;
            Object.defineProperty(Notification, 'permission', { get: () => localStorage.getItem(saved + '-allowed') ?? 'default' });
            Notification.requestPermission = async () => { localStorage.setItem(saved + '-allowed', 'granted'); return 'granted'; };
            const subscription = serverKey => ({
                endpoint: '{{BaseUrl}}/{{phone}}',
                options: { applicationServerKey: bytes(serverKey) },
                getKey: name => bytes(name === 'auth' ? '{{Convert.ToBase64String(_secret)}}' : '{{Convert.ToBase64String(PublicKeyOf(_key.ExportParameters(false)))}}'),
                unsubscribe: async () => { localStorage.removeItem(saved); return true; }
            });
            PushManager.prototype.getSubscription = async () => { const key = localStorage.getItem(saved); return key ? subscription(key) : null; };
            PushManager.prototype.subscribe = async function (options) {
                const key = options.applicationServerKey.replace(/-/g, '+').replace(/_/g, '/');
                localStorage.setItem(saved, key.padEnd(Math.ceil(key.length / 4) * 4, '='));
                return this.getSubscription();
            };
        })();
        """);

    private static byte[] PublicKeyOf(ECParameters key) => [4, .. key.Q.X!, .. key.Q.Y!];

    private async Task Loop()
    {
        while (true)
        {
            HttpListenerContext call;
            try { call = await _listener.GetContextAsync(); }
            catch { return; } // stopped
            using var body = new MemoryStream();
            await call.Request.InputStream.CopyToAsync(body);
            var phone = call.Request.Url!.AbsolutePath.Trim('/');
            lock (_received)
            {
                call.Response.StatusCode = !IsAsAppleWants(call.Request.Headers) ? 400 : _removed.Contains(phone) ? 410 : 201;
                if (call.Response.StatusCode == 201) _received.Add(Read(phone, body.ToArray()));
            }
            call.Response.Close();
        }
    }

    // Apple is the strictest: it wants these, and is reported to refuse a "Topic".
    private static bool IsAsAppleWants(System.Collections.Specialized.NameValueCollection headers) =>
        int.TryParse(headers["TTL"], out var seconds) && seconds > 0 && headers["Urgency"] == "high" && headers["Content-Encoding"] == "aes128gcm"
        && headers["Authorization"]?.StartsWith("vapid t=") == true && headers["Topic"] == null;

    // What the phone does (RFC 8291 and 8188): the key comes from its own key pair, the sender's (sent along) and the secret only the two have.
    private Notification Read(string phone, byte[] message)
    {
        var (salt, sender, content) = (message[..16], message[21..86], message[86..]);
        using var from = ECDiffieHellman.Create(new ECParameters { Curve = ECCurve.NamedCurves.nistP256, Q = new ECPoint { X = sender[1..33], Y = sender[33..] } });
        var info = Encoding.ASCII.GetBytes("WebPush: info\0").Concat(PublicKeyOf(_key.ExportParameters(false))).Concat(sender).ToArray();
        var shared = HKDF.DeriveKey(HashAlgorithmName.SHA256, _key.DeriveRawSecretAgreement(from.PublicKey), 32, _secret, info);
        using var cipher = new AesGcm(HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 16, salt, Encoding.ASCII.GetBytes("Content-Encoding: aes128gcm\0")), 16);
        var text = new byte[content.Length - 16];
        cipher.Decrypt(HKDF.DeriveKey(HashAlgorithmName.SHA256, shared, 12, salt, Encoding.ASCII.GetBytes("Content-Encoding: nonce\0")), content[..^16], content[^16..], text);
        var notification = JsonDocument.Parse(text.AsMemory(0, Array.LastIndexOf(text, (byte)2))).RootElement.GetProperty("notification");
        return new Notification(phone, notification.GetProperty("title").GetString()!, notification.GetProperty("body").GetString()!, notification.GetProperty("navigate").GetString()!);
    }

    public void Dispose()
    {
        try { _listener.Stop(); } catch { /* already stopped */ }
        _key.Dispose();
    }
}
