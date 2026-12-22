using System.Security.Claims;
using Mercurius.Common.Constants;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services;
using Mercurius.Shared.Configuration;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Mercurius.Controllers.Api
{
    /// <summary>
    /// Settings → Appearance: the background of this business's "Choose your own password" screen, a
    /// ready-made one or its own photo. Online only, under /api/admin so the offline worker never saves it.
    /// </summary>
    [ApiController]
    [Route("api/admin/appearance")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.CONFIG_APPEARANCE)]
    public class AppearanceApiController : ControllerBase
    {
        private const long MaxPhotoBytes = 5 * 1024 * 1024;

        private readonly IUnitOfWork _unitOfWork;
        private readonly ProductImageStore _images;

        public AppearanceApiController(IUnitOfWork unitOfWork, ProductImageStore images)
        {
            _unitOfWork = unitOfWork;
            _images = images;
        }

        [HttpGet]
        public async Task<ActionResult<AppearanceSettingsDto>> Get(CancellationToken ct)
        {
            var tenant = await MyTenantAsync(ct);
            return tenant == null ? NotFound() : Ok(ToDto(tenant));
        }

        [HttpPut("background")]
        public async Task<ActionResult<AppearanceSettingsDto>> SaveBackground(SaveWelcomeBackgroundRequest request, CancellationToken ct)
        {
            var tenant = await MyTenantAsync(ct);
            if (tenant == null) return NotFound();
            var valid = WelcomeBackgrounds.IsReadyMade(request.Background)
                || (request.Background == WelcomeBackgrounds.Photo && tenant.WelcomePhotoFilename != null);
            if (!valid) return BadRequest(new { error = "Choose one of the backgrounds, or upload a photo." });

            tenant.WelcomeBackground = request.Background;
            await SaveAsync(tenant, ct);
            return Ok(ToDto(tenant));
        }

        // Uploads the business's own photo and starts using it, replacing the previous one.
        [HttpPost("photo")]
        [RequestSizeLimit(MaxPhotoBytes + 64 * 1024)]
        public async Task<ActionResult<AppearanceSettingsDto>> UploadPhoto(IFormFile? file, CancellationToken ct)
        {
            if (file == null || file.Length == 0) return BadRequest(new { error = "Choose a photo to upload." });
            if (file.Length > MaxPhotoBytes) return BadRequest(new { error = "The photo must be 5 MB or smaller." });
            var tenant = await MyTenantAsync(ct);
            if (tenant == null) return NotFound();

            await using var stream = file.OpenReadStream();
            var extension = await ImageExtensionAsync(stream, ct);
            if (extension == null) return BadRequest(new { error = "Only JPG, PNG or WebP photos are supported." });

            var previous = tenant.WelcomePhotoFilename;
            tenant.WelcomePhotoFilename = await _images.SaveAsync(tenant.Id, stream, extension, ct);
            tenant.WelcomeBackground = WelcomeBackgrounds.Photo;
            await SaveAsync(tenant, ct);
            if (previous != null) _images.Delete(tenant.Id, previous);
            return Ok(ToDto(tenant));
        }

        // Tenants aren't query-filtered: only ever the signed-in user's own.
        private async Task<Tenant?> MyTenantAsync(CancellationToken ct) =>
            int.TryParse(User.FindFirstValue(MercuriusClaimTypes.TenantId), out var id)
                ? await _unitOfWork.Repository<Tenant>().GetByIdAsync(id, ct)
                : null;

        private async Task SaveAsync(Tenant tenant, CancellationToken ct)
        {
            await _unitOfWork.Repository<Tenant>().UpdateAsync(tenant, ct);
            await _unitOfWork.SaveChangesAsync(ct);
        }

        private static AppearanceSettingsDto ToDto(Tenant tenant) => new()
        {
            Background = WelcomeBackgrounds.Resolve(tenant.WelcomeBackground, tenant.WelcomePhotoFilename != null),
            PhotoUrl = tenant.WelcomePhotoFilename == null ? null : ProductImageStore.Url(tenant.Id, tenant.WelcomePhotoFilename),
        };

        // What the file really is, from its first bytes (the name and content type are the sender's word).
        private static async Task<string?> ImageExtensionAsync(Stream stream, CancellationToken ct)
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
    }
}
