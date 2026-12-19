using FixItHub.Domain.Common;
using FixItHub.Domain.Enums;

namespace FixItHub.Domain.Entities;

/// <summary>
/// A maintenance request and the rules of its life. The status rules live HERE (not in a controller or a Razor page), so every way
/// of changing a request - REST call, offline sync replay, test - obeys the same rules:
/// Submitted -> Assigned | Cancelled; Assigned -> InProgress (re-assignment allowed while Assigned); InProgress -> Completed.
/// Completed and Cancelled are terminal.
/// </summary>
public class MaintenanceRequest
{
    public const int TitleMaxLength = 150;
    public const int DescriptionMaxLength = 2000;
    public const int LocationMaxLength = 200;
    public const int SummaryMaxLength = 1000;

    public Guid Id { get; set; } = Guid.NewGuid();

    public string Title { get; set; } = string.Empty;

    public string Description { get; set; } = string.Empty;

    public string Location { get; set; } = string.Empty;

    public Guid CategoryId { get; set; }

    public ServiceCategory? Category { get; set; }

    public RequestPriority Priority { get; set; } = RequestPriority.Normal;

    public RequestStatus Status { get; set; } = RequestStatus.Submitted;

    /// <summary>The Identity user id of the resident who submitted it (always taken from the signed-in user, never from the client).</summary>
    public string ResidentId { get; set; } = string.Empty;

    public Guid? TechnicianProfileId { get; set; }

    public TechnicianProfile? Technician { get; set; }

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public DateTime? AssignedAtUtc { get; set; }

    public DateTime? StartedAtUtc { get; set; }

    public DateTime? CompletedAtUtc { get; set; }

    public string? CompletionSummary { get; set; }

    public ICollection<WorkUpdate> WorkUpdates { get; set; } = [];

    // --------------------------------------------------------------------------------------------- creating

    /// <summary>A new request: Status is always Submitted and the resident is the signed-in user.</summary>
    public static Result<MaintenanceRequest> Create(
        string? title, string? description, string? location, Guid categoryId, RequestPriority priority,
        string residentId, DateTime nowUtc, Guid? id = null)
    {
        var check = ValidateContent(title, description, location, priority);
        if (check.IsFailure)
        {
            return Result.Failure<MaintenanceRequest>(check.Error);
        }

        return Result.Success(new MaintenanceRequest
        {
            Id = id ?? Guid.NewGuid(),
            Title = title!.Trim(),
            Description = description!.Trim(),
            Location = location!.Trim(),
            CategoryId = categoryId,
            Priority = priority,
            Status = RequestStatus.Submitted,
            ResidentId = residentId,
            CreatedAtUtc = nowUtc,
            UpdatedAtUtc = nowUtc,
        });
    }

    // --------------------------------------------------------------------------------------------- resident actions

    /// <summary>A resident may change the content of a request only while it is still Submitted.</summary>
    public Result Edit(string? title, string? description, string? location, Guid categoryId, RequestPriority priority, DateTime nowUtc)
    {
        if (Status != RequestStatus.Submitted)
        {
            return Conflict($"Only a Submitted request can be edited; this one is {Status}.");
        }

        var check = ValidateContent(title, description, location, priority);
        if (check.IsFailure)
        {
            return check;
        }

        Title = title!.Trim();
        Description = description!.Trim();
        Location = location!.Trim();
        CategoryId = categoryId;
        Priority = priority;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>Cancelling keeps the record (it is only marked Cancelled). Only a Submitted request can be cancelled.</summary>
    public Result Cancel(DateTime nowUtc)
    {
        if (Status != RequestStatus.Submitted)
        {
            return Conflict($"Only a Submitted request can be cancelled; this one is {Status}.");
        }

        Status = RequestStatus.Cancelled;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    // --------------------------------------------------------------------------------------------- coordinator action

    /// <summary>
    /// Assigns (or re-assigns) a technician. The caller has already checked that the technician is available and has the skill;
    /// this method protects the status rule: only Submitted or Assigned requests can be assigned.
    /// </summary>
    public Result Assign(Guid technicianProfileId, DateTime nowUtc)
    {
        if (Status is not (RequestStatus.Submitted or RequestStatus.Assigned))
        {
            return Conflict($"A request that is {Status} cannot be assigned. Assignment is only possible while Submitted or Assigned.");
        }

        TechnicianProfileId = technicianProfileId;
        Status = RequestStatus.Assigned;
        AssignedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    // --------------------------------------------------------------------------------------------- technician actions

    /// <summary>Assigned -> InProgress. Only the technician the request is assigned to may start it.</summary>
    public Result Start(Guid technicianProfileId, DateTime nowUtc)
    {
        var owner = CheckAssignedTechnician(technicianProfileId);
        if (owner.IsFailure)
        {
            return owner;
        }

        if (Status != RequestStatus.Assigned)
        {
            return Conflict($"Work can only start on an Assigned request; this one is {Status}.");
        }

        Status = RequestStatus.InProgress;
        StartedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>Records a note and the minutes spent. Allowed only on an InProgress request assigned to this technician.</summary>
    public Result<WorkUpdate> AddWorkUpdate(Guid technicianProfileId, string authorUserId, string? note, int minutesSpent, DateTime nowUtc, Guid? id = null)
    {
        var owner = CheckAssignedTechnician(technicianProfileId);
        if (owner.IsFailure)
        {
            return Result.Failure<WorkUpdate>(owner.Error);
        }

        if (Status != RequestStatus.InProgress)
        {
            return Result.Failure<WorkUpdate>(ResultError.Conflict($"Work updates can only be added while the request is InProgress; this one is {Status}."));
        }

        if (string.IsNullOrWhiteSpace(note))
        {
            return Result.Failure<WorkUpdate>(ResultError.Validation("The note is required."));
        }

        if (note.Trim().Length > WorkUpdate.NoteMaxLength)
        {
            return Result.Failure<WorkUpdate>(ResultError.Validation($"The note can have at most {WorkUpdate.NoteMaxLength} characters."));
        }

        if (minutesSpent < 0)
        {
            return Result.Failure<WorkUpdate>(ResultError.Validation("Minutes spent cannot be negative."));
        }

        var update = new WorkUpdate
        {
            Id = id ?? Guid.NewGuid(),
            RequestId = Id,
            AuthorId = authorUserId,
            Note = note.Trim(),
            MinutesSpent = minutesSpent,
            CreatedAtUtc = nowUtc,
        };
        WorkUpdates.Add(update);
        UpdatedAtUtc = nowUtc;
        return Result.Success(update);
    }

    /// <summary>
    /// InProgress -> Completed. Needs a non-empty summary and at least one saved work update (an optional final update can be
    /// supplied and is saved together with the completion by the same Unit of Work).
    /// </summary>
    public Result Complete(
        Guid technicianProfileId, string authorUserId, string? summary, string? finalNote, int finalMinutes, DateTime nowUtc)
    {
        var owner = CheckAssignedTechnician(technicianProfileId);
        if (owner.IsFailure)
        {
            return owner;
        }

        if (Status != RequestStatus.InProgress)
        {
            return Conflict($"Only an InProgress request can be completed; this one is {Status}.");
        }

        if (string.IsNullOrWhiteSpace(summary))
        {
            return Result.Failure(ResultError.Validation("A completion summary is required."));
        }

        if (summary.Trim().Length > SummaryMaxLength)
        {
            return Result.Failure(ResultError.Validation($"The summary can have at most {SummaryMaxLength} characters."));
        }

        if (!string.IsNullOrWhiteSpace(finalNote))
        {
            var added = AddWorkUpdate(technicianProfileId, authorUserId, finalNote, finalMinutes, nowUtc);
            if (added.IsFailure)
            {
                return Result.Failure(added.Error);
            }
        }

        if (WorkUpdates.Count == 0)
        {
            return Result.Failure(ResultError.Validation("At least one work update must be saved before the request can be completed."));
        }

        Status = RequestStatus.Completed;
        CompletionSummary = summary.Trim();
        CompletedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    // --------------------------------------------------------------------------------------------- helpers

    private Result CheckAssignedTechnician(Guid technicianProfileId) =>
        TechnicianProfileId == technicianProfileId
            ? Result.Success()
            : Result.Failure(ResultError.Forbidden("This request is not assigned to you."));

    private static Result Conflict(string message) => Result.Failure(ResultError.Conflict(message));

    private static Result ValidateContent(string? title, string? description, string? location, RequestPriority priority)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return Result.Failure(ResultError.Validation("The title is required."));
        }

        if (string.IsNullOrWhiteSpace(description))
        {
            return Result.Failure(ResultError.Validation("The description is required."));
        }

        if (string.IsNullOrWhiteSpace(location))
        {
            return Result.Failure(ResultError.Validation("The location is required."));
        }

        if (title.Trim().Length > TitleMaxLength)
        {
            return Result.Failure(ResultError.Validation($"The title can have at most {TitleMaxLength} characters."));
        }

        if (description.Trim().Length > DescriptionMaxLength)
        {
            return Result.Failure(ResultError.Validation($"The description can have at most {DescriptionMaxLength} characters."));
        }

        if (location.Trim().Length > LocationMaxLength)
        {
            return Result.Failure(ResultError.Validation($"The location can have at most {LocationMaxLength} characters."));
        }

        return Enum.IsDefined(priority)
            ? Result.Success()
            : Result.Failure(ResultError.Validation("The priority must be Low, Normal or High."));
    }
}
