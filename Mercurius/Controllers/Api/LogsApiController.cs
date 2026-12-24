using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Mercurius.Middleware;
using Mercurius.Repo.Models;
using Mercurius.Repo.Repositories;
using Mercurius.Services.Auditing;
using Mercurius.Services.Logging;
using Mercurius.Shared.Admin;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Mercurius.Controllers.Api
{
    /// <summary>The server's log (Settings → Logs), whichever store keeps it. It covers every business, so only a database administrator reads it.</summary>
    [ApiController]
    [Route("api/logs")]
    [Authorize(Policy = Mercurius.Common.ModuleRegistry.Pages.ADMIN_SERVER_LOGS)]
    public class LogsApiController : ControllerBase
    {
        private const int MaxPage = 200, MaxDownload = 20_000;

        private readonly ILogStore _store;
        private readonly IOptions<LogSettings> _settings;
        private readonly IUnitOfWork _unitOfWork;
        private readonly IAuditLogger _audit;

        public LogsApiController(ILogStore store, IOptions<LogSettings> settings, IUnitOfWork unitOfWork, IAuditLogger audit)
        {
            _store = store;
            _settings = settings;
            _unitOfWork = unitOfWork;
            _audit = audit;
        }

        // toUtc also keeps the pages in step while new entries arrive: the client sends when it opened the list.
        [HttpGet]
        public ActionResult<LogPageDto> Get(LogLevel level = LogLevel.Trace, string? search = null, DateTime? fromUtc = null, DateTime? toUtc = null,
            int skip = 0, int take = 50)
        {
            take = Math.Clamp(take, 1, MaxPage);
            var entries = _store.Read(new LogQuery(level, search, AsUtc(fromUtc), AsUtc(toUtc), Math.Max(0, skip), take + 1));
            var businesses = _unitOfWork.Query<Tenant>().Select(t => new { t.Id, t.Name }).ToDictionary(t => t.Id, t => t.Name);
            return Ok(new LogPageDto
            {
                Items = entries.Take(take).Select(e => new LogEntryDto
                {
                    TimeUtc = DateTime.SpecifyKind(e.TimeUtc, DateTimeKind.Utc),
                    Level = e.Level.ToString(),
                    Source = e.Source,
                    Message = e.Message,
                    Details = e.Details,
                    UserName = e.UserName,
                    Business = e.TenantId is { } tenant ? businesses.GetValueOrDefault(tenant) : null,
                    Request = e.Request,
                    RequestId = e.RequestId
                }).ToList(),
                HasMore = entries.Count > take,
                Place = _store.Place,
                KeepDays = _settings.Value.KeepDays
            });
        }

        // What the list shows, as text to save or send on.
        [HttpGet("download")]
        public async Task<IActionResult> Download(LogLevel level = LogLevel.Trace, string? search = null, DateTime? fromUtc = null, DateTime? toUtc = null)
        {
            var text = new StringBuilder();
            foreach (var e in _store.Read(new LogQuery(level, search, AsUtc(fromUtc), AsUtc(toUtc), Take: MaxDownload)))
            {
                text.Append(CultureInfo.InvariantCulture, $"{e.TimeUtc:yyyy-MM-dd HH:mm:ss.fff} UTC [{e.Level}] {e.Source}: {e.Message}\n");
                if (e.UserName != null || e.Request != null) text.Append(CultureInfo.InvariantCulture, $"    {e.UserName} {e.Request} {e.RequestId}\n");
                if (e.Details != null) text.Append("    ").Append(e.Details.ReplaceLineEndings("\n    ")).Append('\n');
            }
            await _audit.LogAsync(AuditActions.LogsDownloaded, "Downloaded the server's log");
            return File(Encoding.UTF8.GetBytes(text.ToString()), "text/plain", $"mercurius-log-{DateTime.UtcNow:yyyyMMdd-HHmm}.txt");
        }

        [HttpDelete]
        public async Task<IActionResult> Clear()
        {
            _store.Delete(null);
            await _audit.LogAsync(AuditActions.LogsCleared, "Deleted the server's log");
            return Ok();
        }

        private static DateTime? AsUtc(DateTime? value) =>
            value is { Kind: DateTimeKind.Local } local ? local.ToUniversalTime() : value is { } v ? DateTime.SpecifyKind(v, DateTimeKind.Utc) : null;
    }

    /// <summary>Errors on people's own devices (a page that breaks), which the server wouldn't hear of otherwise. Sent by DeviceErrors.</summary>
    [ApiController]
    [Route(Path)]
    [Authorize]
    public class DeviceLogApiController : ControllerBase
    {
        public const string Path = "api/device-log";

        private readonly AppLog _log;

        public DeviceLogApiController(AppLog log) => _log = log;

        [HttpPost]
        public IActionResult Post([FromBody] List<DeviceErrorDto> errors)
        {
            foreach (var error in errors.Take(DeviceErrorDto.MaxAtOnce))
            {
                _log.Add(LogLevel.Error, error.InApp ? "App" : "Browser", error.Message,
                    $"{error.TimeUtc:yyyy-MM-dd HH:mm:ss} UTC on the device: {error.Device}\n{error.Details}", request: error.Page);
            }
            RequestLogMiddleware.AlreadyLogged(HttpContext);
            return Ok();
        }
    }
}
