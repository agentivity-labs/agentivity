using System.Text.Json;

namespace Agentivity.Infrastructure.AgUi;

/// <summary>
/// Checks the content an agent sends to a person against what the widgets declare. A card whose values do not fit its widget
/// draws an empty shell — three blank choices for options written as plain texts — and each SDK swallows that differently:
/// the Flutter one makes an empty option, the React one drops it. Said here, once, the agent is told what it wrote and
/// corrects itself on its next turn, wherever it runs: alone, in a workflow or in a team.
/// </summary>
public static class AgUiWidgetContentCheck
{
    /// <summary>The keyword a content block's schema carries when its widget has a submit action, so this check and the model read it from the same place.</summary>
    public const string WaitsForTheAnswer = "x-waits-for-the-answer";

    /// <summary>The keyword a content block's schema carries when its widget asks only once this field holds something (a <c>Table</c>'s <c>actions</c>).</summary>
    public const string WaitsWhenSet = "x-waits-when-set";

    /// <summary>
    /// What a widget of the content is: the shape its values must have, and whether it waits for the person to answer, always or
    /// once the field <paramref name="WhenSet"/> holds something.
    /// </summary>
    public sealed record Widget(JsonElement Shape, bool Waits, string? WhenSet = null)
    {
        /// <summary>Whether these values make it wait for the person's answer.</summary>
        public bool WaitsWith(JsonElement? props) => Waits || (WhenSet is { } field && props is { } given && Holds(given, field));
    }

    /// <summary>
    /// What is wrong with the blocks of a <c>content</c> array, in words for the model, or null when they are usable.
    /// <paramref name="waitsForTheAnswer"/> is false for a call that delivers without waiting: a widget with a submit action
    /// is then refused, since the person's answer would go nowhere.
    /// </summary>
    public static string? Problem(IReadOnlyList<(string Type, JsonElement? Props)> blocks, Func<string, Widget?> widgetOf, bool waitsForTheAnswer)
    {
        var problems = new List<string>();
        foreach (var (type, props) in blocks)
        {
            if (string.IsNullOrWhiteSpace(type) || string.Equals(type, "text", StringComparison.OrdinalIgnoreCase))
                continue;
            if (widgetOf(type) is not { } widget)
                continue; // Not a widget of the platform: another check says so.

            if (widget.WaitsWith(props) && !waitsForTheAnswer)
                problems.Add(widget.Waits
                    ? $"'{type}' waits for the person to answer, so it cannot be sent without waiting: ask with it instead, and the run goes on with their answer."
                    : $"'{type}' with '{widget.WhenSet}' waits for the person to answer, so it cannot be sent without waiting: ask with it instead, or send it without '{widget.WhenSet}'.");

            if (props is { } given && Fits(widget.Shape, given, type) is { } wrong)
                problems.Add(wrong);

            if (props is { } held && InnerWidgetProblem(held, widgetOf, type) is { } inner)
                problems.Add(inner);
        }

        return problems.Count == 0 ? null : string.Join(" ", problems);
    }

    /// <summary>
    /// The widgets a human-loop tool offers, read from its own schema (<c>content.items.oneOf</c>): the agent is checked against
    /// what it was given, so there is nothing to keep in step with the catalogue.
    /// </summary>
    public static Func<string, Widget?> WidgetsOf(JsonElement toolDefinition)
    {
        var byType = new Dictionary<string, Widget>(StringComparer.OrdinalIgnoreCase);
        if (Property(toolDefinition, "properties") is { } properties
            && Property(properties, "content") is { } content
            && Property(content, "items") is { } items
            && Property(items, "oneOf") is { ValueKind: JsonValueKind.Array } variants)
        {
            foreach (var variant in variants.EnumerateArray())
            {
                if (Property(variant, "properties") is { } props && Property(props, "type") is { } discriminator && Property(discriminator, "const") is { ValueKind: JsonValueKind.String } key)
                    byType[key.GetString()!] = new Widget(variant, Property(variant, WaitsForTheAnswer) is { ValueKind: JsonValueKind.True }, Property(variant, WaitsWhenSet) is { ValueKind: JsonValueKind.String } when ? when.GetString() : null);
            }
        }

        return type => byType.TryGetValue(type, out var widget) ? widget : null;
    }

    private static JsonElement? Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var found) ? found : null;

    /// <summary>Whether <paramref name="field"/> holds something anywhere in <paramref name="value"/> (a non-empty list, or any other value).</summary>
    private static bool Holds(JsonElement value, string field)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                {
                    if (string.Equals(property.Name, field, StringComparison.Ordinal) && property.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && !(property.Value.ValueKind == JsonValueKind.Array && property.Value.GetArrayLength() == 0))
                        return true;
                    if (Holds(property.Value, field))
                        return true;
                }

                return false;
            case JsonValueKind.Array:
                return value.EnumerateArray().Any(item => Holds(item, field));
            default:
                return false;
        }
    }

    /// <summary>
    /// A widget held inside another one (<c>{"widget": {"type", "props"}}</c>: a cell, a detail) only shows: one that asks, there,
    /// would take an answer the person cannot give. Null when every widget held only shows, or is unknown (drawn as its text).
    /// </summary>
    private static string? InnerWidgetProblem(JsonElement value, Func<string, Widget?> widgetOf, string where)
    {
        var asking = new List<string>();
        void Look(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in element.EnumerateObject())
                {
                    if (property.Name == "widget" && Property(property.Value, "type") is { ValueKind: JsonValueKind.String } inner && widgetOf(inner.GetString()!) is { } held && held.WaitsWith(Property(property.Value, "props")))
                        asking.Add(inner.GetString()!);
                    Look(property.Value);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in element.EnumerateArray())
                    Look(item);
            }
        }

        Look(value);
        return asking.Count == 0 ? null : $"{where} holds {string.Join(", ", asking.Distinct().Select(a => $"'{a}'"))}, which asks the person something: a widget held inside another one only shows. Send it as a block of its own.";
    }

    /// <summary>The blocks of a <c>content</c> array, by type and values, from a tool call's arguments.</summary>
    public static IReadOnlyList<(string Type, JsonElement? Props)> BlocksOf(JsonElement arguments)
    {
        if (Property(arguments, "content") is not { ValueKind: JsonValueKind.Array } content)
            return [];
        var blocks = new List<(string, JsonElement?)>();
        foreach (var block in content.EnumerateArray())
        {
            if (Property(block, "type") is { ValueKind: JsonValueKind.String } type)
                blocks.Add((type.GetString()!, block));
        }

        return blocks;
    }

    /// <summary>What does not fit the shape, in words, or null. Reads the part of JSON Schema the widgets use.</summary>
    private static string? Fits(JsonElement schema, JsonElement value, string where)
    {
        var problems = new List<string>();
        Check(schema, value, where, problems);
        return problems.Count == 0 ? null : string.Join(" ", problems.Take(4));
    }

    private static void Check(JsonElement schema, JsonElement value, string where, List<string> problems)
    {
        if (schema.TryGetProperty("type", out var typeElement) && typeElement.ValueKind == JsonValueKind.String && typeElement.GetString() is { } expected && !IsOfType(value, expected))
        {
            problems.Add($"{where} must be {Said(expected)}, and {Got(value)} was written.");
            return;
        }

        if (schema.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.Array && value.ValueKind == JsonValueKind.Object)
        {
            var missing = required.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.String && !value.TryGetProperty(r.GetString()!, out _)).Select(r => r.GetString()!).ToList();
            if (missing.Count > 0)
                problems.Add($"{where} needs {string.Join(" and ", missing.Select(m => $"'{m}'"))}.");
        }

        if (schema.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object && value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in properties.EnumerateObject())
            {
                if (value.TryGetProperty(property.Name, out var written) && written.ValueKind != JsonValueKind.Null)
                    Check(property.Value, written, $"{where}.{property.Name}", problems);
            }
        }

        if (schema.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object && value.ValueKind == JsonValueKind.Array)
        {
            var index = 0;
            foreach (var item in value.EnumerateArray())
                Check(items, item, $"{where}[{index++}]", problems);
        }

        if (schema.TryGetProperty("minItems", out var minItems) && minItems.TryGetInt32(out var least) && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() < least)
            problems.Add($"{where} needs at least {least} of them.");
        if (schema.TryGetProperty("enum", out var allowed) && allowed.ValueKind == JsonValueKind.Array && value.ValueKind == JsonValueKind.String && !allowed.EnumerateArray().Any(a => a.ValueKind == JsonValueKind.String && a.GetString() == value.GetString()))
            problems.Add($"{where} is one of {string.Join(", ", allowed.EnumerateArray().Select(a => a.GetRawText()))}, and {value.GetRawText()} was written.");
    }

    private static bool IsOfType(JsonElement value, string expected) =>
        expected switch
        {
            "object" => value.ValueKind == JsonValueKind.Object,
            "array" => value.ValueKind == JsonValueKind.Array,
            "string" => value.ValueKind == JsonValueKind.String,
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "number" or "integer" => value.ValueKind == JsonValueKind.Number,
            _ => true,
        };

    private static string Said(string type) =>
        type switch
        {
            "object" => "an object",
            "array" => "a list",
            "string" => "a text",
            "boolean" => "true or false",
            "integer" => "a whole number",
            "number" => "a number",
            var other => other,
        };

    private static string Got(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.Object => "an object",
            JsonValueKind.Array => "a list",
            JsonValueKind.String => $"the text {value.GetRawText()}",
            JsonValueKind.True or JsonValueKind.False => "true or false",
            JsonValueKind.Number => "a number",
            _ => "nothing",
        };
}
