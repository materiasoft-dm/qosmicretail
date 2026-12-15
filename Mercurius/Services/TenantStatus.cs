using Mercurius.Repo.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Mercurius.Services
{
    // Whether a business (Tenant) is active. A suspended business's staff can't sign in
    // (MercuriusSignInManager) and its app tokens stop working (Program.cs, JwtBearer
    // OnTokenValidated). Suspending also changes every one of its users' security stamps
    // (PlatformAdminApiController), which ends their browser sessions at the next 5-minute check.
    // Cached for a minute because the token check runs on every app request.
    public sealed class TenantStatus
    {
        private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

        private readonly IMemoryCache _cache;
        private readonly IServiceScopeFactory _scopes;

        public TenantStatus(IMemoryCache cache, IServiceScopeFactory scopes)
        {
            _cache = cache;
            _scopes = scopes;
        }

        public async Task<bool> IsActiveAsync(int tenantId)
        {
            var key = Key(tenantId);
            if (_cache.TryGetValue(key, out bool active)) return active;

            using var scope = _scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<MercuriusDbContext>();
            // A user whose tenant row is missing (shouldn't happen) is treated as active, as before
            // this check existed: suspension is an explicit IsActive = false.
            active = await db.Tenants.IgnoreQueryFilters().AsNoTracking()
                .Where(t => t.Id == tenantId).Select(t => (bool?)t.IsActive).FirstOrDefaultAsync() ?? true;
            _cache.Set(key, active, Lifetime);
            return active;
        }

        public void Forget(int tenantId) => _cache.Remove(Key(tenantId));

        private static string Key(int tenantId) => $"tenant-active:{tenantId}";
    }
}
