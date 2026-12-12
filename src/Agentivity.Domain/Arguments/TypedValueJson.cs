using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Agentivity.Domain.Arguments;

/// <summary>
/// The one way a <see cref="TypedValue"/> is written in JSON, wherever it goes (the API, the stream of a conversation, what a paused
/// execution keeps, the SDKs): <c>{"type":"imageref","value":{…}}</c>; named values are an object of them by name. It reads back
/// exactly what it wrote: an image stays an image after a pause. A value whose form is not its type's is refused, never read as
/// another type (a file is not read as an image, nor an image as a file).
/// </summary>
public static class TypedValueJson
{
    // The references are read strictly: a member the reference does not have says it is another one (a file read as an image).
    private static readonly JsonSerializerOptions References = new(JsonSerializerDefaults.Web) { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    // Written as it reads (an offset "+01:00", an accent), not escaped: the value is data, never put in a page as it is.
    private static readonly JsonSerializerOptions Plain = new(JsonSerializerDefaults.Web) { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string Serialize(TypedValue value) => JsonSerializer.Serialize(value, Plain);

    public static string Serialize(TypedValues values) => JsonSerializer.Serialize(values, Plain);

    public static TypedValue DeserializeValue(string json) => JsonSerializer.Deserialize<TypedValue>(json, Plain) ?? throw new TypedValueException("A value is an object {\"type\": …, \"value\": …}; null was given.");

    public static TypedValues DeserializeValues(string json) => JsonSerializer.Deserialize<TypedValues>(json, Plain) ?? TypedValues.Empty;

    /// <summary>The value written as <paramref name="element"/>: <c>{"type": …, "value": …}</c>.</summary>
    public static TypedValue Read(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new TypedValueException("A value is written as an object {\"type\": …, \"value\": …}.");
        if (!element.TryGetProperty("type", out var typeName) || typeName.ValueKind != JsonValueKind.String)
            throw new TypedValueException("A value says its type: {\"type\": \"text\", \"value\": …}.");
        if (!element.TryGetProperty("value", out var value) || value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            throw new TypedValueException("A value carries its value: {\"type\": …, \"value\": …}; a value that is not given is left out.");
        foreach (var member in element.EnumerateObject())
        {
            if (member.Name is not ("type" or "value"))
                throw new TypedValueException($"A value is written {{\"type\": …, \"value\": …}}; '{member.Name}' is not part of it.");
        }

        return ReadValue(ArgumentTypes.Parse(typeName.GetString()), value);
    }

    /// <summary>A value of <paramref name="type"/>, from what is written in its <c>value</c>.</summary>
    public static TypedValue ReadValue(ArgumentType type, JsonElement value)
    {
        string Expected() => $"A value of type {ArgumentTypes.NameOf(type)} is {TypedValue.FormOf(type)}; {Describe(value)} was given.";

        return type switch
        {
            ArgumentType.Text when value.ValueKind == JsonValueKind.String => TypedValue.Text(value.GetString()!),
            ArgumentType.Number when value.ValueKind == JsonValueKind.Number => value.TryGetDecimal(out var number) ? TypedValue.Number(number) : TypedValue.Number(value.GetDouble()),
            ArgumentType.Boolean when value.ValueKind is JsonValueKind.True or JsonValueKind.False => TypedValue.Boolean(value.GetBoolean()),
            ArgumentType.Date when value.ValueKind == JsonValueKind.String => DateOnly.TryParseExact(value.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                ? TypedValue.Date(day)
                : throw new TypedValueException($"A day is written yyyy-MM-dd (2026-12-05); '{value.GetString()}' was given."),
            ArgumentType.DateTime when value.ValueKind == JsonValueKind.String => DateTimeOffset.TryParse(value.GetString(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var instant) && HasOffset(value.GetString()!)
                ? TypedValue.DateTime(instant)
                : throw new TypedValueException($"An instant is written in ISO 8601 with its offset (2026-12-05T14:30:00+01:00 or …Z); '{value.GetString()}' was given."),
            ArgumentType.Choice when value.ValueKind == JsonValueKind.String => TypedValue.Choice(value.GetString()!),
            ArgumentType.TextList when value.ValueKind == JsonValueKind.Array => value.EnumerateArray().All(i => i.ValueKind == JsonValueKind.String)
                ? TypedValue.TextList(value.EnumerateArray().Select(i => i.GetString()!))
                : throw new TypedValueException("A list of texts holds texts only."),
            ArgumentType.ImageRef when value.ValueKind == JsonValueKind.Object => TypedValue.Image(Reference<ImageRef>(value, type, "id", "url", "local_path")),
            ArgumentType.ImagesRef when value.ValueKind == JsonValueKind.Object => TypedValue.Images(Images(value)),
            ArgumentType.AudioRef when value.ValueKind == JsonValueKind.Object => TypedValue.Audio(Reference<AudioRef>(value, type, "id", "url", "local_path")),
            ArgumentType.FileRef when value.ValueKind == JsonValueKind.Object => TypedValue.File(Reference<FileRef>(value, type, "id", "url")),
            ArgumentType.FilesRef when value.ValueKind == JsonValueKind.Array => TypedValue.Files(value.EnumerateArray().Select(i => i.ValueKind == JsonValueKind.Object
                ? Reference<FileRef>(i, ArgumentType.FileRef, "id", "url")
                : throw new TypedValueException($"A list of files holds files (FileRef) only; {Describe(i)} was given."))),
            ArgumentType.Structured when value.ValueKind is JsonValueKind.Object or JsonValueKind.Array => TypedValue.Structured(JsonNode.Parse(value.GetRawText())!),
            ArgumentType.AssetRef when value.ValueKind == JsonValueKind.Object => TypedValue.Asset(Reference<AssetReference>(value, type, "id")),
            ArgumentType.Credentials when value.ValueKind == JsonValueKind.Object => TypedValue.Credentials(Reference<CredentialsReference>(value, type, "id")),
            _ => throw new TypedValueException(Expected()),
        };
    }

    /// <summary>What is written in the <c>value</c> of <paramref name="value"/>.</summary>
    public static void WriteValue(Utf8JsonWriter writer, TypedValue value)
    {
        switch (value.Value)
        {
            case string text:
                writer.WriteStringValue(text);
                break;
            case decimal number:
                writer.WriteNumberValue(number);
                break;
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case DateOnly day:
                writer.WriteStringValue(day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                break;
            case DateTimeOffset instant:
                writer.WriteStringValue(instant.ToString("O", CultureInfo.InvariantCulture));
                break;
            case JsonNode node:
                node.WriteTo(writer);
                break;
            default:
                JsonSerializer.Serialize(writer, value.Value, value.Value.GetType(), Plain);
                break;
        }
    }

    // A reference (an image, a file…), read strictly: a member it does not have is refused (it is another reference), and it names
    // what it refers to by one of its keys, never by an id made up when it is read.
    private static T Reference<T>(JsonElement value, ArgumentType type, params string[] keys)
    {
        if (!keys.Any(k => value.TryGetProperty(k, out var key) && key.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(key.GetString())))
            throw new TypedValueException($"A value of type {ArgumentTypes.NameOf(type)} names what it refers to by its {string.Join(" or its ", keys)}.");
        try
        {
            return value.Deserialize<T>(References) ?? throw new TypedValueException($"A value of type {ArgumentTypes.NameOf(type)} is {TypedValue.FormOf(type)}.");
        }
        catch (JsonException e)
        {
            throw new TypedValueException($"A value of type {ArgumentTypes.NameOf(type)} is {TypedValue.FormOf(type)}; what was given is not one ({e.Message}).");
        }
    }

    private static WorkflowImagesRef Images(JsonElement value)
    {
        foreach (var member in value.EnumerateObject())
        {
            if (member.Name != "images")
                throw new TypedValueException($"Several images are written {{\"images\": [ … ]}}; '{member.Name}' is not part of it.");
        }

        if (!value.TryGetProperty("images", out var images) || images.ValueKind != JsonValueKind.Array)
            throw new TypedValueException("Several images are written {\"images\": [ … ]}.");
        return WorkflowImagesRef.FromImages(images.EnumerateArray().Select(i => i.ValueKind == JsonValueKind.Object
            ? Reference<ImageRef>(i, ArgumentType.ImageRef, "id", "url", "local_path")
            : throw new TypedValueException($"Several images hold images (ImageRef) only; {Describe(i)} was given.")));
    }

    // An instant says where it is: Z or an offset after its time (a time without it would be read in the server's own zone).
    private static bool HasOffset(string text)
    {
        var time = text.IndexOf('T');
        return time > 0 && (text.EndsWith('Z') || text.EndsWith('z') || text.LastIndexOfAny(['+', '-']) > time);
    }

    private static string Describe(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.String => "a text",
            JsonValueKind.Number => "a number",
            JsonValueKind.True or JsonValueKind.False => "a yes/no",
            JsonValueKind.Array => "a list",
            JsonValueKind.Object => "an object",
            _ => "nothing",
        };
}

/// <summary>Writes and reads a <see cref="TypedValue"/> as <see cref="TypedValueJson"/> says.</summary>
public sealed class TypedValueJsonConverter : JsonConverter<TypedValue>
{
    public override TypedValue Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        return TypedValueJson.Read(document.RootElement);
    }

    public override void Write(Utf8JsonWriter writer, TypedValue value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteString("type", ArgumentTypes.NameOf(value.Type));
        writer.WritePropertyName("value");
        TypedValueJson.WriteValue(writer, value);
        writer.WriteEndObject();
    }
}

/// <summary>Writes and reads <see cref="TypedValues"/> as an object of values by name, in their order.</summary>
public sealed class TypedValuesJsonConverter : JsonConverter<TypedValues>
{
    public override TypedValues Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        using var document = JsonDocument.ParseValue(ref reader);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new TypedValueException("Named values are written as an object: {\"photo\": {\"type\": \"imageref\", \"value\": …}, …}.");
        return new TypedValues(root.EnumerateObject().Select(member =>
        {
            try
            {
                return new NamedValue(member.Name, TypedValueJson.Read(member.Value));
            }
            catch (TypedValueException e)
            {
                throw new TypedValueException($"The value '{member.Name}': {e.Message}");
            }
        }).ToList());
    }

    public override void Write(Utf8JsonWriter writer, TypedValues value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var item in value)
        {
            writer.WritePropertyName(item.Name);
            JsonSerializer.Serialize(writer, item.Value, options);
        }

        writer.WriteEndObject();
    }
}
