using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Agentivity.Module.Assistant.Loop;

/// <summary>
/// Reads the arguments of a tool call as they arrive. A model that writes a list or an object inside a tool call sometimes sends
/// it as <c>&lt;parameter name="…"&gt;value</c> lines instead of JSON, and the whole lot reaches us as one text: the tool then
/// refuses what the model meant, and it sends the same thing again. What is unmistakably that shape is read here, once, for every
/// tool; anything else is left exactly as it came, so a true mistake is still refused with what arrived.
/// </summary>
public static partial class ToolArguments
{
    [GeneratedRegex("""<parameter\s+name\s*=\s*"([^"]+)"\s*>""")]
    private static partial Regex Opening();

    [GeneratedRegex("<item>(.*?)</item>", RegexOptions.Singleline)]
    private static partial Regex Item();

    /// <summary>The arguments, with any argument written as tags or as text holding JSON read as the list or object it stands for.</summary>
    public static JsonObject Read(JsonObject args)
    {
        foreach (var (key, value) in args.ToList())
        {
            if (value is JsonValue v && v.TryGetValue<string>(out var text) && Decode(text) is { } decoded)
                args[key] = decoded;
        }

        // A list whose items are objects written as text ("{\"kind\": \"agent\"}"): each one is read as the object it is.
        foreach (var (_, value) in args)
        {
            if (value is not JsonArray list)
                continue;
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i] is JsonValue item && item.TryGetValue<string>(out var json) && AsObject(json) is { } parsed)
                    list[i] = parsed;
            }
        }

        // A list the model split into arguments of its own beside it (steps, then step2 and step3): they belong to the list.
        foreach (var (key, value) in args.ToList())
        {
            if (value is not JsonArray list || key.Length < 2 || !key.EndsWith('s'))
                continue;
            var one = key[..^1];
            foreach (var (name, extra) in args.ToList())
            {
                if (name == key || !name.StartsWith(one, StringComparison.OrdinalIgnoreCase) || !name[one.Length..].All(char.IsDigit) || extra is not JsonValue)
                    continue;
                list.Add(extra.DeepClone());
                args.Remove(name);
            }
        }

        return args;
    }

    private static JsonObject? AsObject(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith('{'))
            return null;
        try
        {
            return JsonNode.Parse(trimmed) as JsonObject;
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>What a text of parameter tags stands for: a list of texts, or a list of objects. Null when it is not that shape.</summary>
    public static JsonNode? Decode(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        // One item per <item> tag, as a model writes a list of texts when it does not write JSON.
        if (Item().Matches(text) is { Count: > 0 } tagged)
            return new JsonArray([.. tagged.Select(m => (JsonNode)JsonValue.Create(m.Groups[1].Value.Trim())!)]);

        if (!text.Contains("<parameter", StringComparison.OrdinalIgnoreCase))
            return null;

        var matches = Opening().Matches(text);
        if (matches.Count == 0)
            return null;

        // Each tag holds what follows it, up to the next tag: a name with nothing after it opens an item of a list of objects.
        var pairs = new List<(string Name, string Value)>();
        for (var i = 0; i < matches.Count; i++)
        {
            var start = matches[i].Index + matches[i].Length;
            var end = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
            var value = text[start..end].Replace("</parameter>", "", StringComparison.OrdinalIgnoreCase).Trim();
            pairs.Add((matches[i].Groups[1].Value.Trim(), value));
        }

        if (pairs.All(p => p.Value.Length > 0) && pairs.Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() == 1)
            return new JsonArray([.. pairs.Select(p => (JsonNode)JsonValue.Create(p.Value)!)]);

        var items = new JsonArray();
        JsonObject? current = null;
        foreach (var (name, value) in pairs)
        {
            if (value.Length == 0)
            {
                current = [];
                items.Add(current);
                continue;
            }

            current ??= AddNew(items);

            // The same name again inside one item is a list of its own (an agent's tools, one tag each).
            if (current[name] is JsonArray list)
                list.Add(value);
            else if (current[name] is JsonValue first)
                current[name] = new JsonArray(first.DeepClone(), JsonValue.Create(value));
            else
                current[name] = value;
        }

        return items.Count == 0 ? null : items;
    }

    private static JsonObject AddNew(JsonArray items)
    {
        var item = new JsonObject();
        items.Add(item);
        return item;
    }
}
