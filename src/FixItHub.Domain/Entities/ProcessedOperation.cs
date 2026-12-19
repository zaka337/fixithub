namespace FixItHub.Domain.Entities;

/// <summary>
/// Makes sync replays idempotent: the OperationId of every offline operation the server accepted is stored (with a unique
/// constraint) together with the answer. If the client retries after a lost response, the stored answer is returned and nothing
/// is created twice.
/// </summary>
public class ProcessedOperation
{
    public Guid OperationId { get; set; }

    public string UserId { get; set; } = string.Empty;

    public string OperationType { get; set; } = string.Empty;

    /// <summary>The HTTP-style outcome that was returned (201 created, 409 conflict ...).</summary>
    public int ResultStatus { get; set; }

    public string ResultMessage { get; set; } = string.Empty;

    /// <summary>The id of the request / work update that the operation created, if any.</summary>
    public Guid? ResultEntityId { get; set; }

    public DateTime ProcessedAtUtc { get; set; }
}
