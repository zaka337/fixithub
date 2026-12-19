namespace FixItHub.Domain.Entities;

/// <summary>A chat conversation with the FixItHub Assistant. It belongs to exactly one user (the owner); every read re-checks that.</summary>
public class Conversation
{
    public const int TitleMaxLength = 80;

    public Guid Id { get; set; } = Guid.NewGuid();

    public string OwnerUserId { get; set; } = string.Empty;

    public string Title { get; set; } = "New conversation";

    public DateTime CreatedAtUtc { get; set; }

    public DateTime UpdatedAtUtc { get; set; }

    public List<ChatMessage> Messages { get; set; } = [];
}

public static class ChatRoles
{
    public const string User = "user";
    public const string Assistant = "assistant";
}

/// <summary>One message of a conversation. <see cref="SourcesJson"/> holds the validated source references of an assistant answer.</summary>
public class ChatMessage
{
    public const int TextMaxLength = 4000;

    public Guid Id { get; set; } = Guid.NewGuid();

    public Guid ConversationId { get; set; }

    public Conversation? Conversation { get; set; }

    public string Role { get; set; } = ChatRoles.User;

    public string Text { get; set; } = string.Empty;

    public string? SourcesJson { get; set; }

    public DateTime CreatedAtUtc { get; set; }
}

/// <summary>A short maintenance policy / how-to entry the assistant may cite. Synthetic demo content.</summary>
public class KnowledgeEntry
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>The stable source identifier shown to the user, e.g. KB-03.</summary>
    public string Code { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Body { get; set; } = string.Empty;

    /// <summary>Space-separated keywords used by the retrieval step.</summary>
    public string Keywords { get; set; } = string.Empty;
}
