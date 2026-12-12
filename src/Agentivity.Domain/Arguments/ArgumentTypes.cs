using System.Text.Json;
using System.Text.Json.Nodes;

namespace Agentivity.Domain.Arguments;

/// <summary>
/// The one vocabulary of the types of the platform (<see cref="ArgumentType"/>), and how the others are read in it: the name a type
/// is written with (<c>imageref</c>, <c>number</c>…), a JSON Schema (the inputs of a workflow, of a tool, of the MCP), the type of a
/// named output. Each is one table, so a type means the same everywhere.
/// </summary>
public static class ArgumentTypes
{
    /// <summary>The key of a JSON Schema that says the type of the platform it describes, where the JSON type alone does not (an image and a file are both objects).</summary>
    public const string SchemaKey = "x-agentivity-type";

    /// <summary>The name a type is written with: its name in lower case (<c>imageref</c>, <c>datetime</c>).</summary>
    public static string NameOf(ArgumentType type) => type.ToString().ToLowerInvariant();

    /// <summary>The type written <paramref name="name"/> (whatever its case); null for a name that is none.</summary>
    public static ArgumentType? Find(string? name) =>
        !string.IsNullOrWhiteSpace(name) && !int.TryParse(name, out _) && Enum.TryParse<ArgumentType>(name.Trim(), ignoreCase: true, out var type) && Enum.IsDefined(type) ? type : null;

    /// <summary>The type written <paramref name="name"/>; a name that is none is said plainly, with the names there are.</summary>
    public static ArgumentType Parse(string? name) =>
        Find(name) ?? throw new TypedValueException($"'{name}' is not a type of the platform; the types are {string.Join(", ", Enum.GetValues<ArgumentType>().Select(NameOf))}.");

    /// <summary>
    /// The type a JSON Schema describes: the one its <see cref="SchemaKey"/> names, else the one its JSON type says (a text, a day
    /// or an instant by its format, a choice by its list of values, a number, a yes/no, a list of texts, else a structured value).
    /// Null when it says no type.
    /// </summary>
    public static ArgumentType? OfSchema(JsonElement schema)
    {
        if (schema.ValueKind != JsonValueKind.Object)
            return null;
        if (schema.TryGetProperty(SchemaKey, out var named))
            return Parse(named.ValueKind == JsonValueKind.String ? named.GetString() : named.GetRawText());

        var type = schema.TryGetProperty("type", out var t) ? t : default;
        // A type given as a list (["string", "null"]): the first that is not "null".
        var json = type.ValueKind switch
        {
            JsonValueKind.String => type.GetString(),
            JsonValueKind.Array => type.EnumerateArray().Where(i => i.ValueKind == JsonValueKind.String).Select(i => i.GetString()).FirstOrDefault(i => i != "null"),
            _ => null,
        };
        var format = schema.TryGetProperty("format", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString() : null;
        return json switch
        {
            "string" when format == "date" => ArgumentType.Date,
            "string" when format == "date-time" => ArgumentType.DateTime,
            "string" when schema.TryGetProperty("enum", out var options) && options.ValueKind == JsonValueKind.Array => ArgumentType.Choice,
            "string" => ArgumentType.Text,
            "number" or "integer" => ArgumentType.Number,
            "boolean" => ArgumentType.Boolean,
            "array" when schema.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object && items.TryGetProperty("type", out var itemType)
                && itemType.ValueKind == JsonValueKind.String && itemType.GetString() == "string" => ArgumentType.TextList,
            "array" or "object" => ArgumentType.Structured,
            _ => null,
        };
    }

    /// <summary>The JSON Schema of a value of <paramref name="type"/>, as <see cref="TypedValueJson"/> writes the value; it names its type (<see cref="SchemaKey"/>), so it reads back as the same.</summary>
    public static JsonObject SchemaOf(ArgumentType type)
    {
        var schema = type switch
        {
            ArgumentType.Text or ArgumentType.Choice => new JsonObject { ["type"] = "string" },
            ArgumentType.Number => new JsonObject { ["type"] = "number" },
            ArgumentType.Boolean => new JsonObject { ["type"] = "boolean" },
            ArgumentType.Date => new JsonObject { ["type"] = "string", ["format"] = "date" },
            ArgumentType.DateTime => new JsonObject { ["type"] = "string", ["format"] = "date-time" },
            ArgumentType.TextList => new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
            ArgumentType.FilesRef => new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "object" } },
            ArgumentType.Structured => new JsonObject { ["type"] = new JsonArray("object", "array") },
            _ => new JsonObject { ["type"] = "object" },
        };
        schema[SchemaKey] = NameOf(type);
        return schema;
    }

    /// <summary>
    /// The type of a named output (a port), as the ports name it: the name of a type of the platform, or one of the names of the
    /// first named outputs (<c>text</c>, <c>number</c>, <c>boolean</c>, <c>list</c> and <c>json</c>, both structured). Null for
    /// <c>value</c>, which says no type.
    /// </summary>
    public static ArgumentType? OfPortType(string? portType) =>
        Find(portType) ?? portType?.Trim().ToLowerInvariant() switch
        {
            "list" or "json" => ArgumentType.Structured,
            _ => null,
        };
}
