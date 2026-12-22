using System.Net.Http.Json;
using Mercurius.Shared.Account;

namespace Mercurius.Client.Services
{
    /// <summary>Sends or removes a person's picture: their own (api/account/photo) or a staff member's (api/users/{id}/photo).</summary>
    public static class PhotoUpload
    {
        public const long MaxBytes = 512 * 1024;

        public static async Task<(UserPhotoDto? Saved, string? Error)> SaveAsync(HttpClient http, string url, byte[]? jpeg)
        {
            HttpResponseMessage response;
            if (jpeg == null)
            {
                response = await http.DeleteAsync(url);
            }
            else
            {
                using var content = new MultipartFormDataContent();
                var file = new ByteArrayContent(jpeg);
                file.Headers.ContentType = new("image/jpeg");
                content.Add(file, "file", "photo.jpg");
                response = await http.PostAsync(url, content);
            }
            return response.IsSuccessStatusCode
                ? (await response.Content.ReadFromJsonAsync<UserPhotoDto>(), null)
                : (null, await ApiErrors.ReadAsync(response, "The photo couldn't be saved."));
        }
    }
}
