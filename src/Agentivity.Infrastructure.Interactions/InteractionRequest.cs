using System.Text.Json.Serialization;

namespace Agentivity.Infrastructure.Interactions;

/// <summary>
/// Represents a request for external input during a run (workflow, agent, team…).
/// Channel-agnostic: describes WHAT is needed, not HOW to collect it.
/// </summary>
public sealed record InteractionRequest
{
    public required Guid Id { get; init; }
    public required Guid RunId { get; init; }
    public required string NodeId { get; init; }
    public required InteractionKind Kind { get; init; }
    public HumanInteractionOperation Operation { get; init; } = HumanInteractionOperation.SendAndWait;
    public required string ChannelType { get; init; }
    public required string Title { get; init; }
    public string? Description { get; init; }
    public string? Message { get; init; }
    public string? MessageId { get; init; }
    public string? ThreadId { get; init; }
    public string? ConversationId { get; init; }
    public string? Query { get; init; }
    public IReadOnlyList<InteractionField> Fields { get; init; } = [];
    public IReadOnlyDictionary<string, object?> Metadata { get; init; } = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
    public TimeSpan? Timeout { get; init; }
    /// <summary>Who answers it: one or several people of the workspace (email or name), separated by commas; empty when no one is named.</summary>
    public string? Respondent { get; init; }

    /// <summary>
    /// What it asks, in a line a person reads (an e-mail's title, a list): its own title, the card's or the form's; else, when its title
    /// is the platform's ("Human interaction", the default of a channel), the first line of what it says.
    /// </summary>
    public string Headline
    {
        get
        {
            var platform = string.IsNullOrWhiteSpace(Title)
                || string.Equals(Title, "Human interaction", StringComparison.OrdinalIgnoreCase)
                || (Metadata.TryGetValue("human_review.internal_title", out var internalTitle) && internalTitle?.ToString() == Title);
            var line = platform ? FirstLine(Message) ?? FirstLine(Query) ?? FirstLine(Description) : Title.Trim();
            if (string.IsNullOrWhiteSpace(line))
                return "A question";
            return line.Length <= 120 ? line : line[..119].TrimEnd() + "…";
        }
    }

    private static string? FirstLine(string? text) =>
        text?.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimStart('#', '*', '-', ' ').Trim()).FirstOrDefault(l => l.Length > 0);

    /// <summary>The people it is asked to, one by one (<see cref="Respondent"/> split): only they answer it, the first answer wins.</summary>
    public IReadOnlyList<string> Respondents => SplitRespondents(Respondent);

    /// <summary>Several people written as one value: separated by commas, semicolons or lines.</summary>
    public static IReadOnlyList<string> SplitRespondents(string? written) =>
        string.IsNullOrWhiteSpace(written) ? [] : [.. written.Split([',', ';', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase)];

    /// <summary>
    /// Execution (session) identifier propagated from <c>RunContext.ExecutionId</c>.
    /// Allows the interaction channel to associate the created thread with the session.
    /// </summary>
    public string? ExecutionId { get; init; }

    /// <summary>
    /// SSE channel identifier — from <c>ExecutionContext.StreamId</c>.
    /// Routes HIL events to the correct frontend channel stream.
    /// Distinct from <see cref="RunId"/> and <see cref="ExecutionId"/>.
    /// </summary>
    public string? StreamId { get; init; }

    public DateTime CreatedAt { get; init; } = DateTime.UtcNow;
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum HumanInteractionOperation
{
    Send,
    SendAndWait,
    Receive,
    Update,
    Delete,
    Search,
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InteractionKind
{
    /// <summary>Generic free-text human interaction.</summary>
    Message,

    /// <summary>Collect structured data from user.</summary>
    Input,

    /// <summary>Yes/No/Revise decision.</summary>
    Approval,

    /// <summary>Select from predefined options.</summary>
    Choice,

    /// <summary>Informational only, no response expected.</summary>
    Notification,
}

public sealed record InteractionMessage
{
    public string? MessageId { get; init; }
    public string? ThreadId { get; init; }
    public string? ConversationId { get; init; }
    public string? AuthorId { get; init; }
    public string? AuthorName { get; init; }
    public string? Text { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
}

public sealed record InteractionField
{
    public required string Name { get; init; }
    public required string Label { get; init; }
    public required InteractionFieldType Type { get; init; }
    public bool Required { get; init; } = true;
    public object? DefaultValue { get; init; }
    public string? Hint { get; init; }
    public IReadOnlyList<string>? Options { get; init; }
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum InteractionFieldType
{
    Text,
    MultilineText,
    Number,
    Boolean,
    Choice,
    Date,
    File,

    /// <summary>A photo or a picture (an image).</summary>
    Image,

    /// <summary>Several photos or pictures.</summary>
    Images,

    /// <summary>Several files.</summary>
    Files,
}
