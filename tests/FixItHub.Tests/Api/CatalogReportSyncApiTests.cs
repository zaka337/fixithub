using System.Net;
using System.Text.Json;
using FixItHub.Application.Models;
using FixItHub.Domain.Enums;
using FixItHub.Infrastructure.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using FixItHub.Infrastructure.Persistence;

namespace FixItHub.Tests.Api;

/// <summary>Module 2 (categories and technicians), the reports (Module 4) and the EF Core evidence (no N+1).</summary>
public sealed class CatalogApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ACoordinator_AddsListsEditsAndDeletesCategories_WithUniqueNamesIgnoringCase()
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);

        var created = await coordinator.PostJsonAsync("api/categories", new CategoryInput("Gardening", "Lawns and hedges."));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var category = await created.ReadAsync<CategoryDto>();

        Assert.Equal(HttpStatusCode.Conflict, (await coordinator.PostJsonAsync("api/categories", new CategoryInput("gardening", "dup"))).StatusCode);  // ignoring case
        Assert.Equal(HttpStatusCode.BadRequest, (await coordinator.PostJsonAsync("api/categories", new CategoryInput(" ", "x"))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await coordinator.PutJsonAsync($"api/categories/{category.Id}", new CategoryInput("Garden Care", "Lawns."))).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await coordinator.PutJsonAsync($"api/categories/{category.Id}", new CategoryInput("PLUMBING", "x"))).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await coordinator.DeleteAsync($"api/categories/{category.Id}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await coordinator.DeleteAsync($"api/categories/{category.Id}", Ct)).StatusCode);
    }

    [Fact]
    public async Task ACategoryUsedByARequest_CannotBeDeleted_ButCanBeDeactivated_AndTheHistoryStaysIntact()
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var all = await (await coordinator.GetAsync("api/categories?activeOnly=false", Ct)).ReadAsync<List<CategoryDto>>();
        var painting = all.Single(c => c.Name == "Painting"); // referenced by a seeded (cancelled) request
        Assert.True(painting.RequestCount > 0);

        var delete = await coordinator.DeleteAsync($"api/categories/{painting.Id}", Ct);
        Assert.Equal(HttpStatusCode.Conflict, delete.StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await coordinator.PutJsonAsync($"api/categories/{painting.Id}", new CategoryInput("Painting", painting.Description, false))).StatusCode);
        var requests = await coordinator.ListRequestsAsync($"?categoryId={painting.Id}");
        Assert.NotEmpty(requests); // the existing request history is intact

        var residentView = await (await (await factory.SignedInAsync(Accounts.Ayesha)).GetAsync("api/categories", Ct)).ReadAsync<List<CategoryDto>>();
        Assert.DoesNotContain(residentView, c => c.Name == "Painting"); // residents only see active categories
    }

    [Fact]
    public async Task Technicians_AreSearchedAndFilteredOnTheServer_ByNameCategoryAndAvailability()
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var categories = await (await coordinator.GetAsync("api/categories", Ct)).ReadAsync<List<CategoryDto>>();
        var plumbing = categories.Single(c => c.Name == "Plumbing");
        var appliance = categories.Single(c => c.Name == "Appliance Repair");

        var byName = await (await coordinator.GetAsync("api/technicians?name=mar", Ct)).ReadAsync<List<TechnicianDto>>();
        var byPlumbing = await (await coordinator.GetAsync($"api/technicians?categoryId={plumbing.Id}", Ct)).ReadAsync<List<TechnicianDto>>();
        var byAppliance = await (await coordinator.GetAsync($"api/technicians?categoryId={appliance.Id}&available=true", Ct)).ReadAsync<List<TechnicianDto>>();
        var nobody = await (await coordinator.GetAsync("api/technicians?name=zzz", Ct)).ReadAsync<List<TechnicianDto>>();

        Assert.Equal(["Mariam Yousaf"], byName.Select(t => t.DisplayName));
        Assert.Equal(["Hassan Raza"], byPlumbing.Select(t => t.DisplayName));
        Assert.Equal(["Mariam Yousaf"], byAppliance.Select(t => t.DisplayName));
        Assert.Empty(nobody);
        Assert.All(byName, t => Assert.False(string.IsNullOrEmpty(t.Email)));
    }

    [Fact]
    public async Task EditingATechnician_ChangesDetailsAndSkills_WithoutDuplicatePairs()
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var categories = await (await coordinator.GetAsync("api/categories", Ct)).ReadAsync<List<CategoryDto>>();
        var technicians = await (await coordinator.GetAsync("api/technicians", Ct)).ReadAsync<List<TechnicianDto>>();
        var mariam = technicians.Single(t => t.DisplayName == "Mariam Yousaf");
        var plumbing = categories.Single(c => c.Name == "Plumbing");
        var appliance = categories.Single(c => c.Name == "Appliance Repair");

        // the same category listed twice is stored once (the pair is unique)
        var response = await coordinator.PutJsonAsync($"api/technicians/{mariam.Id}",
            new TechnicianUpdateInput("Mariam Y.", "0322-0000000", true, [plumbing.Id, plumbing.Id, appliance.Id]));
        var updated = await response.ReadAsync<TechnicianDto>();

        Assert.Equal("Mariam Y.", updated.DisplayName);
        Assert.Equal(["Appliance Repair", "Plumbing"], updated.Categories.Select(c => c.Name));
        var links = await factory.WithDbAsync(db => db.TechnicianCategories.CountAsync(l => l.TechnicianProfileId == mariam.Id, Ct));
        Assert.Equal(2, links);

        Assert.Equal(HttpStatusCode.BadRequest, (await coordinator.PutJsonAsync($"api/technicians/{mariam.Id}", new TechnicianUpdateInput("", "1", true, []))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await coordinator.PutJsonAsync($"api/technicians/{mariam.Id}", new TechnicianUpdateInput("Mariam Y.", "1", true, [Guid.NewGuid()]))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await coordinator.PutJsonAsync($"api/technicians/{Guid.NewGuid()}", new TechnicianUpdateInput("X", "1", true, []))).StatusCode);
    }

    [Fact]
    public async Task TheDatabase_RejectsADuplicateTechnicianCategoryPair()
    {
        var pair = await factory.WithDbAsync(db => db.TechnicianCategories.AsNoTracking().FirstAsync(Ct));

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => factory.WithDbAsync(async db =>
        {
            db.TechnicianCategories.Add(new FixItHub.Domain.Entities.TechnicianCategory { TechnicianProfileId = pair.TechnicianProfileId, ServiceCategoryId = pair.ServiceCategoryId });
            return await db.SaveChangesAsync(Ct);
        }));

        Assert.NotNull(error);
    }
}

/// <summary>Counts the SQL commands EF Core sends, to PROVE that a list is built by one query and not one query per row.</summary>
internal sealed class CommandCounter : DbCommandInterceptor
{
    public int Commands { get; private set; }

    public override DbDataReader ReaderExecuted(DbCommand command, CommandExecutedEventData eventData, DbDataReader result)
    {
        Commands++;
        return result;
    }

    public override ValueTask<DbDataReader> ReaderExecutedAsync(DbCommand command, CommandExecutedEventData eventData, DbDataReader result, CancellationToken cancellationToken = default)
    {
        Commands++;
        return ValueTask.FromResult(result);
    }
}

public sealed class ReportCountsTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheCoordinatorReport_CountsByStatusAndCategory_AndEachTechniciansCompletedWorkAndMinutes()
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);

        var report = await (await coordinator.GetAsync("api/reports", Ct)).ReadAsync<ReportDto>();

        // The seed has 11 requests: 4 Submitted (one carries a prompt-injection text), 2 Assigned, 2 InProgress, 2 Completed, 1 Cancelled.
        Assert.Equal([4, 2, 2, 2, 1], report.ByStatus.Select(s => s.Count));
        Assert.Equal(11, report.ByStatus.Sum(s => s.Count));
        Assert.Equal(4, report.ByCategory.Single(c => c.Label == "Plumbing").Count);
        Assert.Equal(0, report.ByCategory.Single(c => c.Label == "Carpentry").Count);

        var hassan = report.Technicians.Single(t => t.DisplayName == "Hassan Raza");
        var mariam = report.Technicians.Single(t => t.DisplayName == "Mariam Yousaf");
        Assert.Equal(2, hassan.CompletedCount);          // completion count comes from Completed requests only
        Assert.Equal(0, mariam.CompletedCount);          // Mariam has one InProgress and one Assigned request, none completed
        Assert.Equal(170, hassan.TotalMinutes);          // 30 + 15 + 90 + 35
        Assert.Equal(60, mariam.TotalMinutes);         // 40 + the 20-minute note that carries the stored prompt-injection text
        Assert.Equal(230, report.TotalMinutes);
    }

}

/// <summary>Uses its own database (its own fixture), because it changes the data.</summary>
public sealed class ReportChangesTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheReport_ChangesWhenRequestsChange()
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var before = await (await coordinator.GetAsync("api/reports", Ct)).ReadAsync<ReportDto>();
        var hassanId = (await (await coordinator.GetAsync("api/technicians?name=hassan", Ct)).ReadAsync<List<TechnicianDto>>()).Single().Id;
        var assigned = (await coordinator.ListRequestsAsync("?status=Assigned")).First(r => r.CategoryName == "Plumbing");
        var hassan = await factory.SignedInAsync(Accounts.Hassan);

        await hassan.PostAsync($"api/requests/{assigned.Id}/start", null, Ct);
        await hassan.PostJsonAsync($"api/requests/{assigned.Id}/complete", new CompleteInput("Done.", "Fixed the pipe.", 20));
        var after = await (await coordinator.GetAsync("api/reports", Ct)).ReadAsync<ReportDto>();

        Assert.Equal(before.Technicians.Single(t => t.TechnicianId == hassanId).CompletedCount + 1, after.Technicians.Single(t => t.TechnicianId == hassanId).CompletedCount);
        Assert.Equal(before.TotalMinutes + 20, after.TotalMinutes);
    }

}

public sealed class QueryEvidenceTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ListsAreBuiltByOneQuery_NotOneQueryPerRow_AndEagerLoadingIsOneQueryToo()
    {
        _ = factory.Services; // starts the API once, which creates and seeds this fixture's database
        var counter = new CommandCounter();
        var options = new DbContextOptionsBuilder<FixItHubDbContext>().UseSqlite(factory.ConnectionString).AddInterceptors(counter).Options;
        await using var db = new FixItHubDbContext(options);
        var queries = new RequestQueries(db);
        var technicians = new TechnicianRepository(db);

        counter.ResetFor(0);
        var list = await queries.SearchAsync(new FixItHub.Application.Abstractions.RequestScope(FixItHub.Domain.Common.Roles.Coordinator, "x", null), new RequestQuery(), Ct);
        var requestListCommands = counter.Commands;

        var before = counter.Commands;
        var techs = await technicians.SearchAsync(null, null, null, Ct);
        var technicianListCommands = counter.Commands - before;

        before = counter.Commands;
        var loaded = await technicians.GetByIdAsync(techs[0].Id, Ct); // Include + ThenInclude
        var eagerCommands = counter.Commands - before;

        Assert.Equal(11, list.Count);
        Assert.Equal(1, requestListCommands);                 // 11 rows, 1 SQL command (category, technician and resident names are joined in)
        Assert.Equal(1, technicianListCommands);              // 2 technicians with their skills: still 1 command
        Assert.Equal(1, eagerCommands);                       // technician + join rows + categories: 1 command
        Assert.All(loaded!.TechnicianCategories, link => Assert.NotNull(link.ServiceCategory)); // loaded without extra queries
        Assert.Equal(1, counter.Commands - before);
    }
}

internal static class CommandCounterExtensions
{
    public static void ResetFor(this CommandCounter counter, int _) { /* the counter starts at zero for a new context */ }
}

/// <summary>Module 5, server side: idempotent replay, revalidation and stale-note conflicts.</summary>
public sealed class SyncApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly JsonSerializerOptions Web = ApiFactory.Json;

    private static SyncOperationRequest Create(Guid operationId, RequestInput input) =>
        new(operationId, SyncOperationTypes.CreateRequest, JsonSerializer.Serialize(input, Web), DateTime.UtcNow);

    private static SyncOperationRequest Note(Guid operationId, Guid requestId, string note, int minutes) =>
        new(operationId, SyncOperationTypes.AddWorkNote, JsonSerializer.Serialize(new AddWorkNotePayload(requestId, note, minutes), Web), DateTime.UtcNow);

    private async Task<Guid> PlumbingAsync()
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        return (await (await coordinator.GetAsync("api/categories", Ct)).ReadAsync<List<CategoryDto>>()).Single(c => c.Name == "Plumbing").Id;
    }

    private static async Task<SyncOperationResult> SendAsync(HttpClient client, SyncOperationRequest operation)
    {
        var response = await client.PostJsonAsync("api/sync/operations", operation);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await response.ReadAsync<SyncOperationResult>();
    }

    [Fact]
    public async Task ReplayingTheSameOperation_NeverCreatesADuplicate_AndReturnsTheRecordedResult()
    {
        var ayesha = await factory.SignedInAsync(Accounts.Ayesha);
        var operationId = Guid.NewGuid();
        var draft = Create(operationId, new RequestInput("Offline draft", "Written offline.", "Flat 9", await PlumbingAsync(), RequestPriority.Normal));

        var first = await SendAsync(ayesha, draft);
        var lostResponseRetry = await SendAsync(ayesha, draft);

        Assert.Equal(201, first.StatusCode);
        Assert.False(first.Replayed);
        Assert.Equal(201, lostResponseRetry.StatusCode);
        Assert.True(lostResponseRetry.Replayed);
        Assert.Equal(first.EntityId, lostResponseRetry.EntityId);
        var matching = (await ayesha.ListRequestsAsync("?search=Offline%20draft")).Count;
        Assert.Equal(1, matching);
        var stored = await factory.WithDbAsync(db => db.ProcessedOperations.CountAsync(o => o.OperationId == operationId, Ct));
        Assert.Equal(1, stored);
    }

    [Fact]
    public async Task AnOfflineDraft_IsRevalidatedOnTheServer_LikeAnOnlineRequest()
    {
        var ayesha = await factory.SignedInAsync(Accounts.Ayesha);
        var invalid = Create(Guid.NewGuid(), new RequestInput("", "no title", "Flat 9", await PlumbingAsync(), RequestPriority.Normal));
        var inactiveCategory = Create(Guid.NewGuid(), new RequestInput("t", "d", "l", Guid.NewGuid(), RequestPriority.Normal));
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);

        Assert.Equal(400, (await SendAsync(ayesha, invalid)).StatusCode);
        Assert.Equal(400, (await SendAsync(ayesha, inactiveCategory)).StatusCode);
        Assert.Equal(403, (await SendAsync(coordinator, Create(Guid.NewGuid(), new RequestInput("t", "d", "l", await PlumbingAsync(), RequestPriority.Low)))).StatusCode); // not a resident
        Assert.Equal(400, (await SendAsync(ayesha, new SyncOperationRequest(Guid.NewGuid(), "Nonsense", "{}", DateTime.UtcNow))).StatusCode);
    }

    private async Task<(Guid RequestId, HttpClient Hassan)> InProgressForHassanAsync()
    {
        var sara = await factory.SignedInAsync(Accounts.Sara);
        var created = await (await sara.PostJsonAsync("api/requests", new RequestInput("Sync target", "d", "Flat 3", await PlumbingAsync(), RequestPriority.Normal))).ReadAsync<RequestDetailDto>();
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var hassanId = (await (await coordinator.GetAsync("api/technicians?name=hassan", Ct)).ReadAsync<List<TechnicianDto>>()).Single().Id;
        await coordinator.PostJsonAsync($"api/requests/{created.Id}/assign", new AssignInput(hassanId));
        var hassan = await factory.SignedInAsync(Accounts.Hassan);
        await hassan.PostAsync($"api/requests/{created.Id}/start", null, Ct);
        return (created.Id, hassan);
    }

    [Fact]
    public async Task AnOfflineWorkNote_IsSavedOnce_EvenWhenSentTwice()
    {
        var (requestId, hassan) = await InProgressForHassanAsync();
        var operation = Note(Guid.NewGuid(), requestId, "Noted offline.", 25);

        var first = await SendAsync(hassan, operation);
        var retry = await SendAsync(hassan, operation);

        Assert.Equal(201, first.StatusCode);
        Assert.True(retry.Replayed);
        var detail = await (await hassan.GetAsync($"api/requests/{requestId}", Ct)).ReadAsync<RequestDetailDto>();
        Assert.Single(detail.WorkUpdates);
        Assert.Equal(25, detail.TotalMinutes);
    }

    [Fact]
    public async Task AStaleNote_ForACompletedRequest_IsRejectedAsAConflict_AndNotApplied()
    {
        var (requestId, hassan) = await InProgressForHassanAsync();
        await hassan.PostJsonAsync($"api/requests/{requestId}/complete", new CompleteInput("Finished online.", "Final note.", 10)); // completed while the note sat offline
        var stale = Note(Guid.NewGuid(), requestId, "My offline note.", 99);

        var first = await SendAsync(hassan, stale);
        var replay = await SendAsync(hassan, stale);

        Assert.Equal(409, first.StatusCode);
        Assert.Equal(409, replay.StatusCode);           // the conflict is remembered: a retry never turns into a success
        Assert.True(replay.Replayed);
        var detail = await (await hassan.GetAsync($"api/requests/{requestId}", Ct)).ReadAsync<RequestDetailDto>();
        Assert.Single(detail.WorkUpdates);              // only the final online note; the stale one was not applied
        Assert.Equal(10, detail.TotalMinutes);
    }

    [Fact]
    public async Task AStaleNote_ForARequestReassignedWhileOffline_IsAConflict()
    {
        var (requestId, hassan) = await InProgressForHassanAsync();
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var mariamId = (await (await coordinator.GetAsync("api/technicians?name=mariam", Ct)).ReadAsync<List<TechnicianDto>>()).Single().Id;
        var electrical = (await (await coordinator.GetAsync("api/categories", Ct)).ReadAsync<List<CategoryDto>>()).Single(c => c.Name == "Electrical");
        // make the request reassignable to Mariam by giving the request an Electrical category through a new Assigned state is not possible
        // once InProgress, so reassign via the database to simulate "reassigned while offline".
        await factory.WithDbAsync(async db =>
        {
            await db.Requests.Where(r => r.Id == requestId).ExecuteUpdateAsync(set => set.SetProperty(r => r.TechnicianProfileId, mariamId), Ct);
            return electrical.Id;
        });

        var result = await SendAsync(hassan, Note(Guid.NewGuid(), requestId, "Stale.", 5));

        Assert.Equal(409, result.StatusCode);
    }

    [Fact]
    public async Task AnOperationIdCannotBeReplayedByAnotherUser()
    {
        var ayesha = await factory.SignedInAsync(Accounts.Ayesha);
        var bilal = await factory.SignedInAsync(Accounts.Bilal);
        var operation = Create(Guid.NewGuid(), new RequestInput("Mine", "d", "l", await PlumbingAsync(), RequestPriority.Low));

        await SendAsync(ayesha, operation);
        var other = await SendAsync(bilal, operation);

        Assert.Equal(403, other.StatusCode);
        Assert.Empty(await bilal.ListRequestsAsync("?search=Mine"));
    }
}
