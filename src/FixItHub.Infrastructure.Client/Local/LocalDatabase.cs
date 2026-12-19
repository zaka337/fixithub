using FixItHub.Application.Abstractions;
using Microsoft.EntityFrameworkCore;

namespace FixItHub.Infrastructure.Client.Local;

/// <summary>A cached request summary (and, once opened, its details). The key is (OwnerUserId, RequestId): each user has their own rows.</summary>
public sealed class CachedRequest
{
    public string OwnerUserId { get; set; } = string.Empty;

    public Guid RequestId { get; set; }

    public string SummaryJson { get; set; } = string.Empty;

    public string? DetailJson { get; set; }

    public DateTime SyncedUtc { get; set; }
}

/// <summary>The categories a user last downloaded (needed to write a draft offline).</summary>
public sealed class CachedCategories
{
    public string OwnerUserId { get; set; } = string.Empty;

    public string Json { get; set; } = string.Empty;

    public DateTime SyncedUtc { get; set; }
}

/// <summary>
/// An entry of the persistent client READ cache. Key = (OwnerUserId, CacheKey). It expires; it is separate from the sync queue, so expiry,
/// invalidation and logout never remove unsynchronized work.
/// </summary>
public sealed class ReadCacheEntry
{
    public string OwnerUserId { get; set; } = string.Empty;

    public string CacheKey { get; set; } = string.Empty;

    public string PayloadJson { get; set; } = string.Empty;

    public DateTime RetrievedAtUtc { get; set; }

    public DateTime ExpiresAtUtc { get; set; }
}

/// <summary>
/// One pending offline operation. It survives closing the app. <see cref="Payload"/> keeps the user's own text, so a conflict never
/// overwrites or loses what they wrote.
/// </summary>
public sealed class SyncQueueItem
{
    public Guid OperationId { get; set; } = Guid.NewGuid();

    public string OwnerUserId { get; set; } = string.Empty;

    public string OperationType { get; set; } = string.Empty;

    public string Payload { get; set; } = string.Empty;

    public DateTime CreatedAtUtc { get; set; }

    public int RetryCount { get; set; }

    public SyncStatus SyncStatus { get; set; }

    public string? LastError { get; set; }

    public DateTime? SyncedAtUtc { get; set; }
}

/// <summary>The device's SQLite database: cached request data and the offline sync queue.</summary>
public sealed class LocalDbContext(DbContextOptions<LocalDbContext> options) : DbContext(options)
{
    public DbSet<CachedRequest> Requests => Set<CachedRequest>();

    public DbSet<CachedCategories> Categories => Set<CachedCategories>();

    public DbSet<SyncQueueItem> SyncQueue => Set<SyncQueueItem>();

    public DbSet<ReadCacheEntry> ReadCache => Set<ReadCacheEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CachedRequest>(request =>
        {
            request.HasKey(r => new { r.OwnerUserId, r.RequestId });
            request.Property(r => r.OwnerUserId).HasMaxLength(450);
        });

        modelBuilder.Entity<CachedCategories>(categories =>
        {
            categories.HasKey(c => c.OwnerUserId);
            categories.Property(c => c.OwnerUserId).HasMaxLength(450);
        });

        modelBuilder.Entity<ReadCacheEntry>(entry =>
        {
            entry.HasKey(e => new { e.OwnerUserId, e.CacheKey });
            entry.Property(e => e.OwnerUserId).HasMaxLength(450);
            entry.Property(e => e.CacheKey).HasMaxLength(300);
        });

        modelBuilder.Entity<SyncQueueItem>(item =>
        {
            item.HasKey(i => i.OperationId);
            item.Property(i => i.OwnerUserId).HasMaxLength(450);
            item.Property(i => i.OperationType).HasMaxLength(40);
            item.HasIndex(i => new { i.OwnerUserId, i.SyncStatus });
        });
    }
}

/// <summary>Opens the local SQLite file, creating the tables the first time.</summary>
public sealed class LocalDatabase(string databasePath) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private bool _created;

    public void Dispose() => _gate.Dispose();

    public async Task<LocalDbContext> OpenAsync(CancellationToken cancellationToken = default)
    {
        var context = new LocalDbContext(new DbContextOptionsBuilder<LocalDbContext>().UseSqlite($"Data Source={databasePath}").Options);
        if (!_created)
        {
            await _gate.WaitAsync(cancellationToken);
            try
            {
                if (!_created)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(databasePath))!);
                    await context.Database.EnsureCreatedAsync(cancellationToken);

                    // A database file created by the original version already exists, and EnsureCreated does not add tables to it: create the read-cache table by hand.
                    await context.Database.ExecuteSqlRawAsync(
                        "CREATE TABLE IF NOT EXISTS \"ReadCache\" (\"OwnerUserId\" TEXT NOT NULL, \"CacheKey\" TEXT NOT NULL, \"PayloadJson\" TEXT NOT NULL, " +
                        "\"RetrievedAtUtc\" TEXT NOT NULL, \"ExpiresAtUtc\" TEXT NOT NULL, PRIMARY KEY (\"OwnerUserId\", \"CacheKey\"))",
                        cancellationToken);
                    _created = true;
                }
            }
            finally
            {
                _gate.Release();
            }
        }

        return context;
    }
}
