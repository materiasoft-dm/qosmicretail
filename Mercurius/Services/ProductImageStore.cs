using Mercurius.Repo.Repositories;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Services
{
    // Product photos, one folder per business: <root>/<tenantId>/<random name>.<ext>, where root is
    // App_Data/ProductImages (or config ProductImages:Path). Kept outside wwwroot so the static file
    // middleware never serves them: GET /ProductImages/{tenantId}/{file} (ProductImagesController)
    // serves a photo only to a signed-in user of that business. Product.ImageFilename keeps just the
    // file name; the folder comes from the product's TenantId.
    //
    // The business's own password-screen photo (Tenant.WelcomePhotoFilename) and its staff's
    // pictures (MercuriusUser.PhotoFilename) are kept here too.
    //
    // Photos uploaded before this lived together in wwwroot/ProductImages; MoveLegacyAsync (startup)
    // moves each into its product's business folder.
    public sealed class ProductImageStore
    {
        private readonly string _root;
        private readonly string _legacyRoot;
        private readonly ILogger<ProductImageStore> _logger;

        public ProductImageStore(IWebHostEnvironment env, IConfiguration config, ILogger<ProductImageStore> logger)
        {
            var configured = config["ProductImages:Path"];
            _root = string.IsNullOrWhiteSpace(configured)
                ? Path.Combine(env.ContentRootPath, "App_Data", "ProductImages")
                : Path.GetFullPath(configured);
            _legacyRoot = Path.Combine(env.WebRootPath ?? Path.Combine(env.ContentRootPath, "wwwroot"), "ProductImages");
            _logger = logger;
        }

        public static string Url(int tenantId, string? fileName) =>
            string.IsNullOrWhiteSpace(fileName) ? "" : $"/ProductImages/{tenantId}/{Uri.EscapeDataString(fileName)}";

        public async Task<string> SaveAsync(int tenantId, Stream content, string extension, CancellationToken ct)
        {
            var folder = TenantFolder(tenantId);
            Directory.CreateDirectory(folder);
            var name = $"{Guid.NewGuid():N}{extension}";
            await using var file = new FileStream(Path.Combine(folder, name), FileMode.CreateNew);
            await content.CopyToAsync(file, ct);
            return name;
        }

        // The photo's path on disk, or null. Only a plain file name inside that business's folder
        // is accepted, so a crafted name can't reach another folder.
        public string? Find(int tenantId, string fileName)
        {
            if (tenantId <= 0 || !IsPlainName(fileName)) return null;
            var path = Path.Combine(TenantFolder(tenantId), fileName);
            return File.Exists(path) ? path : null;
        }

        // Removes a photo that was replaced. One that can't be removed is only wasted space.
        public void Delete(int tenantId, string fileName)
        {
            var path = Find(tenantId, fileName);
            if (path == null) return;
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _logger.LogWarning(ex, "Could not delete replaced photo {File}", fileName);
            }
        }

        public async Task MoveLegacyAsync(MercuriusDbContext db)
        {
            if (!Directory.Exists(_legacyRoot)) return;
            var photos = await db.Products.IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.ImageFilename != null && p.ImageFilename != "")
                .Select(p => new { p.TenantId, p.ImageFilename })
                .ToListAsync();
            var moved = 0;
            foreach (var photo in photos.DistinctBy(p => (p.TenantId, p.ImageFilename)))
            {
                if (photo.TenantId <= 0 || !IsPlainName(photo.ImageFilename)) continue;
                var source = Path.Combine(_legacyRoot, photo.ImageFilename);
                if (!File.Exists(source)) continue;
                var folder = TenantFolder(photo.TenantId);
                var target = Path.Combine(folder, photo.ImageFilename);
                try
                {
                    Directory.CreateDirectory(folder);
                    // Names are random GUIDs, so two businesses never share one; copy-then-delete
                    // keeps the original if anything fails halfway.
                    if (!File.Exists(target)) File.Copy(source, target);
                    File.Delete(source);
                    moved++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Could not move product photo {File} into its business folder", photo.ImageFilename);
                }
            }
            if (moved > 0) _logger.LogInformation("Moved {Count} product photos into per-business folders", moved);
        }

        // What the file really is, from its first bytes (the name and content type are the sender's word).
        public static async Task<string?> ImageExtensionAsync(Stream stream, CancellationToken ct)
        {
            var head = new byte[12];
            var read = await stream.ReadAtLeastAsync(head, head.Length, throwOnEndOfStream: false, ct);
            stream.Position = 0;
            if (read < head.Length) return null;
            if (head.AsSpan().StartsWith(new byte[] { 0xFF, 0xD8, 0xFF })) return ".jpg";
            if (head.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 })) return ".png";
            if (head.AsSpan(0, 4).SequenceEqual("RIFF"u8) && head.AsSpan(8, 4).SequenceEqual("WEBP"u8)) return ".webp";
            return null;
        }

        private string TenantFolder(int tenantId) => Path.Combine(_root, tenantId.ToString(System.Globalization.CultureInfo.InvariantCulture));

        private static bool IsPlainName(string name) =>
            !string.IsNullOrWhiteSpace(name) && name == Path.GetFileName(name) && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
            && name != "." && name != "..";
    }
}
