using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Mercurius.Shared.Account;

namespace Mercurius.App.Core.Services
{
    /// <summary>
    /// Who is signed in to this device: the bearer token the server issued (api/auth/login) and the
    /// user's claims (api/auth/claims: the same permissions the web's cookie carries). Both are kept
    /// in the app's database, so the app opens signed in, with the right menus, without a connection.
    /// The token is only checked by the server: offline the app trusts what it has, and the first
    /// request the server refuses (deactivated, password reset) sends the person to sign in again.
    /// One per app (singleton), shared by every page and the background sync.
    /// </summary>
    public sealed class AppSession
    {
        private const string TokenKey = "auth.token";
        private const string ClaimsKey = "auth.claims";
        private const string UserIdKey = "auth.userId";
        private const string IssuedKey = "auth.issuedUtc";
        private static readonly TimeSpan RefreshTokenAfter = TimeSpan.FromDays(1);
        private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

        private readonly AppDatabase _db;
        private readonly AppOptions _options;
        private readonly HttpClient _http;
        private readonly SemaphoreSlim _loadLock = new(1, 1);
        private bool _loaded;

        public AppSession(AppDatabase db, AppOptions options)
        {
            _db = db;
            _options = options;
            _http = new HttpClient { BaseAddress = options.ServerBaseUrl, Timeout = TimeSpan.FromSeconds(30) };
        }

        public string? Token { get; private set; }
        public string? UserId { get; private set; }
        public ClaimsPrincipal User { get; private set; } = new(new ClaimsIdentity());
        public DateTime? IssuedUtc { get; private set; }

        public event Action? Changed;

        public async Task LoadAsync()
        {
            if (_loaded) return;
            await _loadLock.WaitAsync();
            try
            {
                if (_loaded) return;
                Token = await _db.GetSettingAsync(TokenKey);
                UserId = await _db.GetSettingAsync(UserIdKey);
                var issued = await _db.GetSettingAsync(IssuedKey);
                IssuedUtc = DateTime.TryParse(issued, null, System.Globalization.DateTimeStyles.RoundtripKind, out var at) ? at : null;
                var claims = await _db.GetSettingAsync(ClaimsKey);
                User = Token == null || claims == null
                    ? new ClaimsPrincipal(new ClaimsIdentity())
                    : ToPrincipal(JsonSerializer.Deserialize<List<ClaimDto>>(claims, Json) ?? new());
                _loaded = true;
            }
            finally
            {
                _loadLock.Release();
            }
        }

        /// <returns>null when signed in, else what to tell the person.</returns>
        public async Task<string?> SignInAsync(string email, string password)
        {
            HttpResponseMessage response;
            try
            {
                response = await _http.PostAsJsonAsync("api/auth/login",
                    new AppLoginRequest { Email = email.Trim(), Password = password, App = _options.AppName });
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return "Can't reach the Mercurius server. Signing in needs a connection the first time; after that the app works offline.";
            }

            if (!response.IsSuccessStatusCode)
            {
                if ((int)response.StatusCode == 429) return "Too many sign-in attempts. Wait a minute and try again.";
                try
                {
                    var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
                    if (problem.TryGetProperty("error", out var error) && error.GetString() is { Length: > 0 } message)
                    {
                        return message == "Invalid credentials." ? "That sign-in and password don't match an account." : message;
                    }
                }
                catch (JsonException) { }
                return $"Sign-in failed ({(int)response.StatusCode}).";
            }

            var login = await response.Content.ReadFromJsonAsync<AppLoginResponse>(Json);
            if (login == null || string.IsNullOrEmpty(login.Token)) return "The server's answer couldn't be read. Try again.";

            var claims = await FetchClaimsAsync(login.Token);
            if (claims == null) return "Signed in, but your permissions couldn't be loaded. Try again.";

            // Someone else signing in on this device: their saved data isn't this person's to see.
            var previousUser = await _db.GetSettingAsync(UserIdKey);
            if (previousUser != null && previousUser != login.UserId) await ForgetSavedResponsesAsync(previousUser);

            await SaveAsync(login.Token, login.UserId, claims);
            return null;
        }

        /// <summary>
        /// While online: reloads the claims (a role change since sign-in) and swaps an older token for
        /// a fresh one. A 401 means the server no longer accepts this sign-in: the person is signed out
        /// (their unsent changes stay). Any other failure (offline) keeps what the device has.
        /// </summary>
        public async Task RefreshAsync()
        {
            await LoadAsync();
            if (Token == null || UserId == null) return;
            try
            {
                var token = Token;
                if (IssuedUtc == null || DateTime.UtcNow - IssuedUtc > RefreshTokenAfter)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, "api/auth/refresh");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                    using var response = await _http.SendAsync(request);
                    if (response.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        await SignOutLocallyAsync();
                        return;
                    }
                    if (response.IsSuccessStatusCode)
                    {
                        var fresh = await response.Content.ReadFromJsonAsync<AppLoginResponse>(Json);
                        if (!string.IsNullOrEmpty(fresh?.Token)) token = fresh.Token;
                    }
                }

                var claims = await FetchClaimsAsync(token, signOutOn401: true);
                if (claims != null) await SaveAsync(token, UserId, claims);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                // Offline: keep the sign-in this device has.
            }
        }

        /// <summary>Signs out of this device: forgets the token and this user's saved data. Unsent changes stay.</summary>
        public async Task SignOutAsync()
        {
            if (Token != null)
            {
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, "api/auth/logout");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token);
                    using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                    await _http.SendAsync(request, cts.Token);   // only for the audit trail
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
            }
            if (UserId != null) await ForgetSavedResponsesAsync(UserId);
            await SignOutLocallyAsync();
        }

        /// <summary>The server refused the token (401): sign out here, keeping the saved data for when they sign back in.</summary>
        public async Task SignOutLocallyAsync()
        {
            await _db.SetSettingAsync(TokenKey, null);
            await _db.SetSettingAsync(ClaimsKey, null);
            await _db.SetSettingAsync(IssuedKey, null);
            Token = null;
            IssuedUtc = null;
            User = new ClaimsPrincipal(new ClaimsIdentity());
            Changed?.Invoke();
        }

        private async Task<List<ClaimDto>?> FetchClaimsAsync(string token, bool signOutOn401 = false)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "api/auth/claims");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            using var response = await _http.SendAsync(request);
            if (response.StatusCode == HttpStatusCode.Unauthorized && signOutOn401)
            {
                await SignOutLocallyAsync();
                return null;
            }
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<List<ClaimDto>>(Json) : null;
        }

        private async Task SaveAsync(string token, string userId, List<ClaimDto> claims)
        {
            var issued = token == Token && IssuedUtc != null ? IssuedUtc.Value : DateTime.UtcNow;
            await _db.SetSettingAsync(TokenKey, token);
            await _db.SetSettingAsync(UserIdKey, userId);
            await _db.SetSettingAsync(IssuedKey, issued.ToString("o"));
            await _db.SetSettingAsync(ClaimsKey, JsonSerializer.Serialize(claims, Json));
            Token = token;
            UserId = userId;
            IssuedUtc = issued;
            User = ToPrincipal(claims);
            _loaded = true;
            Changed?.Invoke();
        }

        private Task ForgetSavedResponsesAsync(string userId) =>
            _db.ExecuteAsync("DELETE FROM responses WHERE user_id = $user; DELETE FROM records WHERE user_id = $user", ("$user", userId));

        // Same shape as the web's cookie identity: name and role claim types as Identity issues them.
        private static ClaimsPrincipal ToPrincipal(IEnumerable<ClaimDto> claims) =>
            new(new ClaimsIdentity(claims.Select(c => new Claim(c.Type, c.Value)), "Bearer", ClaimTypes.Name, ClaimTypes.Role));
    }
}
