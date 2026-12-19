using System.Security.Claims;
using FixItHub.Application.Assistant;
using FixItHub.Application.Caching;
using FixItHub.Domain.Common;
using FixItHub.Infrastructure.Persistence;

namespace FixItHub.Presentation.Api.Endpoints;

internal static class AssistantEndpoints
{
    public static IEndpointRouteBuilder MapAssistantEndpoints(this IEndpointRouteBuilder app)
    {
        // Every endpoint needs a signed-in user, and the service re-checks the OWNER of the conversation on each call.
        var group = app.MapGroup("/api/assistant").WithTags("Assistant").RequireAuthorization();

        group.MapGet("/conversations", async (ClaimsPrincipal principal, AssistantService assistant, CancellationToken ct) =>
            Results.Ok(await assistant.ListAsync(principal.ToCurrentUser(), ct)));

        group.MapPost("/conversations", async (ClaimsPrincipal principal, AssistantService assistant, CancellationToken ct) =>
            ApiResults.From(await assistant.CreateAsync(principal.ToCurrentUser(), ct), c => Results.Created($"/api/assistant/conversations/{c.Id}", c)));

        group.MapGet("/conversations/{id:guid}", async (Guid id, ClaimsPrincipal principal, AssistantService assistant, CancellationToken ct) =>
            ApiResults.From(await assistant.GetAsync(principal.ToCurrentUser(), id, ct)));

        group.MapDelete("/conversations/{id:guid}", async (Guid id, ClaimsPrincipal principal, AssistantService assistant, CancellationToken ct) =>
            ApiResults.From(await assistant.DeleteAsync(principal.ToCurrentUser(), id, ct)));

        group.MapPost("/conversations/{id:guid}/messages", async (Guid id, AskInput input, ClaimsPrincipal principal, AssistantService assistant, CancellationToken ct) =>
            ApiResults.From(await assistant.AskAsync(principal.ToCurrentUser(), id, input, ct)));

        // Following a citation: access to the cited record is checked again here.
        group.MapGet("/sources", async (string id, ClaimsPrincipal principal, AssistantService assistant, CancellationToken ct) =>
            ApiResults.From(await assistant.OpenSourceAsync(principal.ToCurrentUser(), id, ct)));

        return app;
    }
}

internal static class OperationsEndpoints
{
    public static IEndpointRouteBuilder MapOperationsEndpoints(this IEndpointRouteBuilder app)
    {
        // Liveness: the process is up. Readiness: the database answers (used by Docker Compose and the Azure health probe).
        app.MapGet("/health", () => Results.Ok(new { status = "healthy" }));
        app.MapGet("/health/ready", async (FixItHubDbContext db, CancellationToken ct) =>
            await db.Database.CanConnectAsync(ct)
                ? Results.Ok(new { status = "ready" })
                : Results.Json(new { status = "database unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable));

        // Evidence for the demonstration: cache hits, misses, database reads and Redis failures since the API started.
        app.MapGet("/api/diagnostics/cache", (ICacheDiagnostics diagnostics) => Results.Ok(diagnostics.Snapshot()))
            .WithTags("Diagnostics").RequireAuthorization(Roles.Coordinator);

        return app;
    }
}
