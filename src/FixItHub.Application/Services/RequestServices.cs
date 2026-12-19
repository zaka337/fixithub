using FixItHub.Application.Abstractions;
using FixItHub.Application.Caching;
using FixItHub.Application.Common;
using FixItHub.Application.Models;
using FixItHub.Domain.Common;
using FixItHub.Domain.Entities;
using Microsoft.Extensions.Logging;

namespace FixItHub.Application.Services;

/// <summary>
/// Every CHANGE to a request: create, edit, cancel, assign, start, record work, complete. Authorization (who may do it), ownership
/// (is it theirs / assigned to them) and the status rules are enforced here and in the domain entity, so hiding a button in the client
/// is never what protects the data. Each public method ends with one SaveChangesAsync (one Unit of Work).
/// </summary>
public sealed class RequestWorkflowService(
    IMaintenanceRequestRepository requests,
    IServiceCategoryRepository categories,
    ITechnicianRepository technicians,
    IUnitOfWork unitOfWork,
    ICacheInvalidator invalidator,
    TimeProvider clock)
{
    private DateTime Now => clock.GetUtcNow().UtcDateTime;

    public async Task<Result<Guid>> CreateAsync(CurrentUser user, RequestInput input, CancellationToken cancellationToken = default)
    {
        var built = await BuildNewAsync(user, input, cancellationToken);
        if (built.IsFailure)
        {
            return Result.Failure<Guid>(built.Error);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await invalidator.AfterRequestChangeAsync(cancellationToken); // after the commit
        return Result.Success(built.Value.Id);
    }

    /// <summary>
    /// Creates and STAGES a new request without saving, so the offline-sync service can save it together with the record of the
    /// operation in one transaction. The resident is the signed-in user and the status is Submitted: the client cannot choose either.
    /// </summary>
    internal async Task<Result<MaintenanceRequest>> BuildNewAsync(CurrentUser user, RequestInput input, CancellationToken cancellationToken)
    {
        if (!user.IsResident)
        {
            return Result.Failure<MaintenanceRequest>(ResultError.Forbidden("Only a Resident can submit maintenance requests."));
        }

        var created = MaintenanceRequest.Create(input.Title, input.Description, input.Location, input.CategoryId, input.Priority, user.UserId, Now);
        if (created.IsFailure)
        {
            return created;
        }

        var category = await CheckCategoryAsync(input.CategoryId, cancellationToken);
        if (category is not null)
        {
            return Result.Failure<MaintenanceRequest>(category);
        }

        await requests.AddAsync(created.Value, cancellationToken);
        return created;
    }

    public async Task<Result> EditAsync(CurrentUser user, Guid id, RequestInput input, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.IsFailure)
        {
            return Result.Failure(loaded.Error);
        }

        var request = loaded.Value;
        if (!user.IsResident || request.ResidentId != user.UserId)
        {
            return Result.Failure(ResultError.Forbidden("You can only edit your own requests."));
        }

        var category = await CheckCategoryAsync(input.CategoryId, cancellationToken);
        if (category is not null)
        {
            return Result.Failure(category);
        }

        var edited = request.Edit(input.Title, input.Description, input.Location, input.CategoryId, input.Priority, Now);
        return await SaveIfOkAsync(edited, cancellationToken);
    }

    /// <summary>A resident can cancel their own Submitted request (a coordinator can cancel any Submitted one). The record is kept.</summary>
    public async Task<Result> CancelAsync(CurrentUser user, Guid id, CancellationToken cancellationToken = default)
    {
        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.IsFailure)
        {
            return Result.Failure(loaded.Error);
        }

        var request = loaded.Value;
        var allowed = user.IsCoordinator || (user.IsResident && request.ResidentId == user.UserId);
        if (!allowed)
        {
            return Result.Failure(ResultError.Forbidden("You can only cancel your own requests."));
        }

        return await SaveIfOkAsync(request.Cancel(Now), cancellationToken);
    }

    /// <summary>Only an AVAILABLE technician whose skills include the request's category can be assigned.</summary>
    public async Task<Result> AssignAsync(CurrentUser user, Guid id, Guid technicianId, CancellationToken cancellationToken = default)
    {
        if (!user.IsCoordinator)
        {
            return Result.Failure(ResultError.Forbidden("Only a Coordinator can assign technicians."));
        }

        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.IsFailure)
        {
            return Result.Failure(loaded.Error);
        }

        var technician = await technicians.GetByIdAsync(technicianId, cancellationToken);
        if (technician is null)
        {
            return Result.Failure(ResultError.NotFound("The technician was not found."));
        }

        if (!technician.IsAvailable)
        {
            return Result.Failure(ResultError.Validation($"{technician.DisplayName} is not available."));
        }

        if (!technician.HasSkill(loaded.Value.CategoryId))
        {
            return Result.Failure(ResultError.Validation($"{technician.DisplayName} does not have the skill for this request's category."));
        }

        return await SaveIfOkAsync(loaded.Value.Assign(technician.Id, Now), cancellationToken);
    }

    public async Task<Result> StartAsync(CurrentUser user, Guid id, CancellationToken cancellationToken = default)
    {
        var context = await LoadForTechnicianAsync(user, id, cancellationToken);
        return context.IsFailure
            ? Result.Failure(context.Error)
            : await SaveIfOkAsync(context.Value.Request.Start(context.Value.TechnicianId, Now), cancellationToken);
    }

    public async Task<Result<Guid>> AddWorkUpdateAsync(CurrentUser user, Guid id, WorkUpdateInput input, CancellationToken cancellationToken = default)
    {
        var context = await LoadForTechnicianAsync(user, id, cancellationToken);
        if (context.IsFailure)
        {
            return Result.Failure<Guid>(context.Error);
        }

        var added = context.Value.Request.AddWorkUpdate(context.Value.TechnicianId, user.UserId, input.Note, input.MinutesSpent, Now);
        if (added.IsFailure)
        {
            return Result.Failure<Guid>(added.Error);
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await invalidator.AfterRequestChangeAsync(cancellationToken);
        return Result.Success(added.Value.Id);
    }

    /// <summary>
    /// InProgress -> Completed with a summary and at least one work update. The final update (if any), the summary, the completion time
    /// and the status change are saved together by ONE SaveChangesAsync, so they succeed or fail as a unit.
    /// </summary>
    public async Task<Result> CompleteAsync(CurrentUser user, Guid id, CompleteInput input, CancellationToken cancellationToken = default)
    {
        var context = await LoadForTechnicianAsync(user, id, cancellationToken);
        if (context.IsFailure)
        {
            return Result.Failure(context.Error);
        }

        var completed = context.Value.Request.Complete(
            context.Value.TechnicianId, user.UserId, input.Summary, input.FinalNote, input.FinalMinutes, Now);
        return await SaveIfOkAsync(completed, cancellationToken);
    }

    /// <summary>Stages a work note from the offline queue (see <see cref="SyncService"/>). The caller saves.</summary>
    internal async Task<Result<WorkUpdate>> BuildWorkNoteAsync(CurrentUser user, AddWorkNotePayload payload, CancellationToken cancellationToken)
    {
        var context = await LoadForTechnicianAsync(user, payload.RequestId, cancellationToken, staleAsConflict: true);
        return context.IsFailure
            ? Result.Failure<WorkUpdate>(context.Error)
            : context.Value.Request.AddWorkUpdate(context.Value.TechnicianId, user.UserId, payload.Note, payload.MinutesSpent, Now);
    }

    // --------------------------------------------------------------------------------------------- helpers

    private async Task<Result<MaintenanceRequest>> LoadAsync(Guid id, CancellationToken cancellationToken)
    {
        var request = await requests.GetForUpdateAsync(id, cancellationToken);
        return request is null
            ? Result.Failure<MaintenanceRequest>(ResultError.NotFound("The request was not found."))
            : Result.Success(request);
    }

    /// <summary>
    /// Loads the request for a technician action. For an offline-sync note (<paramref name="staleAsConflict"/>), "not assigned to you any
    /// more" is reported as a Conflict (409): the note is stale because the request was reassigned while the technician was offline.
    /// </summary>
    private async Task<Result<(MaintenanceRequest Request, Guid TechnicianId)>> LoadForTechnicianAsync(
        CurrentUser user, Guid id, CancellationToken cancellationToken, bool staleAsConflict = false)
    {
        if (!user.IsTechnician)
        {
            return Result.Failure<(MaintenanceRequest, Guid)>(ResultError.Forbidden("Only a Technician can do this."));
        }

        var profile = await technicians.GetByUserIdAsync(user.UserId, cancellationToken);
        if (profile is null)
        {
            return Result.Failure<(MaintenanceRequest, Guid)>(ResultError.Forbidden("No technician profile exists for this account."));
        }

        var loaded = await LoadAsync(id, cancellationToken);
        if (loaded.IsFailure)
        {
            return Result.Failure<(MaintenanceRequest, Guid)>(loaded.Error);
        }

        if (staleAsConflict && loaded.Value.TechnicianProfileId != profile.Id)
        {
            return Result.Failure<(MaintenanceRequest, Guid)>(
                ResultError.Conflict("The request was reassigned while you were offline; your note is stale."));
        }

        return Result.Success((loaded.Value, profile.Id));
    }

    private async Task<ResultError?> CheckCategoryAsync(Guid categoryId, CancellationToken cancellationToken)
    {
        var category = await categories.GetByIdAsync(categoryId, cancellationToken);
        if (category is null)
        {
            return ResultError.Validation("The selected category does not exist.");
        }

        return category.IsActive ? null : ResultError.Validation("The selected category is inactive.");
    }

    private async Task<Result> SaveIfOkAsync(Result domainResult, CancellationToken cancellationToken)
    {
        if (domainResult.IsFailure)
        {
            return domainResult;
        }

        await unitOfWork.SaveChangesAsync(cancellationToken);
        await invalidator.AfterRequestChangeAsync(cancellationToken); // cache entries are cleared only after the database commit
        return domainResult;
    }
}

/// <summary>Reading requests, dashboards and reports with role-aware scope and ownership checks.</summary>
public sealed class RequestQueryService(
    IRequestQueries queries,
    ITechnicianRepository technicians,
    IIdentityGateway identity,
    ISummaryCache summaryCache,
    ICacheDiagnostics diagnostics,
    CachingOptions caching,
    Microsoft.Extensions.Logging.ILogger<RequestQueryService> logger)
{
    public async Task<IReadOnlyList<RequestSummaryDto>> SearchAsync(CurrentUser user, RequestQuery query, CancellationToken cancellationToken = default) =>
        await queries.SearchAsync(await ScopeAsync(user, cancellationToken), query, cancellationToken);

    /// <summary>Ownership rule: a resident reads their own requests, a technician the ones assigned to them, a coordinator all.</summary>
    public async Task<Result<RequestDetailDto>> GetAsync(CurrentUser user, Guid id, CancellationToken cancellationToken = default)
    {
        var access = await queries.GetAccessInfoAsync(id, cancellationToken);
        if (access is null)
        {
            return Result.Failure<RequestDetailDto>(ResultError.NotFound("The request was not found."));
        }

        var allowed = RequestAccessRules.CanView(user, access);

        return allowed
            ? Result.Success((await queries.GetDetailAsync(id, cancellationToken))!)
            : Result.Failure<RequestDetailDto>(ResultError.Forbidden("You do not have access to this request."));
    }

    public async Task<DashboardDto> GetDashboardAsync(CurrentUser user, CancellationToken cancellationToken = default)
    {
        var profile = await identity.GetUserAsync(user.UserId, cancellationToken);
        var counts = await queries.CountByStatusAsync(await ScopeAsync(user, cancellationToken), cancellationToken);
        return new DashboardDto(user.UserId, profile?.DisplayName ?? user.Email, user.Email, user.Role, counts);
    }

    /// <summary>
    /// The Coordinator summary, cached in Redis. Hit: no database call. Miss: read the database and store the report. If Redis cannot be
    /// reached, the report is read from the database, the failure is counted and logged, and the user still gets the correct answer.
    /// </summary>
    public async Task<Result<ReportDto>> GetReportAsync(CurrentUser user, CancellationToken cancellationToken = default)
    {
        if (!user.IsCoordinator)
        {
            return Result.Failure<ReportDto>(ResultError.Forbidden("Only a Coordinator can view reports."));
        }

        var key = CacheKeys.CoordinatorSummary;
        var cacheAvailable = true;
        try
        {
            if (await summaryCache.GetAsync<ReportDto>(key, cancellationToken) is { } cached)
            {
                diagnostics.Record(CacheCounters.SummaryHit);
                return Result.Success(cached);
            }

            diagnostics.Record(CacheCounters.SummaryMiss);
        }
        catch (CacheUnavailableException ex)
        {
            cacheAvailable = false;
            diagnostics.Record(CacheCounters.RedisFailure);
            logger.LogWarning(ex, "Redis is unavailable: reading the Coordinator summary from the database.");
        }

        diagnostics.Record(CacheCounters.SummaryDbRead);
        var report = await queries.BuildReportAsync(cancellationToken);
        if (cacheAvailable)
        {
            try
            {
                await summaryCache.SetAsync(key, report, caching.SummaryTtl, cancellationToken);
            }
            catch (CacheUnavailableException ex)
            {
                diagnostics.Record(CacheCounters.RedisFailure);
                logger.LogWarning(ex, "Redis is unavailable: the Coordinator summary could not be cached.");
            }
        }

        return Result.Success(report);
    }

    private async Task<RequestScope> ScopeAsync(CurrentUser user, CancellationToken cancellationToken)
    {
        Guid? technicianId = null;
        if (user.IsTechnician)
        {
            technicianId = (await technicians.GetByUserIdAsync(user.UserId, cancellationToken))?.Id;
        }

        return new RequestScope(user.Role, user.UserId, technicianId);
    }
}
