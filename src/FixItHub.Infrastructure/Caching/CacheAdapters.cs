using System.Text.Json;
using FixItHub.Application.Caching;
using FixItHub.Application.Common;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;

namespace FixItHub.Infrastructure.Caching;

/// <summary>
/// The service-category catalogue cache, backed by IMemoryCache. Each entry stores its own expiry time and is checked against the injected
/// <see cref="TimeProvider"/>, so expiry can be tested with a fake clock instead of long sleeps.
/// </summary>
public sealed class MemoryCatalogueCache(IMemoryCache memory, TimeProvider clock) : ICatalogueCache
{
    private sealed record Entry(object Value, DateTimeOffset ExpiresAt);

    public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) where T : class
    {
        if (memory.TryGetValue(key, out Entry? entry) && entry is not null)
        {
            if (entry.ExpiresAt > clock.GetUtcNow())
            {
                return Task.FromResult(entry.Value as T);
            }

            memory.Remove(key);
        }

        return Task.FromResult<T?>(null);
    }

    public Task SetAsync<T>(string key, T value, TimeSpan timeToLive, CancellationToken cancellationToken = default) where T : class
    {
        memory.Set(key, new Entry(value, clock.GetUtcNow() + timeToLive), timeToLive);
        return Task.CompletedTask;
    }

    public Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        memory.Remove(key);
        return Task.CompletedTask;
    }
}

/// <summary>
/// The Coordinator summary cache, backed by Redis (IDistributedCache). Any Redis failure becomes a <see cref="CacheUnavailableException"/>, which
/// the application layer answers by reading the database.
/// </summary>
public sealed class RedisSummaryCache(IDistributedCache distributed) : ISummaryCache
{
    public async Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) where T : class
    {
        try
        {
            var bytes = await distributed.GetAsync(key, cancellationToken);
            return bytes is null ? null : JsonSerializer.Deserialize<T>(bytes, ApiJson.Options);
        }
        catch (Exception ex) when (IsCacheFailure(ex, cancellationToken))
        {
            throw new CacheUnavailableException("The summary cache (Redis) is not reachable.", ex);
        }
    }

    public async Task SetAsync<T>(string key, T value, TimeSpan timeToLive, CancellationToken cancellationToken = default) where T : class
    {
        try
        {
            await distributed.SetAsync(
                key, JsonSerializer.SerializeToUtf8Bytes(value, ApiJson.Options),
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = timeToLive }, cancellationToken);
        }
        catch (Exception ex) when (IsCacheFailure(ex, cancellationToken))
        {
            throw new CacheUnavailableException("The summary cache (Redis) is not reachable.", ex);
        }
    }

    public async Task RemoveAsync(string key, CancellationToken cancellationToken = default)
    {
        try
        {
            await distributed.RemoveAsync(key, cancellationToken);
        }
        catch (Exception ex) when (IsCacheFailure(ex, cancellationToken))
        {
            throw new CacheUnavailableException("The summary cache (Redis) is not reachable.", ex);
        }
    }

    private static bool IsCacheFailure(Exception ex, CancellationToken cancellationToken) =>
        ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested;
}
