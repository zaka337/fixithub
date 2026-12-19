using System.Diagnostics;
using FixItHub.Application.Abstractions;
using FixItHub.Application.Models;

namespace FixItHub.Infrastructure.Client.Decorators;

/// <summary>An in-memory ring buffer of the latest operation log entries (shown on the Activity page).</summary>
public sealed class OperationLog : IOperationLog
{
    private const int Capacity = 200;
    private readonly Lock _gate = new();
    private readonly List<OperationLogEntry> _entries = [];

    public event Action? Changed;

    public IReadOnlyList<OperationLogEntry> Entries
    {
        get { lock (_gate) { return [.. _entries]; } }
    }

    public void Add(OperationLogEntry entry)
    {
        lock (_gate)
        {
            _entries.Add(entry);
            if (_entries.Count > Capacity)
            {
                _entries.RemoveAt(0);
            }
        }

        Changed?.Invoke();
    }
}

/// <summary>
/// Decorator pattern: wraps any <see cref="IRequestReader"/> and records the operation, the selected source, the outcome and the elapsed time for
/// successes AND failures. It returns exactly what the inner reader returned, lets exceptions through unchanged and never swallows a cancellation.
/// </summary>
public sealed class LoggingRequestReader(IRequestReader inner, IOperationLog log, TimeProvider clock) : IRequestReader
{
    public Task<ApiResult<RequestListView>> SearchAsync(RequestQuery query, CancellationToken cancellationToken = default, ReadOptions? options = null) =>
        RunAsync("SearchRequests", () => inner.SearchAsync(query, cancellationToken, options), r => r.Value?.Source);

    public Task<ApiResult<RequestDetailView>> GetAsync(Guid id, CancellationToken cancellationToken = default, ReadOptions? options = null) =>
        RunAsync($"GetRequest {id.ToString()[..8]}", () => inner.GetAsync(id, cancellationToken, options), r => r.Value?.Source);

    private async Task<ApiResult<T>> RunAsync<T>(string operation, Func<Task<ApiResult<T>>> call, Func<ApiResult<T>, DataSource?> sourceOf)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var result = await call();
            Write(operation, sourceOf(result)?.ToString() ?? "-", result.IsSuccess ? OperationOutcome.Success : OperationOutcome.Failure, started,
                result.IsSuccess ? null : $"{result.StatusCode}: {result.Message}");
            return result;
        }
        catch (OperationCanceledException)
        {
            Write(operation, "-", OperationOutcome.Cancelled, started, "cancelled");
            throw;
        }
        catch (Exception ex)
        {
            Write(operation, "-", OperationOutcome.Exception, started, ex.GetType().Name + ": " + ex.Message);
            throw;
        }
    }

    private void Write(string operation, string source, OperationOutcome outcome, long started, string? detail) =>
        log.Add(new OperationLogEntry(clock.GetUtcNow().UtcDateTime, operation, source, outcome, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds, detail));
}

/// <summary>
/// Decorator: after every SUCCESSFUL change, the cached lists and the details of that request are dropped for the signed-in user, so the
/// next read asks the API. A failed call changes nothing and so invalidates nothing.
/// </summary>
public sealed class InvalidatingRequestWorkflow(IRequestWorkflow inner, IClientReadCache cache, ISessionProvider session) : IRequestWorkflow
{
    public async Task<ApiResult<RequestDetailDto>> CreateAsync(RequestInput input, CancellationToken cancellationToken = default)
    {
        var result = await inner.CreateAsync(input, cancellationToken);
        await InvalidateAsync(result.IsSuccess, result.Value?.Id);
        return result;
    }

    public async Task<ApiResult> EditAsync(Guid id, RequestInput input, CancellationToken cancellationToken = default) =>
        await After(await inner.EditAsync(id, input, cancellationToken), id);

    public async Task<ApiResult> CancelAsync(Guid id, CancellationToken cancellationToken = default) =>
        await After(await inner.CancelAsync(id, cancellationToken), id);

    public async Task<ApiResult> AssignAsync(Guid id, Guid technicianId, CancellationToken cancellationToken = default) =>
        await After(await inner.AssignAsync(id, technicianId, cancellationToken), id);

    public async Task<ApiResult> StartAsync(Guid id, CancellationToken cancellationToken = default) =>
        await After(await inner.StartAsync(id, cancellationToken), id);

    public async Task<ApiResult> AddWorkUpdateAsync(Guid id, WorkUpdateInput input, CancellationToken cancellationToken = default) =>
        await After(await inner.AddWorkUpdateAsync(id, input, cancellationToken), id);

    public async Task<ApiResult> CompleteAsync(Guid id, CompleteInput input, CancellationToken cancellationToken = default) =>
        await After(await inner.CompleteAsync(id, input, cancellationToken), id);

    private async Task<ApiResult> After(ApiResult result, Guid id)
    {
        await InvalidateAsync(result.IsSuccess, id);
        return result;
    }

    private async Task InvalidateAsync(bool succeeded, Guid? id)
    {
        if (!succeeded || await session.GetCurrentUserAsync() is not { } user)
        {
            return;
        }

        await cache.InvalidateAsync(user.Id, ClientCacheKeys.ListPrefix);
        if (id is { } requestId)
        {
            await cache.InvalidateAsync(user.Id, ClientCacheKeys.Detail(requestId));
        }
    }
}

/// <summary>Decorator: on logout the user's READ data (cached lists, details, the offline copy) is cleared. The sync queue is kept for its owner.</summary>
public sealed class ReadDataClearingAuthClient(IAuthApiClient inner, IClientReadCache cache, ISessionProvider session) : IAuthApiClient
{
    public Task<ApiResult> RegisterAsync(string email, string password, string? displayName, CancellationToken cancellationToken = default) =>
        inner.RegisterAsync(email, password, displayName, cancellationToken);

    public Task<ApiResult> LoginAsync(string email, string password, CancellationToken cancellationToken = default) =>
        inner.LoginAsync(email, password, cancellationToken);

    public async Task<ApiResult> LogoutAsync(CancellationToken cancellationToken = default)
    {
        var user = await session.GetCurrentUserAsync(); // read BEFORE the tokens are cleared
        var result = await inner.LogoutAsync(cancellationToken);
        if (user is not null)
        {
            await cache.ClearUserAsync(user.Id, cancellationToken);
        }

        return result;
    }

    public Task<bool> HasStoredSessionAsync() => inner.HasStoredSessionAsync();
}

/// <summary>A switch that makes the app behave as offline (for the demonstration and for tests) without touching the device network.</summary>
public sealed class OfflineSwitch : IOfflineSwitch
{
    public bool ForceOffline { get; set; }
}

/// <summary>Wraps the platform connectivity service so the switch can force "offline".</summary>
public sealed class SwitchableConnectivityService(IConnectivityService inner, IOfflineSwitch offline) : IConnectivityService
{
    public bool HasNetworkAccess => !offline.ForceOffline && inner.HasNetworkAccess;

    public string DescribeNetwork() => offline.ForceOffline ? "Offline (forced by the demo switch)" : inner.DescribeNetwork();

    public string DescribePlatform() => inner.DescribePlatform();
}
