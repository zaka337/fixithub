using Bunit;
using FixItHub.Application.Abstractions;
using FixItHub.Application.Assistant;
using FixItHub.Application.Models;
using FixItHub.Domain.Enums;
using FixItHub.UI.Components.Assistant;
using FixItHub.UI.Components.Shared;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace FixItHub.Tests.Components;

/// <summary>Module 4 bUnit tests for the shared Razor class library. Readers and the assistant API are mocks: no network, no containers, no AI provider.</summary>
public sealed class UiComponentTests : BunitContext
{
    private static RequestSummaryDto Summary(string title) =>
        new(Guid.NewGuid(), title, "Block A", Guid.NewGuid(), "Plumbing", RequestPriority.Normal, RequestStatus.Submitted, "Ayesha Khan", null, null, DateTime.UtcNow);

    private static ApiResult<RequestListView> Ok(DataSource source, bool stale, string? notice, params RequestSummaryDto[] items) =>
        new(200, "OK", new RequestListView(items, source != DataSource.Remote, new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc), source, stale, notice));

    private IRenderedComponent<RequestListPanel> RenderPanel(Mock<IRequestReader> reader)
    {
        Services.AddSingleton(reader.Object);
        return Render<RequestListPanel>();
    }

    [Fact]
    public void ListPanel_ShowsTheSpinnerWhileLoading_ThenTheItemsAndTheRemoteBadge()
    {
        var gate = new TaskCompletionSource<ApiResult<RequestListView>>();
        var reader = new Mock<IRequestReader>();
        reader.Setup(r => r.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>(), It.IsAny<ReadOptions?>())).Returns(gate.Task);

        var cut = RenderPanel(reader);
        Assert.Contains("Loading", cut.Markup);

        gate.SetResult(Ok(DataSource.Remote, false, null, Summary("Leaking tap")));
        cut.WaitForAssertion(() => Assert.Contains("Leaking tap", cut.Markup));
        Assert.Equal("Remote", cut.Find("#data-source-badge .dsb-label").TextContent);
        Assert.DoesNotContain("stale", cut.Find("#data-source-badge").TextContent);
    }

    [Fact]
    public void ListPanel_WhenOffline_ShowsTheStaleLabelWithTheRetrievalTime_AndTheOfflineBanner()
    {
        var reader = new Mock<IRequestReader>();
        reader.Setup(r => r.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>(), It.IsAny<ReadOptions?>()))
            .ReturnsAsync(Ok(DataSource.OfflineStale, true, "The server did not respond: showing saved data.", Summary("Saved copy")));

        var cut = RenderPanel(reader);

        cut.WaitForAssertion(() => Assert.Contains("Saved copy", cut.Markup));
        Assert.Equal("Offline / Stale", cut.Find("#data-source-badge .dsb-label").TextContent);
        Assert.Contains("stale", cut.Find("#data-source-badge").TextContent);
        Assert.Contains("retrieved 2026-12-01", cut.Find("#data-source-badge").TextContent.Replace("  ", " "));
        Assert.Contains("did not respond", cut.Find("#cached-banner").TextContent);
    }

    [Fact]
    public void ListPanel_WithNoLocalData_ShowsTheEmptyStateMessage_NotAnEndlessSpinner()
    {
        var reader = new Mock<IRequestReader>();
        reader.Setup(r => r.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>(), It.IsAny<ReadOptions?>()))
            .ReturnsAsync(Ok(DataSource.OfflineStale, true, "You are offline and nothing has been saved on this device yet."));

        var cut = RenderPanel(reader);

        cut.WaitForAssertion(() => Assert.Contains("nothing has been saved", cut.Find("#empty-state").TextContent));
        Assert.Empty(cut.FindAll(".spinner, [role=progressbar]"));
    }

    [Fact]
    public void ListPanel_WhenTheApiFails_ShowsTheError_StopsTheSpinner_AndRetryLoadsAgain()
    {
        var calls = 0;
        var reader = new Mock<IRequestReader>();
        reader.Setup(r => r.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>(), It.IsAny<ReadOptions?>()))
            .ReturnsAsync(() => ++calls == 1 ? new ApiResult<RequestListView>(0, "Cannot reach the API.", null) : Ok(DataSource.Remote, false, null, Summary("Back online")));

        var cut = RenderPanel(reader);
        cut.WaitForAssertion(() => Assert.Contains("Cannot reach the API.", cut.Markup));
        Assert.DoesNotContain("Loading requests", cut.Markup);

        cut.Find("#retry-button").Click();

        cut.WaitForAssertion(() => Assert.Contains("Back online", cut.Markup));
        Assert.Equal(2, calls);
    }

    [Fact]
    public void ListPanel_ThrownException_StillStopsTheSpinner()
    {
        var reader = new Mock<IRequestReader>();
        reader.Setup(r => r.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>(), It.IsAny<ReadOptions?>())).ThrowsAsync(new HttpRequestException("socket closed"));

        var cut = RenderPanel(reader);

        cut.WaitForAssertion(() => Assert.Contains("could not be loaded", cut.Markup));
        Assert.DoesNotContain("Loading requests", cut.Markup);
    }

    [Fact]
    public void RefreshButton_AsksTheReaderToBypassTheCache()
    {
        var reader = new Mock<IRequestReader>();
        reader.Setup(r => r.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>(), It.IsAny<ReadOptions?>())).ReturnsAsync(Ok(DataSource.LocalCache, false, null, Summary("A")));
        var cut = RenderPanel(reader);
        cut.WaitForAssertion(() => Assert.Equal("Local Cache", cut.Find("#data-source-badge .dsb-label").TextContent));

        cut.Find("#refresh-button").Click();

        reader.Verify(r => r.SearchAsync(It.IsAny<RequestQuery>(), It.IsAny<CancellationToken>(), It.Is<ReadOptions?>(o => o != null && o.ForceRefresh)), Times.Once);
    }

    // ---- assistant ----

    private static ChatMessageDto Message(string role, string text, params SourceRefDto[] sources) => new(Guid.NewGuid(), role, text, DateTime.UtcNow, sources);

    [Fact]
    public void Assistant_ShowsPersistedHistory_WithSources_AndSafelyRenderedMarkdown()
    {
        var conversationId = Guid.NewGuid();
        var assistant = new Mock<IAssistantApiClient>();
        assistant.Setup(a => a.GetConversationAsync(conversationId, It.IsAny<CancellationToken>())).ReturnsAsync(new ApiResult<ConversationDetailDto>(200, "OK",
            new ConversationDetailDto(new ConversationDto(conversationId, "Tap", DateTime.UtcNow, DateTime.UtcNow), [
                Message("user", "Is my <b>tap</b> fixed?"),
                Message("assistant", "**Yes** [1] <script>alert(1)</script> [x](javascript:alert(1))", new SourceRefDto("REQ:1", "request", "Leaking kitchen tap", Guid.NewGuid()))])));
        Services.AddSingleton(assistant.Object);

        var cut = Render<AssistantChat>(p => p.Add(c => c.ConversationId, conversationId));

        cut.WaitForAssertion(() => Assert.Equal(2, cut.FindAll(".chat-message").Count));
        Assert.Contains("<strong>Yes</strong>", cut.Markup);
        Assert.DoesNotContain("<script>", cut.Markup);
        Assert.DoesNotContain("javascript:", cut.Markup);
        Assert.Contains("Leaking kitchen tap", cut.Find(".source-list").TextContent);
        Assert.Contains("&lt;b&gt;tap&lt;/b&gt;", cut.Find("[data-role=user] .chat-text").InnerHtml); // the user's own text is never treated as HTML
    }

    [Fact]
    public void Assistant_WhenSendingFails_KeepsTheQuestion_ShowsRetry_AndTheRetryReusesTheSameMessageId()
    {
        var conversationId = Guid.NewGuid();
        var ids = new List<Guid>();
        var assistant = new Mock<IAssistantApiClient>();
        assistant.Setup(a => a.GetConversationAsync(conversationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<ConversationDetailDto>(200, "OK", new ConversationDetailDto(new ConversationDto(conversationId, "New", DateTime.UtcNow, DateTime.UtcNow), [])));
        assistant.Setup(a => a.AskAsync(conversationId, It.IsAny<AskInput>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync((Guid _, AskInput input, CancellationToken _) =>
            {
                ids.Add(input.ClientMessageId);
                return ids.Count == 1
                    ? new ApiResult<AskResultDto>(503, "The assistant is not available.", null)
                    : new ApiResult<AskResultDto>(200, "OK", new AskResultDto(Message("user", input.Question), Message("assistant", "Done [1].")));
            });
        Services.AddSingleton(assistant.Object);
        var cut = Render<AssistantChat>(p => p.Add(c => c.ConversationId, conversationId));
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("#question-box")));

        cut.Find("#question-box").Input("status of my tap");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.Contains("not available", cut.Markup));
        Assert.Contains("status of my tap", cut.Find("[data-role=pending]").TextContent);   // the question is preserved on screen
        cut.Find("#retry-button").Click();

        cut.WaitForAssertion(() => Assert.Contains("Done", cut.Markup));
        Assert.Equal(2, ids.Count);
        Assert.Equal(ids[0], ids[1]);                                                       // the same client message id, so the server never duplicates it
        Assert.Empty(cut.FindAll("[data-role=pending]"));
    }

    [Fact]
    public void Assistant_DisablesTheInputWhileASendIsInFlight()
    {
        var conversationId = Guid.NewGuid();
        var gate = new TaskCompletionSource<ApiResult<AskResultDto>>();
        var assistant = new Mock<IAssistantApiClient>();
        assistant.Setup(a => a.GetConversationAsync(conversationId, It.IsAny<CancellationToken>()))
            .ReturnsAsync(new ApiResult<ConversationDetailDto>(200, "OK", new ConversationDetailDto(new ConversationDto(conversationId, "New", DateTime.UtcNow, DateTime.UtcNow), [])));
        assistant.Setup(a => a.AskAsync(conversationId, It.IsAny<AskInput>(), It.IsAny<CancellationToken>())).Returns(gate.Task);
        Services.AddSingleton(assistant.Object);
        var cut = Render<AssistantChat>(p => p.Add(c => c.ConversationId, conversationId));
        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("#question-box")));

        cut.Find("#question-box").Input("hello");
        cut.Find("form").Submit();

        cut.WaitForAssertion(() => Assert.NotNull(cut.Find("#chat-sending")));
        Assert.True(cut.Find("#question-box").HasAttribute("disabled"));
        Assert.True(cut.Find("#send-button").HasAttribute("disabled"));
    }

    [Fact]
    public void ConversationList_RaisesSelectAndDelete_WithTheRightIdentifier()
    {
        var first = new ConversationDto(Guid.NewGuid(), "First", DateTime.UtcNow, DateTime.UtcNow);
        Guid? selected = null, deleted = null;

        var cut = Render<ConversationList>(p => p
            .Add(c => c.Conversations, [first])
            .Add(c => c.OnSelect, id => selected = id)
            .Add(c => c.OnDelete, id => deleted = id));

        Assert.Contains("First", cut.Markup);
        cut.Find(".conversation-open").Click();
        cut.Find(".conversation-delete").Click();
        Assert.Null(deleted);                 // a confirmation comes first
        cut.Find("#confirm-yes").Click();

        Assert.Equal(first.Id, selected);
        Assert.Equal(first.Id, deleted);
    }

    [Fact]
    public void DataSourceBadge_LabelsEachSource()
    {
        Assert.Equal("Remote", Render<DataSourceBadge>(p => p.Add(c => c.Source, DataSource.Remote)).Find(".dsb-label").TextContent);
        Assert.Equal("Local Cache", Render<DataSourceBadge>(p => p.Add(c => c.Source, DataSource.LocalCache)).Find(".dsb-label").TextContent);
        var stale = Render<DataSourceBadge>(p => p.Add(c => c.Source, DataSource.OfflineStale).Add(c => c.IsStale, true));
        Assert.Equal("Offline / Stale", stale.Find(".dsb-label").TextContent);
        Assert.Contains("stale", stale.Find(".dsb-stale").TextContent);
    }
}
