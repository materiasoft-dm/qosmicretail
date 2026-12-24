using System.Net;

namespace Mercurius.Middleware
{
    public class ExceptionHandlingMiddleware
    {
        private readonly RequestDelegate _next;
        private readonly ILogger<ExceptionHandlingMiddleware> _logger;

        public ExceptionHandlingMiddleware(RequestDelegate next, ILogger<ExceptionHandlingMiddleware> logger)
        {
            _next = next;
            _logger = logger;
        }

        public async Task InvokeAsync(HttpContext context)
        {
            try
            {
                await _next(context);
            }
            catch (Microsoft.EntityFrameworkCore.DbUpdateConcurrencyException ex) when (context.Request.Path.StartsWithSegments("/api") && !context.Response.HasStarted)
            {
                // Two requests changed the same stock, batch or order at once and this one lost (see
                // IVersioned). Not a fault — nothing was saved — so say so and let the caller retry,
                // rather than a logged 500. Anything that can simply run again already did
                // (ConcurrencyRetry); what reaches here has used up its attempts.
                _logger.LogWarning(ex, "Concurrent update on {Method} {Path}", context.Request.Method, context.Request.Path);
                RequestLogMiddleware.AlreadyLogged(context);
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                await context.Response.WriteAsJsonAsync(new { error = "Someone else changed the same stock or order at the same moment, so nothing was saved. Please try again." });
            }
            catch (Mercurius.Repo.Repositories.CrossTenantReferenceException ex) when (context.Request.Path.StartsWithSegments("/api") && !context.Response.HasStarted)
            {
                // A request named another business's record (MercuriusDbContext refused to save it).
                // Answered like a record that doesn't exist, which is what it is to this business.
                _logger.LogWarning(ex, "Cross-business reference refused on {Method} {Path}", context.Request.Method, context.Request.Path);
                RequestLogMiddleware.AlreadyLogged(context);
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
            _logger.LogError(exception, "Unhandled exception: {Method} {Path}", context.Request.Method, context.Request.Path);
            RequestLogMiddleware.AlreadyLogged(context);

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
    }

    public static class ExceptionHandlingMiddlewareExtensions
    {
        public static IApplicationBuilder UseExceptionHandling(this IApplicationBuilder app)
        {
            return app.UseMiddleware<ExceptionHandlingMiddleware>();
        }
    }
}
