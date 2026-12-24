using Mercurius.Repo.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Services.Notifications
{
    /// <summary>
    /// This server's own key for sending notifications (VAPID): a device accepts them only from the key it was registered with. Made on first use
    /// and kept where the sign-in keys are, outside the web root and outside git. If that file is ever lost, the devices are too: each registers
    /// again by itself the next time Mercurius is opened on it.
    /// </summary>
    public sealed class PushKey
    {
        private readonly string _path;
        private readonly IServiceScopeFactory _scopes;
        private readonly SemaphoreSlim _gate = new(1, 1);
        private byte[]? _key;

        public PushKey(IWebHostEnvironment environment, IServiceScopeFactory scopes)
        {
            _path = Path.Combine(environment.ContentRootPath, "App_Data", "notification-key.txt");
            _scopes = scopes;
        }

        internal async Task<byte[]> GetAsync(CancellationToken ct)
        {
            if (_key != null) return _key;
            await _gate.WaitAsync(ct);
            try
            {
                if (_key != null) return _key;
                if (File.Exists(_path)) return _key = Convert.FromBase64String(await File.ReadAllTextAsync(_path, ct));

                using var scope = _scopes.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<MercuriusDbContext>();
                await db.NotificationDevices.IgnoreQueryFilters().ExecuteDeleteAsync(ct); // registered with a key that is gone
                var key = WebPush.NewPrivateKey();
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                await File.WriteAllTextAsync(_path, Convert.ToBase64String(key), ct);
                return _key = key;
            }
            finally
            {
                _gate.Release();
            }
        }
    }
}
