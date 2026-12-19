using FixItHub.Application.Abstractions;
using FixItHub.Application.Models;

namespace FixItHub.Infrastructure.Client.Strategies;

/// <summary>How long a read stays fresh in the persistent client cache (client setting "ReadCacheSeconds", default 2 minutes).</summary>
public sealed class ClientCacheOptions
{
    public int ReadCacheSeconds { get; set; } = 120;

    public TimeSpan ReadCacheTtl => TimeSpan.FromSeconds(Math.Max(1, ReadCacheSeconds));
}

/// <summary>
/// Strategy 1: read from the API. A successful read refreshes the persistent cache (the keyed read cache and the offline copy). A connection
/// failure or timeout is reported to <see cref="IApiAvailability"/> and returned as it is: the reader decides about the cached fallback.
/// </summary>
public sealed class RemoteApiRequestStrategy(
    IRequestReader api,
    IRequestCache offlineCopy,
    IClientReadCache readCache,
    ISessionProvider session,
    IApiAvailability availability,
    ClientCacheOptions options) : IRequestReadStrategy
{
    public DataSource Source => DataSource.Remote;

    public async Task<ApiResult<RequestListView>> SearchAsync(RequestQuery query, CancellationToken cancellationToken = default)
    {
        var result = await api.SearchAsync(query, cancellationToken);
        availability.ReportReachable(!result.IsConnectionFailure);
        if (result.IsSuccess && result.Value is not null && await session.GetCurrentUserAsync() is { } user)
        {
            var isFull = string.IsNullOrWhiteSpace(query.Search) && query.Status is null && query.CategoryId is null && query.Priority is null;
            await offlineCopy.SaveListAsync(user.Id, result.Value.Items, replaceAll: isFull, cancellationToken);
            await readCache.SetAsync(user.Id, ClientCacheKeys.List(query), result.Value.Items, options.ReadCacheTtl, cancellationToken);
        }

        return result;
    }

    public async Task<ApiResult<RequestDetailView>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var result = await api.GetAsync(id, cancellationToken);
        availability.ReportReachable(!result.IsConnectionFailure);
        if (result.IsSuccess && result.Value is not null && await session.GetCurrentUserAsync() is { } user)
        {
            await offlineCopy.SaveDetailAsync(user.Id, result.Value.Detail, cancellationToken);
            await readCache.SetAsync(user.Id, ClientCacheKeys.Detail(id), result.Value.Detail, options.ReadCacheTtl, cancellationToken);
        }

        return result;
    }
}

/// <summary>
/// Strategy 2: read from the device (SQLite) only, for the CURRENT user. A fresh entry is a "Local Cache" read; an expired entry, or the
/// offline copy of a request list, is returned marked stale with its retrieval time. Nothing saved yet gives an empty list with a notice.
/// </summary>
public sealed class LocalSqliteRequestStrategy(IRequestCache offlineCopy, IClientReadCache readCache, ISessionProvider session) : IRequestReadStrategy
{
    public DataSource Source => DataSource.OfflineStale;

    public async Task<ApiResult<RequestListView>> SearchAsync(RequestQuery query, CancellationToken cancellationToken = default)
    {
        var user = await session.GetCurrentUserAsync();
        if (user is null)
        {
            return new ApiResult<RequestListView>(401, "Sign in to see your requests.", null);
        }

        var keyed = await readCache.GetAsync<List<RequestSummaryDto>>(user.Id, ClientCacheKeys.List(query), cancellationToken);
        if (keyed is { State: CacheState.Fresh, Value: { } fresh })
        {
            return new ApiResult<RequestListView>(200, "Local cache", new RequestListView(fresh, false, keyed.RetrievedAtUtc, DataSource.LocalCache, false));
        }

        var copy = await offlineCopy.SearchAsync(user.Id, query, cancellationToken);
        return copy is null
            ? new ApiResult<RequestListView>(200, "Nothing saved", new RequestListView(
                [], true, null, DataSource.OfflineStale, true, "You are offline and nothing has been saved on this device yet. Connect once to load your requests."))
            : new ApiResult<RequestListView>(200, "Offline copy", new RequestListView(copy.Value.Items, true, copy.Value.LastSyncedUtc, DataSource.OfflineStale, true));
    }

    public async Task<ApiResult<RequestDetailView>> GetAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var user = await session.GetCurrentUserAsync();
        if (user is null)
        {
            return new ApiResult<RequestDetailView>(401, "Sign in to see this request.", null);
        }

        var keyed = await readCache.GetAsync<RequestDetailDto>(user.Id, ClientCacheKeys.Detail(id), cancellationToken);
        if (keyed is { State: CacheState.Fresh, Value: { } fresh })
        {
            return new ApiResult<RequestDetailView>(200, "Local cache", new RequestDetailView(fresh, false, keyed.RetrievedAtUtc, DataSource.LocalCache, false));
        }

        var copy = await offlineCopy.GetDetailAsync(user.Id, id, cancellationToken);
        return copy is null
            ? new ApiResult<RequestDetailView>(0, "You are offline and this request was not saved on this device.", null)
            : new ApiResult<RequestDetailView>(200, "Offline copy", new RequestDetailView(copy.Value.Detail, true, copy.Value.SyncedUtc, DataSource.OfflineStale, true));
    }
}

/// <summary>Remembers whether the API answered recently: after a failure the API is "not available" for a short cool-down, then tried again.</summary>
public sealed class ApiAvailability(TimeProvider clock) : IApiAvailability
{
    public static readonly TimeSpan CoolDown = TimeSpan.FromSeconds(20);

    private DateTimeOffset? _unreachableSince;

    public bool IsLikelyAvailable => _unreachableSince is not { } since || clock.GetUtcNow() - since >= CoolDown;

    public void ReportReachable(bool reachable) => _unreachableSince = reachable ? null : clock.GetUtcNow();
}

/// <summary>
/// Chooses the strategy: Remote when the device has a network and the API is likely available, otherwise Local. A Refresh (ForceRefresh) always
/// tries the API once more. No Razor page contains this logic.
/// </summary>
public sealed class DefaultRequestStrategySelector(
    IConnectivityService connectivity,
    IApiAvailability availability,
    RemoteApiRequestStrategy remote,
    LocalSqliteRequestStrategy local) : IRequestStrategySelector
{
    public Task<IRequestReadStrategy> SelectAsync(ReadOptions options, CancellationToken cancellationToken = default)
    {
        var useRemote = connectivity.HasNetworkAccess && (options.ForceRefresh || availability.IsLikelyAvailable);
        return Task.FromResult<IRequestReadStrategy>(useRemote ? remote : local);
    }

    public void ReportRemoteOutcome(bool reachable) => availability.ReportReachable(reachable);
}

/// <summary>
/// The reader the screens inject (<see cref="IRequestReader"/>). Order: a FRESH cache entry answers a repeated read without the network;
/// otherwise the selected strategy runs; a timeout or unreachable API falls back to the device copy, clearly labelled stale. A refusal
/// (401, 403, 404) is never replaced by old data: it follows the normal login / access-denied flow.
/// </summary>
public sealed class StrategyRequestReader(
    IRequestStrategySelector selector,
    IClientReadCache readCache,
    LocalSqliteRequestStrategy local,
    ISessionProvider session) : IRequestReader
{
    public async Task<ApiResult<RequestListView>> SearchAsync(RequestQuery query, CancellationToken cancellationToken = default, ReadOptions? options = null)
    {
        options ??= new ReadOptions();
        if (await session.GetCurrentUserAsync() is not { } user)
        {
            return new ApiResult<RequestListView>(401, "Sign in to see your requests.", null);
        }

        if (!options.ForceRefresh
            && await readCache.GetAsync<List<RequestSummaryDto>>(user.Id, ClientCacheKeys.List(query), cancellationToken) is { State: CacheState.Fresh, Value: { } fresh } hit)
        {
            return new ApiResult<RequestListView>(200, "Local cache", new RequestListView(fresh, false, hit.RetrievedAtUtc, DataSource.LocalCache, false));
        }

        var strategy = await selector.SelectAsync(options, cancellationToken);
        var result = await strategy.SearchAsync(query, cancellationToken);
        if (strategy.Source == DataSource.Remote && result.IsConnectionFailure)
        {
            var fallback = await local.SearchAsync(query, cancellationToken);
            if (fallback is { IsSuccess: true, Value: { } view })
            {
                var notice = view.Items.Count == 0 ? view.Notice : $"The server did not respond ({result.Message.TrimEnd('.')}). Showing saved data.";
                return new ApiResult<RequestListView>(200, "Offline copy", view with { Notice = notice });
            }
        }

        return result;
    }

    public async Task<ApiResult<RequestDetailView>> GetAsync(Guid id, CancellationToken cancellationToken = default, ReadOptions? options = null)
    {
        options ??= new ReadOptions();
        if (await session.GetCurrentUserAsync() is not { } user)
        {
            return new ApiResult<RequestDetailView>(401, "Sign in to see this request.", null);
        }

        if (!options.ForceRefresh
            && await readCache.GetAsync<RequestDetailDto>(user.Id, ClientCacheKeys.Detail(id), cancellationToken) is { State: CacheState.Fresh, Value: { } fresh } hit)
        {
            return new ApiResult<RequestDetailView>(200, "Local cache", new RequestDetailView(fresh, false, hit.RetrievedAtUtc, DataSource.LocalCache, false));
        }

        var strategy = await selector.SelectAsync(options, cancellationToken);
        var result = await strategy.GetAsync(id, cancellationToken);
        if (strategy.Source == DataSource.Remote && result.IsConnectionFailure)
        {
            var fallback = await local.GetAsync(id, cancellationToken);
            if (fallback is { IsSuccess: true, Value: { } view })
            {
                return new ApiResult<RequestDetailView>(200, "Offline copy", view with { Notice = $"The server did not respond ({result.Message.TrimEnd('.')}). Showing saved data." });
            }
        }

        return result;
    }
}
