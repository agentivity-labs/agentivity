using System.Globalization;
using Agentivity.Domain.Arguments;

namespace Agentivity.Infrastructure.Interactions;

/// <summary>
/// The values a person gives to answer a question, held to what the question asks: each value is one of its fields, of the type that
/// field asks for, and every field it needs is there. Checked by the engine, the same way whatever answered (no model reads them).
/// </summary>
public static class InteractionAnswers
{
    /// <summary>The name of the one field of a question answered freely (an agent's question): the answer in words.</summary>
    public const string FreeAnswer = "response";

    /// <summary>Why <paramref name="values"/> do not answer <paramref name="question"/>, said plainly; null when they do. A question without fields takes any value.</summary>
    public static string? WhyNot(InteractionRequest question, TypedValues values)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(values);
        if (question.Fields is not { Count: > 0 } fields)
            return null;
        // A question answered freely (its one field is the answer in words, as an agent's question has): it takes any value, a
        // widget's (a photo given to a SourceInput) as well as words. Found on a real run: the photo was refused as no field of it.
        if (fields is [{ Name: FreeAnswer, Type: InteractionFieldType.Text or InteractionFieldType.MultilineText }])
            return null;

        foreach (var given in values)
        {
            var field = fields.FirstOrDefault(f => string.Equals(f.Name, given.Name, StringComparison.OrdinalIgnoreCase));
            if (field is null)
                return $"'{given.Name}' is not a field of this question; its fields are {string.Join(", ", fields.Select(f => f.Name))}.";

            var asked = InteractionFieldTypes.ArgumentTypeOf(field.Type);
            if (given.Value.Type != asked)
                return $"'{field.Label}' ({field.Name}) asks for {TypedValue.FormOf(asked)}; {TypedValue.FormOf(given.Value.Type)} was given.";

            if (given.Value.Value is string option && field.Type == InteractionFieldType.Choice && field.Options is { Count: > 0 } options
                && !options.Contains(option, StringComparer.OrdinalIgnoreCase))
                return $"'{field.Label}' ({field.Name}) is one of {string.Join(", ", options)}; '{option}' is not one of them.";
        }

        var missing = fields.FirstOrDefault(f => f.Required && !values.Contains(f.Name));
        return missing is null ? null : $"'{missing.Label}' ({missing.Name}) is required: give it a value.";
    }

    /// <summary>The values as the steps that read an answer by field name take them: each one its own value (an image an image, a number a number).</summary>
    public static Dictionary<string, object?> DataOf(TypedValues values) => values.ToDictionary(v => v.Name, v => (object?)v.Value.Value, StringComparer.OrdinalIgnoreCase);

    /// <summary>The values as a person reads them in the conversation, one line each ("• Budget → 1200"): what is said, never read back.</summary>
    public static string TextOf(TypedValues values, IReadOnlyList<InteractionField>? fields = null) =>
        string.Join('\n', values.Select(v => $"• {fields?.FirstOrDefault(f => string.Equals(f.Name, v.Name, StringComparison.OrdinalIgnoreCase))?.Label ?? v.Name} → {Shown(v.Value)}"));

    /// <summary>A value as a person reads it: a text as it is, an image or a file by its name.</summary>
    public static string Shown(TypedValue value) =>
        value.Value switch
        {
            string text => text,
            decimal number => number.ToString(CultureInfo.InvariantCulture),
            bool yes => yes ? "Yes" : "No",
            DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTimeOffset instant => instant.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture),
            IReadOnlyList<string> texts => string.Join(", ", texts),
            ImageRef image => image.FileName ?? image.Id,
            WorkflowImagesRef images => string.Join(", ", images.Images.Select(i => i.FileName ?? i.Id)),
            AudioRef audio => audio.FileName ?? audio.Id,
            FileRef file => file.Name ?? file.Id,
            IReadOnlyList<FileRef> files => string.Join(", ", files.Select(f => f.Name ?? f.Id)),
            System.Text.Json.Nodes.JsonNode node => node.ToJsonString(),
            AssetReference asset => asset.Id,
            CredentialsReference => "a connection",
            var other => other.ToString() ?? string.Empty,
        };
}
