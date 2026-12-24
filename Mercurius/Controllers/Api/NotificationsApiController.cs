using System.Buffers.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services.Notifications;
using Mercurius.Shared.Notifications;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using P = Mercurius.Common.ModuleRegistry.Pages;

namespace Mercurius.Controllers.Api
{
    /// <summary>
    /// The bell's list, and the phones and browsers that show notifications (Account settings → Notifications on this device). Only stock changes
    /// that wait for approval go to phones, so only approvers can register one. Online only.
    /// </summary>
    [ApiController]
    [Route("api/notifications")]
    [Authorize]
    public class NotificationsApiController : ControllerBase
    {
        private readonly IUnitOfWork _unitOfWork;
        private readonly UserManager<MercuriusUser> _users;
        private readonly PushClient _push;
        private readonly ILogger<NotificationsApiController> _logger;

        public NotificationsApiController(IUnitOfWork unitOfWork, UserManager<MercuriusUser> users, PushClient push, ILogger<NotificationsApiController> logger)
        {
            _unitOfWork = unitOfWork;
            _users = users;
            _push = push;
            _logger = logger;
        }

        private string UserId => User.FindFirstValue(ClaimTypes.NameIdentifier)!;

        // Every open app asks this every two minutes; it is also how it notices that the server can be reached.
        [HttpGet]
        public Task<NotificationsDto> Get([FromServices] Bell bell, bool fresh = false, CancellationToken ct = default) => bell.GetAsync(User, fresh, ct);

        [HttpGet("key")]
        [Authorize(Policy = P.ADJUSTMENTS_APPROVE)]
        public async Task<NotificationKeyDto> GetKey([FromServices] PushKey key, CancellationToken ct) =>
            new() { PublicKey = Base64Url.EncodeToString(WebPush.PublicKeyOf(await key.GetAsync(ct))) };

        [HttpPost("devices")]
        [Authorize(Policy = P.ADJUSTMENTS_APPROVE)]
        public async Task<IActionResult> TurnOn(NotificationDeviceRequest request, CancellationToken ct)
        {
            if (request.Endpoint.Length > 2000 || !_push.IsPushService(request.Endpoint) || !IsKey(request.PublicKey, WebPush.IsPublicKey) || !IsKey(request.Secret, s => s.Length == 16))
                return BadRequest(new { error = "This browser's notifications aren't supported." });
            var user = await _users.GetUserAsync(User);
            if (user == null) return Unauthorized();

            // The device may still be listed for whoever used it before.
            var hash = Hash(request.Endpoint);
            await _unitOfWork.Query<NotificationDevice>().IgnoreQueryFilters().Where(d => d.EndpointHash == hash).ExecuteDeleteAsync(ct);
            await _unitOfWork.Repository<NotificationDevice>().AddAsync(new NotificationDevice
            {
                UserId = user.Id,
                SecurityStamp = user.SecurityStamp ?? string.Empty,
                Endpoint = request.Endpoint,
                EndpointHash = hash,
                PublicKey = request.PublicKey,
                Secret = request.Secret,
                Site = $"{Request.Scheme}://{Request.Host}",
                CreatedUtc = DateTime.UtcNow
            }, ct);
            await _unitOfWork.SaveChangesAsync(ct);
            return NoContent();
        }

        [HttpPost("devices/off")]
        public async Task<IActionResult> TurnOff(NotificationDeviceRequest request, CancellationToken ct)
        {
            await Mine(request).ExecuteDeleteAsync(ct);
            return NoContent();
        }

        [HttpPost("devices/test")]
        [Authorize(Policy = P.ADJUSTMENTS_APPROVE)]
        public async Task<IActionResult> Test(NotificationDeviceRequest request, CancellationToken ct)
        {
            if (await Mine(request).AsNoTracking().FirstOrDefaultAsync(ct) is not { } device) return NotFound(new { error = "Notifications are off on this device. Turn them on first." });
            var result = await _push.SendAsync(device, new NotificationDto { Title = "Notifications work", Text = "This is how you will hear about a stock change that waits for you.", Link = "stock-approvals" }, ct);
            _logger.LogInformation("Test notification through {Service}: {Result}", new Uri(device.Endpoint).Host, result);
            if (result == PushClient.Result.Delivered) return NoContent();
            if (result == PushClient.Result.Failed)
                return StatusCode(StatusCodes.Status502BadGateway, new { error = "The notification couldn't be delivered. Try again in a few minutes; the reason is under Settings → Logs." });
            await Mine(request).ExecuteDeleteAsync(ct);
            return NotFound(new { error = "This device no longer accepts notifications. Turn them off and on again." });
        }

        private IQueryable<NotificationDevice> Mine(NotificationDeviceRequest request)
        {
            var (hash, me) = (Hash(request.Endpoint), UserId);
            return _unitOfWork.Query<NotificationDevice>().Where(d => d.EndpointHash == hash && d.UserId == me);
        }

        private static string Hash(string address) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(address)));

        private static bool IsKey(string text, Func<byte[], bool> isRight) => text.Length <= 100 && Base64Url.IsValid(text) && isRight(Base64Url.DecodeFromChars(text));
    }
}
