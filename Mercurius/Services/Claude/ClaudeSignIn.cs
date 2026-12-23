using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services.Auditing;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Services.Claude
{
    /// <summary>
    /// "Sign in with Mercurius" from Claude (OAuth 2.1 with PKCE, as the MCP specification asks): Claude opens
    /// <see cref="PagePath"/> in the person's browser, they sign in and press Allow, and Claude gets a code it trades for
    /// tokens here. What was allowed is an <see cref="ApiKey"/> row with IsSignIn, so it is listed, checked and stopped
    /// exactly like an API key. Codes and tokens are encrypted by the server and hold only that row's id, so none are stored.
    ///
    /// Only Claude can use this: the addresses it may be sent back to are fixed (<see cref="ClientName"/>). That makes
    /// the client id just a label the code and tokens are tied to, so registrations aren't kept and Claude's client
    /// metadata document isn't fetched.
    /// </summary>
    public sealed class ClaudeSignIn
    {
        public const string PagePath = "/account/connect-claude";
        public const string RegisterPath = "/oauth/register";
        public const string TokenPath = "/oauth/token";
        public const string ResourceMetadataPath = "/.well-known/oauth-protected-resource";
        public const string ServerMetadataPath = "/.well-known/oauth-authorization-server";
        public const string AccessTokenPrefix = ApiKeys.Prefix + "at_";

        public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan AccessLifetime = TimeSpan.FromHours(1);
        // Without use for this long, Claude has to be allowed again.
        public static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(90);
        // A refresh whose answer got lost may be asked for again this soon; later, a used refresh token means it was copied.
        public static readonly TimeSpan RefreshRetryWindow = TimeSpan.FromMinutes(2);

        private static readonly string[] HostedCallbacks =
        {
            "https://claude.ai/api/mcp/auth_callback",
            "https://claude.com/api/mcp/auth_callback",
        };

        private readonly ITimeLimitedDataProtector _codes, _access, _refresh;

        public ClaudeSignIn(IDataProtectionProvider protection)
        {
            ITimeLimitedDataProtector For(string use) => protection.CreateProtector("Mercurius.ClaudeSignIn", use).ToTimeLimitedDataProtector();
            (_codes, _access, _refresh) = (For("code"), For("access"), For("refresh"));
        }

        private sealed record Code(int Id, string ClientId, string RedirectUri, string Challenge);
        private sealed record Refresh(int Id, int Generation, string ClientId);

        // ---------------------------------------------------------------- the request Claude opens the page with

        /// <summary>Who gets the code at this address: "Claude" (web, desktop, phone), "Claude Code" (a program on the
        /// person's own computer, on any port), or null when it isn't one of Claude's.</summary>
        public static string? ClientName(string? redirectUri)
        {
            if (redirectUri == null) return null;
            if (HostedCallbacks.Contains(redirectUri, StringComparer.Ordinal)) return "Claude";
            return Uri.TryCreate(redirectUri, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttp
                && uri.Host is "localhost" or "127.0.0.1" && uri.AbsolutePath == "/callback"
                && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0 ? "Claude Code" : null;
        }

        public static bool IsClientId(string? clientId) => clientId is { Length: > 0 and <= 500 };

        /// <summary>What's wrong with the rest of the request (an OAuth error code), or null.</summary>
        public static string? Problem(HttpRequest request, string? responseType, string? challenge, string? challengeMethod, string? resource) =>
            responseType != "code" ? "unsupported_response_type"
            // S256 of a verifier: 32 bytes, base64url.
            : challengeMethod != "S256" || challenge is not { Length: 43 } ? "invalid_request"
            : !IsThisServer(request, resource) ? "invalid_target"
            : null;

        /// <summary>The address to send the browser back to Claude with.</summary>
        public static string BackToClaude(HttpRequest request, string redirectUri, string? state, string name, string value)
        {
            var query = new Dictionary<string, string?> { [name] = value, ["iss"] = Origin(request) };
            if (!string.IsNullOrEmpty(state)) query["state"] = state;
            return Microsoft.AspNetCore.WebUtilities.QueryHelpers.AddQueryString(redirectUri, query);
        }

        public static string Origin(HttpRequest request) => $"{request.Scheme}://{request.Host}".ToLowerInvariant();

        private static bool IsThisServer(HttpRequest request, string? resource) =>
            string.IsNullOrEmpty(resource)
            || resource.TrimEnd('/').Equals(Origin(request) + ClaudeConnection.Path, StringComparison.OrdinalIgnoreCase);

        // ---------------------------------------------------------------- allowed

        /// <summary>The person pressed Allow: records the connection and returns the code Claude trades for tokens.</summary>
        public async Task<string> AllowAsync(IUnitOfWork unitOfWork, string userId, string clientId, string redirectUri, string challenge, bool canChange, CancellationToken ct)
        {
            // Connections that were allowed but that Claude never came back for.
            var before = DateTime.UtcNow - TimeSpan.FromHours(1);
            await unitOfWork.Query<ApiKey>().Where(k => k.IsSignIn && k.TokenGeneration == 0 && k.CreatedUtc < before).ExecuteDeleteAsync(ct);

            var connection = new ApiKey
            {
                UserId = userId,
                Name = ClientName(redirectUri) ?? throw new ArgumentException("Not an address of Claude's.", nameof(redirectUri)),
                IsSignIn = true,
                // Nobody ever has this key: a sign-in is only used through its tokens.
                KeyHash = ApiKeys.Hash(ApiKeys.New()),
                CanChange = canChange,
                CreatedUtc = DateTime.UtcNow,
                IsActive = true
            };
            await unitOfWork.Repository<ApiKey>().AddAsync(connection, ct);
            await unitOfWork.SaveChangesAsync(ct);
            return _codes.Protect(JsonSerializer.Serialize(new Code(connection.Id, clientId, redirectUri, challenge)), CodeLifetime);
        }

        /// <summary>Which connection an access token belongs to; null when it's expired or not one of ours.</summary>
        public int? ReadAccessToken(string token) =>
            Open(_access, token[AccessTokenPrefix.Length..]) is { } id && int.TryParse(id, out var value) ? value : null;

        // ---------------------------------------------------------------- tokens

        private async Task<IResult> TokenAsync(HttpContext http, CancellationToken ct)
        {
            http.Response.Headers.CacheControl = "no-store";
            if (!http.Request.HasFormContentType) return Refuse("invalid_request", "Send the request as a form.");
            var form = await http.Request.ReadFormAsync(ct);
            var clientId = form["client_id"].ToString();
            if (!IsThisServer(http.Request, form["resource"])) return Refuse("invalid_target", "Tokens are only given for this server.");

            return form["grant_type"].ToString() switch
            {
                "authorization_code" => await FromCodeAsync(http, form, clientId, ct),
                "refresh_token" => await FromRefreshAsync(http, form["refresh_token"].ToString(), clientId, ct),
                _ => Refuse("unsupported_grant_type", "Use authorization_code or refresh_token.")
            };
        }

        private async Task<IResult> FromCodeAsync(HttpContext http, IFormCollection form, string clientId, CancellationToken ct)
        {
            const string expired = "This code isn't valid, has expired or was already used.";
            if (Read<Code>(_codes, form["code"].ToString()) is not { } code || code.ClientId != clientId) return Refuse("invalid_grant", expired);
            // OAuth 2.1 no longer sends the redirect address here; when it is sent it has to match.
            if (form["redirect_uri"].ToString() is { Length: > 0 } redirectUri && redirectUri != code.RedirectUri) return Refuse("invalid_grant", expired);
            var verifier = SHA256.HashData(Encoding.ASCII.GetBytes(form["code_verifier"].ToString()));
            var challenge = Microsoft.AspNetCore.WebUtilities.WebEncoders.Base64UrlEncode(verifier);
            if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(challenge), Encoding.ASCII.GetBytes(code.Challenge))) return Refuse("invalid_grant", expired);

            // Moving on from generation 0 is what makes a code work once.
            var db = http.RequestServices.GetRequiredService<MercuriusDbContext>();
            return await AdvanceAsync(db, code.Id, 0, ct) ? Tokens(code.Id, 1, clientId) : Refuse("invalid_grant", expired);
        }

        private async Task<IResult> FromRefreshAsync(HttpContext http, string token, string clientId, CancellationToken ct)
        {
            const string ended = "This connection has ended. Connect Claude to Mercurius again.";
            if (Read<Refresh>(_refresh, token) is not { } refresh || refresh.ClientId != clientId) return Refuse("invalid_grant", ended);

            var db = http.RequestServices.GetRequiredService<MercuriusDbContext>();
            async Task<ApiKey?> Load() => await db.ApiKeys.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(k => k.Id == refresh.Id && k.IsSignIn && k.IsActive, ct);

            var connection = await Load();
            if (connection == null || (await ApiKeys.OwnerAsync(http.RequestServices, connection)).Problem != null) return Refuse("invalid_grant", ended);

            if (connection.TokenGeneration == refresh.Generation)
            {
                if (await AdvanceAsync(db, connection.Id, refresh.Generation, ct)) return Tokens(connection.Id, refresh.Generation + 1, clientId);
                connection = await Load(); // the same refresh, sent twice at once
                if (connection == null) return Refuse("invalid_grant", ended);
            }
            if (connection.TokenGeneration == refresh.Generation + 1 && DateTime.UtcNow - connection.TokensUtc < RefreshRetryWindow)
            {
                return Tokens(connection.Id, connection.TokenGeneration, clientId);
            }

            // An old refresh token: either it or the newer one is in the wrong hands, so both stop working.
            var now = DateTime.UtcNow;
            await db.ApiKeys.IgnoreQueryFilters().Where(k => k.Id == connection.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(k => k.IsActive, false).SetProperty(k => k.RevokedUtc, now), ct);
            await http.RequestServices.GetRequiredService<IAuditLogger>().LogAsync(AuditActions.ClaudeDisconnected,
                $"{connection.Name} was disconnected: an old sign-in token was used again", null,
                new AuditActor(connection.UserId, null, connection.TenantId), entityType: nameof(ApiKey), entityId: connection.Id.ToString());
            return Refuse("invalid_grant", ended);
        }

        // One update, so of two requests at once only one can win.
        private static async Task<bool> AdvanceAsync(MercuriusDbContext db, int id, int from, CancellationToken ct)
        {
            var now = DateTime.UtcNow;
            return await db.ApiKeys.IgnoreQueryFilters().Where(k => k.Id == id && k.IsSignIn && k.IsActive && k.TokenGeneration == from)
                .ExecuteUpdateAsync(s => s.SetProperty(k => k.TokenGeneration, from + 1).SetProperty(k => k.TokensUtc, now), ct) == 1;
        }

        private IResult Tokens(int id, int generation, string clientId) => Results.Json(new JsonObject
        {
            ["access_token"] = AccessTokenPrefix + _access.Protect(id.ToString(), AccessLifetime),
            ["token_type"] = "Bearer",
            ["expires_in"] = (int)AccessLifetime.TotalSeconds,
            ["refresh_token"] = _refresh.Protect(JsonSerializer.Serialize(new Refresh(id, generation, clientId)), RefreshLifetime)
        });

        private static IResult Refuse(string error, string description) =>
            Results.Json(new JsonObject { ["error"] = error, ["error_description"] = description }, statusCode: StatusCodes.Status400BadRequest);

        private static T? Read<T>(ITimeLimitedDataProtector protector, string text) where T : class =>
            Open(protector, text) is { } json ? JsonSerializer.Deserialize<T>(json) : null;

        private static string? Open(ITimeLimitedDataProtector protector, string text)
        {
            try { return text.Length == 0 ? null : protector.Unprotect(text); }
            catch (CryptographicException) { return null; }
            catch (FormatException) { return null; }
        }

        // ---------------------------------------------------------------- how Claude finds all this

        public static void Map(WebApplication app)
        {
            // With and without the path of what it describes: clients try both.
            foreach (var path in new[] { ResourceMetadataPath, ResourceMetadataPath + ClaudeConnection.Path })
            {
                app.MapGet(path, (HttpRequest request) => Results.Json(new JsonObject
                {
                    ["resource"] = Origin(request) + ClaudeConnection.Path,
                    ["resource_name"] = "Mercurius",
                    ["authorization_servers"] = new JsonArray(Origin(request)),
                    ["bearer_methods_supported"] = new JsonArray("header")
                }));
            }
            app.MapGet(ServerMetadataPath, (HttpRequest request) => Results.Json(new JsonObject
            {
                ["issuer"] = Origin(request),
                ["authorization_endpoint"] = Origin(request) + PagePath,
                ["token_endpoint"] = Origin(request) + TokenPath,
                ["registration_endpoint"] = Origin(request) + RegisterPath,
                ["response_types_supported"] = new JsonArray("code"),
                ["grant_types_supported"] = new JsonArray("authorization_code", "refresh_token"),
                ["code_challenge_methods_supported"] = new JsonArray("S256"),
                ["token_endpoint_auth_methods_supported"] = new JsonArray("none"),
                ["client_id_metadata_document_supported"] = true,
                ["authorization_response_iss_parameter_supported"] = true
            }));
            app.MapPost(RegisterPath, RegisterAsync);
            app.MapPost(TokenPath, (HttpContext http, ClaudeSignIn signIn, CancellationToken ct) => signIn.TokenAsync(http, ct));
        }

        // For versions of Claude that register first. Nothing is kept (see the class summary).
        private static async Task<IResult> RegisterAsync(HttpContext http, CancellationToken ct)
        {
            string[] addresses;
            try
            {
                var asked = await JsonNode.ParseAsync(http.Request.Body, cancellationToken: ct);
                addresses = asked?["redirect_uris"]?.AsArray().Select(a => a!.GetValue<string>()).ToArray() ?? [];
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException or FormatException)
            {
                return Refuse("invalid_client_metadata", "Send the registration as JSON.");
            }
            if (addresses.Length is 0 or > 10 || addresses.Any(a => ClientName(a) == null))
                return Refuse("invalid_redirect_uri", "Only Claude can connect here.");

            http.Response.Headers.CacheControl = "no-store";
            return Results.Json(new JsonObject
            {
                ["client_id"] = Guid.NewGuid().ToString("N"),
                ["client_id_issued_at"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                ["client_name"] = ClientName(addresses[0]),
                ["redirect_uris"] = new JsonArray(addresses.Select(a => (JsonNode)a).ToArray()),
                ["grant_types"] = new JsonArray("authorization_code", "refresh_token"),
                ["response_types"] = new JsonArray("code"),
                ["token_endpoint_auth_method"] = "none"
            }, statusCode: StatusCodes.Status201Created);
        }
    }
}
