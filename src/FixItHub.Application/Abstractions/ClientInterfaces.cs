using FixItHub.Application.Assistant;
using FixItHub.Application.Models;
using FixItHub.Domain.Enums;

namespace FixItHub.Application.Abstractions;

// The client-side abstractions. The MAUI app depends on these interfaces only; the HTTP and SQLite implementations are registered in
// MauiProgram.cs. They are small and focused (Interface Segregation): a screen that only READS requests depends on IRequestReader and
// cannot call assignment or deletion.

/// <summary>The outcome of one API call: the HTTP status (0 = the API could not be reached), a readable message, and the value if any.</summary>
public sealed record ApiResult<T>(int StatusCode, string Message, T? Value)
{
    public bool IsSuccess => StatusCode is >= 200 and < 300;

    public bool IsConnectionFailure => StatusCode == 0;
}

public sealed record ApiResult(int StatusCode, string Message)
{
    public bool IsSuccess => StatusCode is >= 200 and < 300;

    public bool IsConnectionFailure => StatusCode == 0;
}

/// <summary>Where a read came from. This is what the DataSourceBadge shows.</summary>
public enum DataSource
{
    /// <summary>Fresh from the API on this call.</summary>
    Remote = 0,

    /// <summary>The persistent client cache, still within its expiry period (fresh, no network call needed).</summary>
    LocalCache = 1,

    /// <summary>The persistent client cache, past its expiry or the API could not be reached: shown with its timestamp and a stale label.</summary>
    OfflineStale = 2,
}

/// <summary>Per-call read options. <see cref="ForceRefresh"/> (the Refresh action) bypasses the client read cache and retries the API.</summary>
public sealed record ReadOptions(bool ForceRefresh = false);

/// <summary>
/// Request summaries for the screen. The same contract whichever strategy produced it: the data source, the retrieval timestamp
/// (<see cref="LastSyncedUtc"/>) and the stale-state indicator. <see cref="Notice"/> explains a fallback (for example a timeout).
/// </summary>
public sealed record RequestListView(
    IReadOnlyList<RequestSummaryDto> Items, bool IsCached, DateTime? LastSyncedUtc, DataSource Source = DataSource.Remote, bool IsStale = false, string? Notice = null)
{
    public DateTime? RetrievedAtUtc => LastSyncedUtc;
}

public sealed record RequestDetailView(
    RequestDetailDto Detail, bool IsCached, DateTime? LastSyncedUtc, DataSource Source = DataSource.Remote, bool IsStale = false, string? Notice = null)
{
    public DateTime? RetrievedAtUtc => LastSyncedUtc;
}

/// <summary>Where the access and refresh tokens are kept between runs (MAUI SecureStorage on the device).</summary>
public interface ITokenStore
{
    event EventHandler? Changed;

    Task<string?> GetAccessTokenAsync();

    Task<string?> GetRefreshTokenAsync();

    Task SaveAsync(TokenResponse tokens);

    Task ClearAsync();
}

public interface IAuthApiClient
{
    Task<ApiResult> RegisterAsync(string email, string password, string? displayName, CancellationToken cancellationToken = default);

    /// <summary>Signs in and saves the tokens in the <see cref="ITokenStore"/>.</summary>
    Task<ApiResult> LoginAsync(string email, string password, CancellationToken cancellationToken = default);

    /// <summary>Revokes the refresh token on the server and clears both tokens on this device.</summary>
    Task<ApiResult> LogoutAsync(CancellationToken cancellationToken = default);

    Task<bool> HasStoredSessionAsync();
}

/// <summary>Categories and technicians (the Coordinator's catalog, and the lists other roles pick from).</summary>
public interface ICatalogApiClient
{
    Task<ApiResult<IReadOnlyList<CategoryDto>>> ListCategoriesAsync(bool activeOnly, CancellationToken cancellationToken = default);

    Task<ApiResult<CategoryDto>> CreateCategoryAsync(CategoryInput input, CancellationToken cancellationToken = default);

    Task<ApiResult<CategoryDto>> UpdateCategoryAsync(Guid id, CategoryInput input, CancellationToken cancellationToken = default);

    Task<ApiResult> DeleteCategoryAsync(Guid id, CancellationToken cancellationToken = default);

    Task<ApiResult<IReadOnlyList<TechnicianDto>>> SearchTechniciansAsync(
        string? name, Guid? categoryId, bool? isAvailable, CancellationToken cancellationToken = default);

    Task<ApiResult<TechnicianDto>> UpdateTechnicianAsync(Guid id, TechnicianUpdateInput input, CancellationToken cancellationToken = default);

    Task<ApiResult<IReadOnlyList<TechnicianOptionDto>>> ListEligibleTechniciansAsync(Guid categoryId, CancellationToken cancellationToken = default);
}

/// <summary>Reading requests. Implementations: the API, the offline copy, and a decorator that falls back from one to the other.</summary>
public interface IRequestReader
{
    Task<ApiResult<RequestListView>> SearchAsync(RequestQuery query, CancellationToken cancellationToken = default, ReadOptions? options = null);

    Task<ApiResult<RequestDetailView>> GetAsync(Guid id, CancellationToken cancellationToken = default, ReadOptions? options = null);
}

/// <summary>One way of reading requests (Strategy pattern): from the API, or from the device. Both return the same DTO contract.</summary>
public interface IRequestReadStrategy
{
    DataSource Source { get; }

    Task<ApiResult<RequestListView>> SearchAsync(RequestQuery query, CancellationToken cancellationToken = default);

    Task<ApiResult<RequestDetailView>> GetAsync(Guid id, CancellationToken cancellationToken = default);
}

/// <summary>Chooses the strategy for the next read: remote when the network and API are available, local when offline. Kept out of Razor pages.</summary>
public interface IRequestStrategySelector
{
    Task<IRequestReadStrategy> SelectAsync(ReadOptions options, CancellationToken cancellationToken = default);

    /// <summary>Called by the remote strategy so the next reads do not keep waiting for an API that just timed out.</summary>
    void ReportRemoteOutcome(bool reachable);
}

/// <summary>Changing requests (always online). Offline drafts and notes go through <see cref="ISyncQueue"/> instead.</summary>
public interface IRequestWorkflow
{
    Task<ApiResult<RequestDetailDto>> CreateAsync(RequestInput input, CancellationToken cancellationToken = default);

    Task<ApiResult> EditAsync(Guid id, RequestInput input, CancellationToken cancellationToken = default);

    Task<ApiResult> CancelAsync(Guid id, CancellationToken cancellationToken = default);

    Task<ApiResult> AssignAsync(Guid id, Guid technicianId, CancellationToken cancellationToken = default);

    Task<ApiResult> StartAsync(Guid id, CancellationToken cancellationToken = default);

    Task<ApiResult> AddWorkUpdateAsync(Guid id, WorkUpdateInput input, CancellationToken cancellationToken = default);

    Task<ApiResult> CompleteAsync(Guid id, CompleteInput input, CancellationToken cancellationToken = default);
}

public interface IReportApiClient
{
    Task<ApiResult<DashboardDto>> GetDashboardAsync(CancellationToken cancellationToken = default);

    Task<ApiResult<ReportDto>> GetReportAsync(CancellationToken cancellationToken = default);
}

public enum SyncStatus
{
    Pending = 0,
    Synced = 1,
    Failed = 2,
    Conflict = 3,
}

/// <summary>One item of the user's offline queue, as shown on the Sync page.</summary>
public sealed record SyncItemDto(
    Guid OperationId,
    string OperationType,
    string Summary,
    DateTime CreatedAtUtc,
    int RetryCount,
    SyncStatus Status,
    string? LastError);

public sealed record SyncSummary(int Attempted, int Synced, int Conflicts, int Failed, int StillPending, string Message);

/// <summary>The durable offline queue of the CURRENT user. It never shows or uploads another user's items.</summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "ISyncQueue is the interface name required by the assignment.")]
public interface ISyncQueue
{
    Task<Guid> EnqueueRequestDraftAsync(RequestInput draft, CancellationToken cancellationToken = default);

    Task<Guid> EnqueueWorkNoteAsync(Guid requestId, string note, int minutesSpent, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<SyncItemDto>> GetItemsAsync(CancellationToken cancellationToken = default);

    Task<int> CountPendingAsync(CancellationToken cancellationToken = default);

    Task<DateTime?> GetLastSyncedUtcAsync(CancellationToken cancellationToken = default);

    /// <summary>Sends the current user's pending (and retryable failed) items, one by one, when the API is reachable and the session is valid.</summary>
    Task<SyncSummary> SyncNowAsync(CancellationToken cancellationToken = default);

    Task DiscardAsync(Guid operationId, CancellationToken cancellationToken = default);
}

/// <summary>Sends one offline operation to the API (POST /api/sync/operations).</summary>
public interface ISyncGateway
{
    Task<ApiResult<SyncOperationResult>> SendAsync(SyncOperationRequest operation, CancellationToken cancellationToken = default);
}

/// <summary>The offline copy of request data on the device, partitioned by user id: one user can never read another user's rows.</summary>
public interface IRequestCache
{
    /// <summary>Stores request summaries. A full (unfiltered) list REPLACES the user's cached summaries; a filtered list is merged in.</summary>
    Task SaveListAsync(string userId, IReadOnlyList<RequestSummaryDto> items, bool replaceAll, CancellationToken cancellationToken = default);

    Task SaveDetailAsync(string userId, RequestDetailDto detail, CancellationToken cancellationToken = default);

    /// <summary>The cached summaries of this user that match the query (search and filters are applied locally), or null if nothing was ever cached.</summary>
    Task<(IReadOnlyList<RequestSummaryDto> Items, DateTime LastSyncedUtc)?> SearchAsync(string userId, RequestQuery query, CancellationToken cancellationToken = default);

    Task<(RequestDetailDto Detail, DateTime SyncedUtc)?> GetDetailAsync(string userId, Guid id, CancellationToken cancellationToken = default);

    Task<DateTime?> GetLastSyncedUtcAsync(string userId, CancellationToken cancellationToken = default);

    Task SaveCategoriesAsync(string userId, IReadOnlyList<CategoryDto> categories, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<CategoryDto>?> GetCategoriesAsync(string userId, CancellationToken cancellationToken = default);
}

public enum CacheState
{
    Miss = 0,
    Fresh = 1,
    Expired = 2,
}

public sealed record CacheLookup<T>(CacheState State, T? Value, DateTime? RetrievedAtUtc, DateTime? ExpiresAtUtc);

/// <summary>
/// The persistent client read cache (SQLite): OwnerUserId + cache key + RetrievedAtUtc + ExpiresAtUtc. Entries expire; an expired entry is
/// refreshed while online and may still be shown (labelled stale) offline. Unsynchronized drafts live in the SEPARATE sync queue and are never
/// touched by expiry, invalidation or logout.
/// </summary>
public interface IClientReadCache
{
    Task<CacheLookup<T>> GetAsync<T>(string ownerUserId, string key, CancellationToken cancellationToken = default);

    Task SetAsync<T>(string ownerUserId, string key, T value, TimeSpan timeToLive, CancellationToken cancellationToken = default);

    /// <summary>Removes the entries of this user whose key starts with the prefix (for example "list:" or "detail:{id}").</summary>
    Task InvalidateAsync(string ownerUserId, string keyPrefix, CancellationToken cancellationToken = default);

    /// <summary>Removes every read-cache entry of the user AND the offline copy of their requests (logout). The sync queue is left alone.</summary>
    Task ClearUserAsync(string ownerUserId, CancellationToken cancellationToken = default);
}

public static class ClientCacheKeys
{
    public const string ListPrefix = "list:";

    public static string List(RequestQuery q) => $"{ListPrefix}{q.Search?.Trim().ToLowerInvariant()}|{q.Status}|{q.CategoryId}|{q.Priority}";

    public static string Detail(Guid id) => $"detail:{id}";
}

/// <summary>Remembers whether the API answered recently. Written by the remote strategy, read by the selector.</summary>
public interface IApiAvailability
{
    bool IsLikelyAvailable { get; }

    void ReportReachable(bool reachable);
}

/// <summary>A switch for demonstrations and tests: "work offline" without touching the device network.</summary>
public interface IOfflineSwitch
{
    bool ForceOffline { get; set; }
}

public enum OperationOutcome
{
    Success,
    Failure,
    Exception,
    Cancelled,
}

/// <summary>One line of the operation log written by the logging decorator.</summary>
public sealed record OperationLogEntry(
    DateTime TimestampUtc, string Operation, string Source, OperationOutcome Outcome, long ElapsedMilliseconds, string? Detail);

public interface IOperationLog
{
    void Add(OperationLogEntry entry);

    IReadOnlyList<OperationLogEntry> Entries { get; }

    event Action? Changed;
}

/// <summary>Who is signed in on this device, read from the stored access token (no network needed).</summary>
public interface ISessionProvider
{
    Task<CurrentUserDto?> GetCurrentUserAsync();
}

/// <summary>A platform service (implemented per platform in the MAUI project): connectivity and device information.</summary>
public interface IConnectivityService
{
    /// <summary>True when the device reports network access. The API can still be unreachable.</summary>
    bool HasNetworkAccess { get; }

    string DescribeNetwork();

    string DescribePlatform();
}

/// <summary>The FixItHub Assistant API (the server holds the provider key; the app only sends questions to its own API).</summary>
public interface IAssistantApiClient
{
    Task<ApiResult<IReadOnlyList<ConversationDto>>> ListConversationsAsync(CancellationToken cancellationToken = default);

    Task<ApiResult<ConversationDto>> CreateConversationAsync(CancellationToken cancellationToken = default);

    Task<ApiResult<ConversationDetailDto>> GetConversationAsync(Guid id, CancellationToken cancellationToken = default);

    Task<ApiResult> DeleteConversationAsync(Guid id, CancellationToken cancellationToken = default);

    Task<ApiResult<AskResultDto>> AskAsync(Guid conversationId, AskInput input, CancellationToken cancellationToken = default);

    Task<ApiResult<SourceDetailDto>> OpenSourceAsync(string sourceId, CancellationToken cancellationToken = default);
}
