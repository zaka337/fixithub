using FixItHub.Application.Abstractions;
using FixItHub.Application.Caching;
using FixItHub.Application.Common;
using FixItHub.Application.Models;
using FixItHub.Application.Services;
using FixItHub.Domain.Common;
using FixItHub.Infrastructure.Caching;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace FixItHub.Tests.Services;

/// <summary>Module 2 (server side): catalogue cache (IMemoryCache), Coordinator summary cache (Redis port), invalidation and the Redis fallback.</summary>
public sealed class ServerCacheTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly CurrentUser Coordinator = new("c1", "c@x.test", Roles.Coordinator);
    private static readonly CurrentUser Resident = new("r1", "r@x.test", Roles.Resident);
    private static readonly CachingOptions Options = new() { CatalogueSeconds = 300, SummarySeconds = 60 };

    private static readonly ReportDto Report = new([new CountDto("Submitted", 3)], [], [], 120);

    private static CategoryService MakeCategories(
        Mock<IServiceCategoryRepository> repo, ICatalogueCache cache, ICacheDiagnostics? diagnostics = null, Mock<ICacheInvalidator>? invalidator = null, Mock<IUnitOfWork>? uow = null) =>
        new(repo.Object, (uow ?? new Mock<IUnitOfWork>()).Object, cache, (invalidator ?? new Mock<ICacheInvalidator>()).Object, diagnostics ?? new CacheDiagnostics(), Options);

    [Fact]
    public async Task Catalogue_MissReadsTheDatabaseOnce_ThenHitsServeFromTheCache()
    {
        var repo = new Mock<IServiceCategoryRepository>();
        repo.Setup(r => r.ListAsync(true, It.IsAny<CancellationToken>())).ReturnsAsync([new CategoryDto(Guid.NewGuid(), "Plumbing", "", true, 2)]);
        var diagnostics = new CacheDiagnostics();
        var cache = new MemoryCatalogueCache(new MemoryCache(new MemoryCacheOptions()), new FakeTimeProvider());
        var service = MakeCategories(repo, cache, diagnostics);

        var first = await service.ListAsync(Resident, true, Ct);
        var second = await service.ListAsync(Resident, true, Ct);

        Assert.Equal(first, second);
        repo.Verify(r => r.ListAsync(true, It.IsAny<CancellationToken>()), Times.Once);
        var counters = diagnostics.Snapshot();
        Assert.Equal(1, counters[CacheCounters.CatalogueMiss]);
        Assert.Equal(1, counters[CacheCounters.CatalogueHit]);
        Assert.Equal(1, counters[CacheCounters.CatalogueDbRead]);
    }

    [Fact]
    public async Task Catalogue_EntryExpiresAfterTheConfiguredPeriod_ThenTheDatabaseIsReadAgain()
    {
        var clock = new FakeTimeProvider();
        var repo = new Mock<IServiceCategoryRepository>();
        repo.Setup(r => r.ListAsync(true, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var service = MakeCategories(repo, new MemoryCatalogueCache(new MemoryCache(new MemoryCacheOptions()), clock));

        await service.ListAsync(Resident, true, Ct);
        clock.Advance(TimeSpan.FromSeconds(299));
        await service.ListAsync(Resident, true, Ct);
        repo.Verify(r => r.ListAsync(true, It.IsAny<CancellationToken>()), Times.Once);

        clock.Advance(TimeSpan.FromSeconds(2)); // 301 s: past the 300 s lifetime
        await service.ListAsync(Resident, true, Ct);
        repo.Verify(r => r.ListAsync(true, It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    [Fact]
    public async Task Catalogue_KeyContainsTheFilter_SoTheCoordinatorsFullListNeverReachesOtherRoles()
    {
        var repo = new Mock<IServiceCategoryRepository>();
        repo.Setup(r => r.ListAsync(false, It.IsAny<CancellationToken>())).ReturnsAsync([new CategoryDto(Guid.NewGuid(), "Hidden", "", false, 0)]);
        repo.Setup(r => r.ListAsync(true, It.IsAny<CancellationToken>())).ReturnsAsync([]);
        var service = MakeCategories(repo, new MemoryCatalogueCache(new MemoryCache(new MemoryCacheOptions()), new FakeTimeProvider()));

        Assert.Single(await service.ListAsync(Coordinator, false, Ct));   // the coordinator asked for ALL
        Assert.Empty(await service.ListAsync(Resident, false, Ct));       // a resident asking for "all" still gets only active ones
    }

    [Fact]
    public async Task CreatingACategory_InvalidatesTheCatalogue_AfterTheCommit()
    {
        var order = new List<string>();
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).Callback(() => order.Add("commit")).ReturnsAsync(1);
        var invalidator = new Mock<ICacheInvalidator>();
        invalidator.Setup(i => i.AfterCatalogueChangeAsync(It.IsAny<CancellationToken>())).Callback(() => order.Add("invalidate")).Returns(Task.CompletedTask);
        var repo = new Mock<IServiceCategoryRepository>();
        var service = MakeCategories(repo, Mock.Of<ICatalogueCache>(), invalidator: invalidator, uow: uow);

        var result = await service.CreateAsync(Coordinator, new CategoryInput("Gardening", "Lawns"), Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(["commit", "invalidate"], order); // never before the database commit
    }

    [Fact]
    public async Task AFailedSave_NeverInvalidatesTheCache()
    {
        var uow = new Mock<IUnitOfWork>();
        uow.Setup(u => u.SaveChangesAsync(It.IsAny<CancellationToken>())).ThrowsAsync(new InvalidOperationException("db down"));
        var invalidator = new Mock<ICacheInvalidator>();
        var service = MakeCategories(new Mock<IServiceCategoryRepository>(), Mock.Of<ICatalogueCache>(), invalidator: invalidator, uow: uow);

        await Assert.ThrowsAsync<InvalidOperationException>(() => service.CreateAsync(Coordinator, new CategoryInput("Gardening", "Lawns"), Ct));

        invalidator.Verify(i => i.AfterCatalogueChangeAsync(It.IsAny<CancellationToken>()), Times.Never);
    }

    private static RequestQueryService MakeQueries(Mock<IRequestQueries> queries, ISummaryCache cache, ICacheDiagnostics diagnostics) =>
        new(queries.Object, Mock.Of<ITechnicianRepository>(), Mock.Of<IIdentityGateway>(), cache, diagnostics, Options, NullLogger<RequestQueryService>.Instance);

    [Fact]
    public async Task Summary_MissReadsTheDatabaseAndFillsRedis_ThenTheNextReadIsAHit()
    {
        var queries = new Mock<IRequestQueries>();
        queries.Setup(q => q.BuildReportAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Report);
        var store = new Dictionary<string, object>();
        var cache = new Mock<ISummaryCache>();
        cache.Setup(c => c.GetAsync<ReportDto>(It.IsAny<string>(), It.IsAny<CancellationToken>())).ReturnsAsync((string k, CancellationToken _) => store.GetValueOrDefault(k) as ReportDto);
        cache.Setup(c => c.SetAsync(It.IsAny<string>(), It.IsAny<ReportDto>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Callback((string k, ReportDto v, TimeSpan _, CancellationToken _) => store[k] = v).Returns(Task.CompletedTask);
        var diagnostics = new CacheDiagnostics();
        var service = MakeQueries(queries, cache.Object, diagnostics);

        await service.GetReportAsync(Coordinator, Ct);
        await service.GetReportAsync(Coordinator, Ct);

        queries.Verify(q => q.BuildReportAsync(It.IsAny<CancellationToken>()), Times.Once);
        cache.Verify(c => c.SetAsync(CacheKeys.CoordinatorSummary, Report, Options.SummaryTtl, It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(1, diagnostics.Snapshot()[CacheCounters.SummaryHit]);
        Assert.Equal(1, diagnostics.Snapshot()[CacheCounters.SummaryDbRead]);
    }

    [Fact]
    public async Task Summary_WhenRedisIsUnavailable_TheDatabaseAnswers_AndTheFailureIsReported()
    {
        var queries = new Mock<IRequestQueries>();
        queries.Setup(q => q.BuildReportAsync(It.IsAny<CancellationToken>())).ReturnsAsync(Report);
        var cache = new Mock<ISummaryCache>();
        cache.Setup(c => c.GetAsync<ReportDto>(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new CacheUnavailableException("redis down"));
        var diagnostics = new CacheDiagnostics();

        var result = await MakeQueries(queries, cache.Object, diagnostics).GetReportAsync(Coordinator, Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(Report, result.Value);
        Assert.Equal(1, diagnostics.Snapshot()[CacheCounters.RedisFailure]);
        cache.Verify(c => c.SetAsync(It.IsAny<string>(), It.IsAny<ReportDto>(), It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()), Times.Never); // no pointless write to a dead cache
    }

    [Fact]
    public async Task Summary_IsForTheCoordinatorOnly_AndNeverTouchesTheCacheForOthers()
    {
        var cache = new Mock<ISummaryCache>();
        var result = await MakeQueries(new Mock<IRequestQueries>(), cache.Object, new CacheDiagnostics()).GetReportAsync(Resident, Ct);

        Assert.Equal(ErrorType.Forbidden, result.Error.Type);
        cache.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Invalidator_ClearsBothCaches_AndARedisFailureDoesNotFailTheOperation()
    {
        var catalogue = new Mock<ICatalogueCache>();
        var summary = new Mock<ISummaryCache>();
        summary.Setup(s => s.RemoveAsync(It.IsAny<string>(), It.IsAny<CancellationToken>())).ThrowsAsync(new CacheUnavailableException("redis down"));
        var diagnostics = new CacheDiagnostics();
        var invalidator = new CacheInvalidator(catalogue.Object, summary.Object, diagnostics, NullLogger<CacheInvalidator>.Instance);

        await invalidator.AfterRequestChangeAsync(Ct); // must not throw

        catalogue.Verify(c => c.RemoveAsync(CacheKeys.Catalogue(true), It.IsAny<CancellationToken>()), Times.Once);
        catalogue.Verify(c => c.RemoveAsync(CacheKeys.Catalogue(false), It.IsAny<CancellationToken>()), Times.Once);
        Assert.Equal(1, diagnostics.Snapshot()[CacheCounters.RedisFailure]);
    }
}
