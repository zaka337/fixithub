using FixItHub.Application.Abstractions;

namespace FixItHub.Presentation.Client.Services;

/// <summary>The platform service: connectivity and device information through MAUI Essentials (Windows, Android, iOS, Mac Catalyst).</summary>
public sealed class MauiConnectivityService : IConnectivityService
{
    public bool HasNetworkAccess => Connectivity.Current.NetworkAccess == NetworkAccess.Internet;

    public string DescribeNetwork()
    {
        var profiles = string.Join(", ", Connectivity.Current.ConnectionProfiles);
        return $"{Connectivity.Current.NetworkAccess} ({(string.IsNullOrEmpty(profiles) ? "no profile" : profiles)})";
    }

    public string DescribePlatform() =>
        $"{DeviceInfo.Current.Platform} {DeviceInfo.Current.VersionString}, {DeviceInfo.Current.Manufacturer} {DeviceInfo.Current.Model}, {DeviceInfo.Current.Idiom}";
}

/// <summary>Opens a NATIVE MAUI page from the Blazor UI; the native page has a Back button that returns to the hybrid view.</summary>
public interface INativeNavigator
{
    Task OpenDiagnosticsAsync();
}

public sealed class NativeNavigator(IServiceProvider services) : INativeNavigator
{
    public Task OpenDiagnosticsAsync() => MainThread.InvokeOnMainThreadAsync(async () =>
    {
        var window = Microsoft.Maui.Controls.Application.Current?.Windows.FirstOrDefault();
        if (window?.Page?.Navigation is { } navigation)
        {
            await navigation.PushAsync((DiagnosticsPage)services.GetService(typeof(DiagnosticsPage))!);
        }
    });
}

/// <summary>
/// Shared state for the header: how many items wait in the offline queue and when the data was last synchronized. Screens call
/// <see cref="RefreshAsync"/> after they change the queue; the layout listens to <see cref="Changed"/>.
/// </summary>
public sealed class SyncStatusState(ISyncQueue queue)
{
    public event Action? Changed;

    public int Pending { get; private set; }

    public DateTime? LastSyncedUtc { get; private set; }

    public bool IsSyncing { get; private set; }

    public string? LastMessage { get; private set; }

    /// <summary>False when the last read had to fall back to the offline copy: the device has a network but the API did not answer.</summary>
    public bool ApiReachable { get; private set; } = true;

    public void ReportApiReachable(bool reachable)
    {
        if (ApiReachable == reachable) return;
        ApiReachable = reachable;
        Changed?.Invoke();
    }

    public async Task RefreshAsync()
    {
        try
        {
            Pending = await queue.CountPendingAsync();
            LastSyncedUtc = await queue.GetLastSyncedUtcAsync();
        }
        catch (Exception)
        {
            Pending = 0; // no signed-in user, or the local file is unavailable: nothing to show
        }

        Changed?.Invoke();
    }

    public async Task<SyncSummary> SyncNowAsync()
    {
        IsSyncing = true;
        Changed?.Invoke();
        try
        {
            var summary = await queue.SyncNowAsync();
            LastMessage = summary.Message;
            return summary;
        }
        finally
        {
            IsSyncing = false;
            await RefreshAsync();
        }
    }
}

/// <summary>Runs a search after a short pause and cancels the pending run when the user types again, so an older response never replaces a newer one.</summary>
public sealed class Debouncer : IDisposable
{
    private CancellationTokenSource? _cts;

    public async Task RunAsync(Func<CancellationToken, Task> action, int delayMilliseconds = 300)
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        try
        {
            await Task.Delay(delayMilliseconds, token);
            await action(token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // replaced by a newer keystroke
        }
    }

    public void Dispose() => _cts?.Dispose();
}
