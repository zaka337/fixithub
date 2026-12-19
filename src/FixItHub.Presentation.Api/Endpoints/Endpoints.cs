using System.Security.Claims;
using FixItHub.Application.Common;
using FixItHub.Application.Models;
using FixItHub.Application.Services;
using FixItHub.Domain.Common;
using FixItHub.Domain.Enums;

namespace FixItHub.Presentation.Api.Endpoints;

/// <summary>Translates application results into HTTP answers: 400 invalid, 401 not signed in, 403 forbidden, 404 missing, 409 conflict.</summary>
internal static class ApiResults
{
    public static IResult Failure(ResultError error) => Results.Json(new { message = error.Description }, statusCode: error.Type switch
    {
        ErrorType.Validation => StatusCodes.Status400BadRequest,
        ErrorType.NotFound => StatusCodes.Status404NotFound,
        ErrorType.Conflict => StatusCodes.Status409Conflict,
        ErrorType.Unauthorized => StatusCodes.Status401Unauthorized,
        ErrorType.Forbidden => StatusCodes.Status403Forbidden,
        ErrorType.Unavailable => StatusCodes.Status503ServiceUnavailable,
        _ => StatusCodes.Status400BadRequest,
    });

    public static IResult From(Result result, Func<IResult>? success = null) =>
        result.IsFailure ? Failure(result.Error) : success?.Invoke() ?? Results.NoContent();

    public static IResult From<T>(Result<T> result, Func<T, IResult>? success = null) =>
        result.IsFailure ? Failure(result.Error) : success is null ? Results.Ok(result.Value) : success(result.Value);

    /// <summary>The signed-in user, built from the VALIDATED token claims (never from the request body).</summary>
    public static CurrentUser ToCurrentUser(this ClaimsPrincipal principal) => new(
        principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty,
        principal.FindFirstValue(ClaimTypes.Email) ?? string.Empty,
        principal.FindFirstValue(ClaimTypes.Role) ?? string.Empty);
}

internal static class AuthEndpoints
{
    public static IEndpointRouteBuilder MapAuthEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/auth").WithTags("Auth");

        // Public registration: the body has NO role field; the account is always a Resident.
        group.MapPost("/register", async (RegisterRequest input, AuthService auth, CancellationToken ct) =>
            ApiResults.From(await auth.RegisterAsync(input, ct), user => Results.Created("/api/auth/me", user)));

        group.MapPost("/login", async (LoginRequest input, AuthService auth, CancellationToken ct) =>
            ApiResults.From(await auth.LoginAsync(input, ct)));

        group.MapPost("/refresh", async (RefreshRequest input, AuthService auth, CancellationToken ct) =>
            ApiResults.From(await auth.RefreshAsync(input.RefreshToken, ct)));

        // Anonymous on purpose: the access token may already have expired when the user logs out.
        group.MapPost("/logout", async (RefreshRequest input, AuthService auth, CancellationToken ct) =>
        {
            await auth.LogoutAsync(input.RefreshToken, ct);
            return Results.NoContent();
        });

        group.MapGet("/me", (ClaimsPrincipal principal) => Results.Ok(new CurrentUserDto(
            principal.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty,
            principal.FindFirstValue(ClaimTypes.Email) ?? string.Empty,
            principal.FindFirstValue(ClaimTypes.Name) ?? string.Empty,
            principal.FindFirstValue(ClaimTypes.Role) ?? string.Empty))).RequireAuthorization();

        return app;
    }
}

internal static class CategoryEndpoints
{
    public static IEndpointRouteBuilder MapCategoryEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/categories").WithTags("Categories").RequireAuthorization();

        // Everybody signed in can read the ACTIVE categories (a resident needs them for a new request). The coordinator can ask for all.
        group.MapGet("/", async (bool? activeOnly, ClaimsPrincipal principal, CategoryService categories, CancellationToken ct) =>
            Results.Ok(await categories.ListAsync(principal.ToCurrentUser(), activeOnly ?? true, ct)));

        group.MapPost("/", async (CategoryInput input, ClaimsPrincipal principal, CategoryService categories, CancellationToken ct) =>
            ApiResults.From(await categories.CreateAsync(principal.ToCurrentUser(), input, ct), c => Results.Created($"/api/categories/{c.Id}", c)))
            .RequireAuthorization(Roles.Coordinator);

        group.MapPut("/{id:guid}", async (Guid id, CategoryInput input, ClaimsPrincipal principal, CategoryService categories, CancellationToken ct) =>
            ApiResults.From(await categories.UpdateAsync(principal.ToCurrentUser(), id, input, ct)))
            .RequireAuthorization(Roles.Coordinator);

        group.MapDelete("/{id:guid}", async (Guid id, ClaimsPrincipal principal, CategoryService categories, CancellationToken ct) =>
            ApiResults.From(await categories.DeleteAsync(principal.ToCurrentUser(), id, ct)))
            .RequireAuthorization(Roles.Coordinator);

        return app;
    }
}

internal static class TechnicianEndpoints
{
    public static IEndpointRouteBuilder MapTechnicianEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/technicians").WithTags("Technicians").RequireAuthorization(Roles.Coordinator);

        // API-side search and filters: ?name=hass&categoryId=...&available=true
        group.MapGet("/", async (string? name, Guid? categoryId, bool? available, ClaimsPrincipal principal, TechnicianService technicians, CancellationToken ct) =>
            ApiResults.From(await technicians.SearchAsync(principal.ToCurrentUser(), name, categoryId, available, ct)));

        group.MapGet("/eligible", async (Guid categoryId, ClaimsPrincipal principal, TechnicianService technicians, CancellationToken ct) =>
            ApiResults.From(await technicians.ListEligibleAsync(principal.ToCurrentUser(), categoryId, ct)));

        group.MapPut("/{id:guid}", async (Guid id, TechnicianUpdateInput input, ClaimsPrincipal principal, TechnicianService technicians, CancellationToken ct) =>
            ApiResults.From(await technicians.UpdateAsync(principal.ToCurrentUser(), id, input, ct)));

        return app;
    }
}

internal static class RequestEndpoints
{
    public static IEndpointRouteBuilder MapRequestEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/requests").WithTags("Requests").RequireAuthorization();

        // Role-scoped list with API-side search and filters.
        group.MapGet("/", async (string? search, RequestStatus? status, Guid? categoryId, RequestPriority? priority,
            ClaimsPrincipal principal, RequestQueryService queries, CancellationToken ct) =>
            Results.Ok(await queries.SearchAsync(principal.ToCurrentUser(), new RequestQuery(search, status, categoryId, priority), ct)));

        // Ownership is checked inside: a resident reads only their own, a technician only assigned ones.
        group.MapGet("/{id:guid}", async (Guid id, ClaimsPrincipal principal, RequestQueryService queries, CancellationToken ct) =>
            ApiResults.From(await queries.GetAsync(principal.ToCurrentUser(), id, ct)));

        group.MapPost("/", async (RequestInput input, ClaimsPrincipal principal, RequestWorkflowService workflow, RequestQueryService queries, CancellationToken ct) =>
        {
            var user = principal.ToCurrentUser();
            var created = await workflow.CreateAsync(user, input, ct);
            if (created.IsFailure)
            {
                return ApiResults.Failure(created.Error);
            }

            var detail = await queries.GetAsync(user, created.Value, ct);
            return Results.Created($"/api/requests/{created.Value}", detail.Value);
        }).RequireAuthorization(Roles.Resident);

        group.MapPut("/{id:guid}", async (Guid id, RequestInput input, ClaimsPrincipal principal, RequestWorkflowService workflow, CancellationToken ct) =>
            ApiResults.From(await workflow.EditAsync(principal.ToCurrentUser(), id, input, ct)));

        group.MapPost("/{id:guid}/cancel", async (Guid id, ClaimsPrincipal principal, RequestWorkflowService workflow, CancellationToken ct) =>
            ApiResults.From(await workflow.CancelAsync(principal.ToCurrentUser(), id, ct)));

        group.MapPost("/{id:guid}/assign", async (Guid id, AssignInput input, ClaimsPrincipal principal, RequestWorkflowService workflow, CancellationToken ct) =>
            ApiResults.From(await workflow.AssignAsync(principal.ToCurrentUser(), id, input.TechnicianId, ct)))
            .RequireAuthorization(Roles.Coordinator);

        group.MapPost("/{id:guid}/start", async (Guid id, ClaimsPrincipal principal, RequestWorkflowService workflow, CancellationToken ct) =>
            ApiResults.From(await workflow.StartAsync(principal.ToCurrentUser(), id, ct)))
            .RequireAuthorization(Roles.Technician);

        group.MapPost("/{id:guid}/updates", async (Guid id, WorkUpdateInput input, ClaimsPrincipal principal, RequestWorkflowService workflow, CancellationToken ct) =>
            ApiResults.From(await workflow.AddWorkUpdateAsync(principal.ToCurrentUser(), id, input, ct), updateId => Results.Created($"/api/requests/{id}", new { id = updateId })))
            .RequireAuthorization(Roles.Technician);

        group.MapPost("/{id:guid}/complete", async (Guid id, CompleteInput input, ClaimsPrincipal principal, RequestWorkflowService workflow, CancellationToken ct) =>
            ApiResults.From(await workflow.CompleteAsync(principal.ToCurrentUser(), id, input, ct)))
            .RequireAuthorization(Roles.Technician);

        app.MapGet("/api/dashboard", async (ClaimsPrincipal principal, RequestQueryService queries, CancellationToken ct) =>
            Results.Ok(await queries.GetDashboardAsync(principal.ToCurrentUser(), ct))).RequireAuthorization();

        return app;
    }
}

internal static class ReportEndpoints
{
    public static IEndpointRouteBuilder MapReportEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/reports", async (ClaimsPrincipal principal, RequestQueryService queries, CancellationToken ct) =>
            ApiResults.From(await queries.GetReportAsync(principal.ToCurrentUser(), ct)))
            .WithTags("Reports").RequireAuthorization(Roles.Coordinator);

        return app;
    }
}

internal static class SyncEndpoints
{
    public static IEndpointRouteBuilder MapSyncEndpoints(this IEndpointRouteBuilder app)
    {
        // The HTTP status is 200 whenever the operation was PROCESSED; the per-operation outcome (201, 409, 400 ...) is in the body.
        app.MapPost("/api/sync/operations", async (SyncOperationRequest operation, ClaimsPrincipal principal, SyncService sync, CancellationToken ct) =>
            Results.Ok(await sync.ProcessAsync(principal.ToCurrentUser(), operation, ct)))
            .WithTags("Sync").RequireAuthorization();

        return app;
    }
}
