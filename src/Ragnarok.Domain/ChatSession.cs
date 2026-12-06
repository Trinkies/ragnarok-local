namespace Ragnarok.Domain;

/// <summary>One conversation. A user can keep several and switch between them.</summary>
public sealed class ChatSession
{
    public const int MaxTitleLength = 80;

    public Guid Id { get; init; } = Guid.NewGuid();

    public string Title { get; set; } = "Neue Unterhaltung";

    /// <summary>Limits retrieval to the documents of this library; null searches all documents.</summary>
    public Guid? LibraryId { get; set; }

    public SearchMode SearchMode { get; set; } = SearchMode.Hybrid;

    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;

    public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

    public List<ChatMessage> Messages { get; init; } = [];

    /// <summary>Derives a readable title from the first question of the conversation.</summary>
    public static string TitleFromQuestion(string question)
    {
        var singleLine = string.Join(' ', question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (singleLine.Length == 0)
        {
            return "Neue Unterhaltung";
        }

        return singleLine.Length <= MaxTitleLength ? singleLine : singleLine[..(MaxTitleLength - 1)] + "…";
    }
}

public sealed class ChatMessage
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public Guid ChatSessionId { get; init; }

    public ChatRole Role { get; init; }

    public required string Content { get; set; }

    /// <summary>JSON list of the sources that were actually sent to the model for this answer.</summary>
    public string? SourcesJson { get; set; }

    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;

    /// <summary>Feedback on an assistant answer; null if not rated.</summary>
    public AnswerRating? Rating { get; set; }

    public DateTime? RatedAtUtc { get; set; }
}

public enum ChatRole
{
    User = 0,
    Assistant = 1,
}
