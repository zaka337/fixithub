using FixItHub.Application.Abstractions;
using FixItHub.Application.Assistant;
using FixItHub.Application.Models;
using FixItHub.Domain.Enums;

namespace FixItHub.Infrastructure.Client.Http;

/// <summary>Register, login and logout. Uses the PUBLIC client (no handler): these calls carry no token and are never retried.</summary>
public sealed class HttpAuthApiClient(HttpClient publicClient, ITokenStore tokens) : IAuthApiClient
{
    public Task<ApiResult> RegisterAsync(string email, string password, string? displayName, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync(publicClient, HttpMethod.Post, "api/auth/register", new RegisterRequest(email, password, displayName), cancellationToken);

    public async Task<ApiResult> LoginAsync(string email, string password, CancellationToken cancellationToken = default)
    {
        var result = await ApiCaller.SendAsync<TokenResponse>(publicClient, HttpMethod.Post, "api/auth/login", new LoginRequest(email, password), cancellationToken);
        if (!result.IsSuccess || result.Value is null)
        {
            return new ApiResult(result.StatusCode, result.Message);
        }

        await tokens.SaveAsync(result.Value); // SecureStorage on the device; the tokens are never returned to the screen
        return new ApiResult(result.StatusCode, "Signed in.");
    }

    public async Task<ApiResult> LogoutAsync(CancellationToken cancellationToken = default)
    {
        var refresh = await tokens.GetRefreshTokenAsync();
        var result = string.IsNullOrWhiteSpace(refresh)
            ? new ApiResult(204, "Signed out on this device.")
            : await ApiCaller.SendAsync(publicClient, HttpMethod.Post, "api/auth/logout", new RefreshRequest(refresh), cancellationToken);

        await tokens.ClearAsync(); // whatever the network said, this device forgets both tokens
        return result;
    }

    public async Task<bool> HasStoredSessionAsync() => !string.IsNullOrWhiteSpace(await tokens.GetAccessTokenAsync());
}

public sealed class HttpCatalogApiClient(HttpClient http) : ICatalogApiClient
{
    public Task<ApiResult<IReadOnlyList<CategoryDto>>> ListCategoriesAsync(bool activeOnly, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<IReadOnlyList<CategoryDto>>(http, HttpMethod.Get, $"api/categories?activeOnly={activeOnly.ToString().ToLowerInvariant()}", null, cancellationToken);

    public Task<ApiResult<CategoryDto>> CreateCategoryAsync(CategoryInput input, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<CategoryDto>(http, HttpMethod.Post, "api/categories", input, cancellationToken);

    public Task<ApiResult<CategoryDto>> UpdateCategoryAsync(Guid id, CategoryInput input, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<CategoryDto>(http, HttpMethod.Put, $"api/categories/{id}", input, cancellationToken);

    public Task<ApiResult> DeleteCategoryAsync(Guid id, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync(http, HttpMethod.Delete, $"api/categories/{id}", null, cancellationToken);

    public Task<ApiResult<IReadOnlyList<TechnicianDto>>> SearchTechniciansAsync(string? name, Guid? categoryId, bool? isAvailable, CancellationToken cancellationToken = default)
    {
        // The filters are passed to the API as query parameters; the server does the searching.
        var query = new List<string>();
        if (!string.IsNullOrWhiteSpace(name))
        {
            query.Add("name=" + Uri.EscapeDataString(name.Trim()));
        }

        if (categoryId is { } category)
        {
            query.Add($"categoryId={category}");
        }

        if (isAvailable is { } available)
        {
            query.Add("available=" + available.ToString().ToLowerInvariant());
        }

        var url = "api/technicians" + (query.Count > 0 ? "?" + string.Join("&", query) : string.Empty);
        return ApiCaller.SendAsync<IReadOnlyList<TechnicianDto>>(http, HttpMethod.Get, url, null, cancellationToken);
    }

    public Task<ApiResult<TechnicianDto>> UpdateTechnicianAsync(Guid id, TechnicianUpdateInput input, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<TechnicianDto>(http, HttpMethod.Put, $"api/technicians/{id}", input, cancellationToken);

    public Task<ApiResult<IReadOnlyList<TechnicianOptionDto>>> ListEligibleTechniciansAsync(Guid categoryId, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<IReadOnlyList<TechnicianOptionDto>>(http, HttpMethod.Get, $"api/technicians/eligible?categoryId={categoryId}", null, cancellationToken);
}

/// <summary>Reads requests from the API. One implementation of <see cref="IRequestReader"/>; the offline copy is another.</summary>
public sealed class HttpRequestReader(HttpClient http, TimeProvider clock) : IRequestReader
{
    public async Task<ApiResult<RequestListView>> SearchAsync(RequestQuery query, CancellationToken cancellationToken = default, ReadOptions? options = null)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            parts.Add("search=" + Uri.EscapeDataString(query.Search.Trim()));
        }

        if (query.Status is { } status)
        {
            parts.Add($"status={status}");
        }

        if (query.CategoryId is { } category)
        {
            parts.Add($"categoryId={category}");
        }

        if (query.Priority is { } priority)
        {
            parts.Add($"priority={priority}");
        }

        var url = "api/requests" + (parts.Count > 0 ? "?" + string.Join("&", parts) : string.Empty);
        var result = await ApiCaller.SendAsync<List<RequestSummaryDto>>(http, HttpMethod.Get, url, null, cancellationToken);
        return result.IsSuccess
            ? new ApiResult<RequestListView>(result.StatusCode, "OK", new RequestListView(result.Value ?? [], false, clock.GetUtcNow().UtcDateTime, DataSource.Remote, false))
            : new ApiResult<RequestListView>(result.StatusCode, result.Message, null);
    }

    public async Task<ApiResult<RequestDetailView>> GetAsync(Guid id, CancellationToken cancellationToken = default, ReadOptions? options = null)
    {
        var result = await ApiCaller.SendAsync<RequestDetailDto>(http, HttpMethod.Get, $"api/requests/{id}", null, cancellationToken);
        return result.IsSuccess && result.Value is not null
            ? new ApiResult<RequestDetailView>(result.StatusCode, "OK", new RequestDetailView(result.Value, false, clock.GetUtcNow().UtcDateTime, DataSource.Remote, false))
            : new ApiResult<RequestDetailView>(result.StatusCode, result.Message, null);
    }
}

/// <summary>The changing operations (always online).</summary>
public sealed class HttpRequestWorkflow(HttpClient http) : IRequestWorkflow
{
    public Task<ApiResult<RequestDetailDto>> CreateAsync(RequestInput input, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<RequestDetailDto>(http, HttpMethod.Post, "api/requests", input, cancellationToken);

    public Task<ApiResult> EditAsync(Guid id, RequestInput input, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync(http, HttpMethod.Put, $"api/requests/{id}", input, cancellationToken);

    public Task<ApiResult> CancelAsync(Guid id, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync(http, HttpMethod.Post, $"api/requests/{id}/cancel", null, cancellationToken);

    public Task<ApiResult> AssignAsync(Guid id, Guid technicianId, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync(http, HttpMethod.Post, $"api/requests/{id}/assign", new AssignInput(technicianId), cancellationToken);

    public Task<ApiResult> StartAsync(Guid id, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync(http, HttpMethod.Post, $"api/requests/{id}/start", null, cancellationToken);

    public Task<ApiResult> AddWorkUpdateAsync(Guid id, WorkUpdateInput input, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync(http, HttpMethod.Post, $"api/requests/{id}/updates", input, cancellationToken);

    public Task<ApiResult> CompleteAsync(Guid id, CompleteInput input, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync(http, HttpMethod.Post, $"api/requests/{id}/complete", input, cancellationToken);
}

public sealed class HttpReportApiClient(HttpClient http) : IReportApiClient
{
    public Task<ApiResult<DashboardDto>> GetDashboardAsync(CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<DashboardDto>(http, HttpMethod.Get, "api/dashboard", null, cancellationToken);

    public Task<ApiResult<ReportDto>> GetReportAsync(CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<ReportDto>(http, HttpMethod.Get, "api/reports", null, cancellationToken);
}

public sealed class HttpSyncGateway(HttpClient http) : ISyncGateway
{
    public Task<ApiResult<SyncOperationResult>> SendAsync(SyncOperationRequest operation, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<SyncOperationResult>(http, HttpMethod.Post, "api/sync/operations", operation, cancellationToken);
}

public sealed class HttpAssistantApiClient(HttpClient http) : IAssistantApiClient
{
    public Task<ApiResult<IReadOnlyList<ConversationDto>>> ListConversationsAsync(CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<IReadOnlyList<ConversationDto>>(http, HttpMethod.Get, "api/assistant/conversations", null, cancellationToken);

    public Task<ApiResult<ConversationDto>> CreateConversationAsync(CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<ConversationDto>(http, HttpMethod.Post, "api/assistant/conversations", null, cancellationToken);

    public Task<ApiResult<ConversationDetailDto>> GetConversationAsync(Guid id, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<ConversationDetailDto>(http, HttpMethod.Get, $"api/assistant/conversations/{id}", null, cancellationToken);

    public Task<ApiResult> DeleteConversationAsync(Guid id, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync(http, HttpMethod.Delete, $"api/assistant/conversations/{id}", null, cancellationToken);

    public Task<ApiResult<AskResultDto>> AskAsync(Guid conversationId, AskInput input, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<AskResultDto>(http, HttpMethod.Post, $"api/assistant/conversations/{conversationId}/messages", input, cancellationToken);

    public Task<ApiResult<SourceDetailDto>> OpenSourceAsync(string sourceId, CancellationToken cancellationToken = default) =>
        ApiCaller.SendAsync<SourceDetailDto>(http, HttpMethod.Get, $"api/assistant/sources?id={Uri.EscapeDataString(sourceId)}", null, cancellationToken);
}
