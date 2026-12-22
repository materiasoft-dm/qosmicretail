using Mercurius.Repo.IdentityModel;
using Microsoft.AspNetCore.Identity;

namespace Mercurius.Services
{
    /// <summary>
    /// A user's picture, uploaded by themselves (Account settings) or by an administrator (Settings →
    /// Users). Kept with the business's other photos (ProductImageStore), so only signed-in people of
    /// that business can open it; the saved-users sign-in screen gets it from <see cref="SavedSignIns"/>.
    /// </summary>
    public sealed class StaffPhotos
    {
        // The pages shrink a photo to 480 px before sending it, far below this. It is also sent
        // inside the sign-in page, so it must stay small.
        public const int MaxBytes = 512 * 1024;

        private readonly UserManager<MercuriusUser> _users;
        private readonly ProductImageStore _images;

        public StaffPhotos(UserManager<MercuriusUser> users, ProductImageStore images)
        {
            _users = users;
            _images = images;
        }

        public static string? Url(MercuriusUser user) =>
            user.PhotoFilename == null ? null : ProductImageStore.Url(user.TenantId, user.PhotoFilename);

        /// <returns>What went wrong, or null.</returns>
        public async Task<string?> SaveAsync(MercuriusUser user, IFormFile? file, CancellationToken ct)
        {
            if (file == null || file.Length == 0) return "Choose a photo to upload.";
            if (file.Length > MaxBytes) return "The photo must be 512 KB or smaller.";
            await using var stream = file.OpenReadStream();
            var extension = await ProductImageStore.ImageExtensionAsync(stream, ct);
            if (extension == null) return "Only JPG, PNG or WebP photos are supported.";

            var saved = await _images.SaveAsync(user.TenantId, stream, extension, ct);
            var error = await ReplaceAsync(user, saved);
            if (error != null) _images.Delete(user.TenantId, saved);
            return error;
        }

        public Task<string?> RemoveAsync(MercuriusUser user) => ReplaceAsync(user, null);

        private async Task<string?> ReplaceAsync(MercuriusUser user, string? filename)
        {
            var previous = user.PhotoFilename;
            user.PhotoFilename = filename;
            var result = await _users.UpdateAsync(user);
            if (!result.Succeeded) return string.Join(" ", result.Errors.Select(e => e.Description));
            if (previous != null) _images.Delete(user.TenantId, previous);
            return null;
        }
    }
}
