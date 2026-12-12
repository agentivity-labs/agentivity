using System.Text.Json;
using System.Text.RegularExpressions;

namespace Agentivity.Infrastructure.Workflows;

/// <summary>A value a workflow reads from what it is started with: its name, its JSON type, whether it cannot do without it, and what it is.</summary>
/// <param name="Format">
/// <c>file</c> for one file of the workspace (given by its id, as <c>POST /api/v1/uploads</c> answers it, its JSON type a string),
/// <c>files</c> for several (a list of ids); null for any other value.
/// </param>
public sealed record WorkflowStartInput(string Name, string Type, bool Required, string Description, string? Format = null)
{
    public const string File = "file";
    public const string Files = "files";

    /// <summary>Whether it is a file, or files.</summary>
    public bool IsFile => Format is File or Files;
}

/// <summary>
/// What a workflow needs to start, read from its steps, not declared: what it is started with is put in its state under its own
/// names, and a step reads it by an expression (<c>{{ cv }}</c>), as it reads what another step gave (<c>{{ step.output }}</c>).
/// So a name a step reads that no step gives is one to give at the start; a Set step's field takes, by its name, a value given at
/// the start before its own (needed when the field is required and has no value of its own). A workflow that reads none (it asks
/// for what it needs once started, or needs nothing) needs nothing to start.
/// </summary>
public static partial class WorkflowStartInputs
{
    public static IReadOnlyList<WorkflowStartInput> Of(WorkflowEntity workflow)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        var steps = workflow.Nodes.Select(n => n.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new Dictionary<string, WorkflowStartInput>(StringComparer.OrdinalIgnoreCase);

        foreach (var node in workflow.Nodes)
        {
            var step = StepName(node);
            foreach (var name in Read(node.Parameters).Select(e => StartName(e, steps)).OfType<string>())
                Note(found, new WorkflowStartInput(name, "string", true, $"Read by the step \"{step}\"."));

            if (node.NodeType == "core.set")
            {
                foreach (var field in SetFields(node).Where(f => !steps.Contains(f.Key)))
                {
                    var about = string.Equals(field.Label, field.Key, StringComparison.Ordinal) ? $"Set by the step \"{step}\"" : field.Label;
                    var format = FormatOf(field.Type);
                    var what = format switch
                    {
                        WorkflowStartInput.File => " A file: its id, as an upload gives it.",
                        WorkflowStartInput.Files => " Files: their ids, as an upload gives them.",
                        _ => string.Empty,
                    };
                    Note(found, new WorkflowStartInput(field.Key, JsonType(field.Type), field.Required && !field.HasValue, (field.HasValue ? $"{about} (it has a value of its own when not given)." : $"{about}.") + what, format));
                }
            }
        }

        return [.. found.Values.OrderByDescending(i => i.Required).ThenBy(i => i.Name, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Gives <paramref name="files"/> (the files sent with the request: the photos of a message) to the file input the workflow starts
    /// with, when it was not given: all of them to its first input of files, else the first to its first input of a file. Nothing
    /// else changes; a workflow with no such input reads them under <c>files</c>, as they came. Returns the name of the input filled.
    /// </summary>
    public static string? FillFiles(WorkflowEntity workflow, IDictionary<string, object?> state, IReadOnlyList<Agentivity.Domain.Arguments.FileRef> files)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        ArgumentNullException.ThrowIfNull(state);
        if (files is not { Count: > 0 })
            return null;
        var inputs = Of(workflow).Where(i => i.IsFile && !Given(state, i.Name)).ToList();
        if (inputs.FirstOrDefault(i => i.Format == WorkflowStartInput.Files) is { } many)
        {
            state[many.Name] = files;
            return many.Name;
        }

        if (inputs.FirstOrDefault(i => i.Format == WorkflowStartInput.File) is { } one)
        {
            state[one.Name] = files[0];
            return one.Name;
        }

        return null;
    }

    private static bool Given(IDictionary<string, object?> state, string name) =>
        state.TryGetValue(name, out var value) && value is not null && !(value is string text && string.IsNullOrWhiteSpace(text)) && !(value is JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined });

    // The same name read twice is one value: required when one of its readers cannot do without it.
    private static void Note(Dictionary<string, WorkflowStartInput> found, WorkflowStartInput input) =>
        found[input.Name] = found.TryGetValue(input.Name, out var known) ? known with { Required = known.Required || input.Required, Format = known.Format ?? input.Format } : input;

    /// <summary>Whether the type of a field (as the Studio writes it) is a file, or files.</summary>
    public static string? FormatOf(string type) =>
        type.Trim().ToLowerInvariant() switch
        {
            "file" or "fileref" or "imageref" or "image" => WorkflowStartInput.File,
            "files" or "filesref" or "file[]" or "imagesref" or "images" => WorkflowStartInput.Files,
            _ => null,
        };

    // The name an expression reads from the start, or null when it reads a step (its id, then a path) or the platform's own (__…, $…).
    private static string? StartName(string expression, HashSet<string> steps)
    {
        if (steps.Any(s => expression.Equals(s, StringComparison.OrdinalIgnoreCase) || expression.StartsWith(s + ".", StringComparison.OrdinalIgnoreCase) || expression.StartsWith(s + "[", StringComparison.OrdinalIgnoreCase)))
            return null;
        var name = Root().Match(expression);
        return name.Success && !name.Value.StartsWith("__", StringComparison.Ordinal) ? name.Value : null;
    }

    private static IEnumerable<string> Read(JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                foreach (Match match in Expression().Matches(value.GetString() ?? string.Empty))
                    yield return match.Groups[1].Value.Trim();
                break;
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                foreach (var expression in Read(property.Value))
                    yield return expression;
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray())
                foreach (var expression in Read(item))
                    yield return expression;
                break;
        }
    }

    private static string StepName(WorkflowNodeDefinition node) =>
        (node.Metadata.TryGetValue("displayName", out var shown) ? shown?.ToString() : null) is { Length: > 0 } name ? name : node.Id;

    private sealed record SetField(string Key, string Type, string Label, bool Required, bool HasValue);

    // The fields of a Set step, as it reads them (metadata.setFields: key, type, label, required, value).
    private static IEnumerable<SetField> SetFields(WorkflowNodeDefinition node)
    {
        if (!node.Metadata.TryGetValue("setFields", out var raw) || raw is null)
            yield break;
        var fields = raw is JsonElement json ? json : JsonSerializer.SerializeToElement(raw);
        if (fields.ValueKind != JsonValueKind.Array)
            yield break;
        foreach (var field in fields.EnumerateArray().Where(f => f.ValueKind == JsonValueKind.Object))
        {
            if (!field.TryGetProperty("key", out var key) || key.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(key.GetString()))
                continue;
            var type = field.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString()! : "string";
            var label = field.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(l.GetString()) ? l.GetString()! : key.GetString()!;
            var required = field.TryGetProperty("required", out var r) && r.ValueKind == JsonValueKind.True;
            var hasValue = field.TryGetProperty("value", out var v) && v.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && !(v.ValueKind == JsonValueKind.String && string.IsNullOrEmpty(v.GetString()));
            yield return new SetField(key.GetString()!, type, label, required, hasValue);
        }
    }

    private static string JsonType(string type) =>
        type.ToLowerInvariant() switch
        {
            "number" or "integer" or "float" or "double" => "number",
            "boolean" or "bool" => "boolean",
            "array" or "list" or "files" or "filesref" or "file[]" or "imagesref" or "images" => "array",
            "object" or "json" => "object",
            _ => "string",
        };

    [GeneratedRegex(@"\{\{\s*([^\}\n\r]+?)\s*\}\}")]
    private static partial Regex Expression();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*")]
    private static partial Regex Root();
}
