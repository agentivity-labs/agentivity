using System.Text.Json;
using Agentivity.Domain.Arguments;

namespace Agentivity.Infrastructure.Workflows;

/// <summary>
/// Converts workflow state between the runtime representation (Dictionary&lt;string, object?&gt;)
/// and the persistable representation (Dictionary&lt;string, JsonElement&gt;). An image, several images, a sound, a file or several
/// files are written with their type (<c>{"$typed": {"type": "imageref", "value": …}}</c>, see <see cref="TypedValueJson"/>), so that
/// a run paused and taken up again finds them as they were, never as raw JSON.
/// </summary>
public static class WorkflowStateSerializer
{
    private static readonly JsonSerializerOptions SerializeOptions = new() { PropertyNameCaseInsensitive = true, WriteIndented = false };

    /// <summary>
    /// Normalizes every value in the runtime state into a <see cref="JsonElement"/>
    /// suitable for JSON serialization.
    /// </summary>
    public static Dictionary<string, JsonElement> SerializeState(Dictionary<string, object?> state)
    {
        var result = new Dictionary<string, JsonElement>(state.Count, StringComparer.OrdinalIgnoreCase);

        foreach (var (key, value) in state)
        {
            result[key] = JsonSerializer.SerializeToElement(Persistable(value), SerializeOptions);
        }

        return result;
    }

    /// <summary>
    /// Converts persisted <see cref="JsonElement"/> values back to runtime primitives.
    /// <list type="bullet">
    ///   <item><see cref="JsonValueKind.String"/>  → <see cref="string"/></item>
    ///   <item><see cref="JsonValueKind.Number"/>  → <see cref="long"/> (integer) or <see cref="double"/></item>
    ///   <item><see cref="JsonValueKind.True"/>/<see cref="JsonValueKind.False"/> → <see cref="bool"/></item>
    ///   <item><see cref="JsonValueKind.Null"/>    → <c>null</c></item>
    ///   <item><see cref="JsonValueKind.Object"/>/<see cref="JsonValueKind.Array"/> → kept as <see cref="JsonElement"/>
    ///         (the <c>WorkflowValueResolver</c> already navigates <see cref="JsonElement"/>)</item>
    /// </list>
    /// </summary>
    public static Dictionary<string, object?> DeserializeState(Dictionary<string, JsonElement> persisted)
    {
        var result = new Dictionary<string, object?>(persisted.Count, StringComparer.OrdinalIgnoreCase);

        foreach (var (key, element) in persisted)
        {
            result[key] = ConvertElement(element);
        }

        return result;
    }

    /// <summary>The key that marks a value written with its type.</summary>
    public const string TypedKey = "$typed";

    // A value as it is written: a reference (an image, a file…) with its type, the values of a dictionary or a list each so.
    private static object? Persistable(object? value) =>
        value switch
        {
            ImageRef image => Typed(TypedValue.Image(image)),
            WorkflowImagesRef images => Typed(TypedValue.Images(images)),
            AudioRef audio => Typed(TypedValue.Audio(audio)),
            FileRef file => Typed(TypedValue.File(file)),
            IEnumerable<FileRef> files => Typed(TypedValue.Files(files)),
            // Left as they always were: JSON already, and a bare list of images (its own shape, read by the steps that take it).
            System.Text.Json.Nodes.JsonNode or IEnumerable<ImageRef> => value,
            IDictionary<string, object?> map => map.ToDictionary(p => p.Key, p => Persistable(p.Value)),
            IReadOnlyDictionary<string, object?> map => map.ToDictionary(p => p.Key, p => Persistable(p.Value)),
            IEnumerable<object?> list when value is not string => list.Select(Persistable).ToList(),
            _ => value,
        };

    private static Dictionary<string, JsonElement> Typed(TypedValue value) => new() { [TypedKey] = JsonSerializer.SerializeToElement(value) };

    // Whether a value written holds a value written with its type, at any depth.
    private static bool HoldsTyped(JsonElement element) =>
        element.ValueKind switch
        {
            JsonValueKind.Object => element.EnumerateObject().Any(p => p.NameEquals(TypedKey) || HoldsTyped(p.Value)),
            JsonValueKind.Array => element.EnumerateArray().Any(HoldsTyped),
            _ => false,
        };

    private static object? ConvertElement(JsonElement element)
    {
        // A value written with its type comes back as itself (an image an ImageRef); what holds one comes back as a dictionary or a
        // list of what it holds. Any other object or list stays as it always did.
        if (element.ValueKind == JsonValueKind.Object && element.TryGetProperty(TypedKey, out var typed) && element.EnumerateObject().Count() == 1)
            return TypedValueJson.Read(typed).Value;
        if (element.ValueKind == JsonValueKind.Object && HoldsTyped(element))
            return element.EnumerateObject().ToDictionary(p => p.Name, p => ConvertElement(p.Value), StringComparer.OrdinalIgnoreCase);
        if (element.ValueKind == JsonValueKind.Array && HoldsTyped(element))
            return element.EnumerateArray().Select(ConvertElement).ToList();

        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number => element.TryGetInt64(out var l) ? l : element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            // Object and Array stay as JsonElement — WorkflowValueResolver handles them.
            _ => element.Clone(),
        };
    }
}
