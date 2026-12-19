using System.Text.Json;
using FixItHub.Application.Abstractions;
using FixItHub.Application.Common;
using Microsoft.EntityFrameworkCore;

namespace FixItHub.Infrastructure.Client.Local;

/// <summary>
/// The persistent client read cache in SQLite. Every query filters by the owner id. Time comes from the injected
/// <see cref="TimeProvider"/>, so expiry is testable without sleeping.
/// </summary>
public sealed class SqliteClientReadCache(LocalDatabase database, TimeProvider clock) : IClientReadCache
{
    public async Task<CacheLookup<T>> GetAsync<T>(string ownerUserId, string key, CancellationToken cancellationToken = default)
    {
        await using var db = await database.OpenAsync(cancellationToken);
        var row = await db.ReadCache.AsNoTracking().FirstOrDefaultAsync(e => e.OwnerUserId == ownerUserId && e.CacheKey == key, cancellationToken);
        if (row is null)
        {
            return new CacheLookup<T>(CacheState.Miss, default, null, null);
        }

        var value = JsonSerializer.Deserialize<T>(row.PayloadJson, ApiJson.Options);
        var state = row.ExpiresAtUtc > clock.GetUtcNow().UtcDateTime ? CacheState.Fresh : CacheState.Expired;
        return new CacheLookup<T>(state, value, row.RetrievedAtUtc, row.ExpiresAtUtc);
    }

    public async Task SetAsync<T>(string ownerUserId, string key, T value, TimeSpan timeToLive, CancellationToken cancellationToken = default)
    {
        await using var db = await database.OpenAsync(cancellationToken);
        var now = clock.GetUtcNow().UtcDateTime;
        var row = await db.ReadCache.FirstOrDefaultAsync(e => e.OwnerUserId == ownerUserId && e.CacheKey == key, cancellationToken);
        if (row is null)
        {
            row = new ReadCacheEntry { OwnerUserId = ownerUserId, CacheKey = key };
            db.ReadCache.Add(row);
        }

        row.PayloadJson = JsonSerializer.Serialize(value, ApiJson.Options);
        row.RetrievedAtUtc = now;
        row.ExpiresAtUtc = now + timeToLive;
        await db.SaveChangesAsync(cancellationToken);
    }

    public async Task InvalidateAsync(string ownerUserId, string keyPrefix, CancellationToken cancellationToken = default)
    {
        await using var db = await database.OpenAsync(cancellationToken);
        await db.ReadCache.Where(e => e.OwnerUserId == ownerUserId && e.CacheKey.StartsWith(keyPrefix)).ExecuteDeleteAsync(cancellationToken);
    }

    public async Task ClearUserAsync(string ownerUserId, CancellationToken cancellationToken = default)
    {
        await using var db = await database.OpenAsync(cancellationToken);
        await db.ReadCache.Where(e => e.OwnerUserId == ownerUserId).ExecuteDeleteAsync(cancellationToken);
        await db.Requests.Where(r => r.OwnerUserId == ownerUserId).ExecuteDeleteAsync(cancellationToken);
        await db.Categories.Where(c => c.OwnerUserId == ownerUserId).ExecuteDeleteAsync(cancellationToken);
        // SyncQueue is deliberately NOT touched: unsynchronized drafts and notes stay on the device, owner-scoped, until they are uploaded.
    }
}
