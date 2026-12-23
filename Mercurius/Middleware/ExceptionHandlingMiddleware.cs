using System.Diagnostics;
using System.Net;
using System.Text;

namespace Mercurius.Middleware
{
    public class ExceptionHandlingMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<ExceptionHandlingMiddleware> _logger;
        private readonly SemaphoreSlim _semaphore = new(1, 1);
        private readonly string _logDirectory;

        // Null when the log file couldn't be opened (see the constructor) — the app then relies on
        // ILogger alone rather than failing to start.
        private readonly StreamWriter? _logWriter;
        private readonly Timer _flushTimer;
        private bool _disposed;

        public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger, IWebHostEnvironment env)
        {
            _next = next;
            _logger = logger;
            _logDirectory = Path.Combine(env.ContentRootPath, "logs");
            
            if (!Directory.Exists(_logDirectory))
            {
                Directory.CreateDirectory(_logDirectory);
            }

            var logFile = Path.Combine(_logDirectory, $"mercurius_{DateTime.UtcNow:yyyyMMdd}.log");

            // Opened with FileShare.ReadWrite rather than a bare StreamWriter (which uses
            // FileShare.None): a logging sink must never be the reason the app fails to start. The
            // repo lives in a OneDrive-synced folder, and OneDrive/antivirus can hold the file open
            // at the same time as the app does — with an exclusive handle that threw IOException from
            // this constructor and took the whole host down with it.
            try
            {
                _logWriter = new StreamWriter(
                    new FileStream(logFile, FileMode.Append, FileAccess.Write, FileShare.ReadWrite),
                    Encoding.UTF8)
                {
                    AutoFlush = false
                };
            }
            catch (IOException)
            {
                // Another process owns the file exclusively. Carry on with ILogger only rather
                // than refusing to run.
                _logWriter = null;
            }
            
            // Flush every 5 seconds
            _flushTimer = new Timer(_ => FlushAsync().ConfigureAwait(false).GetAwaiter().GetResult(), 
                null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
        }

        public async Task InvokeAsync(HttpContext context)
        {
            try
            {
                _logger.LogTrace($"Request: {context.Request.Method} {context.Request.Path}");
                await _next(context);
            }
            catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException ex) when (context.Request.Path.StartsWithSegments("/api") && !context.Response.HasStarted)
            {
                // Two requests changed the same stock, batch or order at once and this one lost (see
                // IVersioned). Not a fault — nothing was saved — so say so and let the caller retry,
                // rather than a logged 500. Anything that can simply run again already did
                // (ConcurrencyRetry); what reaches here has used up its attempts.
                _logger.LogWarning(ex, "Concurrent update on {Method} {Path}", context.Request.Method, context.Request.Path);
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                await context.Response.WriteAsJsonAsync(new { error = "Someone else changed the same stock or order at the same moment, so nothing was saved. Please try again." });
            }
            catch (Mercurius.Repo.Repositories.CrossTenantReferenceException ex) when (context.Request.Path.StartsWithSegments("/api") && !context.Response.HasStarted)
            {
                // A request named another business's record (MercuriusDbContext refused to save it).
                // Answered like a record that doesn't exist, which is what it is to this business.
                _logger.LogWarning(ex, "Cross-business reference refused on {Method} {Path}", context.Request.Method, context.Request.Path);
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                await context.Response.WriteAsJsonAsync(new { error = "A record in this request wasn't found." });
            }
            catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
            {
                // The person left the page or lost the connection while it was loading: nobody to answer, and not a
                // fault. These used to fill the log with "unhandled exceptions" that hid the real ones.
                _logger.LogDebug("Request abandoned: {Method} {Path}", context.Request.Method, context.Request.Path);
            }
            catch (Exception ex)
            {
                await HandleExceptionAsync(context, ex);
            }
        }

        private async Task HandleExceptionAsync(HttpContext context, Exception exception)
        {
            var requestPath = context.Request.Path;
            var requestMethod = context.Request.Method;
            var user = context.User?.Identity?.Name ?? "Anonymous";
            
            var errorMessage = $@"========================================
UNHANDLED EXCEPTION
========================================
Timestamp: {DateTime.UtcNow:yyyy-MM-dd HH:mm:ss.fff} UTC
Request: {requestMethod} {requestPath}
User: {user}
UserAgent: {context.Request.Headers["User-Agent"].ToString()}
IP: {context.Connection.RemoteIpAddress}
Exception: {exception.GetType().Name}: {exception.Message}
StackTrace: {exception.StackTrace}
========================================";

            _logger.LogCritical(errorMessage);

            // Write to file with fallback
            await WriteToFileAsync(errorMessage);

            context.Response.ContentType = "application/json";
            context.Response.StatusCode = (int)HttpStatusCode.InternalServerError;

            // For API requests, return JSON
            if (context.Request.Path.StartsWithSegments("/api") || 
                context.Request.Headers["Accept"].ToString().Contains("application/json"))
            {
                var response = new
                {
                    StatusCode = context.Response.StatusCode,
                    Message = "An unexpected error occurred. Please check the logs for details.",
                    RequestId = context.TraceIdentifier
                };
                
                await context.Response.WriteAsJsonAsync(response);
                return;
            }

            // For regular requests, redirect to error page
            context.Response.Redirect($"/error?requestId={Uri.EscapeDataString(context.TraceIdentifier)}");
        }

        private async Task WriteToFileAsync(string message)
        {
            if (_logWriter == null) return;
            try
            {
                await _semaphore.WaitAsync();
                try
                {
                    await _logWriter.WriteAsync(message + "\n\n");
                }
                finally
                {
                    _semaphore.Release();
                }
            }
            catch (Exception ex)
            {
                // Fallback to Event Log
                FallbackLog("CRITICAL", message + $"\nFile write failed: {ex.Message}");
            }
        }

        private void FallbackLog(string level, string message)
        {
            try
            {
#if WINDOWS
                var source = "Mercurius";
                var logName = "Application";
                
                if (!EventLog.SourceExists(source))
                {
                    EventLog.CreateEventSource(source, logName);
                }
                
                EventLog.WriteEntry(source, message, EventLogEntryType.Error);
#else
                System.Diagnostics.Debug.WriteLine($"[{level}] {message}");
#endif
            }
            catch
            {
                System.Diagnostics.Debug.WriteLine($"[{level}] {message}");
            }
        }

        private async Task FlushAsync()
        {
            if (_disposed || _logWriter == null) return;
            
            await _semaphore.WaitAsync();
            try
            {
                await _logWriter.FlushAsync();
            }
            catch (Exception ex)
            {
                FallbackLog("WARN", $"Failed to flush exception log: {ex.Message}");
            }
            finally
            {
                _semaphore.Release();
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            
            _flushTimer.Dispose();
            _semaphore.Wait();
            try
            {
                _logWriter?.Flush();
                _logWriter?.Dispose();
            }
            finally
            {
                _semaphore.Dispose();
            }
        }
    }

    public static class ExceptionHandlingMiddlewareExtensions
    {
        public static IApplicationBuilder UseExceptionHandling(this IApplicationBuilder app)
        {
            return app.UseMiddleware<ExceptionHandlingMiddleware>();
        }
    }
}
