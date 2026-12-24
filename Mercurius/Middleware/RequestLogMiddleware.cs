using System.Diagnostics;
using System.Text.Json;
using Mercurius.Services.Claude;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Mercurius.Middleware
{
    /// <summary>
    /// A log line for every request that changed something, was refused (with the reason the person was given), failed or was slow.
    /// Reading something, which open pages do all the time, is only logged with "Mercurius.Middleware.RequestLogMiddleware": "Debug".
    /// </summary>
    public sealed class RequestLogMiddleware
    {
        private static readonly TimeSpan Slow = TimeSpan.FromSeconds(3);
        private static readonly string[] Ours = { "/api", "/account", "/oauth", "/Downloads", ClaudeConnection.Path };

        // Set by whoever already logged how this request ended.
        private const string LoggedKey = "RequestLogged", ReasonKey = "RefusalReason";

        private readonly RequestDelegate _next;
        private readonly ILogger<RequestLogMiddleware> _logger;

        public RequestLogMiddleware(RequestDelegate next, ILogger<RequestLogMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public static void AlreadyLogged(HttpContext http) => http.Items[LoggedKey] = true;

        public async Task InvokeAsync(HttpContext http)
        {
            var started = Stopwatch.GetTimestamp();
            await _next(http);
            if (http.Items.ContainsKey(LoggedKey) || http.RequestAborted.IsCancellationRequested) return;

            var status = http.Response.StatusCode;
            // Everything else is pages and files: strangers' guesses at addresses would fill the log.
            if (status < 500 && !Ours.Any(o => http.Request.Path.StartsWithSegments(o))) return;

            var took = Stopwatch.GetElapsedTime(started);
            _logger.Log(LevelOf(http, status, took), "{Method} {Path} answered {Status} in {Milliseconds} ms{Reason}",
                http.Request.Method, http.Request.Path, status, (int)took.TotalMilliseconds, http.Items[ReasonKey] is string reason ? ": " + reason : "");
        }

        private static LogLevel LevelOf(HttpContext http, int status, TimeSpan took)
        {
            if (status >= 500) return LogLevel.Error;
            // Signed out: how a page finds out that it has to ask for a sign-in. A wrong password is in the audit trail.
            if (status >= 400) return status == StatusCodes.Status401Unauthorized ? LogLevel.Information : LogLevel.Warning;
            return took > Slow || !(HttpMethods.IsGet(http.Request.Method) || HttpMethods.IsHead(http.Request.Method)) ? LogLevel.Information : LogLevel.Debug;
        }

        /// <summary>Remembers what a refusal answered, which the middleware can't read back from the response.</summary>
        public sealed class RefusalReasons : IAlwaysRunResultFilter
        {
            public void OnResultExecuting(ResultExecutingContext context)
            {
                if (context.Result is not ObjectResult { Value: { } value } result || (result.StatusCode ?? 200) < 400) return;
                var text = value as string ?? JsonSerializer.Serialize(value, value.GetType(), JsonSerializerOptions.Web);
                context.HttpContext.Items[ReasonKey] = text.Length <= 500 ? text : text[..500] + "…";
            }

            public void OnResultExecuted(ResultExecutedContext context) { }
        }
    }
}
