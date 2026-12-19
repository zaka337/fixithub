using FixItHub.Application.Abstractions;
using FixItHub.Infrastructure.Client;
using FixItHub.Presentation.Client.Services;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.Logging;

namespace FixItHub.Presentation.Client;

public static class MauiProgram
{
    public static MauiApp CreateMauiApp()
    {
        var builder = MauiApp.CreateBuilder();
        builder
            .UseMauiApp<App>()
            .ConfigureFonts(fonts => fonts.AddFont("OpenSans-Regular.ttf", "OpenSansRegular"));

        builder.Services.AddMauiBlazorWebView();

        // Where the local SQLite file lives. FIXITHUB_DATA_DIR lets automated UI tests use a throw-away folder.
        var dataDirectory = Environment.GetEnvironmentVariable("FIXITHUB_DATA_DIR") ?? FileSystem.AppDataDirectory;

        // Environment-specific settings (Local, Docker or Azure) select the API address; see Services/ClientEnvironment.cs and the README.
        var environment = ClientEnvironment.Load(DeviceInfo.Current.Platform == DevicePlatform.Android);
        var apiBaseUrl = environment.ApiBaseUrl;
        builder.Services.AddSingleton(environment);
        builder.Services.AddSingleton(new FixItHub.Infrastructure.Client.Strategies.ClientCacheOptions { ReadCacheSeconds = environment.ReadCacheSeconds });

        // Platform services: the MAUI-specific implementations of Application interfaces.
        builder.Services.AddSingleton<ITokenStore, MauiSecureTokenStore>();
        builder.Services.AddSingleton<MauiConnectivityService>();
        // The platform connectivity service, wrapped by a switch that can force "offline" for the demonstration.
        builder.Services.AddSingleton<IConnectivityService>(p => new FixItHub.Infrastructure.Client.Decorators.SwitchableConnectivityService(
            p.GetRequiredService<MauiConnectivityService>(), p.GetRequiredService<IOfflineSwitch>()));
        builder.Services.AddSingleton<INativeNavigator, NativeNavigator>();
        builder.Services.AddTransient<DiagnosticsPage>();

        // HTTP clients (with the refreshing DelegatingHandler), the local SQLite cache and the offline queue.
        builder.Services.AddClientInfrastructure(apiBaseUrl, Path.Combine(dataDirectory, "fixithub-local.db3"));
        builder.Services.AddSingleton<SyncStatusState>();

        // Who is signed in? Blazor's authorization asks this provider, which reads the access token.
        builder.Services.AddAuthorizationCore();
        builder.Services.AddSingleton<AuthenticationStateProvider, TokenAuthenticationStateProvider>();
        builder.Services.AddCascadingAuthenticationState();

#if DEBUG
        builder.Services.AddBlazorWebViewDeveloperTools();
        builder.Logging.AddDebug();
#endif

        return builder.Build();
    }
}
