using System.Text.Json;
using FixItHub.Application.Abstractions;
using FixItHub.Application.Common;
using FixItHub.Application.Models;
using Microsoft.EntityFrameworkCore;

namespace FixItHub.Infrastructure.Client.Local;

/// <summary>Who is signed in on this device, read from the stored access token. No network call: it also works while offline.</summary>
public sealed class TokenSessionProvider(ITokenStore tokens) : ISessionProvider
{
    public async Task<CurrentUserDto?> GetCurrentUserAsync()
    {
        var principal = JwtPrincipalFactory.FromAccessToken(await tokens.GetAccessTokenAsync());
        if (principal.Identity?.IsAuthenticated != true)
        {
            return null;
        }

        return new CurrentUserDto(
            principal.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value ?? string.Empty,
            principal.FindFirst(System.Security.Claims.ClaimTypes.Email)?.Value ?? string.Empty,
            principal.FindFirst(System.Security.Claims.ClaimTypes.Name)?.Value ?? string.Empty,
            principal.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value ?? string.Empty);
    }
}

/// <summary>The offline copy of request data in SQLite. EVERY query is filtered by the owner's user id: users never see each other's rows.</summary>
public sealed class SqliteRequestCache(LocalDatabase database, TimeProvider clock) : IRequestCache
{
    public async Task SaveListAsync(string userId, IReadOnlyList<RequestSummaryDto> items, bool replaceAll, CancellationToken cancellationToken = default)
    {
        await using var db = await database.OpenAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;

        if (replaceAll)
        {
            // A complete list tells us exactly which requests the user can see now: drop the ones that are gone.
            var keep = items.Select(i => i.Id).ToList();
            db.Requests.RemoveRange(await db.Requests.Where(r => r.OwnerUserId == userId && !keep.Contains(r.RequestId)).ToListAsync(cancellationToken));
        }

        var existing = await db.Requests.Where(r => r.OwnerUserId == userId).ToDictionaryAsync(r => r.RequestId, cancellationToken);
        foreach (var item in items)
        {
            var json = JsonSerializer.Serialize(item, ApiJson.Options);
            if (existing.TryGetValue(item.Id, out var row))
            {
                row.SummaryJson = json;
                row.SyncedUtc = now;
            }
            else
            {
                db.Requests.Add(new CachedRequest { OwnerUserId = userId, RequestId = item.Id, SummaryJson = json, SyncedUtc = now });
            }
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task SaveDetailAsync(string userId, RequestDetailDto detail, CancellationToken cancellationToken = default)
    {
        await using var db = await database.OpenAsync(cancellationToken);
        var row = await db.Requests.FirstOrDefaultAsync(r => r.OwnerUserId == userId && r.RequestId == detail.Id, cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var summary = new RequestSummaryDto(
            detail.Id, detail.Title, detail.Location, detail.CategoryId, detail.CategoryName, detail.Priority, detail.Status,
            detail.ResidentName, detail.TechnicianId, detail.TechnicianName, detail.CreatedAtUtc);

        if (row is null)
        {
            db.Requests.Add(new CachedRequest
            {
                OwnerUserId = userId, RequestId = detail.Id, SyncedUtc = now,
                SummaryJson = JsonSerializer.Serialize(summary, ApiJson.Options),
                DetailJson = JsonSerializer.Serialize(detail, ApiJson.Options),
            });
        }
        else
        {
            row.SummaryJson = JsonSerializer.Serialize(summary, ApiJson.Options);
            row.DetailJson = JsonSerializer.Serialize(detail, ApiJson.Options);
            row.SyncedUtc = now;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<(IReadOnlyList<RequestSummaryDto> Items, DateTime LastSyncedUtc)?> SearchAsync(
        string userId, RequestQuery query, CancellationToken cancellationToken = default)
    {
        await using var db = await database.OpenAsync(cancellationToken);
        var rows = await db.Requests.AsNoTracking().Where(r => r.OwnerUserId == userId).ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            return null;
        }

        // Search and filters are applied locally, with the same meaning as on the server.
        var items = rows.Select(r => JsonSerializer.Deserialize<RequestSummaryDto>(r.SummaryJson, ApiJson.Options)!)
            .Where(i => string.IsNullOrWhiteSpace(query.Search)
                        || i.Title.Contains(query.Search.Trim(), StringComparison.OrdinalIgnoreCase)
                        || i.Location.Contains(query.Search.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(i => query.Status is null || i.Status == query.Status)
            .Where(i => query.CategoryId is null || i.CategoryId == query.CategoryId)
            .Where(i => query.Priority is null || i.Priority == query.Priority)
            .OrderByDescending(i => i.CreatedAtUtc)
            .ToList();

        return (items, rows.Max(r => r.SyncedUtc));
    }

    public async Task<(RequestDetailDto Detail, DateTime SyncedUtc)?> GetDetailAsync(string userId, Guid id, CancellationToken cancellationToken = default)
    {
        await using var db = await database.OpenAsync(cancellationToken);
        var row = await db.Requests.AsNoTracking().FirstOrDefaultAsync(r => r.OwnerUserId == userId && r.RequestId == id, cancellationToken);
        return row?.DetailJson is null
            ? null
            : (JsonSerializer.Deserialize<RequestDetailDto>(row.DetailJson, ApiJson.Options)!, row.SyncedUtc);
    }

    public async Task<DateTime?> GetLastSyncedUtcAsync(string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await database.OpenAsync(cancellationToken);
        return await db.Requests.AsNoTracking().Where(r => r.OwnerUserId == userId).MaxAsync(r => (DateTime?)r.SyncedUtc, cancellationToken);
    }

    public async Task SaveCategoriesAsync(string userId, IReadOnlyList<CategoryDto> categories, CancellationToken cancellationToken = default)
    {
        await using var db = await database.OpenAsync(cancellationToken);
        var row = await db.Categories.FirstOrDefaultAsync(c => c.OwnerUserId == userId, cancellationToken);
        var json = JsonSerializer.Serialize(categories, ApiJson.Options);
        if (row is null)
        {
            db.Categories.Add(new CachedCategories { OwnerUserId = userId, Json = json, SyncedUtc = clock.GetUtcNow().UtcDateTime });
        }
        else
        {
            row.Json = json;
            row.SyncedUtc = clock.GetUtcNow().UtcDateTime;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<CategoryDto>?> GetCategoriesAsync(string userId, CancellationToken cancellationToken = default)
    {
        await using var db = await database.OpenAsync(cancellationToken);
        var row = await db.Categories.AsNoTracking().FirstOrDefaultAsync(c => c.OwnerUserId == userId, cancellationToken);
        return row is null ? null : JsonSerializer.Deserialize<List<CategoryDto>>(row.Json, ApiJson.Options);
    }
}

/// <summary>Remembers the active categories per user so a resident can still write a draft offline. Everything else passes straight through.</summary>
public sealed class CachedCatalogApiClient(ICatalogApiClient inner, IRequestCache cache, ISessionProvider session) : ICatalogApiClient
{
    public async Task<ApiResult<IReadOnlyList<CategoryDto>>> ListCategoriesAsync(bool activeOnly, CancellationToken cancellationToken = default)
    {
        var result = await inner.ListCategoriesAsync(activeOnly, cancellationToken);
        var user = await session.GetCurrentUserAsync();
        if (user is null)
        {
            return result;
        }

        if (result.IsSuccess && result.Value is not null)
        {
            if (activeOnly)
            {
                await cache.SaveCategoriesAsync(user.Id, result.Value, cancellationToken);
            }

            return result;
        }

        if (result.IsConnectionFailure && activeOnly && await cache.GetCategoriesAsync(user.Id, cancellationToken) is { } saved)
        {
            return new ApiResult<IReadOnlyList<CategoryDto>>(200, "Cached data", saved);
        }

        return result;
    }

    public Task<ApiResult<CategoryDto>> CreateCategoryAsync(CategoryInput input, CancellationToken cancellationToken = default) => inner.CreateCategoryAsync(input, cancellationToken);

    public Task<ApiResult<CategoryDto>> UpdateCategoryAsync(Guid id, CategoryInput input, CancellationToken cancellationToken = default) => inner.UpdateCategoryAsync(id, input, cancellationToken);

    public Task<ApiResult> DeleteCategoryAsync(Guid id, CancellationToken cancellationToken = default) => inner.DeleteCategoryAsync(id, cancellationToken);

    public Task<ApiResult<IReadOnlyList<TechnicianDto>>> SearchTechniciansAsync(string? name, Guid? categoryId, bool? isAvailable, CancellationToken cancellationToken = default) =>
        inner.SearchTechniciansAsync(name, categoryId, isAvailable, cancellationToken);

    public Task<ApiResult<TechnicianDto>> UpdateTechnicianAsync(Guid id, TechnicianUpdateInput input, CancellationToken cancellationToken = default) =>
        inner.UpdateTechnicianAsync(id, input, cancellationToken);

    public Task<ApiResult<IReadOnlyList<TechnicianOptionDto>>> ListEligibleTechniciansAsync(Guid categoryId, CancellationToken cancellationToken = default) =>
        inner.ListEligibleTechniciansAsync(categoryId, cancellationToken);
}

/// <summary>
/// The durable offline queue. Every item belongs to ONE user and every query is filtered by the current user, so another account that signs
/// in on the same device neither sees nor uploads these items. There is no background service: items are sent only when the user presses
/// Sync Now.
/// </summary>
public sealed class OfflineSyncService(LocalDatabase database, ISessionProvider session, ISyncGateway gateway, IRequestCache cache, TimeProvider clock, IClientReadCache? readCache = null) : ISyncQueue
{
    public Task<Guid> EnqueueRequestDraftAsync(RequestInput draft, CancellationToken cancellationToken = default) =>
        EnqueueAsync(SyncOperationTypes.CreateRequest, JsonSerializer.Serialize(draft, ApiJson.Options), cancellationToken);

    public Task<Guid> EnqueueWorkNoteAsync(Guid requestId, string note, int minutesSpent, CancellationToken cancellationToken = default) =>
        EnqueueAsync(SyncOperationTypes.AddWorkNote, JsonSerializer.Serialize(new AddWorkNotePayload(requestId, note, minutesSpent), ApiJson.Options), cancellationToken);

    public async Task<IReadOnlyList<SyncItemDto>> GetItemsAsync(CancellationToken cancellationToken = default)
    {
        if (await session.GetCurrentUserAsync() is not { } user)
        {
            return [];
        }

        await using var db = await database.OpenAsync(cancellationToken);
        var items = await db.SyncQueue.AsNoTracking().Where(i => i.OwnerUserId == user.Id).OrderBy(i => i.CreatedAtUtc).ToListAsync(cancellationToken);
        return [.. items.Select(i => new SyncItemDto(i.OperationId, i.OperationType, Summarise(i), i.CreatedAtUtc, i.RetryCount, i.SyncStatus, i.LastError))];
    }

    public async Task<int> CountPendingAsync(CancellationToken cancellationToken = default)
    {
        if (await session.GetCurrentUserAsync() is not { } user)
        {
            return 0;
        }

        await using var db = await database.OpenAsync(cancellationToken);
        return await db.SyncQueue.CountAsync(i => i.OwnerUserId == user.Id && (i.SyncStatus == SyncStatus.Pending || i.SyncStatus == SyncStatus.Failed), cancellationToken);
    }

    public async Task<DateTime?> GetLastSyncedUtcAsync(CancellationToken cancellationToken = default)
    {
        if (await session.GetCurrentUserAsync() is not { } user)
        {
            return null;
        }

        await using var db = await database.OpenAsync(cancellationToken);
        var queue = await db.SyncQueue.AsNoTracking().Where(i => i.OwnerUserId == user.Id).MaxAsync(i => i.SyncedAtUtc, cancellationToken);
        var cached = await cache.GetLastSyncedUtcAsync(user.Id, cancellationToken);
        return queue is null ? cached : cached is null ? queue : queue > cached ? queue : cached;
    }

    public async Task<SyncSummary> SyncNowAsync(CancellationToken cancellationToken = default)
    {
        if (await session.GetCurrentUserAsync() is not { } user)
        {
            return new SyncSummary(0, 0, 0, 0, 0, "Sign in to synchronize.");
        }

        await using var db = await database.OpenAsync(cancellationToken);

        // Only THIS user's items that still need sending (Pending, or Failed and allowed to retry). Synced and Conflict items are left alone.
        var due = await db.SyncQueue
            .Where(i => i.OwnerUserId == user.Id && (i.SyncStatus == SyncStatus.Pending || i.SyncStatus == SyncStatus.Failed))
            .OrderBy(i => i.CreatedAtUtc)
            .ToListAsync(cancellationToken);

        int attempted = 0, synced = 0, conflicts = 0, failed = 0;
        string? stopped = null;

        foreach (var item in due)
        {
            attempted++;
            var answer = await gateway.SendAsync(new SyncOperationRequest(item.OperationId, item.OperationType, item.Payload, item.CreatedAtUtc), cancellationToken);

            if (answer.IsConnectionFailure || answer.StatusCode >= 500)
            {
                item.RetryCount++;
                item.LastError = "The API could not be reached. The item stays pending and will be retried.";
                stopped = "The API is not reachable. Your changes are still saved on this device.";
                await db.SaveChangesAsync(cancellationToken);
                break;
            }

            if (answer.StatusCode == 401)
            {
                stopped = "Your session is not valid. Sign in again, then press Sync Now.";
                break;
            }

            var result = answer.Value;
            if (result is null || !answer.IsSuccess)
            {
                item.SyncStatus = SyncStatus.Failed;
                item.RetryCount++;
                item.LastError = answer.Message;
                failed++;
            }
            else if (result.IsSuccess)
            {
                // Removed/marked ONLY now, after the server acknowledged it.
                item.SyncStatus = SyncStatus.Synced;
                item.SyncedAtUtc = clock.GetUtcNow().UtcDateTime;
                item.LastError = null;
                synced++;
            }
            else if (result.IsConflict)
            {
                item.SyncStatus = SyncStatus.Conflict; // the local text is preserved in Payload for review
                item.LastError = result.Message;
                conflicts++;
            }
            else
            {
                item.SyncStatus = SyncStatus.Failed;
                item.RetryCount++;
                item.LastError = result.Message;
                failed++;
            }

            await db.SaveChangesAsync(cancellationToken);
        }

        if (synced > 0 && readCache is not null)
        {
            // New requests and notes changed what the server would answer: drop the user's cached lists and details (never the queue).
            await readCache.InvalidateAsync(user.Id, string.Empty, cancellationToken);
        }

        var remaining = await db.SyncQueue.CountAsync(i => i.OwnerUserId == user.Id && (i.SyncStatus == SyncStatus.Pending || i.SyncStatus == SyncStatus.Failed), cancellationToken);
        var message = stopped ?? (attempted == 0
            ? "Nothing to synchronize."
            : $"{synced} synchronized, {conflicts} conflict(s), {failed} failed.");
        return new SyncSummary(attempted, synced, conflicts, failed, remaining, message);
    }

    public async Task DiscardAsync(Guid operationId, CancellationToken cancellationToken = default)
    {
        if (await session.GetCurrentUserAsync() is not { } user)
        {
            return;
        }

        await using var db = await database.OpenAsync(cancellationToken);
        var item = await db.SyncQueue.FirstOrDefaultAsync(i => i.OperationId == operationId && i.OwnerUserId == user.Id, cancellationToken);
        if (item is not null)
        {
            db.SyncQueue.Remove(item);
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task<Guid> EnqueueAsync(string type, string payload, CancellationToken cancellationToken)
    {
        var user = await session.GetCurrentUserAsync()
            ?? throw new InvalidOperationException("Sign in once while online before saving work offline.");

        await using var db = await database.OpenAsync(cancellationToken);
        var item = new SyncQueueItem
        {
            OwnerUserId = user.Id,
            OperationType = type,
            Payload = payload,
            CreatedAtUtc = clock.GetUtcNow().UtcDateTime,
            SyncStatus = SyncStatus.Pending, // Pending: never shown as confirmed server data
        };
        db.SyncQueue.Add(item);
        await db.SaveChangesAsync(cancellationToken);
        return item.OperationId;
    }

    private static string Summarise(SyncQueueItem item)
    {
        try
        {
            return item.OperationType switch
            {
                SyncOperationTypes.CreateRequest => "New request: " + JsonSerializer.Deserialize<RequestInput>(item.Payload, ApiJson.Options)?.Title,
                SyncOperationTypes.AddWorkNote => JsonSerializer.Deserialize<AddWorkNotePayload>(item.Payload, ApiJson.Options) is { } note
                    ? $"Work note ({note.MinutesSpent} min): {(note.Note.Length > 50 ? note.Note[..50] + "..." : note.Note)}"
                    : "Work note",
                _ => item.OperationType,
            };
        }
        catch (JsonException)
        {
            return item.OperationType;
        }
    }
}
