namespace FixItHub.Domain.Entities;

/// <summary>One note a technician recorded against a request, with the minutes spent.</summary>
public class WorkUpdate
{
    public const int NoteMaxLength = 1000;

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid RequestId { get; set; }

    public MaintenanceRequest? Request { get; set; }

    /// <summary>The Identity user id of the technician who wrote it.</summary>
    public string AuthorId { get; set; } = string.Empty;

    public string Note { get; set; } = string.Empty;

    public int MinutesSpent { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}
