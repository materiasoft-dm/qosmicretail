using Mercurius;
using Mercurius.Client;
using Mercurius.Common.Constants;
using Mercurius.Components;
using Mercurius.Endpoints;
using Mercurius.Models;
using Mercurius.Repo;
using Mercurius.Repo.IdentityModel;
using Mercurius.Repo.Repositories;
using Mercurius.Repo.Models;
using Mercurius.Services;
using Mercurius.Services.Claude;
using Mercurius.Services.Logging;
using Mercurius.Services.Notifications;
using Mercurius.Middleware;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using System.IO;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// ============================================
// DATABASE CONFIGURATION
// ============================================
// EF Core backs all data (business + Identity). Two providers are supported, chosen via
// "DatabaseProvider" ("Sqlite" [default] or "SqlServer"):
//   Sqlite    — single local file, from "ConnectionStrings:DefaultConnection" if set, else
//               MERCURIUS_DB=mercurius → mercurius.sqlite (default);
//               MERCURIUS_DB=veramay → veramay.sqlite (clean import target for new client).
//               The daily DatabaseBackupService only makes sense for this provider (it VACUUMs
//               the local file), so it's only registered when Sqlite is active.
//   SqlServer — "ConnectionStrings:SqlServer" is used as-is. No local file, so no backup
//               service — hosting providers typically manage SQL Server backups themselves.
// Kept as separate keys (rather than both reusing DefaultConnection) so flipping the provider
// back and forth doesn't require re-entering/losing either connection string.
// ============================================

var databaseProvider = builder.Configuration.GetValue<string>("DatabaseProvider") ?? "Sqlite";
var useSqlServer = string.Equals(databaseProvider, "SqlServer", StringComparison.OrdinalIgnoreCase);

var dbName = Environment.GetEnvironmentVariable("MERCURIUS_DB") ?? "mercurius";
var configuredSqliteConnectionString = builder.Configuration.GetConnectionString("DefaultConnection");
var sqliteConnectionString = string.IsNullOrWhiteSpace(configuredSqliteConnectionString)
    ? $"Data Source={Path.Combine(builder.Environment.ContentRootPath, $"{dbName}.sqlite")}"
    : configuredSqliteConnectionString;
var sqlServerConnectionString = builder.Configuration.GetConnectionString("SqlServer");
if (useSqlServer && builder.Environment.IsDevelopment() && !builder.Configuration.GetValue<bool>("AllowRemoteDatabaseInDevelopment"))
{
    Mercurius.Services.LocalDatabaseGuard.Check(sqlServerConnectionString); // localhost never runs on the live database
}

// Resolves the tenant boundary MercuriusDbContext's global query filter (and EfRepository's
// auto-stamping) rely on — see MULTITENANCY_ARCHITECTURE.md. Registered before AddDbContext so
// MercuriusDbContext's constructor dependency resolves regardless of registration order (DI
// doesn't actually require this ordering, but it reads better next to what it's for).
// One instance per scope, exposed under both interfaces — a background job's
// ITenantScopeOverride.UseTenant(...) must be visible to the ICurrentTenantContext that
// MercuriusDbContext and EfRepository read in that same scope.
builder.Services.AddScoped<Mercurius.Services.HttpContextCurrentTenantContext>();
builder.Services.AddScoped<Mercurius.Repo.Repositories.ICurrentTenantContext>(sp =>
    sp.GetRequiredService<Mercurius.Services.HttpContextCurrentTenantContext>());
builder.Services.AddScoped<Mercurius.Services.ITenantScopeOverride>(sp =>
    sp.GetRequiredService<Mercurius.Services.HttpContextCurrentTenantContext>());

// Audit trail — see Mercurius.Repo/Repositories/Auditing/AuditSaveChangesInterceptor.cs. Every
// insert/update/delete through EF gets an AuditLog row (who, branch, device, IP, what changed);
// IAuditLogger covers events with no data change of their own (sign-in/out, raw SQL console).
builder.Services.AddScoped<Mercurius.Services.Auditing.HttpAuditContextProvider>();
builder.Services.AddScoped<Mercurius.Repo.Repositories.Auditing.IAuditContextProvider>(sp =>
    sp.GetRequiredService<Mercurius.Services.Auditing.HttpAuditContextProvider>());
builder.Services.AddScoped<Mercurius.Repo.Repositories.Auditing.AuditSaveChangesInterceptor>();
builder.Services.AddScoped<Mercurius.Services.Auditing.IAuditLogger, Mercurius.Services.Auditing.AuditLogger>();

builder.Services.AddDbContext<MercuriusDbContext>((sp, options) =>
{
    // Scoped interceptor (per request) — AddDbContext's options are scoped by default, so
    // resolving it here gives each DbContext its own instance.
    // Order matters: the invoice change-stamp runs first so the audit interceptor sees (and
    // records) the UpdatedDate it sets.
    options.AddInterceptors(
        new Mercurius.Repo.Repositories.Auditing.InvoiceChangeStampInterceptor(),
        sp.GetRequiredService<Mercurius.Repo.Repositories.Auditing.AuditSaveChangesInterceptor>());

    UseMercuriusDatabase(options);
});

void UseMercuriusDatabase(DbContextOptionsBuilder options)
{
    if (useSqlServer)
    {
        // A separate migrations assembly/history from SQLite's — the two providers' migrations
        // aren't interchangeable (column type strings like "INTEGER"/"TEXT" are baked in at
        // generation time for whichever provider was active then). See
        // Mercurius.Repo.Migrations.SqlServer and MULTITENANCY_ARCHITECTURE.md §6.1.
        options.UseSqlServer(sqlServerConnectionString,
            sql => sql.MigrationsAssembly("Mercurius.Repo.Migrations.SqlServer"));
    }
    else
    {
        options.UseSqlite(sqliteConnectionString);
    }
}

// Where everything written to an ILogger is kept: files, this database or a SQLite file ("Logs:Store").
builder.AddAppLog(UseMercuriusDatabase);

// Register Unit of Work pattern
builder.Services.AddScoped<IUnitOfWork>(sp =>
    new EfUnitOfWork(sp.GetRequiredService<MercuriusDbContext>(), sp.GetRequiredService<Mercurius.Repo.Repositories.ICurrentTenantContext>()));

// ============================================
// ASP.NET CORE IDENTITY (EF Core-backed)
// ============================================

// Data Protection keys encrypt the sign-in cookie and every form's antiforgery token. On the
// shared host the worker process has no user profile, so by default the key ring lives only in
// memory: each app restart (a deploy, or IIS recycling an idle app) would sign everyone out and
// make any sign-in page opened before the restart fail with HTTP 400. Keep the keys on disk in the
// app's own folder instead (outside wwwroot, so never served; git-ignored).
builder.Services.AddDataProtection()
    .SetApplicationName("Mercurius")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(builder.Environment.ContentRootPath, "App_Data", "DataProtection-Keys")));

// The sign-in cookie is the web app's default scheme; the account pages (Components/Account) and
// the /account/logout endpoint are the UI for it.
// The installable app (Mercurius.App) calls the same /api controllers with a bearer token instead
// (it has no cookie), so the default scheme is a selector: a request with "Authorization: Bearer"
// is authenticated by the JWT scheme below, everything else by the cookie, exactly as before.
const string CookieOrBearerScheme = "CookieOrBearer";
builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = CookieOrBearerScheme;
    options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
})
    .AddPolicyScheme(CookieOrBearerScheme, "Cookie or bearer token", options =>
    {
        options.ForwardDefaultSelector = context =>
        {
            // Claude's connection: its own endpoint, and the API calls its tools make from there.
            if (context.Request.Path.StartsWithSegments(ClaudeConnection.Path)
                || context.Features.Get<ApiKeyCall>() != null)
            {
                return ApiKeyAuthenticationHandler.Scheme;
            }
            var authorization = context.Request.Headers.Authorization.ToString();
            return authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                ? Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme
                : IdentityConstants.ApplicationScheme;
        };
    })
    .AddIdentityCookies();

builder.Services.AddIdentityCore<MercuriusUser>(options =>
{
    options.SignIn.RequireConfirmedAccount = false;
    options.SignIn.RequireConfirmedEmail = false;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.AllowedForNewUsers = true;
    // Identity's default characters plus the backslash of "business\username" (SignInNames).
    options.User.AllowedUserNameCharacters += "\\";
    options.Password.RequireDigit = true;
    options.Password.RequireLowercase = true;
    options.Password.RequireUppercase = true;
    options.Password.RequireNonAlphanumeric = true;
    options.Password.RequiredLength = 8;
    // The classic site's Identity UI (AddDefaultUI) set this, so every migration and the live
    // schema have 128-character AspNetUserLogins/AspNetUserTokens key columns. Without it the
    // model defaults to 450, and Migrate() would refuse to start over the pending model change.
    options.Stores.MaxLengthForKeys = 128;
})
    .AddRoles<MercuriusRole>()
    .AddEntityFrameworkStores<MercuriusDbContext>()
    // Refuses deactivated users (MercuriusUser.IsActive) on every sign-in path.
    .AddSignInManager<MercuriusSignInManager>()
    .AddDefaultTokenProviders()
    .AddClaimsPrincipalFactory<MercuriusClaimsPrincipalFactory>();

// How often a signed-in browser's cookie is re-checked against the user's security stamp. A
// password reset or deactivation changes the stamp, so this is how long an existing web session
// can outlive it (Identity's default is 30 minutes).
builder.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.FromMinutes(5));

builder.Services.ConfigureApplicationCookie(options =>
{
    options.LoginPath = "/account/login";
    options.LogoutPath = "/account/logout";
    options.AccessDeniedPath = "/account/access-denied";

    // API calls get a status code, never a redirect to an HTML page they can't use: the Blazor
    // client turns a 401 into "sign in again", and shows a 403 as "no permission".
    options.Events.OnRedirectToLogin = context =>
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        }
        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
    options.Events.OnRedirectToAccessDenied = context =>
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        }
        context.Response.Redirect(context.RedirectUri);
        return Task.CompletedTask;
    };
});

// ============================================
// JWT BEARER AUTH (mobile/API clients)
// ============================================
// Added alongside Identity's cookie scheme (the MVC site's default) rather than replacing it —
// AddAuthentication() with no default-scheme argument here just registers an additional scheme.
// Api/AuthController issues tokens; Api/SyncController requires this scheme explicitly via
// [Authorize(AuthenticationSchemes = JwtBearerDefaults.AuthenticationScheme)].

var jwtSection = builder.Configuration.GetSection("Jwt");
builder.Services.AddClaudeConnection();
builder.Services.AddScoped<Mercurius.Services.BearerClaimsCache>();
builder.Services.AddSingleton<Mercurius.Services.TenantStatus>();
builder.Services.AddSingleton<Mercurius.Services.ProductImageStore>();
builder.Services.AddScoped<Mercurius.Services.SavedSignIns>();
builder.Services.AddScoped<Mercurius.Services.StaffPhotos>();
var jwtKey = jwtSection.GetValue<string>("Key") ?? string.Empty;

builder.Services.AddAuthentication()
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new Microsoft.IdentityModel.Tokens.TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtSection.GetValue<string>("Issuer"),
            ValidAudience = jwtSection.GetValue<string>("Audience"),
            IssuerSigningKey = new Microsoft.IdentityModel.Tokens.SymmetricSecurityKey(
                System.Text.Encoding.UTF8.GetBytes(jwtKey))
        };

        // A valid signature isn't enough: mobile tokens last weeks, so each request also checks the
        // user still exists and is active, and — for tokens that carry it (issued by AuthController
        // since this check was added) — that the security stamp hasn't changed since sign-in, which
        // a password reset or deactivation does. Without this, the app kept working for a
        // deactivated user, or after their password was reset, until the token expired.
        options.Events = new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerEvents
        {
            OnTokenValidated = async context =>
            {
                var userManager = context.HttpContext.RequestServices.GetRequiredService<UserManager<MercuriusUser>>();
                var userId = context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                var user = string.IsNullOrEmpty(userId) ? null : await userManager.FindByIdAsync(userId);
                if (user == null || !user.IsActive)
                {
                    context.Fail("This account is no longer active.");
                    return;
                }
                // A suspended business's tokens stop working at once, including old tokens that
                // carry no security stamp (suspending also changes every stamp in that business).
                if (!await context.HttpContext.RequestServices.GetRequiredService<Mercurius.Services.TenantStatus>().IsActiveAsync(user.TenantId))
                {
                    context.Fail("This business's account is suspended.");
                    return;
                }
                var tokenStamp = context.Principal?.FindFirst(MercuriusClaimTypes.SecurityStamp)?.Value;
                if (tokenStamp != null && tokenStamp != await userManager.GetSecurityStampAsync(user))
                {
                    context.Fail("This sign-in has expired. Sign in again.");
                    return;
                }

                // The token only says who this is. What they may do (role permissions, platform
                // admin, display name) is added here from the database, the same claims a cookie
                // sign-in carries, so every [Authorize(Policy = ...)] API works for the app and a
                // role change applies within a minute instead of at the next sign-in.
                if (context.Principal?.Identity is System.Security.Claims.ClaimsIdentity identity)
                {
                    var claimsCache = context.HttpContext.RequestServices.GetRequiredService<Mercurius.Services.BearerClaimsCache>();
                    foreach (var claim in await claimsCache.GetAsync(user))
                    {
                        if (!identity.HasClaim(c => c.Type == claim.Type && (c.Value == claim.Value || IsSingleValued(c.Type))))
                        {
                            identity.AddClaim(new System.Security.Claims.Claim(claim.Type, claim.Value));
                        }
                    }
                }

                // Claims the token itself already carries (who, tenant) win over the database copy.
                static bool IsSingleValued(string type) =>
                    type == System.Security.Claims.ClaimTypes.NameIdentifier
                    || type == System.Security.Claims.ClaimTypes.Name
                    || type == System.Security.Claims.ClaimTypes.Email
                    || type == MercuriusClaimTypes.TenantId
                    || type == MercuriusClaimTypes.SecurityStamp;
            }
        };
    });

// ============================================
// API CONTROLLERS & BLAZOR
// ============================================

builder.Services.AddControllers(options =>
{
    // The POCOs in Mercurius.Repo.Models use non-nullable `string` properties for many
    // optional fields (Description, Note, CustomWarning, Model, ImageFilename, etc.).
    // With <Nullable>enable</Nullable>, ASP.NET Core's model binder treats every
    // non-nullable reference as implicitly [Required], which made requests silently fail
    // validation when those fields weren't sent. Rely on explicit [Required] only.
    options.SuppressImplicitRequiredAttributeForNonNullableReferenceTypes = true;

    // A change sent with an Idempotency-Key header (the device outbox does this for everything it
    // queues) is applied once; a resend gets the first answer back. See Filters/IdempotencyFilter.cs.
    options.Filters.Add<Mercurius.Filters.IdempotencyFilter>();
    options.Filters.Add<RequestLogMiddleware.RefusalReasons>();
});

// The UI: Mercurius.Client's pages, prerendered here and then run in the browser on WebAssembly.
// The signed-in user's claims are serialized into each page so the browser knows who's signed in
// (and what they may see) without asking the server again.
builder.Services.AddRazorComponents()
    .AddInteractiveWebAssemblyComponents()
    .AddAuthenticationStateSerialization(options => options.SerializeAllClaims = true);

// The pages' own services, for their server-side prerender. Their HttpClient refuses to call the
// API (pages fetch data only once running in the browser), and the app shell's profile is built
// straight from the database instead of over HTTP.
builder.Services.AddMercuriusClientServices();
builder.Services.AddScoped(_ => new HttpClient(new Mercurius.Components.PrerenderApiGuardHandler())
{
    BaseAddress = new Uri("http://prerender.invalid/")
});
builder.Services.AddScoped<CurrentUserProfileService>();
builder.Services.AddScoped<Mercurius.Client.Services.ICurrentUserProfileSource, Mercurius.Components.ServerCurrentUserProfileSource>();

// ============================================
// APPLICATION SERVICES
// ============================================

builder.Services.AddScoped<Mercurius.Services.BatchPricingService>();
builder.Services.AddScoped<Mercurius.Services.SaleRecorder>();
builder.Services.AddScoped<Mercurius.Services.UserPermissions>();
builder.Services.AddScoped<Mercurius.Services.AdjustmentService>();
builder.Services.AddScoped<Mercurius.Services.StockReceiving>();
builder.Services.AddScoped<Mercurius.Services.Loyverse.AddedStock>();
builder.Services.AddScoped<Mercurius.Services.ProductHistoryService>();
builder.Services.AddScoped<Mercurius.Services.SalesReports>();
builder.Services.AddScoped<Mercurius.Services.Admin.TenantProvisioningService>();
builder.Services.AddScoped<Mercurius.Services.Admin.DemoData.DemoTenantSeeder>();
builder.Services.AddSingleton<Mercurius.Services.Admin.DemoData.DemoBusinessJobs>();
builder.Services.AddScoped<TenantRoles>();

builder.Services.Configure<DatabaseBackupOptions>(builder.Configuration.GetSection("DatabaseBackup"));
// Registered as a singleton (not just via AddHostedService) so DatabaseBackupsApiController can
// inject the concrete type directly (e.g. to read BackupDirectory) alongside the hosting
// infrastructure starting/stopping the same instance as an IHostedService. Kept registered
// regardless of provider so the controller's DI resolves either way; only actually scheduled
// as a background job when Sqlite is the active provider — the VACUUM INTO snapshot mechanism
// has no SQL Server equivalent, and hosting providers manage SQL Server backups themselves.
builder.Services.AddSingleton<DatabaseBackupService>();
if (!useSqlServer)
{
    builder.Services.AddHostedService(sp => sp.GetRequiredService<DatabaseBackupService>());
}

// Product CSV import runs on a background queue so a large file doesn't block the upload
// request, and keeps processing even if the uploader navigates away.
builder.Services.AddSingleton<ImportJobTracker>();
builder.Services.AddSingleton<ProductImportQueue>();
builder.Services.AddHostedService<ProductImportBackgroundService>();

// Loyverse sync (Settings, Loyverse sync): reads a Loyverse shop and brings it in, in the background.
builder.Services.AddHttpClient<Mercurius.Services.Loyverse.LoyverseClient>();
builder.Services.AddHttpClient<Mercurius.Services.GoogleVisionReceiptOcr>(client =>
{
    client.BaseAddress = new Uri("https://vision.googleapis.com/");
    client.Timeout = TimeSpan.FromSeconds(60);
});
// Receipt photos are read by Claude when Anthropic:ApiKey is set, else by Google Vision (above).
builder.Services.AddSingleton<Mercurius.Services.ClaudeReceiptReader>();
builder.Services.AddHttpClient<Mercurius.Services.ChatReceiptReader>(client => client.Timeout = TimeSpan.FromSeconds(120));
builder.Services.AddScoped<Mercurius.Services.ReceiptReaderSettings>();
builder.Services.AddScoped<Mercurius.Services.ReceiptNameMemory>();
builder.Services.AddSingleton<Mercurius.Services.Loyverse.LoyverseSyncTracker>();
builder.Services.AddSingleton<Mercurius.Services.Loyverse.LoyverseSyncQueue>();
builder.Services.AddSingleton<Mercurius.Services.Loyverse.LoyverseSyncService>();
builder.Services.AddHostedService<Mercurius.Services.Loyverse.LoyverseSyncBackgroundService>();
builder.Services.AddHostedService<Mercurius.Services.Loyverse.LoyverseAutoSync>();

// The bell, and notifications on phones (Web Push)
builder.Services.AddScoped<Bell>();
builder.Services.AddSingleton<PushKey>();
builder.Services.AddSingleton<PushClient>();
builder.Services.AddHttpClient(nameof(PushClient), client => client.Timeout = TimeSpan.FromSeconds(20))
    .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton<StockChangeAlerts>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<StockChangeAlerts>());

// ============================================
// AUTHORIZATION
// ============================================

builder.Services.AddAuthorization(options =>
{
    // Note: No FallbackPolicy - controllers and pages opt in to auth with [Authorize].
    foreach (var module in Mercurius.Common.ModuleRegistry.Modules)
    {
        options.AddPolicy(module, policy => policy.RequireClaim(MercuriusClaimTypes.AccessPages, module));
    }

    // Outside every tenant's boundary — see MULTITENANCY_ARCHITECTURE.md §3.6/§4.3. Deliberately
    // not part of ModuleRegistry: no tenant's own Administrator role can ever be granted this,
    // since it's what creates/manages tenants in the first place.
    options.AddPolicy("PlatformAdmin", policy => policy.RequireClaim(MercuriusClaimTypes.IsPlatformAdmin, "true"));
});

builder.Services.AddHttpContextAccessor();

// ============================================
// SECURITY
// ============================================

builder.Services.AddMemoryCache();

builder.Services.AddHsts(options =>
{
    options.Preload = true;
    options.IncludeSubDomains = true;
    options.MaxAge = TimeSpan.FromDays(365);
});

// IIS terminates HTTPS on the standard port; naming it means the redirect never depends on
// discovering the binding at runtime.
builder.Services.AddHttpsRedirection(options => options.HttpsPort = 443);

// ============================================
// RATE LIMITING
// ============================================

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Sign-in attempts, per client IP, on both the web form and the mobile login API. Per-account
    // lockout (5 failures, 15 minutes) stops guessing one password; this stops one address trying
    // many accounts. Loopback is exempt so local runs and the E2E suite (dozens of sign-ins from
    // 127.0.0.1) aren't throttled; live clients never arrive as loopback.
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
    {
        var path = context.Request.Path;
        var isSignIn = HttpMethods.IsPost(context.Request.Method)
            && (path.Equals(new PathString("/account/login"), StringComparison.OrdinalIgnoreCase)
                || path.Equals(new PathString("/api/auth/login"), StringComparison.OrdinalIgnoreCase)
                || path.Equals(new PathString("/api/auth/pin"), StringComparison.OrdinalIgnoreCase));
        // Claude's connection, per key (hashed: partition names shouldn't hold a working key).
        if (path.StartsWithSegments(ClaudeConnection.Path))
        {
            var key = ApiKeys.Hash(ApiKeys.FromRequest(context.Request) ?? "");
            return RateLimitPartition.GetFixedWindowLimiter("claude:" + key, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 120,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
        }
        var ip = context.Connection.RemoteIpAddress;
        // Errors that devices report, for all of a shop's together: a page that breaks over and over mustn't fill the log.
        if (path.Equals("/" + Mercurius.Controllers.Api.DeviceLogApiController.Path, StringComparison.OrdinalIgnoreCase))
        {
            return RateLimitPartition.GetFixedWindowLimiter("device-log:" + ip, _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 30,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            });
        }
        if (!isSignIn || ip == null || System.Net.IPAddress.IsLoopback(ip))
        {
            return RateLimitPartition.GetNoLimiter("unlimited");
        }
        return RateLimitPartition.GetFixedWindowLimiter("signin:" + ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 10,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
    });

    options.AddPolicy("fixed", context => 
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: context.User.Identity?.Name ?? context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 100,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 10
            }));
    
    options.AddPolicy("sliding", context => 
        RateLimitPartition.GetSlidingWindowLimiter(
            partitionKey: context.User.Identity?.Name ?? context.Connection.RemoteIpAddress?.ToString() ?? "anonymous",
            factory: _ => new SlidingWindowRateLimiterOptions
            {
                PermitLimit = 200,
                Window = TimeSpan.FromMinutes(1),
                SegmentsPerWindow = 4,
                QueueLimit = 20
            }));
    
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.ContentType = "application/json";
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            StatusCode = 429,
            Message = "Too many requests. Please try again later.",
            RetryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter) 
                ? retryAfter.TotalSeconds 
                : 60
        }, cancellationToken);
    };
});

// ============================================
// HEALTH CHECKS
// ============================================

builder.Services.AddHealthChecks()
    .AddCheck("database", () =>
    {
        try
        {
            // Simple connectivity check
            using System.Data.Common.DbConnection connection = useSqlServer
                ? new Microsoft.Data.SqlClient.SqlConnection(sqlServerConnectionString)
                : new SqliteConnection(sqliteConnectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT 1";
            command.ExecuteScalar();
            return HealthCheckResult.Healthy($"{databaseProvider} connection is healthy");
        }
        catch (Exception ex)
        {
            return HealthCheckResult.Unhealthy($"{databaseProvider} connection failed", ex);
        }
    }, tags: new[] { "db", "ready" });

// ============================================
// BUILD APPLICATION
// ============================================

// Validate required configuration at startup so misconfigured deployments fail fast
// with a clear error rather than silently misbehaving at runtime.
var seedAdminEmail = builder.Configuration.GetValue<string>("SeedAdmin:Email");
var seedAdminPassword = builder.Configuration.GetValue<string>("SeedAdmin:Password");
if (string.IsNullOrWhiteSpace(seedAdminEmail) || string.IsNullOrWhiteSpace(seedAdminPassword))
{
    // Log a warning — missing seed config is non-fatal (admin may already exist).
    Console.Error.WriteLine("WARNING: SeedAdmin:Email and/or SeedAdmin:Password are not configured. Admin user will not be seeded.");
}

var app = builder.Build();
app.LogStartsAndCrashes();

// ============================================
// HTTP REQUEST PIPELINE
// ============================================

if (app.Environment.IsDevelopment())
{
    app.UseWebAssemblyDebugging();
}
else
{
    app.UseHsts();
}

app.UseClaudeToolCalls(); // first, so a tool's API call goes through everything below
app.UseMiddleware<RequestLogMiddleware>();
app.UseExceptionHandling();
app.UseLegacyRedirects();  // old MVC / previous /app URLs → current pages
app.UseRateLimiter();

// The live host serves HTTPS with a valid certificate, so browsers are sent there: otherwise
// passwords and the sign-in cookie cross the network in the clear. API calls are left alone —
// .NET's HttpClient drops the Authorization header when it follows a redirect, so redirecting
// /api would sign out every mobile app built for http:// until it's replaced. The mobile app
// itself now targets https:// (Mercurius.Mobile/Configuration/ApiConfig.cs).
if (!app.Environment.IsDevelopment())
{
    app.UseWhen(context => !context.Request.Path.StartsWithSegments("/api"),
        branch => branch.UseHttpsRedirection());
}

// A page (not API) request for something that doesn't exist gets the app's "not found" page.
app.UseWhen(context => !context.Request.Path.StartsWithSegments("/api")
        && !context.Request.Path.StartsWithSegments(ClaudeConnection.Path),
    branch => branch.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true));

// Files that aren't known at build time, so MapStaticAssets below can't serve them. (Product photos
// are not among them any more: they live per business under App_Data, served by
// ProductImagesController to that business's users only.)
app.UseStaticFiles();
app.UseRouting();
app.UseAuthentication();
// A temporary password (new staff account, admin reset) unlocks only choosing your own.
app.UseMiddleware<Mercurius.Middleware.MustChangePasswordMiddleware>();
app.UseAuthorization();
app.UseAntiforgery();

// Every sign-in opens "/". A role without the dashboard is sent to its first page here, before anything is made of that page:
// Home.razor would do it halfway, and what the page was still reading then fails without its request, logged as errors.
app.Use((context, next) =>
{
    var start = context.Request.Path == "/" && context.User.Identity?.IsAuthenticated == true
        ? Mercurius.Client.Access.StartPage(context.User) : string.Empty;
    if (start.Length == 0) return next(context);
    context.Response.Redirect("/" + start);
    return Task.CompletedTask;
});

app.MapStaticAssets();

app.MapHealthChecks("/health", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            Status = report.Status.ToString(),
            TotalDuration = report.TotalDuration.TotalMilliseconds,
            Checks = report.Entries.Select(e => new
            {
                Name = e.Key,
                Status = e.Value.Status.ToString(),
                Duration = e.Value.Duration.TotalMilliseconds,
                Description = e.Value.Description
            })
        });
    }
});

app.MapControllers();
app.MapClaudeConnection();
app.MapAccountEndpoints();

// The UI. Pages live in Mercurius.Client (prerendered here, then interactive on WebAssembly); the
// sign-in pages and error page live in this project's Components folder.
app.MapRazorComponents<App>()
    .AddInteractiveWebAssemblyRenderMode()
    .AddAdditionalAssemblies(typeof(Mercurius.Client._Imports).Assembly);

// ============================================
// DATABASE SCHEMA
// ============================================
// EF Core Migrations apply the schema for whichever provider is active — Migrate() applies only
// the delta, so existing data survives future schema changes. SQLite's migrations live in
// Mercurius.Repo/Migrations; SQL Server's live in the separate Mercurius.Repo.Migrations.SqlServer
// assembly (configured above via MigrationsAssembly), since the two providers' migration files
// aren't interchangeable. SQL Server previously used EnsureCreated() while it was dormant — now
// that it's the live provider, it needs a real, repeatable migration history like SQLite always
// had.

using (var schemaScope = app.Services.CreateScope())
{
    var db = schemaScope.ServiceProvider.GetRequiredService<MercuriusDbContext>();
    db.Database.Migrate();
}

// ============================================
// SEED DATA
// ============================================

await SeedDataAsync(app);

// Photos uploaded before they were kept per business move into their business's folder (a no-op
// once done).
using (var imageScope = app.Services.CreateScope())
{
    await imageScope.ServiceProvider.GetRequiredService<Mercurius.Services.ProductImageStore>()
        .MoveLegacyAsync(imageScope.ServiceProvider.GetRequiredService<Mercurius.Repo.Repositories.MercuriusDbContext>());
}

app.Run();

// ============================================
// SEED DATA METHOD
// ============================================

// A couple of seed blocks (InvoiceStatuses, ShipmentArrivalStatuses) insert rows with an
// explicit Id matching a fixed enum/constant, rather than letting the identity column assign
// one — necessary since other code casts directly to/from those specific int values. SQLite
// allows this unconditionally; SQL Server rejects it ("Cannot insert explicit value for identity
// column") unless IDENTITY_INSERT is toggled on for the duration of the insert. Found by actually
// testing against SQL Server before the live cutover, not by inspection.
static async Task SaveWithExplicitIdsAsync(MercuriusDbContext dbContext, IUnitOfWork unitOfWork, string tableName, bool useSqlServer)
{
    if (!useSqlServer)
    {
        await unitOfWork.SaveChangesAsync();
        return;
    }

    // SET IDENTITY_INSERT is scoped to the connection/session it ran on, not the database — EF's
    // connection pooling would otherwise hand the actual SaveChanges insert a different pooled
    // connection than the one this just configured, and the setting silently wouldn't apply
    // (confirmed: this exact failure mode, even with the toggle present, until the connection was
    // pinned open explicitly). OpenConnectionAsync/CloseConnectionAsync keep one connection alive
    // across both calls.
    // A SQL identifier can't be a query parameter, so each seeded table gets its own literal
    // statement pair (EF's SQL-injection analyzer rejects any concatenated SQL string).
    var (identityInsertOn, identityInsertOff) = tableName switch
    {
        "InvoiceStatuses" => ("SET IDENTITY_INSERT [InvoiceStatuses] ON", "SET IDENTITY_INSERT [InvoiceStatuses] OFF"),
        "ShipmentArrivalStatuses" => ("SET IDENTITY_INSERT [ShipmentArrivalStatuses] ON", "SET IDENTITY_INSERT [ShipmentArrivalStatuses] OFF"),
        _ => throw new ArgumentOutOfRangeException(nameof(tableName), tableName, "No explicit-id seeding is set up for this table.")
    };

    await dbContext.Database.OpenConnectionAsync();
    try
    {
        await dbContext.Database.ExecuteSqlRawAsync(identityInsertOn);
        await unitOfWork.SaveChangesAsync();
        await dbContext.Database.ExecuteSqlRawAsync(identityInsertOff);
    }
    finally
    {
        await dbContext.Database.CloseConnectionAsync();
    }
}

static Task<int> BackfillEntityTenantGenericAsync<TEntity>(MercuriusDbContext dbContext, int tenantId)
    where TEntity : class, ITenantScoped
{
    return dbContext.Set<TEntity>().IgnoreQueryFilters()
        .Where(e => e.TenantId == 0)
        .ExecuteUpdateAsync(s => s.SetProperty(e => e.TenantId, tenantId));
}

async Task SeedDataAsync(WebApplication app)
{
    using var scope = app.Services.CreateScope();
    var services = scope.ServiceProvider;

    try
    {
        var userManager = services.GetRequiredService<UserManager<MercuriusUser>>();
        var logger = services.GetRequiredService<ILogger<Program>>();
        // Startup has no signed-in user, so anything that reads a tenant's roles picks the tenant
        // explicitly (roles are filtered to the current tenant plus platform roles).
        var tenantScope = services.GetRequiredService<ITenantScopeOverride>();

        var unitOfWork = services.GetRequiredService<IUnitOfWork>();

        // The first tenant — either a fresh install, or the existing single-pharmacy deployment
        // being anchored under multitenancy for the first time. See MULTITENANCY_ARCHITECTURE.md
        // §6.2 for the full rollout plan (this covers only the "fresh database" bootstrap case;
        // backfilling a database that already has pre-tenancy data is a separate, explicit
        // one-time migration step, not something startup seeding should do silently).
        var tenantRepo = unitOfWork.Repository<Tenant>();
        var existingTenants = await tenantRepo.GetAllAsync();
        var defaultTenant = existingTenants.FirstOrDefault();
        if (defaultTenant == null)
        {
            defaultTenant = new Tenant { Name = "Default Tenant", IsActive = true, CreatedDate = DateTime.UtcNow };
            await tenantRepo.AddAsync(defaultTenant);
            await unitOfWork.SaveChangesAsync();
            logger.LogInformation("Created default tenant");
        }

        // Backfill: the AddTenantFoundation migration added every ITenantScoped column as
        // NOT NULL with a default of 0, which no real Tenant row can ever have — so every row
        // that existed before this migration ran needs its TenantId pointed at the default
        // tenant, or the query filter above makes it invisible to everyone. Bypasses
        // IUnitOfWork.Query<T>() (which is itself filtered — during startup there's no
        // HttpContext, so ICurrentTenantContext resolves to -1 and would see nothing here) via
        // the raw DbContext, deliberately, for this one bootstrap operation only. Safe to leave
        // running on every startup: idempotent, and a real second tenant's own rows are never at
        // TenantId 0 in the first place (EfRepository always stamps a real tenant id on create).
        var dbContext = services.GetRequiredService<MercuriusDbContext>();

        // Every ITenantScoped entity, backfilled explicitly (compile-time generics — reflection
        // over a top-level-statement local function turned out not to resolve reliably at
        // runtime, so this trades a bit of repetition for something guaranteed to work). Add a
        // line here whenever a new entity adopts ITenantScoped.
        var totalBackfilled = 0
            + await BackfillEntityTenantGenericAsync<Product>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<Location>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<ProductCategory>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<CategoryField>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<Supplier>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<AdjustmentReason>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<RefundReason>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<MedicineBatch>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<Invoice>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<InvoiceItem>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<InvoiceItemRefund>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<InvoiceRefund>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<Adjustment>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<PurchaseOrder>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<PurchaseOrderItem>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<ShipmentArrival>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<ShipmentArrivalItem>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<ZeroStockSaleAuditLog>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<Customer>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<CustomerContactInformation>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<LocationSetting>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<Address>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<ContactInformation>(dbContext, defaultTenant.Id)
            + await BackfillEntityTenantGenericAsync<Mercurius.Repo.Models.File>(dbContext, defaultTenant.Id);

        // MercuriusUser isn't ITenantScoped (see its own comment — the filter would break
        // sign-in), but it still carries a plain TenantId column that claims-issuing reads, so it
        // needs the same one-time correction.
        var backfilledUsers = await dbContext.Users.IgnoreQueryFilters()
            .Where(u => u.TenantId == 0)
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.TenantId, defaultTenant.Id));

        if (totalBackfilled + backfilledUsers > 0)
        {
            logger.LogInformation(
                "Backfilled TenantId to default tenant: {Entities} tenant-scoped rows, {Users} users",
                totalBackfilled, backfilledUsers);
        }

        // Roles: each tenant has its own (MercuriusRole.TenantId). Databases from before per-tenant
        // roles have one shared set, which is split per tenant first so nobody's permissions
        // change; then every tenant gets any fixed role it's missing, and its Administrator any
        // new permission. Database Administrator stays a single platform role.
        var tenantRoles = services.GetRequiredService<TenantRoles>();
        await tenantRoles.SplitLegacyRolesAsync(defaultTenant.Id);
        await tenantRoles.EnsurePlatformRolesAsync();
        foreach (var tenantId in await dbContext.Tenants.IgnoreQueryFilters().OrderBy(t => t.Id).Select(t => t.Id).ToListAsync())
        {
            await tenantRoles.EnsureForTenantAsync(tenantId);
        }

        var addressRepo = unitOfWork.Repository<Address>();
        var contactInformationRepo = unitOfWork.Repository<ContactInformation>();
        var locationRepo = unitOfWork.Repository<Location>();
        var userCurrentLocationRepo = unitOfWork.Repository<UserCurrentLocation>();
        // Bypasses the tenant filter deliberately — same reasoning as the backfill above. Startup
        // seeding runs with no HttpContext (ICurrentTenantContext resolves to -1), so a filtered
        // read here would always see zero locations and re-seed a duplicate "Branch1" on every
        // restart once tenancy is active, regardless of what already exists.
        var locationExists = await dbContext.Locations.IgnoreQueryFilters().AnyAsync();
        if (!locationExists)
        {
            var defaultAddress = new Address { TenantId = defaultTenant.Id, IsActive = true, Province = "Pampanga", Country = "Philippines" };
            await addressRepo.AddAsync(defaultAddress);
            await unitOfWork.SaveChangesAsync();
            logger.LogInformation($"Created default address: {defaultAddress.Province}, {defaultAddress.Country}");

            // Location.ContactInformationId is a required FK — create a placeholder record so
            // seeding succeeds; branches can fill in real contact details via Locations/Edit.
            var defaultContactInformation = new ContactInformation { TenantId = defaultTenant.Id };
            await contactInformationRepo.AddAsync(defaultContactInformation);
            await unitOfWork.SaveChangesAsync();

            var defaultLocation = new Location { Name = "Branch1", TenantId = defaultTenant.Id, AddressId = defaultAddress.Id, ContactInformationId = defaultContactInformation.Id };
            await locationRepo.AddAsync(defaultLocation);
            await unitOfWork.SaveChangesAsync();
            logger.LogInformation($"Created default location: {defaultLocation.Name}");
        }

        var seedConfig = app.Configuration.GetSection("SeedAdmin");
        var adminEmail = seedConfig.GetValue<string>("Email");
        var adminPassword = seedConfig.GetValue<string>("Password");

        if (string.IsNullOrWhiteSpace(adminEmail) || string.IsNullOrWhiteSpace(adminPassword))
        {
            logger.LogWarning("SeedAdmin:Email and SeedAdmin:Password are not configured. Skipping admin seed.");
        }
        else
        {
            var adminUser = await userManager.FindByEmailAsync(adminEmail);
            if (adminUser == null)
            {
                adminUser = new MercuriusUser { UserName = adminEmail, Email = adminEmail, EmailConfirmed = true, FirstName = "Admin", LastName = "User", TenantId = defaultTenant.Id, IsPlatformAdmin = true, IsActive = true };
                var result = await userManager.CreateAsync(adminUser, adminPassword);
                if (result.Succeeded)
                {
                    logger.LogInformation($"Created admin user: {adminEmail}");
                }
                else
                {
                    adminUser = null;
                }
            }
            else if (!adminUser.IsPlatformAdmin)
            {
                // The very first seeded admin doubles as the platform operator (whoever runs this
                // deployment) until a real "invite a platform admin" flow exists — see
                // MULTITENANCY_ARCHITECTURE.md §3.6. Only ever applies to this one seed account,
                // never to a tenant's own admin created later through normal signup/provisioning.
                adminUser.IsPlatformAdmin = true;
                await userManager.UpdateAsync(adminUser);
                logger.LogInformation("Granted platform-admin to seed admin user");
            }

            // The seed admin (the deployment's operator) always holds both Administrator and
            // Database Administrator, so it keeps the database tools (Data Query, Database Backups,
            // Server Logs) that Administrator no longer carries. Anyone else gets Database
            // Administrator from the Users page.
            if (adminUser != null)
            {
                // Sign-in refuses an inactive user (MercuriusSignInManager). The operator account must
                // never be locked out by that flag, whatever an old database or a stray click left in it.
                if (!adminUser.IsActive)
                {
                    adminUser.IsActive = true;
                    await userManager.UpdateAsync(adminUser);
                    logger.LogInformation("Re-activated the seed admin user");
                }

                // "Administrator" here means the seed admin's own tenant's Administrator.
                using var adminTenant = tenantScope.UseTenant(adminUser.TenantId);
                foreach (var roleName in new[] { TenantRoles.Administrator, Mercurius.Common.ModuleRegistry.DatabaseAdministratorRole })
                {
                    if (!await userManager.IsInRoleAsync(adminUser, roleName))
                    {
                        await userManager.AddToRoleAsync(adminUser, roleName);
                        logger.LogInformation($"Assigned {roleName} role to seed admin user");
                    }
                }
            }

            // Assign default location to admin (new or existing) — unfiltered for the same
            // startup-has-no-tenant-context reason as above.
            var defaultLocation = await dbContext.Locations.IgnoreQueryFilters().OrderBy(l => l.Id).FirstOrDefaultAsync();
            if (defaultLocation != null && adminUser != null)
            {
                var existingUserLocation = await userCurrentLocationRepo.FindAsync(ucl => ucl.UserId == adminUser.Id);
                if (!existingUserLocation.Any())
                {
                    await userCurrentLocationRepo.AddAsync(new UserCurrentLocation { UserId = adminUser.Id, LocationId = defaultLocation.Id });
                    await unitOfWork.SaveChangesAsync();
                    logger.LogInformation("Assigned default location to admin user");
                }
            }
        }

        // Seed pharmacy reference data (categories, custom fields, dosage forms). Other businesses get their
        // type's when they are created (TenantProvisioningService).
        if (defaultTenant.BusinessType == Mercurius.Shared.Configuration.BusinessTypes.Pharmacy)
        {
            await PharmacySeedData.SeedAsync(unitOfWork, dbContext, defaultTenant.Id, logger);
        }

        // A refund needs a reason to choose. New businesses come with some (TenantProvisioningService); older ones get theirs here.
        foreach (var tenant in await dbContext.Tenants.IgnoreQueryFilters().OrderBy(t => t.Id).ToListAsync())
        {
            await StarterCatalog.AddRefundReasonsAsync(dbContext, tenant.Id, tenant.BusinessType, logger);
        }

        await GenericNameFields.FillInAsync(dbContext, logger);

        // Seed InvoiceStatuses — a required FK on both Invoice and InvoiceItem (StatusId).
        // This was missing entirely, so any invoice creation (NewSale, sync push) would fail
        // with a FOREIGN KEY constraint violation on a freshly created database.
        var invoiceStatusRepo = unitOfWork.Repository<InvoiceStatus>();
        var existingStatuses = await invoiceStatusRepo.GetAllAsync();
        if (!existingStatuses.Any())
        {
            foreach (var status in Enum.GetValues<Mercurius.Common.Constants.StatusCollection.InvoiceStatus>())
            {
                await invoiceStatusRepo.AddAsync(new InvoiceStatus { Id = (int)status, Name = status.ToString() });
            }
            await SaveWithExplicitIdsAsync(dbContext, unitOfWork, "InvoiceStatuses", useSqlServer);
            logger.LogInformation("Seeded InvoiceStatuses");
        }

        // Seed ShipmentArrivalStatuses — same gap as InvoiceStatuses above:
        // ShipmentArrival.ShipmentArrivalStatus is a required (non-nullable) navigation, so this
        // being empty meant creating any shipment failed with a FOREIGN KEY constraint violation
        // on a freshly created database. Confirmed zero rows in ShipmentArrivals live — this
        // feature had never actually been used successfully.
        var shipmentStatusRepo = unitOfWork.Repository<ShipmentArrivalStatus>();
        var existingShipmentStatuses = await shipmentStatusRepo.GetAllAsync();
        if (!existingShipmentStatuses.Any())
        {
            var shipmentStatuses = new[]
            {
                new ShipmentArrivalStatus { Id = 1, Name = "Pending", CssClass = "badge-light-warning", IsActive = true },
                new ShipmentArrivalStatus { Id = 2, Name = "Received", CssClass = "badge-light-success", IsActive = true },
                new ShipmentArrivalStatus { Id = 3, Name = "Delayed", CssClass = "badge-light-danger", IsActive = true },
                new ShipmentArrivalStatus { Id = 4, Name = "Damaged", CssClass = "badge-light-dark", IsActive = true },
            };
            foreach (var status in shipmentStatuses)
            {
                await shipmentStatusRepo.AddAsync(status);
            }
            await SaveWithExplicitIdsAsync(dbContext, unitOfWork, "ShipmentArrivalStatuses", useSqlServer);
            logger.LogInformation("Seeded ShipmentArrivalStatuses");
        }

    }
    catch (Exception ex)
    {
        var logger = services.GetRequiredService<ILogger<Program>>();
        logger.LogError(ex, "An error occurred while seeding the database.");
    }
}
