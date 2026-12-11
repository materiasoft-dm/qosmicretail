using System.Security.Claims;
using Mercurius.Repo.IdentityModel;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Caching.Memory;

namespace Mercurius.Services
{
    // The claims a cookie sign-in would carry for a user (role permissions, platform admin, display
    // name), for requests authenticated by a bearer token (the installable app, Mercurius.App).
    // Built by the same MercuriusClaimsPrincipalFactory as the cookie, and kept for a minute so a
    // page's burst of API calls doesn't rebuild them each time. Keyed on the security stamp too, so
    // a password reset or deactivation never reuses an old entry.
    public sealed class BearerClaimsCache
    {
        private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

        private readonly IMemoryCache _cache;
        private readonly IUserClaimsPrincipalFactory<MercuriusUser> _factory;

        public BearerClaimsCache(IMemoryCache cache, IUserClaimsPrincipalFactory<MercuriusUser> factory)
        {
            _cache = cache;
            _factory = factory;
        }

        public async Task<IReadOnlyList<(string Type, string Value)>> GetAsync(MercuriusUser user)
        {
            var key = $"bearer-claims:{user.Id}:{user.SecurityStamp}";
            if (_cache.TryGetValue(key, out IReadOnlyList<(string Type, string Value)>? cached) && cached != null)
            {
                return cached;
            }
            var principal = await _factory.CreateAsync(user);
            var claims = principal.Claims.Select(c => (c.Type, c.Value)).ToList();
            _cache.Set(key, (IReadOnlyList<(string Type, string Value)>)claims, Lifetime);
            return claims;
        }

    }
}
