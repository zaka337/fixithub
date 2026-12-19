using System.Collections.Concurrent;
using FixItHub.Domain.Common;
using Microsoft.Extensions.Logging;

namespace FixItHub.Application.Caching;

/// <summary>Thrown by a cache adapter when the cache itself (for example Redis) cannot be reached. The caller falls back to the database.</summary>
public sealed class CacheUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Cache expiry periods, read from configuration section "Caching" (values in seconds).</summary>
public sealed class CachingOptions
{
    public const string SectionName = "Caching";

    /// <summary>How long the service-category catalogue stays in the in-memory cache (default 5 minutes: it changes rarely).</summary>
    public int CatalogueSeconds { get; set; } = 300;

    /// <summary>How long the Coordinator summary stays in Redis (default 60 seconds: it is a live-ish report).</summary>
    public int SummarySeconds { get; set; } = 60;

    public TimeSpan CatalogueTtl => TimeSpan.FromSeconds(Math.Max(1, CatalogueSeconds));

    public TimeSpan SummaryTtl => TimeSpan.FromSeconds(Math.Max(1, SummarySeconds));
}

/// <summary>A key/value cache port. Values are serialized by the adapter, so the application layer stays free of cache-provider code.</summary>
public interface IServerCache
{
    Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) where T : class;

    Task SetAsync<T>(string key, T value, TimeSpan timeToLive, CancellationToken cancellationToken = default) where T : class;

    Task RemoveAsync(string key, CancellationToken cancellationToken = default);
}

/// <summary>The cache of the service-category catalogue (implemented with IMemoryCache).</summary>
public interface ICatalogueCache : IServerCache;

/// <summary>The cache of the Coordinator summary (implemented with Redis).</summary>
public interface ISummaryCache : IServerCache;

/// <summary>Counters that make caching visible: hits, misses, database reads, invalidations and cache failures.</summary>
public interface ICacheDiagnostics
{
    void Record(string counter);

    IReadOnlyDictionary<string, long> Snapshot();
}

public static class CacheCounters
{
    public const string CatalogueHit = "catalogue.hit";
    public const string CatalogueMiss = "catalogue.miss";
    public const string CatalogueDbRead = "catalogue.dbRead";
    public const string SummaryHit = "summary.hit";
    public const string SummaryMiss = "summary.miss";
    public const string SummaryDbRead = "summary.dbRead";
    public const string RedisFailure = "summary.redisFailure";
    public const string Invalidation = "cache.invalidation";
}

public sealed class CacheDiagnostics : ICacheDiagnostics
{
    private readonly ConcurrentDictionary<string, long> _counters = new();

    public void Record(string counter) => _counters.AddOrUpdate(counter, 1, (_, value) => value + 1);

    public IReadOnlyDictionary<string, long> Snapshot() => new Dictionary<string, long>(_counters);
}

/// <summary>
/// Invalidation. Called AFTER the database commit succeeded, so a failed save never clears a good cache entry and a cache can never be
/// refilled with data that is about to change. A cache failure here is reported but never fails the user's operation.
/// </summary>
public interface ICacheInvalidator
{
    /// <summary>The catalogue (category list with request counts) and the Coordinator summary both depend on request changes.</summary>
    Task AfterRequestChangeAsync(CancellationToken cancellationToken = default);

    Task AfterCatalogueChangeAsync(CancellationToken cancellationToken = default);

    Task AfterTechnicianChangeAsync(CancellationToken cancellationToken = default);
}

public static class CacheKeys
{
    /// <summary>The key contains the filter (active only or all). The Coordinator is the only role that can ask for inactive ones.</summary>
    public static string Catalogue(bool activeOnly) => $"fixithub:catalogue:categories:activeOnly={(activeOnly ? "1" : "0")}";

    /// <summary>The key contains the authorization scope (role). Only the Coordinator may read this report.</summary>
    public static string CoordinatorSummary => $"fixithub:summary:{Roles.Coordinator}:report";
}

public sealed class CacheInvalidator(ICatalogueCache catalogue, ISummaryCache summary, ICacheDiagnostics diagnostics, ILogger<CacheInvalidator> logger) : ICacheInvalidator
{
    public async Task AfterRequestChangeAsync(CancellationToken cancellationToken = default)
    {
        await RemoveCatalogueAsync(cancellationToken);
        await RemoveSummaryAsync(cancellationToken);
    }

    public async Task AfterCatalogueChangeAsync(CancellationToken cancellationToken = default)
    {
        await RemoveCatalogueAsync(cancellationToken);
        await RemoveSummaryAsync(cancellationToken); // the report counts requests per category name
    }

    public Task AfterTechnicianChangeAsync(CancellationToken cancellationToken = default) => RemoveSummaryAsync(cancellationToken);

    private async Task RemoveCatalogueAsync(CancellationToken cancellationToken)
    {
        diagnostics.Record(CacheCounters.Invalidation);
        await catalogue.RemoveAsync(CacheKeys.Catalogue(true), cancellationToken);
        await catalogue.RemoveAsync(CacheKeys.Catalogue(false), cancellationToken);
    }

    private async Task RemoveSummaryAsync(CancellationToken cancellationToken)
    {
        diagnostics.Record(CacheCounters.Invalidation);
        try
        {
            await summary.RemoveAsync(CacheKeys.CoordinatorSummary, cancellationToken);
        }
        catch (CacheUnavailableException ex)
        {
            diagnostics.Record(CacheCounters.RedisFailure);
            logger.LogWarning(ex, "Redis is unavailable: the Coordinator summary could not be invalidated (it expires by itself).");
        }
    }
}
