using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Mercurius.Common;
using Mercurius.Common.Constants;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Repositories;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Mercurius.Services.Claude
{
    public static class ApiKeys
    {
        // So a key is recognisable for what it is (in a password manager, or if it leaks somewhere).
        public const string Prefix = "merc_";

        public static string New() =>
            Prefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        public static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

        // "Authorization: Bearer <key>", or x-api-key for clients that can't set the first. Never the URL: those get logged.
        public static string? FromRequest(HttpRequest request)
        {
            var authorization = request.Headers.Authorization.ToString();
            var key = authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? authorization[7..]
                : authorization.Length > 0 ? authorization
                : request.Headers["x-api-key"].ToString();
            key = key.Trim();
            return key.StartsWith(Prefix, StringComparison.Ordinal) ? key : null;
        }
    }

    /// <summary>
    /// Marks an API request made by one of Claude's tools (<see cref="ToolApiCaller"/>), carrying who the key belongs to.
    /// Only the server can attach it, so a key itself is no use on /api: it only works through the tools.
    /// </summary>
    public sealed record ApiKeyCall(ClaimsPrincipal User, string KeyName);

    /// <summary>
    /// Signs in Claude's connection with an API key, as the user who made it. Everything is checked on each request: a
    /// revoked key, a deactivated user, a suspended business, or a user who may no longer have keys is refused at once
    /// (within a minute for role and suspension changes, which are cached).
    /// </summary>
    public sealed class ApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
    {
        public new const string Scheme = "ApiKey";
        public const string CanChangeClaim = "api_key.can_change";
        public const string KeyNameClaim = "api_key.name";

        public ApiKeyAuthenticationHandler(IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder)
            : base(options, logger, encoder) { }

        protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
        {
            if (Context.Features.Get<ApiKeyCall>() is { } call)
            {
                return AuthenticateResult.Success(new AuthenticationTicket(call.User, Scheme));
            }

            if (ApiKeys.FromRequest(Request) is not { } text) return AuthenticateResult.NoResult();

            var services = Context.RequestServices;
            var db = services.GetRequiredService<MercuriusDbContext>();
            var hash = ApiKeys.Hash(text);
            // Which business this is comes from the key, so there is no current tenant to filter by yet.
            var key = await db.ApiKeys.IgnoreQueryFilters().AsNoTracking().FirstOrDefaultAsync(k => k.KeyHash == hash && k.IsActive);
            if (key == null) return AuthenticateResult.Fail("This API key isn't valid. It may have been revoked.");

            var user = await services.GetRequiredService<UserManager<MercuriusUser>>().FindByIdAsync(key.UserId);
            if (user == null || !user.IsActive || user.TenantId != key.TenantId)
            {
                return AuthenticateResult.Fail("The account this API key belongs to is no longer active.");
            }
            if (!await services.GetRequiredService<TenantStatus>().IsActiveAsync(key.TenantId))
            {
                return AuthenticateResult.Fail("This business's account is suspended.");
            }

            var claims = (await services.GetRequiredService<BearerClaimsCache>().GetAsync(user))
                // A key belongs to one business, even when a platform admin made it.
                .Where(c => c.Type != MercuriusClaimTypes.IsPlatformAdmin)
                .Select(c => new Claim(c.Type, c.Value)).ToList();
            if (!claims.Any(c => c.Type == MercuriusClaimTypes.AccessPages && c.Value == ModuleRegistry.Pages.CONFIG_API_KEYS))
            {
                return AuthenticateResult.Fail("The person who made this API key may no longer connect Claude.");
            }
            if (key.CanChange) claims.Add(new Claim(CanChangeClaim, "true"));
            claims.Add(new Claim(KeyNameClaim, key.Name));

            var now = DateTime.UtcNow;
            if (key.LastUsedUtc == null || now - key.LastUsedUtc > TimeSpan.FromMinutes(1))
            {
                await db.ApiKeys.IgnoreQueryFilters().Where(k => k.Id == key.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(k => k.LastUsedUtc, now));
            }

            var principal = new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme));
            return AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme));
        }

        protected override Task HandleChallengeAsync(AuthenticationProperties properties)
        {
            Response.StatusCode = StatusCodes.Status401Unauthorized;
            Response.Headers.WWWAuthenticate = "Bearer";
            return Task.CompletedTask;
        }
    }
}
