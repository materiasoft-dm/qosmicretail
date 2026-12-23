using System.Security.Claims;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services.Claude;
using Mercurius.Shared.ApiKeys;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Mercurius.Controllers.Api
{
    /// <summary>
    /// Settings → Claude connection: makes and revokes this business's API keys, and disconnects sign-ins from Claude
    /// (made on the page Claude opens, ClaudeSignIn). Online only, under /api/admin so the
    /// offline worker never saves it. Not reachable with an API key itself.
    /// </summary>
    [ApiController]
    [Route("api/admin/api-keys")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.CONFIG_API_KEYS)]
    public class ApiKeysApiController : ControllerBase
    {
        private const int MaxActiveKeys = 20;
        private readonly IUnitOfWork _unitOfWork;
        private readonly UserManager<MercuriusUser> _users;

        public ApiKeysApiController(IUnitOfWork unitOfWork, UserManager<MercuriusUser> users)
        {
            _unitOfWork = unitOfWork;
            _users = users;
        }

        private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier) ?? "";

        [HttpGet]
        public async Task<ActionResult<List<ApiKeyDto>>> Get(CancellationToken ct)
        {
            var keys = await _unitOfWork.Query<ApiKey>().AsNoTracking()
                .Where(k => !k.IsSignIn || k.TokenGeneration > 0) // allowed, but Claude never came back for it
                .OrderByDescending(k => k.IsActive).ThenByDescending(k => k.Id).Take(100).ToListAsync(ct);
            var ids = keys.Select(k => k.UserId).Distinct().ToList();
            var people = (await _users.Users.Where(u => ids.Contains(u.Id)).ToListAsync(ct)).ToDictionary(u => u.Id);
            return Ok(keys.Select(k => new ApiKeyDto
            {
                Id = k.Id,
                Name = k.Name,
                LastCharacters = k.LastCharacters,
                CanChange = k.CanChange,
                CreatedBy = people.TryGetValue(k.UserId, out var u) ? u.GetSignInName() : "",
                CreatedUtc = DateTime.SpecifyKind(k.CreatedUtc, DateTimeKind.Utc),
                LastUsedUtc = k.LastUsedUtc is { } used ? DateTime.SpecifyKind(used, DateTimeKind.Utc) : null,
                RevokedUtc = k.RevokedUtc is { } revoked ? DateTime.SpecifyKind(revoked, DateTimeKind.Utc) : null,
                IsActive = k.IsActive,
                IsSignIn = k.IsSignIn
            }).ToList());
        }

        [HttpPost]
        public async Task<ActionResult<CreatedApiKeyDto>> Create(CreateApiKeyRequest request, CancellationToken ct)
        {
            var name = (request.Name ?? "").Trim();
            if (name.Length is 0 or > 100) return BadRequest(new { error = "Give the key a name of up to 100 characters, such as \"My Claude\"." });
            if (await _unitOfWork.Query<ApiKey>().CountAsync(k => k.IsActive && !k.IsSignIn, ct) >= MaxActiveKeys)
                return BadRequest(new { error = $"There are already {MaxActiveKeys} keys. Revoke one you no longer use first." });

            var key = ApiKeys.New();
            await _unitOfWork.Repository<ApiKey>().AddAsync(new ApiKey
            {
                UserId = UserId,
                Name = name,
                KeyHash = ApiKeys.Hash(key),
                LastCharacters = key[^4..],
                CanChange = request.CanChange,
                CreatedUtc = DateTime.UtcNow,
                IsActive = true
            }, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            Response.Headers.CacheControl = "no-store";
            return Ok(new CreatedApiKeyDto { Key = key });
        }

        [HttpDelete("{id:int}")]
        public async Task<IActionResult> Revoke(int id, CancellationToken ct)
        {
            var key = await _unitOfWork.Query<ApiKey>().FirstOrDefaultAsync(k => k.Id == id, ct);
            if (key == null) return NotFound(new { error = "That key wasn't found." });
            if (key.IsActive)
            {
                key.IsActive = false;
                key.RevokedUtc = DateTime.UtcNow;
                key.RevokedBy = UserId;
                await _unitOfWork.Repository<ApiKey>().UpdateAsync(key, ct);
                await _unitOfWork.SaveChangesAsync(ct);
            }
            return NoContent();
        }
    }
}
