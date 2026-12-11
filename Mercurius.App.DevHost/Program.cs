using Mercurius.App.Core;
using Mercurius.App.Core.Services;
using Mercurius.App.DevHost.Components;

// Usage: dotnet run -- --Server=http://localhost:5094/ --Database=/tmp/app.db --urls=http://localhost:5200
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddMercuriusApp(new AppOptions
{
    ServerBaseUrl = new Uri(builder.Configuration["Server"] ?? "http://localhost:5094/"),
    DatabasePath = builder.Configuration["Database"] ?? Path.Combine(Path.GetTempPath(), "mercurius-app-devhost.db"),
    AppName = "Dev app",
    Version = "dev",
    ReadTimeout = TimeSpan.FromSeconds(double.TryParse(builder.Configuration["ReadTimeoutSeconds"], out var s) ? s : 10)
});

var app = builder.Build();
app.UseAntiforgery();
app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
