using System.Text.Json;
using FixItHub.Application.Abstractions;
using FixItHub.Application.Assistant;
using FixItHub.Application.Caching;
using FixItHub.Application.Common;
using FixItHub.Application.Models;
using FixItHub.Domain.Common;
using FixItHub.Domain.Entities;
using Microsoft.Extensions.DependencyInjection;

namespace FixItHub.Application.Services;

/// <summary>
/// The server side of offline synchronization. The client replays its queued operations here, one by one.
/// <list type="bullet">
/// <item><b>Idempotent:</b> the OperationId of every accepted (or conflicting) operation is stored with a UNIQUE constraint. If the client
/// retries after a lost response, the stored answer is returned and no second request or note is created.</item>
/// <item><b>Revalidated:</b> every operation is checked again against the CURRENT server state and the signed-in user, exactly like an
/// online call. A note for a request that was completed or reassigned in the meantime is rejected as a Conflict (409), never applied.</item>
/// <item><b>Atomic:</b> the change and the record of the operation are saved by one SaveChangesAsync.</item>
/// </list>
/// </summary>
public sealed class SyncService(
    RequestWorkflowService workflow,
    IProcessedOperationRepository processed,
    IUnitOfWork unitOfWork,
    ICacheInvalidator invalidator,
    TimeProvider clock)
{
    private static readonly JsonSerializerOptions Json = ApiJson.Options;

    public async Task<SyncOperationResult> ProcessAsync(CurrentUser user, SyncOperationRequest operation, CancellationToken cancellationToken = default)
    {
        var stored = await processed.FindAsync(operation.OperationId, cancellationToken);
        if (stored is not null)
        {
            return Replay(stored, user);
        }

        var (status, message, entityId) = await ExecuteAsync(user, operation, cancellationToken);

        // Only definite outcomes are remembered: success, or a conflict with the server state (which must stay a conflict on retry).
        var remember = status is >= 200 and < 300 || status == 409;
        if (remember)
        {
            await processed.AddAsync(new ProcessedOperation
            {
                OperationId = operation.OperationId,
                UserId = user.UserId,
                OperationType = operation.OperationType,
                ResultStatus = status,
                ResultMessage = message,
                ResultEntityId = entityId,
                ProcessedAtUtc = clock.GetUtcNow().UtcDateTime,
            }, cancellationToken);
        }

        try
        {
            await unitOfWork.SaveChangesAsync(cancellationToken);
        }
        catch (UniqueConstraintException)
        {
            // Two copies of the same operation arrived at once; the other one won. Answer with ITS result.
            var winner = await processed.FindAsync(operation.OperationId, cancellationToken);
            if (winner is not null)
            {
                return Replay(winner, user);
            }

            throw;
        }

        if (status is >= 200 and < 300)
        {
            await invalidator.AfterRequestChangeAsync(cancellationToken); // a synchronized request or note changes lists and summaries
        }

        return new SyncOperationResult(operation.OperationId, status, message, entityId, false);
    }

    private static SyncOperationResult Replay(ProcessedOperation stored, CurrentUser user) =>
        stored.UserId == user.UserId
            ? new SyncOperationResult(stored.OperationId, stored.ResultStatus, stored.ResultMessage, stored.ResultEntityId, true)
            : new SyncOperationResult(stored.OperationId, 403, "This operation id belongs to another user.", null, false);

    private async Task<(int Status, string Message, Guid? EntityId)> ExecuteAsync(
        CurrentUser user, SyncOperationRequest operation, CancellationToken cancellationToken)
    {
        try
        {
            switch (operation.OperationType)
            {
                case SyncOperationTypes.CreateRequest:
                {
                    var input = JsonSerializer.Deserialize<RequestInput>(operation.PayloadJson, Json);
                    if (input is null)
                    {
                        return (400, "The request draft is empty.", null);
                    }

                    var created = await workflow.BuildNewAsync(user, input, cancellationToken);
                    return created.IsSuccess
                        ? (201, "The request was created.", created.Value.Id)
                        : (StatusOf(created.Error), created.Error.Description, null);
                }

                case SyncOperationTypes.AddWorkNote:
                {
                    var payload = JsonSerializer.Deserialize<AddWorkNotePayload>(operation.PayloadJson, Json);
                    if (payload is null)
                    {
                        return (400, "The work note is empty.", null);
                    }

                    var note = await workflow.BuildWorkNoteAsync(user, payload, cancellationToken);
                    return note.IsSuccess
                        ? (201, "The work note was saved.", note.Value.Id)
                        : (StatusOf(note.Error), note.Error.Description, null);
                }

                default:
                    return (400, $"Unknown operation type '{operation.OperationType}'.", null);
            }
        }
        catch (JsonException)
        {
            return (400, "The operation payload is not valid.", null);
        }
    }

    private static int StatusOf(ResultError error) => error.Type switch
    {
        ErrorType.NotFound => 404,
        ErrorType.Conflict => 409,
        ErrorType.Forbidden => 403,
        ErrorType.Unauthorized => 401,
        ErrorType.Unavailable => 503,
        _ => 400,
    };
}

public static class ApplicationServiceCollectionExtensions
{
    /// <summary>Registers the use-case services. Infrastructure supplies the interfaces they depend on.</summary>
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.AddScoped<AuthService>();
        services.AddScoped<CategoryService>();
        services.AddScoped<TechnicianService>();
        services.AddScoped<RequestWorkflowService>();
        services.AddScoped<RequestQueryService>();
        services.AddScoped<SyncService>();

        // Caching, diagnostics and the grounded assistant.
        services.AddSingleton<ICacheDiagnostics, CacheDiagnostics>();
        services.AddScoped<ICacheInvalidator, CacheInvalidator>();
        services.AddScoped<IGroundingRetriever, GroundingRetriever>();
        services.AddScoped<AssistantService>();
        return services;
    }
}
