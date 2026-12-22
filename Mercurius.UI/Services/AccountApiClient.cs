using System.Net;
using System.Net.Http.Json;
using Mercurius.Shared.Account;

namespace Mercurius.Client.Services
{
    // The signed-in user's own account: branch switching and personal settings.
    public class AccountApiClient
    {
        private readonly HttpClient _http;

        public AccountApiClient(HttpClient http) => _http = http;

        public async Task<(BranchOptionDto? Branch, string? Error)> SwitchBranchAsync(int locationId)
        {
            var response = await _http.PostAsJsonAsync("api/account/branch", new SwitchBranchRequest { LocationId = locationId });
            if (response.IsSuccessStatusCode) return (await response.Content.ReadFromJsonAsync<BranchOptionDto>(), null);
            return (null, response.StatusCode == HttpStatusCode.Forbidden ? "That branch isn't available to you." : "Couldn't switch branch.");
        }

        public async Task<AccountProfileDto?> GetProfileAsync() =>
            await _http.GetFromJsonAsync<AccountProfileDto>("api/account/profile");

        public async Task<(bool Success, string? Error)> UpdateProfileAsync(UpdateAccountProfileRequest request) =>
            await SendAsync(_http.PutAsJsonAsync("api/account/profile", request), "Couldn't save your details.");

        public async Task<(bool Success, string? Error)> ChangePasswordAsync(ChangePasswordRequest request) =>
            await SendAsync(_http.PostAsJsonAsync("api/account/change-password", request), "Couldn't change your password.");

        public async Task<(bool Success, string? Error)> SetPinAsync(SetPinRequest request) =>
            await SendAsync(_http.PostAsJsonAsync("api/account/pin", request), "Couldn't save your PIN.");

        public async Task<(bool Success, string? Error)> RemovePinAsync() =>
            await SendAsync(_http.DeleteAsync("api/account/pin"), "Couldn't turn off your PIN.");

        /// <param name="jpeg">null removes the photo.</param>
        public Task<(UserPhotoDto? Saved, string? Error)> SavePhotoAsync(byte[]? jpeg) =>
            PhotoUpload.SaveAsync(_http, "api/account/photo", jpeg);

        private static async Task<(bool Success, string? Error)> SendAsync(Task<HttpResponseMessage> call, string fallback)
        {
            HttpResponseMessage response;
            try
            {
                response = await call;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                return (false, "This needs a connection. Try again when you're back online.");
            }
            if (response.IsSuccessStatusCode) return (true, null);
            try
            {
                var body = await response.Content.ReadFromJsonAsync<Dictionary<string, object>>();
                if (body != null && body.TryGetValue("error", out var e) && e != null) return (false, e.ToString());
            }
            catch
            {
                // Not a JSON error body.
            }
            return (false, fallback);
        }
    }
}
