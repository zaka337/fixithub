using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FixItHub.Application.Abstractions;
using FixItHub.Application.Common;
using FixItHub.Application.Models;
using FixItHub.Domain.Enums;
using FixItHub.Infrastructure.Client.Http;
using FixItHub.Infrastructure.Client.Local;
using FixItHub.Tests.Api;

namespace FixItHub.Tests.Client;

/// <summary>Module 5, client side: the SQLite cache, the durable per-user queue, Sync Now, conflicts and user isolation.</summary>
public sealed class OfflineTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly string _folder = Path.Combine(Path.GetTempPath(), $"fixithub-client-tests-{Guid.NewGuid():N}");
    private string DbPath => Path.Combine(_folder, "local.db3");

    private readonly FakeSession _session = new() { User = FakeSession.Resident("ayesha", "Ayesha Khan") };
    private readonly FakeGateway _gateway = new();
    private readonly DateTime _now = new(2026, 11, 27, 10, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_folder, recursive: true); } catch (IOException) { /* best effort */ }
    }

    private sealed class FakeGateway : ISyncGateway
    {
        public Func<SyncOperationRequest, ApiResult<SyncOperationResult>>? Respond { get; set; }

        public List<SyncOperationRequest> Sent { get; } = [];

        public Task<ApiResult<SyncOperationResult>> SendAsync(SyncOperationRequest operation, CancellationToken cancellationToken = default)
        {
            Sent.Add(operation);
            return Task.FromResult(Respond?.Invoke(operation)
                ?? new ApiResult<SyncOperationResult>(200, "OK", new SyncOperationResult(operation.OperationId, 201, "created", Guid.NewGuid(), false)));
        }
    }

    private LocalDatabase NewDatabase() => new(DbPath);

    private OfflineSyncService NewQueue(LocalDatabase? database = null)
    {
        database ??= NewDatabase();
        return new OfflineSyncService(database, _session, _gateway, new SqliteRequestCache(database, new FixedClock(_now)), new FixedClock(_now));
    }

    private sealed class FixedClock(DateTime now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(now, TimeSpan.Zero);
    }

    private static RequestInput Draft(string title = "Leaking tap") => new(title, "Water everywhere", "Flat 1", Guid.NewGuid(), RequestPriority.High);

    private static ApiResult<SyncOperationResult> Outcome(SyncOperationRequest op, int status, string message) =>
        new(200, "OK", new SyncOperationResult(op.OperationId, status, message, status < 300 ? Guid.NewGuid() : null, false));

    // ------------------------------------------------------------------ the durable queue

    [Fact]
    public async Task ADraft_IsSavedAsPending_WithEveryRequiredField()
    {
        var queue = NewQueue();

        var id = await queue.EnqueueRequestDraftAsync(Draft(), Ct);

        var item = Assert.Single(await queue.GetItemsAsync(Ct));
        Assert.Equal(id, item.OperationId);
        Assert.Equal(SyncOperationTypes.CreateRequest, item.OperationType);
        Assert.Equal(SyncStatus.Pending, item.Status);     // never shown as confirmed server data
        Assert.Equal(0, item.RetryCount);
        Assert.Equal(_now, item.CreatedAtUtc);
        Assert.Contains("Leaking tap", item.Summary, StringComparison.Ordinal);
        Assert.Equal(1, await queue.CountPendingAsync(Ct));

        await using var db = await NewDatabase().OpenAsync(Ct);
        var row = db.SyncQueue.Single();
        Assert.Equal("ayesha", row.OwnerUserId);
        Assert.Contains("Leaking tap", row.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task PendingWork_SurvivesClosingAndReopeningTheApp()
    {
        var firstRun = NewQueue();
        await firstRun.EnqueueRequestDraftAsync(Draft("Survives restart"), Ct);
        await firstRun.EnqueueWorkNoteAsync(Guid.NewGuid(), "A note", 15, Ct);

        var afterRestart = NewQueue(NewDatabase()); // brand-new objects over the same SQLite file

        var items = await afterRestart.GetItemsAsync(Ct);
        Assert.Equal(2, items.Count);
        Assert.Equal(2, await afterRestart.CountPendingAsync(Ct));
        Assert.Contains(items, i => i.Summary.Contains("Survives restart", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SavingOffline_RequiresASignedInUser()
    {
        _session.User = null;

        await Assert.ThrowsAsync<InvalidOperationException>(() => NewQueue().EnqueueRequestDraftAsync(Draft(), Ct));
    }

    // ------------------------------------------------------------------ Sync Now

    [Fact]
    public async Task SyncNow_SendsTheItem_AndMarksItSyncedOnlyAfterTheServerAcknowledges()
    {
        var queue = NewQueue();
        var id = await queue.EnqueueRequestDraftAsync(Draft(), Ct);

        var summary = await queue.SyncNowAsync(Ct);

        Assert.Equal(1, summary.Synced);
        Assert.Equal(0, summary.StillPending);
        var item = Assert.Single(await queue.GetItemsAsync(Ct));
        Assert.Equal(SyncStatus.Synced, item.Status);
        Assert.Equal(id, Assert.Single(_gateway.Sent).OperationId);
        Assert.Equal(0, await queue.CountPendingAsync(Ct));
        Assert.Equal(_now, await queue.GetLastSyncedUtcAsync(Ct));
    }

    [Fact]
    public async Task WhenTheApiIsUnreachable_TheItemStaysPending_AndKeepsTheSameOperationIdForTheRetry()
    {
        var queue = NewQueue();
        var id = await queue.EnqueueRequestDraftAsync(Draft(), Ct);
        _gateway.Respond = _ => new ApiResult<SyncOperationResult>(0, "Cannot reach the API.", null);

        var offline = await queue.SyncNowAsync(Ct);
        var item = Assert.Single(await queue.GetItemsAsync(Ct));
        Assert.Equal(SyncStatus.Pending, item.Status);
        Assert.Equal(1, item.RetryCount);
        Assert.NotNull(item.LastError);
        Assert.Contains("not reachable", offline.Message, StringComparison.Ordinal);

        _gateway.Respond = null; // the API is back (the earlier response may have been lost: the retry carries the SAME id)
        await queue.SyncNowAsync(Ct);

        Assert.All(_gateway.Sent, op => Assert.Equal(id, op.OperationId)); // idempotent replay: the server deduplicates on this id
        Assert.Equal(2, _gateway.Sent.Count);
        Assert.Equal(SyncStatus.Synced, Assert.Single(await queue.GetItemsAsync(Ct)).Status);
    }

    [Fact]
    public async Task AConflict_MarksTheItemConflict_AndKeepsTheLocalTextForReview()
    {
        var queue = NewQueue();
        _session.User = FakeSession.Technician("hassan", "Hassan Raza");
        await queue.EnqueueWorkNoteAsync(Guid.NewGuid(), "My careful offline note", 30, Ct);
        _gateway.Respond = op => Outcome(op, 409, "The request was completed while you were offline.");

        var summary = await queue.SyncNowAsync(Ct);

        Assert.Equal(1, summary.Conflicts);
        var item = Assert.Single(await queue.GetItemsAsync(Ct));
        Assert.Equal(SyncStatus.Conflict, item.Status);
        Assert.Contains("completed", item.LastError, StringComparison.Ordinal);
        await using var db = await NewDatabase().OpenAsync(Ct);
        Assert.Contains("My careful offline note", db.SyncQueue.Single().Payload, StringComparison.Ordinal); // never silently lost

        // a conflict is not sent again by the next Sync Now
        _gateway.Sent.Clear();
        await queue.SyncNowAsync(Ct);
        Assert.Empty(_gateway.Sent);
    }

    [Fact]
    public async Task AFailedItem_ShowsTheReason_AndIsRetriedOnTheNextSync()
    {
        var queue = NewQueue();
        await queue.EnqueueRequestDraftAsync(Draft(), Ct);
        _gateway.Respond = op => Outcome(op, 400, "The selected category is inactive.");

        var first = await queue.SyncNowAsync(Ct);
        var failed = Assert.Single(await queue.GetItemsAsync(Ct));
        Assert.Equal(1, first.Failed);
        Assert.Equal(SyncStatus.Failed, failed.Status);
        Assert.Equal("The selected category is inactive.", failed.LastError);
        Assert.Equal(1, await queue.CountPendingAsync(Ct)); // still needs attention

        _gateway.Respond = null;
        await queue.SyncNowAsync(Ct);

        Assert.Equal(SyncStatus.Synced, Assert.Single(await queue.GetItemsAsync(Ct)).Status);
    }

    [Fact]
    public async Task AnExpiredSession_StopsTheSync_WithoutLosingAnything()
    {
        var queue = NewQueue();
        await queue.EnqueueRequestDraftAsync(Draft(), Ct);
        _gateway.Respond = _ => new ApiResult<SyncOperationResult>(401, "expired", null);

        var summary = await queue.SyncNowAsync(Ct);

        Assert.Contains("Sign in again", summary.Message, StringComparison.Ordinal);
        Assert.Equal(SyncStatus.Pending, Assert.Single(await queue.GetItemsAsync(Ct)).Status);
    }

    // ------------------------------------------------------------------ user isolation

    [Fact]
    public async Task AnotherAccountOnTheSameDevice_NeitherSeesNorUploadsTheFirstUsersQueue()
    {
        var queue = NewQueue();
        await queue.EnqueueRequestDraftAsync(Draft("Ayesha's draft"), Ct);

        _session.User = FakeSession.Resident("bilal", "Bilal Ahmed"); // someone else signs in on this device
        var bilalsView = await queue.GetItemsAsync(Ct);
        var bilalsSync = await queue.SyncNowAsync(Ct);

        Assert.Empty(bilalsView);
        Assert.Equal(0, await queue.CountPendingAsync(Ct));
        Assert.Equal(0, bilalsSync.Attempted);
        Assert.Empty(_gateway.Sent);                          // nothing of Ayesha's was uploaded by Bilal

        _session.User = null;                                  // logout: no data at all is shown
        Assert.Empty(await queue.GetItemsAsync(Ct));

        _session.User = FakeSession.Resident("ayesha", "Ayesha Khan"); // Ayesha comes back: her draft is still there
        Assert.Single(await queue.GetItemsAsync(Ct));
    }

    [Fact]
    public async Task AUserCanOnlyDiscardTheirOwnItems()
    {
        var queue = NewQueue();
        var id = await queue.EnqueueRequestDraftAsync(Draft(), Ct);

        _session.User = FakeSession.Resident("bilal", "Bilal Ahmed");
        await queue.DiscardAsync(id, Ct);
        _session.User = FakeSession.Resident("ayesha", "Ayesha Khan");
        Assert.Single(await queue.GetItemsAsync(Ct));

        await queue.DiscardAsync(id, Ct);
        Assert.Empty(await queue.GetItemsAsync(Ct));
    }

    // ------------------------------------------------------------------ the cache and the reader

    private static RequestSummaryDto Summary(string title, RequestStatus status = RequestStatus.Submitted, Guid? categoryId = null) =>
        new(Guid.NewGuid(), title, "Flat 1", categoryId ?? Guid.NewGuid(), "Plumbing", RequestPriority.Normal, status, "Ayesha Khan", null, null, DateTime.UtcNow);

    [Fact]
    public async Task TheCache_IsPartitionedByUser_AndSearchedLocally()
    {
        var cache = new SqliteRequestCache(NewDatabase(), TimeProvider.System);
        var tap = Summary("Leaking tap");
        await cache.SaveListAsync("ayesha", [tap, Summary("Broken light", RequestStatus.Assigned)], replaceAll: true, Ct);
        await cache.SaveListAsync("bilal", [Summary("Bilal's problem")], replaceAll: true, Ct);

        var ayesha = await cache.SearchAsync("ayesha", new RequestQuery(), Ct);
        var byText = await cache.SearchAsync("ayesha", new RequestQuery(Search: "tap"), Ct);
        var byStatus = await cache.SearchAsync("ayesha", new RequestQuery(Status: RequestStatus.Assigned), Ct);
        var nobody = await cache.SearchAsync("carol", new RequestQuery(), Ct);

        Assert.Equal(2, ayesha!.Value.Items.Count);
        Assert.DoesNotContain(ayesha.Value.Items, i => i.Title.Contains("Bilal", StringComparison.Ordinal)); // another user's row is invisible
        Assert.Equal(tap.Id, Assert.Single(byText!.Value.Items).Id);
        Assert.Equal("Broken light", Assert.Single(byStatus!.Value.Items).Title);
        Assert.Null(nobody);
    }

    [Fact]
    public async Task AFullList_ReplacesTheCache_ButAFilteredListOnlyMergesIn()
    {
        var cache = new SqliteRequestCache(NewDatabase(), TimeProvider.System);
        var gone = Summary("Will disappear");
        var stays = Summary("Stays");
        await cache.SaveListAsync("ayesha", [gone, stays], replaceAll: true, Ct);

        await cache.SaveListAsync("ayesha", [stays with { Title = "Stays (filtered view)" }], replaceAll: false, Ct);
        Assert.Equal(2, (await cache.SearchAsync("ayesha", new RequestQuery(), Ct))!.Value.Items.Count);

        await cache.SaveListAsync("ayesha", [stays], replaceAll: true, Ct); // the server no longer lists "gone"
        Assert.Equal("Stays", Assert.Single((await cache.SearchAsync("ayesha", new RequestQuery(), Ct))!.Value.Items).Title);
    }
}

public sealed class ClientAgainstApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private (HttpClient Public, HttpClient Secured, InMemoryTokenStore Tokens) Clients()
    {
        var tokens = new InMemoryTokenStore();
        var publicClient = new HttpClient(factory.Server.CreateHandler()) { BaseAddress = new Uri("http://localhost/") };
        var secured = new HttpClient(new RefreshingBearerHandler(tokens, publicClient, factory.Server.CreateHandler())) { BaseAddress = new Uri("http://localhost/") };
        return (publicClient, secured, tokens);
    }

    [Fact]
    public async Task Login_StoresTheTokens_AndTheSecuredClientCanReadRequests()
    {
        var (publicClient, secured, tokens) = Clients();
        var auth = new HttpAuthApiClient(publicClient, tokens);

        var login = await auth.LoginAsync(Accounts.Ayesha, ApiFactory.Password, Ct);
        var list = await new HttpRequestReader(secured, TimeProvider.System).SearchAsync(new RequestQuery(), Ct);

        Assert.True(login.IsSuccess);
        Assert.False(string.IsNullOrEmpty(tokens.Access));
        Assert.True(list.IsSuccess);
        Assert.Equal(4, list.Value!.Items.Count); // Ayesha's own four requests
    }

    [Fact]
    public async Task AnExpiredAccessToken_IsRefreshedAutomatically_AndTheCallSucceeds()
    {
        var (publicClient, secured, tokens) = Clients();
        await new HttpAuthApiClient(publicClient, tokens).LoginAsync(Accounts.Bilal, ApiFactory.Password, Ct);
        var oldRefresh = tokens.Refresh;
        tokens.Access = Http.Jwt("x", "Resident", lifetime: TimeSpan.FromMinutes(-5)); // an expired / invalid access token

        var list = await new HttpRequestReader(secured, TimeProvider.System).SearchAsync(new RequestQuery(), Ct);

        Assert.True(list.IsSuccess);                            // the handler refreshed and replayed
        Assert.NotEqual(oldRefresh, tokens.Refresh);            // rotation: a new refresh token is now stored
        Assert.Equal(2, tokens.SaveCount);                      // login + refresh
    }

    [Fact]
    public async Task AFailedRefresh_ClearsTheSession_SoTheAppReturnsToLogin()
    {
        var (publicClient, secured, tokens) = Clients();
        await new HttpAuthApiClient(publicClient, tokens).LoginAsync(Accounts.Sara, ApiFactory.Password, Ct);
        await new HttpAuthApiClient(publicClient, tokens).LogoutAsync(Ct); // revokes the refresh token on the server and clears locally
        tokens.Access = Http.Jwt("x", "Resident", lifetime: TimeSpan.FromMinutes(-5));
        tokens.Refresh = "a-refresh-token-that-the-server-does-not-know";

        var list = await new HttpRequestReader(secured, TimeProvider.System).SearchAsync(new RequestQuery(), Ct);

        Assert.Equal(401, list.StatusCode);
        Assert.Null(tokens.Access);
        Assert.Null(tokens.Refresh);
        Assert.False(await new HttpAuthApiClient(publicClient, tokens).HasStoredSessionAsync());
    }

    [Fact]
    public async Task Logout_RevokesTheRefreshTokenOnTheServer_AndClearsTheDevice()
    {
        var (publicClient, _, tokens) = Clients();
        var auth = new HttpAuthApiClient(publicClient, tokens);
        await auth.LoginAsync(Accounts.Hassan, ApiFactory.Password, Ct);
        var refresh = tokens.Refresh!;

        var logout = await auth.LogoutAsync(Ct);
        var reuse = await publicClient.PostAsJsonAsync("api/auth/refresh", new RefreshRequest(refresh), ApiJson.Options, Ct);

        Assert.True(logout.IsSuccess);
        Assert.Null(tokens.Access);
        Assert.Null(tokens.Refresh);
        Assert.Equal(HttpStatusCode.Unauthorized, reuse.StatusCode);
    }

    [Fact]
    public async Task EndToEnd_AnOfflineDraft_IsSyncedOnce_EvenWhenTheFirstResponseWasLost()
    {
        var (publicClient, secured, tokens) = Clients();
        await new HttpAuthApiClient(publicClient, tokens).LoginAsync(Accounts.Ayesha, ApiFactory.Password, Ct);
        var session = new TokenSessionProvider(tokens);
        var database = new LocalDatabase(Path.Combine(Path.GetTempPath(), $"fixithub-e2e-{Guid.NewGuid():N}.db3"));
        var cache = new SqliteRequestCache(database, TimeProvider.System);
        var plumbing = (await new HttpCatalogApiClient(secured).ListCategoriesAsync(true, Ct)).Value!.Single(c => c.Name == "Plumbing");

        // a gateway that "loses" the first response: the server processed the call, but the client sees a timeout
        var real = new HttpSyncGateway(secured);
        var lostOnce = false;
        var gateway = new LossyGateway(real, () => !lostOnce && (lostOnce = true));
        var queue = new OfflineSyncService(database, session, gateway, cache, TimeProvider.System);
        await queue.EnqueueRequestDraftAsync(new RequestInput("E2E offline draft", "Written offline", "Flat 7", plumbing.Id, RequestPriority.Normal), Ct);

        var firstTry = await queue.SyncNowAsync(Ct);   // the response is lost: still pending
        var secondTry = await queue.SyncNowAsync(Ct);  // the retry carries the same OperationId: the server replays the stored result

        Assert.Equal(0, firstTry.Synced);
        Assert.Equal(1, secondTry.Synced);
        var mine = await new HttpRequestReader(secured, TimeProvider.System).SearchAsync(new RequestQuery(Search: "E2E offline draft"), Ct);
        Assert.Single(mine.Value!.Items);               // exactly ONE request exists: no duplicate
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
    }

    private sealed class LossyGateway(ISyncGateway inner, Func<bool> loseThisResponse) : ISyncGateway
    {
        public async Task<ApiResult<SyncOperationResult>> SendAsync(SyncOperationRequest operation, CancellationToken cancellationToken = default)
        {
            var result = await inner.SendAsync(operation, cancellationToken);
            return loseThisResponse() ? new ApiResult<SyncOperationResult>(0, "The response was lost.", null) : result;
        }
    }
}
