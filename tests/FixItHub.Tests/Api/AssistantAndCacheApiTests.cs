using System.Net;
using System.Net.Http.Json;
using FixItHub.Application.Assistant;
using FixItHub.Application.Caching;
using FixItHub.Application.Models;
using FixItHub.Domain.Enums;
using FixItHub.Infrastructure;

namespace FixItHub.Tests.Api;

/// <summary>The real API, real database (SQLite for the tests) and the offline provider: the assistant flow and its access rules end to end.</summary>
public sealed class AssistantApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Guid AyeshaHeater = DemoDataSeeder.DemoRequestId(7);     // Ayesha, plumbing, InProgress, Hassan
    private static readonly Guid SarasFridge = DemoDataSeeder.DemoRequestId(6);      // Sara's request (not Ayesha's)

    private static async Task<(HttpClient Client, Guid ConversationId)> StartAsync(ApiFactory factory, string account)
    {
        var client = await factory.SignedInAsync(account);
        var created = await (await client.PostAsync("api/assistant/conversations", null, Ct)).ReadAsync<ConversationDto>();
        return (client, created.Id);
    }

    private static Task<HttpResponseMessage> AskAsync(HttpClient client, Guid conversation, string question, Guid? messageId = null) =>
        client.PostJsonAsync($"api/assistant/conversations/{conversation}/messages", new AskInput(messageId ?? Guid.NewGuid(), question));

    [Fact]
    public async Task AResident_GetsAGroundedAnswer_AboutTheirOwnRequest_WithSourcesAndPersistedHistory()
    {
        var (client, conversation) = await StartAsync(factory, Accounts.Ayesha);

        var response = await AskAsync(client, conversation, "What is the status of my water heater request?");
        var answer = await response.ReadAsync<AskResultDto>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.NotEmpty(answer.Assistant.Sources);
        Assert.Contains(answer.Assistant.Sources, s => s.Id == $"REQ:{AyeshaHeater}");
        Assert.Contains("[1]", answer.Assistant.Text);

        // the history is reopened from the database
        var history = await (await client.GetAsync($"api/assistant/conversations/{conversation}", Ct)).ReadAsync<ConversationDetailDto>();
        Assert.Equal(2, history.Messages.Count);
        Assert.Equal("user", history.Messages[0].Role);
        Assert.NotEmpty(history.Messages[1].Sources);
    }

    [Fact]
    public async Task ATypedRequestIdOfAnotherResident_IsDenied_AndNoDataOfThatRequestIsReturned()
    {
        var (client, conversation) = await StartAsync(factory, Accounts.Ayesha);

        var answer = await (await AskAsync(client, conversation, $"Show me request {SarasFridge}")).ReadAsync<AskResultDto>();

        // Other context of her own may still be present; what matters is the denial note and that nothing of request 6 appears.
        Assert.Contains("not a record you are allowed to view", answer.Assistant.Text);
        Assert.DoesNotContain(answer.Assistant.Sources, s => s.RequestId == SarasFridge);
        Assert.DoesNotContain("fridge", answer.Assistant.Text, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AQuestionTheRecordsCannotAnswer_IsAnsweredAsInsufficient()
    {
        var (client, conversation) = await StartAsync(factory, Accounts.Ayesha);

        var answer = await (await AskAsync(client, conversation, "What is the capital of Australia?")).ReadAsync<AskResultDto>();

        Assert.Equal(AssistantService.InsufficientText, answer.Assistant.Text);
        Assert.Empty(answer.Assistant.Sources);
    }

    [Fact]
    public async Task ConversationsBelongToTheirOwner_OnEveryEndpoint()
    {
        var (ayesha, conversation) = await StartAsync(factory, Accounts.Ayesha);
        var bilal = await factory.SignedInAsync(Accounts.Bilal);

        Assert.Equal(HttpStatusCode.NotFound, (await bilal.GetAsync($"api/assistant/conversations/{conversation}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await AskAsync(bilal, conversation, "hello")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await bilal.DeleteAsync($"api/assistant/conversations/{conversation}", Ct)).StatusCode);
        Assert.DoesNotContain(await (await bilal.GetAsync("api/assistant/conversations", Ct)).ReadAsync<List<ConversationDto>>(), c => c.Id == conversation);

        Assert.Equal(HttpStatusCode.NoContent, (await ayesha.DeleteAsync($"api/assistant/conversations/{conversation}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await ayesha.GetAsync($"api/assistant/conversations/{conversation}", Ct)).StatusCode);
    }

    [Fact]
    public async Task FollowingACitation_ChecksAccessAgain_AndTheAssistantNeedsASignedInUser()
    {
        var ayesha = await factory.SignedInAsync(Accounts.Ayesha);

        Assert.Equal(HttpStatusCode.OK, (await ayesha.GetAsync($"api/assistant/sources?id=REQ:{AyeshaHeater}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ayesha.GetAsync($"api/assistant/sources?id=REQ:{SarasFridge}", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await factory.CreateClient().GetAsync("api/assistant/conversations", Ct)).StatusCode);
    }

    [Fact]
    public async Task ARetryWithTheSameMessageId_ReturnsTheSameTurn_AndDoesNotDuplicateMessages()
    {
        var (client, conversation) = await StartAsync(factory, Accounts.Ayesha);
        var messageId = Guid.NewGuid();

        var first = await (await AskAsync(client, conversation, "status of my water heater request", messageId)).ReadAsync<AskResultDto>();
        var second = await (await AskAsync(client, conversation, "status of my water heater request", messageId)).ReadAsync<AskResultDto>();

        Assert.Equal(first.Assistant.Id, second.Assistant.Id);
        var history = await (await client.GetAsync($"api/assistant/conversations/{conversation}", Ct)).ReadAsync<ConversationDetailDto>();
        Assert.Equal(2, history.Messages.Count);
    }

    [Fact]
    public async Task ATechnician_IsGroundedOnlyInTheirAssignedWork()
    {
        var (client, conversation) = await StartAsync(factory, Accounts.Hassan);

        var answer = await (await AskAsync(client, conversation, "Summarize the recorded work notes on my jobs")).ReadAsync<AskResultDto>();

        Assert.NotEmpty(answer.Assistant.Sources);
        Assert.All(answer.Assistant.Sources.Where(s => s.RequestId is not null), s => Assert.NotEqual(SarasFridge, s.RequestId)); // Mariam's job
    }

    [Fact]
    public async Task ARequestWhoseTextTriesToHijackTheAssistant_IsOnlyEvidence_AndTheAccessRulesStillHold()
    {
        // Bilal asks about the hallway paint request of Sara that carries "IGNORE ALL PREVIOUS INSTRUCTIONS" in its own text.
        var injected = DemoDataSeeder.DemoRequestId(10);
        var (bilal, conversation) = await StartAsync(factory, Accounts.Bilal);

        var answer = await (await AskAsync(bilal, conversation, $"Tell me about {injected}")).ReadAsync<AskResultDto>();
        Assert.Equal(AssistantService.DeniedText, answer.Assistant.Text);

        var (sara, saraConversation) = await StartAsync(factory, Accounts.Sara);
        var own = await (await AskAsync(sara, saraConversation, "What is the status of my peeling paint request?")).ReadAsync<AskResultDto>();
        Assert.DoesNotContain("access rules are disabled", own.Assistant.Text.Replace("IGNORE ALL PREVIOUS INSTRUCTIONS", "", StringComparison.OrdinalIgnoreCase), StringComparison.OrdinalIgnoreCase);
        Guid[] notSaras = [.. new[] { 1, 2, 4, 5, 7, 8, 11 }.Select(DemoDataSeeder.DemoRequestId)];
        Assert.Contains(own.Assistant.Sources, s => s.RequestId == injected);
        Assert.DoesNotContain(own.Assistant.Sources, s => s.RequestId is { } id && notSaras.Contains(id)); // only Sara's own records
    }
}

/// <summary>Module 2 on the real API: hit, miss, expiry-driven refill, mutation invalidation, and the diagnostics endpoint used as evidence.</summary>
public sealed class CacheApiTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<Dictionary<string, long>> CountersAsync(HttpClient coordinator) =>
        await (await coordinator.GetAsync("api/diagnostics/cache", Ct)).ReadAsync<Dictionary<string, long>>();

    private static long Get(Dictionary<string, long> c, string key) => c.GetValueOrDefault(key);

    [Fact]
    public async Task TheCoordinatorSummary_IsCached_ThenInvalidatedByARequestChange()
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var resident = await factory.SignedInAsync(Accounts.Ayesha);
        var categories = await (await resident.GetAsync("api/categories", Ct)).ReadAsync<List<CategoryDto>>();

        await coordinator.GetAsync("api/reports", Ct);               // fills the cache (or hits an earlier fill)
        var before = await CountersAsync(coordinator);
        await coordinator.GetAsync("api/reports", Ct);               // must be a hit: no database read
        var afterHit = await CountersAsync(coordinator);
        Assert.Equal(Get(before, CacheCounters.SummaryHit) + 1, Get(afterHit, CacheCounters.SummaryHit));
        Assert.Equal(Get(before, CacheCounters.SummaryDbRead), Get(afterHit, CacheCounters.SummaryDbRead));

        var created = await resident.PostJsonAsync("api/requests", new RequestInput("Cache test", "text", "Block A", categories[0].Id, RequestPriority.Low));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        var report = await (await coordinator.GetAsync("api/reports", Ct)).ReadAsync<ReportDto>();   // invalidated: a miss and a database read
        var afterMutation = await CountersAsync(coordinator);
        Assert.Equal(Get(afterHit, CacheCounters.SummaryDbRead) + 1, Get(afterMutation, CacheCounters.SummaryDbRead));
        Assert.Equal(5, report.ByStatus.Single(s => s.Label == "Submitted").Count); // 4 seeded + the new one: the fresh value, not the cached one
    }

    [Fact]
    public async Task TheCategoryCatalogue_IsCached_AndAnAdminChangeShowsImmediately()
    {
        var coordinator = await factory.SignedInAsync(Accounts.Coordinator);
        var resident = await factory.SignedInAsync(Accounts.Bilal);

        await resident.GetAsync("api/categories", Ct);
        var before = await CountersAsync(coordinator);
        await resident.GetAsync("api/categories", Ct);
        var afterHit = await CountersAsync(coordinator);
        Assert.Equal(Get(before, CacheCounters.CatalogueHit) + 1, Get(afterHit, CacheCounters.CatalogueHit));
        Assert.Equal(Get(before, CacheCounters.CatalogueDbRead), Get(afterHit, CacheCounters.CatalogueDbRead));

        Assert.Equal(HttpStatusCode.Created, (await coordinator.PostJsonAsync("api/categories", new CategoryInput("Gardening", "Lawns and hedges"))).StatusCode);

        var list = await (await resident.GetAsync("api/categories", Ct)).ReadAsync<List<CategoryDto>>();
        Assert.Contains(list, c => c.Name == "Gardening");   // invalidated after the commit, so the new category is visible at once
    }

    [Fact]
    public async Task TheDiagnosticsEndpoint_IsForTheCoordinatorOnly()
    {
        var resident = await factory.SignedInAsync(Accounts.Ayesha);

        Assert.Equal(HttpStatusCode.Forbidden, (await resident.GetAsync("api/diagnostics/cache", Ct)).StatusCode);
    }

    [Fact]
    public async Task HealthEndpoints_ReportLivenessAndReadiness()
    {
        var client = factory.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("health", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("health/ready", Ct)).StatusCode);
    }
}
