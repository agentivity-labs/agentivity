using System.Globalization;
using System.Text;
using System.Text.Json;
using Agentivity.Domain.Arguments;

namespace Agentivity.Infrastructure.Storage.Files;

/// <summary>
/// What a model is given of named values (<see cref="TypedValues"/>): the one place where values are put in the form a model reads,
/// the edge where a type is shown, never changed. Each value is named with its type: a text, a number, a yes/no, a day, a choice, a
/// list or a structured value is written; an image is shown; a file is shown when it is an image and given by its text when it is a
/// document; a connection is named, never shown. A sound stops the step: no model here hears one.
/// </summary>
public static class ModelValues
{
    /// <param name="firstNumber">The number of the first image or file (after the files the same message already numbers).</param>
    public static async Task<FilesForModel> PrepareAsync(TypedValues values, CancellationToken cancellationToken = default, int firstNumber = 1)
    {
        ArgumentNullException.ThrowIfNull(values);
        if (values.Count == 0)
            return FilesForModel.None;

        var media = values.Sum(v => MediaOf(v.Value));
        if (media > ModelFiles.MaxFiles)
            throw new FilesForModelException($"{media} images and files were given at once: a model is given {ModelFiles.MaxFiles} at most. Send them in several messages.");

        var collected = new ModelFiles.Collected();
        var said = new StringBuilder();
        said.AppendLine(values.Count == 1 ? "A value is given with this message:" : $"{values.Count} values are given with this message:");
        var number = firstNumber - 1;
        var numbered = number;
        foreach (var (name, value) in values)
        {
            var head = $"- {name} ({ArgumentTypes.NameOf(value.Type)})";
            switch (value.Value)
            {
                case ImageRef image:
                    said.Append(head).Append(": ").AppendLine(await AddImageAsync(collected, ++number, image, cancellationToken).ConfigureAwait(false));
                    break;
                case WorkflowImagesRef images:
                    said.Append(head).AppendLine(images.Images.Count == 0 ? ": no image." : ":");
                    foreach (var image in images.Images)
                        said.Append("  - ").AppendLine(await AddImageAsync(collected, ++number, image, cancellationToken).ConfigureAwait(false));
                    break;
                case FileRef file:
                    said.Append(head).Append(": ").AppendLine(await AddFileAsync(collected, ++number, file, cancellationToken).ConfigureAwait(false));
                    break;
                case IReadOnlyList<FileRef> files:
                    said.Append(head).AppendLine(files.Count == 0 ? ": no file." : ":");
                    foreach (var file in files)
                        said.Append("  - ").AppendLine(await AddFileAsync(collected, ++number, file, cancellationToken).ConfigureAwait(false));
                    break;
                case AudioRef audio:
                    throw new FilesForModelException($"The value '{name}' is a sound ({audio.FileName ?? audio.Id}): no model here hears sounds. Turn it into text with a step made for it first.");
                case CredentialsReference:
                    said.Append(head).AppendLine(": a connection, given to the tools that use it; its secrets are never shown.");
                    break;
                case AssetReference asset:
                    said.Append(head).Append(": ").Append(asset.Kind is { Length: > 0 } kind ? $"{kind} " : string.Empty).Append("id ").AppendLine(asset.Id);
                    break;
                default:
                    said.Append(head).Append(": ").AppendLine(Written(value));
                    break;
            }
        }

        if (number > numbered)
            said.AppendLine("When you speak of an image or a file, name it by its number and its name; give its id where one is expected.");
        var text = said.ToString().TrimEnd();
        if (collected.List.Length > 0)
            text = $"{text}\nThe images and files:\n{collected.List.ToString().TrimEnd()}";
        if (collected.Documents.Length > 0)
            text = $"{text}\n{collected.Documents.ToString().TrimEnd()}";
        return new FilesForModel(collected.Images, text);
    }

    /// <summary>
    /// The latest of <paramref name="values"/> a model can be given at once: every value that is not an image or a file, and, from the
    /// latest back, the images and files while they number <paramref name="mostImagesAndFiles"/> at most. In their order.
    /// </summary>
    public static TypedValues Latest(TypedValues values, int mostImagesAndFiles)
    {
        ArgumentNullException.ThrowIfNull(values);
        var kept = new List<NamedValue>();
        var left = Math.Max(0, mostImagesAndFiles);
        for (var i = values.Count - 1; i >= 0; i--)
        {
            var count = MediaOf(values[i].Value);
            if (count == 0 || count <= left)
            {
                kept.Add(values[i]);
                left -= count;
            }
        }

        kept.Reverse();
        return kept.Count == values.Count ? values : new TypedValues(kept);
    }

    private static int MediaOf(TypedValue value) =>
        value.Value switch
        {
            ImageRef or FileRef or AudioRef => 1,
            WorkflowImagesRef images => images.Images.Count,
            IReadOnlyList<FileRef> files => files.Count,
            _ => 0,
        };

    // A value written for a model: as it is when it holds on a line; a longer text or a structured value in a block of its own.
    private static string Written(TypedValue value) =>
        value.Value switch
        {
            string text when !text.Contains('\n') => text,
            string text => $"\n<<<\n{text}\n>>>",
            decimal number => number.ToString(CultureInfo.InvariantCulture),
            bool flag => flag ? "true" : "false",
            DateOnly day => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            DateTimeOffset instant => instant.ToString("O", CultureInfo.InvariantCulture),
            IReadOnlyList<string> texts => JsonSerializer.Serialize(texts),
            System.Text.Json.Nodes.JsonNode node => $"\n<<<\n{node.ToJsonString(new JsonSerializerOptions { WriteIndented = true })}\n>>>",
            var other => other.ToString() ?? string.Empty,
        };

    private static async Task<string> AddImageAsync(ModelFiles.Collected collected, int number, ImageRef image, CancellationToken cancellationToken)
    {
        var name = image.FileName is { Length: > 0 } given ? given : image.Id;
        var type = ImageRefs.MimeTypeOf(image);
        var external = image.Url is { Length: > 0 } url && url.StartsWith("http", StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(image.LocalPath);
        var label = external ? $"File {number}: {name} ({type})" : $"File {number}: {name} ({type}, image id {image.Id})";
        var bytes = await ImageRefs.ReadBytesAsync(image, cancellationToken).ConfigureAwait(false)
            ?? throw new FilesForModelException($"The image '{name}' cannot be read: it is not kept any more, or its address gives nothing. Send it again.");
        ModelFiles.AddImage(collected, label, bytes, type, name);
        return label;
    }

    private static async Task<string> AddFileAsync(ModelFiles.Collected collected, int number, FileRef file, CancellationToken cancellationToken)
    {
        var known = await ModelFiles.KnownAsync(file, hasBytes: false, cancellationToken).ConfigureAwait(false);
        var label = ModelFiles.LabelOf(number, known);
        await ModelFiles.AddFileAsync(collected, label, known, null, cancellationToken).ConfigureAwait(false);
        return label;
    }
}
