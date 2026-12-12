using System.Text;
using System.Text.Json;

namespace Agentivity.Infrastructure.Interactions;

/// <summary>One row of a card: a label and its value, in a section when the card groups its rows.</summary>
public sealed record InteractionCardRow(string Label, string Value, string? Section = null);

/// <summary>
/// A card shown to a person: a title, a short text, rows of label and value, and the choices offered as buttons (none: it is
/// only shown). Channel-agnostic, like <see cref="InteractionRequest"/>: it rides on the request under <see cref="Key"/>,
/// a channel that draws cards (the chat) shows it as one, and any other sends <see cref="ToText"/>.
/// </summary>
public sealed record InteractionCard(string Title, string? Message, IReadOnlyList<InteractionCardRow> Rows, IReadOnlyList<string> Choices)
{
    /// <summary>The key of the card in the metadata of its request, as JSON.</summary>
    public const string Key = "interaction.card";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>The card a request carries, or null.</summary>
    public static InteractionCard? Of(InteractionRequest request)
    {
        if (request.Metadata?.TryGetValue(Key, out var raw) != true || raw is null)
            return null;
        var text = raw is JsonElement { ValueKind: JsonValueKind.String } element ? element.GetString() : raw.ToString();
        return string.IsNullOrWhiteSpace(text) ? null : JsonSerializer.Deserialize<InteractionCard>(text, Json);
    }

    /// <summary>The card as plain text, for a channel that does not draw cards.</summary>
    public string ToText()
    {
        var sb = new StringBuilder();
        sb.AppendLine(Title);
        if (!string.IsNullOrWhiteSpace(Message))
            sb.AppendLine().AppendLine(Message.Trim());
        string? section = null;
        foreach (var row in Rows)
        {
            if (!string.IsNullOrWhiteSpace(row.Section) && row.Section != section)
                sb.AppendLine().AppendLine(row.Section);
            section = row.Section;
            sb.Append("• ").Append(row.Label).Append(": ").AppendLine(row.Value);
        }

        if (Choices.Count > 0)
            sb.AppendLine().Append("Reply with one of: ").AppendLine(string.Join(" | ", Choices));
        return sb.ToString().TrimEnd();
    }

    /// <summary>
    /// The choice a reply makes: one of <see cref="Choices"/>, as written there, whether the reply is the choice itself or what
    /// the chat's choice card writes ("Choice: Continue"). Null when it is none of them.
    /// </summary>
    public string? ChoiceOf(string? reply)
    {
        var given = reply?.Trim() ?? "";
        if (given.StartsWith("Choice:", StringComparison.OrdinalIgnoreCase))
            given = given["Choice:".Length..].Trim();
        return Choices.FirstOrDefault(c => string.Equals(c.Trim(), given, StringComparison.OrdinalIgnoreCase));
    }
}
