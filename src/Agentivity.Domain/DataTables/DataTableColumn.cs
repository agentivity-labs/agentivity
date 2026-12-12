using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Agentivity.Domain.Arguments;

namespace Agentivity.Domain.DataTables;

/// <summary>
/// Defines a column in a DataTable: its JSON definition shape, type constraints, and validation behavior.
/// </summary>
public sealed class DataTableColumn
{
    [JsonPropertyName("name")]
    public string Name { get; init; }

    [JsonPropertyName("type")]
    public string TypeName { get; init; }

    [JsonPropertyName("required")]
    public bool Required { get; init; }

    /// <summary>
    /// The value a row takes when it gives none. Read from JSON it is a plain value (text, number, yes/no, list), never a
    /// <see cref="JsonElement"/>: the default of a column sent through the API or kept on disk works as one given in code.
    /// </summary>
    [JsonPropertyName("default")]
    public object? Default
    {
        get => _default;
        init => _default = Plain(value);
    }

    private readonly object? _default;

    /// <summary>
    /// The type of the column. A column said "Date" or "DateTime" keeps its dates as texts, as it always has: columns of days of their
    /// own are a change of the Data Tables (how they are kept, the tables already made), not of the types of the platform.
    /// </summary>
    [JsonIgnore]
    public ArgumentType Type => Enum.TryParse<ArgumentType>(TypeName, ignoreCase: true, out var t) && t is not (ArgumentType.Date or ArgumentType.DateTime) ? t : ArgumentType.Text;

    [JsonIgnore]
    public object? DefaultValue => Default;

    public DataTableColumn()
    {
        Name = string.Empty;
        TypeName = "Text";
    }

    public DataTableColumn(string name, ArgumentType type, bool required = false, object? defaultValue = null)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("Column name cannot be null or whitespace.", nameof(name));

        Name = name;
        TypeName = type.ToString();
        Required = required;
        Default = defaultValue;
    }

    /// <summary>A value read from JSON as a plain value; any other value as it is.</summary>
    public static object? Plain(object? value) => value is JsonElement element ? Plain(element) : value;

    private static object? Plain(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number when element.TryGetInt64(out var whole) => whole,
            JsonValueKind.Number => element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Array => element.EnumerateArray().Select(Plain).ToList(),
            JsonValueKind.Object => element.EnumerateObject().ToDictionary(p => p.Name, p => Plain(p.Value), StringComparer.OrdinalIgnoreCase),
            _ => null,
        };

    /// <summary>Why <paramref name="value"/> cannot go in this column, in words a person or a model can act on; null when it can.</summary>
    public string? WhyNotValid(object? value)
    {
        if (value is null)
            return IsValidValue(null) ? null : $"'{Name}' is required: give it a value.";
        if (IsValidValue(value))
            return null;
        var given = value is string text ? $"\"{(text.Length > 40 ? text[..40] + "…" : text)}\"" : value is System.Collections.IEnumerable ? "a list" : Convert.ToString(value, CultureInfo.InvariantCulture);
        return Type switch
        {
            ArgumentType.Number => $"'{Name}' holds a number: {given} is not one.",
            ArgumentType.Boolean => $"'{Name}' holds true or false: {given} is neither.",
            ArgumentType.TextList => $"'{Name}' holds a list of texts, such as [\"a\", \"b\"]: {given} is not one.",
            _ => $"'{Name}' cannot hold {given}.",
        };
    }

    /// <summary>
    /// Validates that a value is compatible with this column's type.
    /// </summary>
    public bool IsValidValue(object? value)
    {
        if (value is null)
            return !Required || Default is not null;

        return Type switch
        {
            ArgumentType.Text => value is string || true,
            ArgumentType.Number => IsNumeric(value),
            ArgumentType.Boolean => value is bool || (value is string s && bool.TryParse(s, out _)),
            ArgumentType.TextList => value is System.Collections.IEnumerable,
            _ => true,
        };
    }

    /// <summary>
    /// Coerces a value to the appropriate type for this column.
    /// </summary>
    public object? CoerceValue(object? value)
    {
        if (value is null)
            return Default;

        return Type switch
        {
            ArgumentType.Text => value.ToString(),
            ArgumentType.Number => ConvertToNumber(value),
            ArgumentType.Boolean => ConvertToBoolean(value),
            ArgumentType.TextList => ConvertToTextList(value),
            _ => value,
        };
    }

    private static bool IsNumeric(object value) => value is int or long or double or float or decimal || (value is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _));

    private static double? ConvertToNumber(object? value) =>
        value switch
        {
            null => null,
            int i => i,
            long l => l,
            double d => d,
            float f => f,
            decimal m => (double)m,
            string s when double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var p) => p,
            _ => null,
        };

    private static bool? ConvertToBoolean(object? value) =>
        value switch
        {
            null => null,
            bool b => b,
            string s when bool.TryParse(s, out var p) => p,
            _ => null,
        };

    private static List<string>? ConvertToTextList(object? value) =>
        value switch
        {
            null => null,
            IEnumerable<string> strings => strings.ToList(),
            IEnumerable<object?> objects => objects.Select(o => o?.ToString() ?? string.Empty).ToList(),
            string single => [single],
            _ => null,
        };
}
