namespace FixItHub.Domain.Enums;

/// <summary>
/// The life of a request. Allowed moves: Submitted -> Assigned | Cancelled, Assigned -> InProgress (or re-assigned while Assigned),
/// InProgress -> Completed. Completed and Cancelled are terminal.
/// </summary>
public enum RequestStatus
{
    Submitted = 0,
    Assigned = 1,
    InProgress = 2,
    Completed = 3,
    Cancelled = 4,
}

public enum RequestPriority
{
    Low = 0,
    Normal = 1,
    High = 2,
}
