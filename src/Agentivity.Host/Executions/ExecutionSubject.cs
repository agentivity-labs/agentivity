using System.Text.Json;

namespace Agentivity.Host.Executions;

/// <summary>
/// What an execution is about, in a few words, from what started it: the first line of what was asked, or, for the fields of a form
/// or of an event, its first short values one after the other ("Marc Dubois · Lyon trip · 412"). What tells two executions of the same
/// thing apart in a list.
/// </summary>
public static class ExecutionSubject
{
    private const int Longest = 90;

    /// <summary>The subject of <paramref name="input"/>; null when it says nothing a person would read.</summary>
    public static string? Of(string? input)
    {
        var text = (input ?? string.Empty).Trim();
        if (text.Length == 0)
            return null;
        if (text[0] is '{' or '[')
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                return OfJson(document.RootElement);
            }
            catch (JsonException)
            {
                // Not JSON after all: read as words.
            }
        }

        return Cut(text);
    }

    /// <summary>A text cut to a line, at a word, without the marks of its formatting (**bold**, # title, `code`, &gt; quote).</summary>
    public static string? Cut(string? text, int longest = Longest)
    {
        var line = (text ?? string.Empty)
            .Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(Plain)
            .FirstOrDefault(l => l.Length > 0);
        if (string.IsNullOrWhiteSpace(line))
            return null;
        if (line.Length <= longest)
            return line;
        var cut = line[..longest];
        var space = cut.LastIndexOf(' ');
        return (space > longest / 2 ? cut[..space] : cut).TrimEnd(',', ';', ':', '.') + "…";
    }

    // A line as a person reads it: the marks of Markdown taken off.
    private static string Plain(string line)
    {
        var text = line.Replace("**", string.Empty, StringComparison.Ordinal).Replace("__", string.Empty, StringComparison.Ordinal).Replace("`", string.Empty, StringComparison.Ordinal);
        text = text.TrimStart('#', '>', ' ');
        if (text.StartsWith("- ", StringComparison.Ordinal) || text.StartsWith("* ", StringComparison.Ordinal))
            text = text[2..];
        return text.Trim();
    }

    private static string? OfJson(JsonElement element)
    {
        // A message given as JSON ({"message": "..."}, a string alone): its words.
        if (element.ValueKind == JsonValueKind.String)
            return Cut(element.GetString());
        if (element.ValueKind == JsonValueKind.Array)
            return element.EnumerateArray().Select(OfJson).FirstOrDefault(s => s is not null);
        if (element.ValueKind != JsonValueKind.Object)
            return null;

        var properties = element.EnumerateObject().ToList();
        foreach (var name in new[] { "message", "text", "input", "query", "question", "prompt", "subject", "title" })
        {
            if (properties.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { Value.ValueKind: JsonValueKind.String } said
                && Cut(said.Value.GetString()) is { } words)
            {
                return words;
            }
        }

        // The fields of a form or of an event: their first short values, as a person would read them.
        var values = new List<string>();
        foreach (var property in properties)
        {
            if (Readable(property.Value) is { } value)
                values.Add(value);
            if (values.Count == 3)
                break;
        }
        return values.Count == 0 ? null : Cut(string.Join(" · ", values));
    }

    // A value a person reads: a short text that is not an id, a link or an address of a file; a number. Not a yes or no, not a list.
    private static string? Readable(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Number:
                return value.GetRawText();
            case JsonValueKind.String:
                var text = value.GetString()?.Trim();
                if (string.IsNullOrEmpty(text) || text.Length > 60 || text.Contains('\n'))
                    return null;
                if (Guid.TryParse(text, out _) || text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return null;
                // An id of the platform (wf_…, cred_…, a long run of letters and digits with no space).
                if (!text.Contains(' ') && text.Length >= 20 && text.All(c => char.IsLetterOrDigit(c) || c is '_' or '-'))
                    return null;
                if (DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _) && text.Contains('T'))
                    return null;
                return text;
            default:
                return null;
        }
    }
}
