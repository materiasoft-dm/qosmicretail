using Mercurius.Common.Constants;

namespace Mercurius.Middleware
{
    // A user who still has the password an administrator gave them (a new staff account, or a reset)
    // may only choose their own: every other API answers 403 until they do. The pages show only the
    // change-password screen meanwhile (MainLayout); this is what actually enforces it, for the web's
    // cookie and the app's bearer token alike (both carry the claim, MercuriusClaimsPrincipalFactory).
    // Changing the password reissues the cookie without the claim; the app signs in again.
    public sealed class MustChangePasswordMiddleware
    {
        // What the change-password screen itself needs, plus signing in and out.
        private static readonly string[] AllowedPrefixes =
        {
            "/api/account/me",
            "/api/account/change-password",
            "/api/auth",
        };

        private readonly RequestDelegate _next;

        public MustChangePasswordMiddleware(RequestDelegate next) => _next = next;

        public async Task InvokeAsync(HttpContext context)
        {
            var path = context.Request.Path;
            if (path.StartsWithSegments("/api")
                && context.User.HasClaim(MercuriusClaimTypes.MustChangePassword, "true")
                && !AllowedPrefixes.Any(p => path.StartsWithSegments(p, StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new
                {
                    error = "Choose your own password first (you're still using the one an administrator gave you).",
                    mustChangePassword = true
                });
                return;
            }
            await _next(context);
        }
    }
}
