using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Agentivity.Module.Assistant.Loop;

/// <summary>
/// What a step that failed says for whoever debugs it: which tool ran, the arguments it got, and the precise reason. It is shown and
/// kept with the conversation, so nothing that could hold a secret gets into it.
/// </summary>
public static partial class StepDetail
{
    /// <summary>Longest detail kept for one step.</summary>
    public const int MaxChars = 6000;

    private const int MaxArgumentChars = 300;
    private const string Hidden = "[hidden]";

    /// <summary>The name of a value that may hold a secret or a connection key.</summary>
    [GeneratedRegex("key|secret|token|password|passwd|pwd|credential|authorization|bearer|connection", RegexOptions.IgnoreCase)]
    private static partial Regex SecretName();

    // key=value and "key": "value", in commands or in a message.
    [GeneratedRegex("""(?<name>"?[\w.-]*(?:key|secret|token|password|passwd|pwd|credential|authorization|connection)[\w.-]*"?)(?<sep>\s*[=:]\s*)(?<value>"(?:[^"\\]|\\.)*"|[^\s,;}]+)""", RegexOptions.IgnoreCase)]
    private static partial Regex NamedSecret();

    // set_input ... input=api_key value="..."
    [GeneratedRegex("""(?<input>input\s*=\s*"?[\w.-]*(?:key|secret|token|password|passwd|pwd|credential|authorization)[\w.-]*"?\s+value\s*=\s*)(?<value>"(?:[^"\\]|\\.)*"|\S+)""", RegexOptions.IgnoreCase)]
    private static partial Regex SecretInput();

    // What is a secret by its shape, whatever it is called.
    [GeneratedRegex(@"\b(?:sk|pk|rk|xox[a-z])-[A-Za-z0-9_-]{8,}|\bcred_[0-9a-fA-F]{8,}|\bBearer\s+[A-Za-z0-9._~+/=-]{8,}|\bAKIA[0-9A-Z]{12,}|\bgh[pousr]_[A-Za-z0-9]{16,}", RegexOptions.None)]
    private static partial Regex SecretShape();

    /// <summary>The text with whatever could be a secret taken out.</summary>
    public static string Redact(string text)
    {
        var clean = SecretInput().Replace(text, m => m.Groups["input"].Value + Hidden);
        clean = NamedSecret().Replace(clean, m => m.Groups["name"].Value + m.Groups["sep"].Value + Hidden);
        return SecretShape().Replace(clean, Hidden);
    }

    /// <summary>One line per argument the tool got, short, and with no secret.</summary>
    public static string Arguments(JsonObject? args)
    {
        if (args is null || args.Count == 0)
            return "(none)";

        var lines = new StringBuilder();
        foreach (var (name, value) in args)
        {
            var text = SecretName().IsMatch(name) ? Hidden : Redact(Render(Clean(value)));
            if (text.Length > MaxArgumentChars)
                text = text[..MaxArgumentChars] + "…";
            lines.Append("  ").Append(name).Append(" = ").AppendLine(text);
        }

        return lines.ToString().TrimEnd();
    }

    private static string Render(JsonNode? value) => value is JsonValue v && v.TryGetValue<string>(out var text) ? text : value?.ToJsonString() ?? "null";

    // The values under a secret's name, deep in a list of operations or a description; and the value given to an input named so.
    private static JsonNode? Clean(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject item:
                var clean = new JsonObject();
                var secretInput = item["input"] is JsonValue input && input.TryGetValue<string>(out var inputName) && SecretName().IsMatch(inputName);
                foreach (var (name, value) in item)
                    clean[name] = SecretName().IsMatch(name) || (secretInput && name == "value") ? Hidden : Clean(value);
                return clean;
            case JsonArray list:
                return new JsonArray([.. list.Select(Clean)]);
            default:
                return node?.DeepClone();
        }
    }

    /// <summary>What a step that was not done says: the tool, its arguments, and the reason.</summary>
    public static string Of(string tool, JsonObject? args, string? reason)
    {
        var text = new StringBuilder();
        text.Append("Tool: ").AppendLine(tool);
        text.AppendLine("Arguments:").AppendLine(Arguments(args));
        if (!string.IsNullOrWhiteSpace(reason))
            text.AppendLine("Reason:").Append(Redact(reason.Trim()));
        return Limit(text.ToString().TrimEnd());
    }

    /// <summary>An exception as it can be read: its type and its message, never its stack.</summary>
    public static string Of(Exception exception) => Limit(Redact($"{exception.GetType().Name}: {exception.Message}"));

    /// <summary>The first line of a message, short enough for one line of the conversation.</summary>
    public static string Short(string message, int length = 160)
    {
        var line = message.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        line = Redact(line);
        return line.Length <= length ? line : line[..length] + "…";
    }

    public static string Limit(string text) => text.Length <= MaxChars ? text : text[..MaxChars] + "… (cut here)";
}
