using FixItHub.Domain.Enums;

namespace FixItHub.Application.Models;

// DTO contracts shared by the API and the MAUI client. They contain no database entities, no password hashes and no refresh-token records.

// ------------------------------------------------------------------------------------------------ authentication

public sealed record RegisterRequest(string Email, string Password, string? DisplayName = null);

public sealed record LoginRequest(string Email, string Password);

public sealed record RefreshRequest(string RefreshToken);

/// <summary>What the server hands out after login or refresh. The refresh token is long, random and works once.</summary>
public sealed record TokenResponse(string AccessToken, string RefreshToken, DateTime ExpiresUtc);

public sealed record CurrentUserDto(string Id, string Email, string DisplayName, string Role);

// ------------------------------------------------------------------------------------------------ categories and technicians

public sealed record CategoryDto(Guid Id, string Name, string Description, bool IsActive, int RequestCount);

public sealed record CategoryInput(string Name, string Description, bool IsActive = true);

public sealed record CategoryRefDto(Guid Id, string Name);

public sealed record TechnicianDto(
    Guid Id,
    string DisplayName,
    string Email,
    string PhoneNumber,
    bool IsAvailable,
    IReadOnlyList<CategoryRefDto> Categories);

public sealed record TechnicianUpdateInput(string DisplayName, string PhoneNumber, bool IsAvailable, IReadOnlyList<Guid> CategoryIds);

/// <summary>An option in the technician picker: only technicians who may take a given request are offered.</summary>
public sealed record TechnicianOptionDto(Guid Id, string DisplayName, string PhoneNumber);

// ------------------------------------------------------------------------------------------------ requests

public sealed record RequestInput(string Title, string Description, string Location, Guid CategoryId, RequestPriority Priority);

public sealed record RequestQuery(string? Search = null, RequestStatus? Status = null, Guid? CategoryId = null, RequestPriority? Priority = null);

public sealed record RequestSummaryDto(
    Guid Id,
    string Title,
    string Location,
    Guid CategoryId,
    string CategoryName,
    RequestPriority Priority,
    RequestStatus Status,
    string ResidentName,
    Guid? TechnicianId,
    string? TechnicianName,
    DateTime CreatedAtUtc);

public sealed record WorkUpdateDto(Guid Id, string AuthorName, string Note, int MinutesSpent, DateTime CreatedAtUtc);

public sealed record RequestDetailDto(
    Guid Id,
    string Title,
    string Description,
    string Location,
    Guid CategoryId,
    string CategoryName,
    RequestPriority Priority,
    RequestStatus Status,
    string ResidentName,
    Guid? TechnicianId,
    string? TechnicianName,
    DateTime CreatedAtUtc,
    DateTime UpdatedAtUtc,
    DateTime? AssignedAtUtc,
    DateTime? StartedAtUtc,
    DateTime? CompletedAtUtc,
    string? CompletionSummary,
    IReadOnlyList<WorkUpdateDto> WorkUpdates,
    int TotalMinutes);

public sealed record AssignInput(Guid TechnicianId);

public sealed record WorkUpdateInput(string Note, int MinutesSpent);

/// <summary>Completion: a summary, plus an optional final work update that is saved together with the completion.</summary>
public sealed record CompleteInput(string Summary, string? FinalNote = null, int FinalMinutes = 0);

/// <summary>Who owns a request. Used only by the server to check access; never sent to a client.</summary>
public sealed record RequestAccessInfo(Guid Id, string ResidentId, string? TechnicianUserId, RequestStatus Status);

// ------------------------------------------------------------------------------------------------ dashboard and reports

public sealed record CountDto(string Label, int Count);

public sealed record DashboardDto(string UserId, string DisplayName, string Email, string Role, IReadOnlyList<CountDto> Counts);

public sealed record TechnicianReportRow(Guid TechnicianId, string DisplayName, int CompletedCount, int TotalMinutes);

/// <summary>The Coordinator's report. The completion count of a technician counts Completed requests only.</summary>
public sealed record ReportDto(
    IReadOnlyList<CountDto> ByStatus,
    IReadOnlyList<CountDto> ByCategory,
    IReadOnlyList<TechnicianReportRow> Technicians,
    int TotalMinutes);

// ------------------------------------------------------------------------------------------------ offline synchronization

public static class SyncOperationTypes
{
    public const string CreateRequest = "CreateRequest";
    public const string AddWorkNote = "AddWorkNote";
}

/// <summary>One offline operation sent to POST /api/sync/operations. OperationId makes the replay idempotent.</summary>
public sealed record SyncOperationRequest(Guid OperationId, string OperationType, string PayloadJson, DateTime CreatedAtUtc);

/// <summary>The answer for one operation. <paramref name="Replayed"/> is true when the server had already processed this OperationId.</summary>
public sealed record SyncOperationResult(Guid OperationId, int StatusCode, string Message, Guid? EntityId, bool Replayed)
{
    public bool IsSuccess => StatusCode is >= 200 and < 300;

    public bool IsConflict => StatusCode == 409;
}

public sealed record AddWorkNotePayload(Guid RequestId, string Note, int MinutesSpent);
