using FixItHub.Application.Abstractions;
using FixItHub.Application.Models;
using FixItHub.Domain.Enums;
using FixItHub.Infrastructure.Client.Decorators;
using FixItHub.Infrastructure.Client.Local;
using FixItHub.Infrastructure.Client.Strategies;
using FixItHub.Tests.Client;
using Microsoft.Extensions.Time.Testing;
using Moq;

namespace FixItHub.Tests.Services;

/// <summary>Module 1: Strategy selection, the cached fallback and the logging Decorator. Network, time, repositories and strategies are mocked.</summary>
public sealed class ClientReadStrategyTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
    private readonly FakeSession _session = new() { User = FakeSession.Resident("ayesha", "Ayesha Khan") };
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"fixithub-strategy-{Guid.NewGuid():N}.db3");
    private LocalDatabase? _database;

    public void Dispose()
    {
        _database?.Dispose();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { File.Delete(_dbPath); } catch (IOException) { }
    }

    private LocalDatabase Database => _database ??= new LocalDatabase(_dbPath);

    private static RequestSummaryDto Summary(string title) =>
        new(Guid.NewGuid(), title, "Block A", Guid.NewGuid(), "Plumbing", RequestPriority.Normal, RequestStatus.Submitted, "Ayesha Khan", null, null, DateTime.UtcNow);

    private static ApiResult<RequestListView> Remote(params RequestSummaryDto[] items) =>
        new(200, "OK", new RequestListView(items, false, DateTime.UtcNow, DataSource.Remote, false));

    private (StrategyRequestReader Reader, Mock<IRequestStrategySelector> Selector, SqliteClientReadCache Cache, SqliteRequestCache Copy) Build(IRequestReadStrategy? chosen = null)
    {
        var cache = new SqliteClientReadCache(Database, _clock);
        var copy = new SqliteRequestCache(Database, _clock);
        var selector = new Mock<IRequestStrategySelector>();
        if (chosen is not null)
        {
            selector.Setup(s => s.SelectAsync(It.IsAny<ReadOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(chosen);
        }

        var local = new LocalSqliteRequestStrategy(copy, cache, _session);
        return (new StrategyRequestReader(selector.Object, cache, local, _session), selector, cache, copy);
    }

    // ---- selection (the selector chooses; pages never do) ----

    [Fact]
    public async Task Selector_ChoosesRemote_WhenTheNetworkAndTheApiAreAvailable_AndLocalWhenOffline()
    {
        var connectivity = new Mock<IConnectivityService>();
        var availability = new Mock<IApiAvailability>();
        availability.SetupGet(a => a.IsLikelyAvailable).Returns(true);
        var remote = MakeRemote(availability.Object);
        var local = new LocalSqliteRequestStrategy(new SqliteRequestCache(Database, _clock), new SqliteClientReadCache(Database, _clock), _session);
        var selector = new DefaultRequestStrategySelector(connectivity.Object, availability.Object, remote, local);

        connectivity.SetupGet(c => c.HasNetworkAccess).Returns(true);
        Assert.Same(remote, await selector.SelectAsync(new ReadOptions(), Ct));

        connectivity.SetupGet(c => c.HasNetworkAccess).Returns(false);
        Assert.Same(local, await selector.SelectAsync(new ReadOptions(), Ct));
    }

    [Fact]
    public async Task Selector_UsesLocal_WhileTheApiIsInItsCoolDown_ButARefreshTriesTheApiAgain()
    {
        var connectivity = new Mock<IConnectivityService>();
        connectivity.SetupGet(c => c.HasNetworkAccess).Returns(true);
        var availability = new ApiAvailability(_clock);
        var remote = MakeRemote(availability);
        var local = new LocalSqliteRequestStrategy(new SqliteRequestCache(Database, _clock), new SqliteClientReadCache(Database, _clock), _session);
        var selector = new DefaultRequestStrategySelector(connectivity.Object, availability, remote, local);

        availability.ReportReachable(false); // the API just timed out
        Assert.Same(local, await selector.SelectAsync(new ReadOptions(), Ct));
        Assert.Same(remote, await selector.SelectAsync(new ReadOptions(ForceRefresh: true), Ct));

        _clock.Advance(ApiAvailability.CoolDown + TimeSpan.FromSeconds(1)); // controlled time, no sleeping
        Assert.Same(remote, await selector.SelectAsync(new ReadOptions(), Ct));
    }

    private RemoteApiRequestStrategy MakeRemote(IApiAvailability availability) => new(
        Mock.Of<IRequestReader>(), new SqliteRequestCache(Database, _clock), new SqliteClientReadCache(Database, _clock), _session, availability, new ClientCacheOptions());

    // ---- unavailable local data, timeout fallback, auth failures ----

    [Fact]
    public async Task LocalStrategy_WithNothingSaved_ReturnsAnEmptyListWithAnExplanation_NotAnError()
    {
        var (reader, selector, _, _) = Build();
        var local = new LocalSqliteRequestStrategy(new SqliteRequestCache(Database, _clock), new SqliteClientReadCache(Database, _clock), _session);
        selector.Setup(s => s.SelectAsync(It.IsAny<ReadOptions>(), It.IsAny<CancellationToken>())).ReturnsAsync(local);

        var result = await reader.SearchAsync(new RequestQuery(), Ct);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value!.Items);
        Assert.Equal(DataSource.OfflineStale, result.Value.Source);
        Assert.Contains("nothing has been saved", result.Value.Notice);
    }

    [Fact]
    public async Task ATimeout_FallsBackToTheSavedCopy_ClearlyLabelledStale_WithItsTimestamp()
    {
        var failing = new Mock<IRequestReadStrategy>();
        failing.SetupGet(s => s.Source).Returns(DataSource.Remote);
        failing.Setup(s => s.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<RequestListView>(0, "The API request timed out.", null));
        var (reader, _, _, copy) = Build(failing.Object);
        await copy.SaveListAsync("ayesha", [Summary("Saved earlier")], true, Ct);

        var result = await reader.SearchAsync(new RequestQuery(), Ct);

        Assert.True(result.IsSuccess);
        Assert.Equal(DataSource.OfflineStale, result.Value!.Source);
        Assert.True(result.Value.IsStale);
        Assert.NotNull(result.Value.RetrievedAtUtc);
        Assert.Contains("did not respond", result.Value.Notice);
        Assert.Equal("Saved earlier", Assert.Single(result.Value.Items).Title);
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task AFailedAuthenticationOrAuthorization_IsNeverHiddenBehindCachedData(int status)
    {
        var refusing = new Mock<IRequestReadStrategy>();
        refusing.SetupGet(s => s.Source).Returns(DataSource.Remote);
        refusing.Setup(s => s.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<RequestListView>(status, "refused", null));
        var (reader, _, _, copy) = Build(refusing.Object);
        await copy.SaveListAsync("ayesha", [Summary("Old data")], true, Ct);

        var result = await reader.SearchAsync(new RequestQuery(), Ct);

        Assert.Equal(status, result.StatusCode);
        Assert.False(result.IsSuccess);
    }

    // ---- client cache: hit, expiry, refresh ----

    [Fact]
    public async Task AFreshCacheEntry_AnswersARepeatedRead_WithoutCallingAnyStrategy()
    {
        var strategy = new Mock<IRequestReadStrategy>();
        strategy.SetupGet(s => s.Source).Returns(DataSource.Remote);
        var (reader, selector, cache, _) = Build(strategy.Object);
        var query = new RequestQuery();
        await cache.SetAsync("ayesha", ClientCacheKeys.List(query), new List<RequestSummaryDto> { Summary("Cached") }, TimeSpan.FromSeconds(60), Ct);

        var result = await reader.SearchAsync(query, Ct);

        Assert.Equal(DataSource.LocalCache, result.Value!.Source);
        Assert.False(result.Value.IsStale);
        selector.Verify(s => s.SelectAsync(It.IsAny<ReadOptions>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task AnExpiredEntry_IsRefreshedFromTheApi_WhileOnline()
    {
        var strategy = new Mock<IRequestReadStrategy>();
        strategy.SetupGet(s => s.Source).Returns(DataSource.Remote);
        strategy.Setup(s => s.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(Remote(Summary("Fresh from API")));
        var (reader, _, cache, _) = Build(strategy.Object);
        var query = new RequestQuery();
        await cache.SetAsync("ayesha", ClientCacheKeys.List(query), new List<RequestSummaryDto> { Summary("Old") }, TimeSpan.FromSeconds(60), Ct);

        _clock.Advance(TimeSpan.FromSeconds(61)); // expiry is tested with a fake clock, not with a sleep
        var result = await reader.SearchAsync(query, Ct);

        Assert.Equal(DataSource.Remote, result.Value!.Source);
        Assert.Equal("Fresh from API", Assert.Single(result.Value.Items).Title);
        strategy.Verify(s => s.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task Refresh_BypassesAFreshCacheEntry()
    {
        var strategy = new Mock<IRequestReadStrategy>();
        strategy.SetupGet(s => s.Source).Returns(DataSource.Remote);
        strategy.Setup(s => s.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>())).ReturnsAsync(Remote(Summary("Live")));
        var (reader, _, cache, _) = Build(strategy.Object);
        var query = new RequestQuery();
        await cache.SetAsync("ayesha", ClientCacheKeys.List(query), new List<RequestSummaryDto> { Summary("Cached") }, TimeSpan.FromMinutes(5), Ct);

        var result = await reader.SearchAsync(query, Ct, new ReadOptions(ForceRefresh: true));

        Assert.Equal("Live", Assert.Single(result.Value!.Items).Title);
    }

    [Fact]
    public async Task TheClientCache_IsPerUser_AndExpiryIsReportedAsExpired_NotMissing()
    {
        var cache = new SqliteClientReadCache(Database, _clock);
        await cache.SetAsync("ayesha", "k", "private", TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(CacheState.Miss, (await cache.GetAsync<string>("bilal", "k", Ct)).State);
        Assert.Equal(CacheState.Fresh, (await cache.GetAsync<string>("ayesha", "k", Ct)).State);
        _clock.Advance(TimeSpan.FromSeconds(31));
        var expired = await cache.GetAsync<string>("ayesha", "k", Ct);
        Assert.Equal(CacheState.Expired, expired.State);
        Assert.Equal("private", expired.Value); // still readable offline, labelled stale
    }

    [Fact]
    public async Task LoggingOut_ClearsReadData_ButKeepsTheUsersUnsynchronizedWork()
    {
        var cache = new SqliteClientReadCache(Database, _clock);
        var copy = new SqliteRequestCache(Database, _clock);
        var queue = new OfflineSyncService(Database, _session, Mock.Of<ISyncGateway>(), copy, _clock, cache);
        await cache.SetAsync("ayesha", "list:", "data", TimeSpan.FromMinutes(1), Ct);
        await copy.SaveListAsync("ayesha", [Summary("Saved copy")], true, Ct);
        await queue.EnqueueRequestDraftAsync(new RequestInput("Offline draft", "text", "A1", Guid.NewGuid(), RequestPriority.Low), Ct);

        await cache.ClearUserAsync("ayesha", Ct);

        Assert.Equal(CacheState.Miss, (await cache.GetAsync<string>("ayesha", "list:", Ct)).State);
        Assert.Null(await copy.SearchAsync("ayesha", new RequestQuery(), Ct));
        Assert.Equal(1, await queue.CountPendingAsync(Ct)); // the draft is retained for its owner
    }

    // ---- invalidation by mutations ----

    [Fact]
    public async Task ASuccessfulMutation_InvalidatesTheListsAndTheDetail_ButAFailedOneDoesNot()
    {
        var id = Guid.NewGuid();
        var cache = new Mock<IClientReadCache>();
        var inner = new Mock<IRequestWorkflow>();
        inner.Setup(w => w.AssignAsync(id, It.IsAny<Guid>(), It.IsAny<CancellationToken>())).ReturnsAsync(new ApiResult(204, "OK"));
        inner.Setup(w => w.CancelAsync(id, It.IsAny<CancellationToken>())).ReturnsAsync(new ApiResult(409, "conflict"));
        var workflow = new InvalidatingRequestWorkflow(inner.Object, cache.Object, _session);

        await workflow.AssignAsync(id, Guid.NewGuid(), Ct);
        cache.Verify(c => c.InvalidateAsync("ayesha", ClientCacheKeys.ListPrefix, It.IsAny<CancellationToken>()), Times.Once);
        cache.Verify(c => c.InvalidateAsync("ayesha", ClientCacheKeys.Detail(id), It.IsAny<CancellationToken>()), Times.Once);

        cache.Invocations.Clear();
        await workflow.CancelAsync(id, Ct);
        cache.Verify(c => c.InvalidateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    // ---- Decorator ----

    [Fact]
    public async Task Decorator_LogsOperationSourceOutcomeAndTime_AndReturnsTheSameValue()
    {
        var expected = Remote(Summary("X"));
        var inner = new Mock<IRequestReader>();
        inner.Setup(r => r.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>(), It.IsAny<ReadOptions?>())).ReturnsAsync(expected);
        var log = new OperationLog();

        var result = await new LoggingRequestReader(inner.Object, log, _clock).SearchAsync(new RequestQuery(), Ct);

        Assert.Same(expected, result);
        var entry = Assert.Single(log.Entries);
        Assert.Equal("SearchRequests", entry.Operation);
        Assert.Equal("Remote", entry.Source);
        Assert.Equal(OperationOutcome.Success, entry.Outcome);
        Assert.True(entry.ElapsedMilliseconds >= 0);
    }

    [Fact]
    public async Task Decorator_LogsAFailureAndAnException_WithoutChangingThem()
    {
        var failure = new ApiResult<RequestDetailView>(0, "timeout", null);
        var inner = new Mock<IRequestReader>();
        inner.Setup(r => r.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>(), It.IsAny<ReadOptions?>())).ReturnsAsync(failure);
        var log = new OperationLog();
        var decorator = new LoggingRequestReader(inner.Object, log, _clock);

        Assert.Same(failure, await decorator.GetAsync(Guid.NewGuid(), Ct));
        Assert.Equal(OperationOutcome.Failure, log.Entries[0].Outcome);

        inner.Setup(r => r.GetAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>(), It.IsAny<ReadOptions?>())).ThrowsAsync(new InvalidOperationException("boom"));
        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => decorator.GetAsync(Guid.NewGuid(), Ct));
        Assert.Equal("boom", thrown.Message);
        Assert.Equal(OperationOutcome.Exception, log.Entries[1].Outcome);
    }

    [Fact]
    public async Task Decorator_PreservesCancellation()
    {
        var inner = new Mock<IRequestReader>();
        inner.Setup(r => r.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>(), It.IsAny<ReadOptions?>())).ThrowsAsync(new OperationCanceledException());
        var log = new OperationLog();

        await Assert.ThrowsAsync<OperationCanceledException>(() => new LoggingRequestReader(inner.Object, log, _clock).SearchAsync(new RequestQuery(), Ct));

        Assert.Equal(OperationOutcome.Cancelled, Assert.Single(log.Entries).Outcome);
    }
}
