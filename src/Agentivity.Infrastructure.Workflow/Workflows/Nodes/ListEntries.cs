using System.Text.Json;
using Agentivity.Domain.Arguments;

namespace Agentivity.Infrastructure.Workflows.Nodes;

/// <summary>
/// One property of the entries of a list input: its key, its type (<see cref="ListEntries.Types"/>), what it is, whether an
/// entry cannot do without it, and its values when it is a choice.
/// </summary>
public sealed record ListEntryProperty(string Key, string Type, string Description, bool Required = false, IReadOnlyList<string>? Choices = null, object? Default = null);

/// <summary>
/// A list input whose entries are declared: the Studio edits it as a list (add an entry, fill in each property, no JSON to
/// write), the catalogue says what an entry holds, and the validator checks each entry against it. The value is a JSON list
/// of objects; the declaration travels in the input's <see cref="ArgumentUiMetadata.StructuredEditorDefinition"/>, under
/// the editor <see cref="Editor"/>.
/// </summary>
public static class ListEntries
{
    public const string Editor = "list";

    /// <summary>The types a property can have: one line of text, several lines, a yes/no, one of its choices, a list of texts.</summary>
    public static readonly IReadOnlyList<string> Types = ["text", "multiline", "boolean", "choice", "text_list"];

    /// <summary>The editor definition that declares the entries.</summary>
    public static JsonElement Definition(IReadOnlyList<ListEntryProperty> properties)
    {
        foreach (var property in properties.Where(p => !Types.Contains(p.Type)))
            throw new ArgumentException($"The type of '{property.Key}' is one of: {string.Join(", ", Types)}.", nameof(properties));

        return JsonSerializer.SerializeToElement(
            new
            {
                layout = Editor,
                entries = properties.Select(p => new
                {
                    key = p.Key,
                    type = p.Type,
                    description = p.Description,
                    required = p.Required,
                    choices = p.Choices,
                    @default = p.Default,
                }),
            }
        );
    }

    /// <summary>The properties an input's entries are declared with; null when it is not a list input.</summary>
    public static IReadOnlyList<ListEntryProperty>? Of(ArgumentUiMetadata? ui)
    {
        if (!string.Equals(ui?.Editor, Editor, StringComparison.OrdinalIgnoreCase) || ui?.StructuredEditorDefinition is not { ValueKind: JsonValueKind.Object } definition)
            return null;
        if (!definition.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
            return null;

        return
        [
            .. entries
                .EnumerateArray()
                .Where(e => e.ValueKind == JsonValueKind.Object)
                .Select(e => new ListEntryProperty(
                    Text(e, "key") ?? "",
                    Text(e, "type") ?? "text",
                    Text(e, "description") ?? "",
                    e.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True,
                    e.TryGetProperty("choices", out var c) && c.ValueKind == JsonValueKind.Array ? [.. c.EnumerateArray().Select(v => v.ToString())] : null,
                    e.TryGetProperty("default", out var d) && d.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) ? d.ToString() : null
                ))
                .Where(p => p.Key.Length > 0),
        ];
    }

    /// <summary>What an entry holds, in one line for a reader: "label* (text) — what it is; type (choice: a | b, default a)".</summary>
    public static string Describe(IReadOnlyList<ListEntryProperty> properties) =>
        string.Join(
            "; ",
            properties.Select(p =>
            {
                var type = p.Choices is { Count: > 0 } choices ? $"{p.Type}: {string.Join(" | ", choices)}" : p.Type;
                var shown = p.Default is { } value ? $"{type}, default {(value is bool b ? (b ? "true" : "false") : value)}" : type;
                return $"{p.Key}{(p.Required ? "*" : "")} ({shown}){(p.Description.Length > 0 ? " — " + p.Description : "")}";
            })
        );

    /// <summary>
    /// The entries a value holds, as JSON objects: a list, or a list written as text (as the Studio and older workflows keep
    /// it). Null when there is no value; an error when there is one that is not a list of objects, for a step to fail on it
    /// rather than run with nothing.
    /// </summary>
    public static IReadOnlyList<JsonElement>? Read(JsonElement? value, string input)
    {
        if (value is not { } given || given.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;
        var list = given;
        if (given.ValueKind == JsonValueKind.String)
        {
            var text = given.GetString() ?? "";
            if (string.IsNullOrWhiteSpace(text))
                return null;
            try
            {
                list = JsonDocument.Parse(text).RootElement.Clone();
            }
            catch (JsonException error)
            {
                throw new InvalidOperationException($"'{input}' is a list of entries, and what it holds cannot be read: {error.Message}");
            }
        }

        if (list.ValueKind != JsonValueKind.Array || list.EnumerateArray().Any(e => e.ValueKind != JsonValueKind.Object))
            throw new InvalidOperationException($"'{input}' is a list of entries, each with its own properties: it holds {list.ValueKind.ToString().ToLowerInvariant()} instead.");
        return [.. list.EnumerateArray()];
    }

    private static string? Text(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
