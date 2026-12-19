using FixItHub.Application.Abstractions;
using FixItHub.Infrastructure.Client.Decorators;
using FixItHub.Infrastructure.Client.Http;
using FixItHub.Infrastructure.Client.Local;
using FixItHub.Infrastructure.Client.Strategies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace FixItHub.Infrastructure.Client;

/// <summary>The two HttpClients of the app. <c>Public</c> has no handler (login, register, refresh, logout); <c>Secured</c> has the refreshing bearer handler.</summary>
public sealed record ApiHttpClients(HttpClient Public, HttpClient Secured, HttpClient? Assistant = null)
{
    /// <summary>The assistant needs a longer timeout (the AI provider may take several seconds) than ordinary reads.</summary>
    public HttpClient ForAssistant => Assistant ?? Secured;
}

public static class ClientServiceCollectionExtensions
{
    /// <summary>
    /// Registers the client-side implementations. The host (MauiProgram.cs) must register <see cref="ITokenStore"/> and
    /// <see cref="IConnectivityService"/> first, because those are platform services (SecureStorage, the device network).
    /// </summary>
    /// <param name="apiBaseUrl">The documented API base address, e.g. http://localhost:5150/ (http://10.0.2.2:5150/ from the Android emulator).</param>
    public static IServiceCollection AddClientInfrastructure(this IServiceCollection services, string apiBaseUrl, string databasePath)
    {
        services.TryAddSingleton(TimeProvider.System);

        services.AddSingleton(provider =>
        {
            var publicClient = new HttpClient { BaseAddress = new Uri(apiBaseUrl), Timeout = TimeSpan.FromSeconds(15) };
            var securedClient = new HttpClient(new RefreshingBearerHandler(provider.GetRequiredService<ITokenStore>(), publicClient))
            {
                BaseAddress = new Uri(apiBaseUrl),
                Timeout = TimeSpan.FromSeconds(15),
            };
            var assistantClient = new HttpClient(new RefreshingBearerHandler(provider.GetRequiredService<ITokenStore>(), publicClient))
            {
                BaseAddress = new Uri(apiBaseUrl),
                Timeout = TimeSpan.FromSeconds(45),
            };
            return new ApiHttpClients(publicClient, securedClient, assistantClient);
        });

        services.AddSingleton(new LocalDatabase(databasePath));
        services.AddSingleton<ISessionProvider, TokenSessionProvider>();
        services.AddSingleton<IRequestCache, SqliteRequestCache>();

        services.AddSingleton<IAuthApiClient>(p => new ReadDataClearingAuthClient(
            new HttpAuthApiClient(p.GetRequiredService<ApiHttpClients>().Public, p.GetRequiredService<ITokenStore>()),
            p.GetRequiredService<IClientReadCache>(), p.GetRequiredService<ISessionProvider>()));
        services.AddSingleton<IRequestWorkflow>(p => new InvalidatingRequestWorkflow(
            new HttpRequestWorkflow(p.GetRequiredService<ApiHttpClients>().Secured), p.GetRequiredService<IClientReadCache>(), p.GetRequiredService<ISessionProvider>()));
        services.AddSingleton<IReportApiClient>(p => new HttpReportApiClient(p.GetRequiredService<ApiHttpClients>().Secured));
        services.AddSingleton<ISyncGateway>(p => new HttpSyncGateway(p.GetRequiredService<ApiHttpClients>().Secured));

        // ICatalogApiClient: the HTTP client, wrapped so the active categories are remembered for offline drafts.
        services.AddSingleton<ICatalogApiClient>(p => new CachedCatalogApiClient(
            new HttpCatalogApiClient(p.GetRequiredService<ApiHttpClients>().Secured),
            p.GetRequiredService<IRequestCache>(),
            p.GetRequiredService<ISessionProvider>()));

        // Module 1 (Strategy + Decorator): two read strategies, a selector, and the reader the pages inject. The logging Decorator wraps the reader,
        // so a page asks for IRequestReader and never knows which strategy ran or that it is being timed.
        services.AddSingleton<IClientReadCache, SqliteClientReadCache>();
        services.AddSingleton<IApiAvailability, ApiAvailability>();
        services.AddSingleton<IOperationLog, OperationLog>();
        services.AddSingleton<IOfflineSwitch, OfflineSwitch>();
        services.TryAddSingleton(new ClientCacheOptions());
        services.AddSingleton(p => new HttpRequestReader(p.GetRequiredService<ApiHttpClients>().Secured, p.GetRequiredService<TimeProvider>()));
        services.AddSingleton(p => new RemoteApiRequestStrategy(p.GetRequiredService<HttpRequestReader>(), p.GetRequiredService<IRequestCache>(),
            p.GetRequiredService<IClientReadCache>(), p.GetRequiredService<ISessionProvider>(), p.GetRequiredService<IApiAvailability>(), p.GetRequiredService<ClientCacheOptions>()));
        services.AddSingleton<LocalSqliteRequestStrategy>();
        services.AddSingleton<IRequestStrategySelector, DefaultRequestStrategySelector>();
        services.AddSingleton<StrategyRequestReader>();
        services.AddSingleton<IRequestReader>(p => new LoggingRequestReader(p.GetRequiredService<StrategyRequestReader>(), p.GetRequiredService<IOperationLog>(), p.GetRequiredService<TimeProvider>()));

        services.AddSingleton<IAssistantApiClient>(p => new HttpAssistantApiClient(p.GetRequiredService<ApiHttpClients>().ForAssistant));
        services.AddSingleton<ISyncQueue, OfflineSyncService>();
        return services;
    }
}
