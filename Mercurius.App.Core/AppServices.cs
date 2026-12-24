using Mercurius.App.Core.Services;
using Mercurius.Client;
using Mercurius.Client.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Mercurius.App.Core
{
    public static class AppServices
    {
        /// <summary>
        /// Everything the installable app's pages need: the web's client services (Mercurius.UI),
        /// with the parts that differ swapped for the app's own: sign-in by token (AppSession), the
        /// SQLite store, saved server responses, and IAppHost.
        /// </summary>
        public static IServiceCollection AddMercuriusApp(this IServiceCollection services, AppOptions options)
        {
            services.AddSingleton(options);
            services.AddSingleton<AppDatabase>();
            services.AddSingleton<AppSession>();
            services.AddSingleton<OfflineDataSync>();
            if (options.QuitForUpdate != null)
            {
                // Only where the app can replace itself (Windows): the top bar's update notice finds it.
                services.AddSingleton<AppUpdater>();
                services.AddSingleton<IAppUpdates>(sp => sp.GetRequiredService<AppUpdater>());
            }
            services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(new AppLoggerProvider(options));

            services.AddMercuriusClientServices();
            services.AddSingleton<Microsoft.Extensions.Logging.ILoggerProvider>(sp => sp.GetRequiredService<DeviceErrors>());

            // Registered after the web's, so these are the ones resolved.
            services.AddScoped<IAppHost, NativeAppHost>();
            services.AddScoped<OfflineStoreService, SqliteOfflineStore>();
            services.AddScoped<AuthenticationStateProvider, AppAuthenticationStateProvider>();
            services.AddScoped<ICurrentUserProfileSource, HttpCurrentUserProfileSource>();

            // The pages' HttpClient, the same pipeline as the web's (Mercurius.Client/Program.cs) plus
            // the token and the saved responses (the web's service worker does that part):
            //   401 → sign in again · saved data shown → top bar · offline change → outbox
            //   → bearer token → save / answer from saved → the server
            services.AddScoped(sp => new HttpClient(
                new SessionExpiredHandler(sp.GetRequiredService<NavigationManager>(), sp.GetRequiredService<IAppHost>())
                {
                    InnerHandler = new OfflineDataHandler(sp)
                    {
                        InnerHandler = new OfflineWriteHandler(sp)
                        {
                            InnerHandler = new BearerTokenHandler(sp.GetRequiredService<AppSession>())
                            {
                                InnerHandler = new SavedResponsesHandler(
                                    sp.GetRequiredService<AppDatabase>(), sp.GetRequiredService<AppSession>(), options)
                                {
                                    InnerHandler = new HttpClientHandler()
                                }
                            }
                        }
                    }
                })
            {
                BaseAddress = options.ServerBaseUrl,
                Timeout = TimeSpan.FromSeconds(100)
            });
            return services;
        }
    }
}
