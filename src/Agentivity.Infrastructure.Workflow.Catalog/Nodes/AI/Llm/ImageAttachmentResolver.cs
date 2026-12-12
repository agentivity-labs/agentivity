using Agentivity.Infrastructure.Storage.Files;
using System.Text.Json;
using Agentivity.Domain.Arguments;
using Agentivity.Infrastructure.Core;
using Agentivity.Infrastructure.Core.Llm;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Llm;

/// <summary>
/// Resolves a bound "images" input value (an <see cref="ImageRef"/> in whatever tolerant shape it
/// arrives — native, JSON element, or JSON string) down to an <see cref="ImageAttachment"/> a
/// vision-capable model can consume. Shared by <see cref="LlmPromptNode"/> and <c>AiNode</c> —
/// both resolve an "images" input the exact same way.
/// </summary>
internal static class ImageAttachmentResolver
{
    // Same tolerant shapes ImageDisplayNode/WordPressPublishMediaNode accept — a bound value can
    // arrive as a native ImageRef, a JsonElement, or a raw JSON string depending on how it was
    // produced upstream.
    public static ImageRef? ResolveImageRefOrNull(object? resolved)
    {
        if (resolved is ImageRef imageRef)
        {
            return imageRef;
        }

        // A file of the workspace (an upload, a file a step produced) that is an image.
        if (FileRef.ImageOf(resolved) is { } fromFile)
        {
            return fromFile;
        }

        if (resolved is List<ImageRef> { Count: > 0 } images)
        {
            return images[0];
        }

        if (resolved is JsonElement { ValueKind: JsonValueKind.Object } jsonObject)
        {
            return JsonSerializer.Deserialize<ImageRef>(jsonObject.GetRawText());
        }

        if (resolved is JsonElement { ValueKind: JsonValueKind.Array } jsonArray)
        {
            return JsonSerializer.Deserialize<List<ImageRef>>(jsonArray.GetRawText()) is { Count: > 0 } list ? list[0] : null;
        }

        if (resolved is string json && !string.IsNullOrWhiteSpace(json))
        {
            try
            {
                return JsonSerializer.Deserialize<ImageRef>(json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }

    public static async Task<ImageAttachment> LoadImageAttachmentAsync(ImageRef imageRef, CancellationToken cancellationToken)
    {
        // The person's image, one the workflows made, its data, or a public address (never a file of the installation, nor of the network).
        var bytes = await ImageRefs.ReadBytesAsync(imageRef, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Image reference has neither a readable local path ('{imageRef.LocalPath}') nor an absolute http(s) URL ('{imageRef.Url}').");

        return new ImageAttachment(Convert.ToBase64String(bytes), imageRef.MimeType ?? "image/png");
    }

    /// <summary>
    /// What the model is given of the bound "images" input: every file it names (one or several: images, a PDF…), numbered and named
    /// (see <see cref="ModelFiles"/>) — the images shown, the documents given by their text. An old image reference with a local path
    /// is read from there, as before. Nothing bound gives nothing.
    /// </summary>
    public static async Task<FilesForModel> ResolveAsync(object? boundImagesValue, CancellationToken cancellationToken)
    {
        var files = new List<ModelFile>();
        foreach (var item in Items(boundImagesValue))
        {
            // An image of before the files, kept at a local path: read from there (never a file of the installation).
            if (item is not FileRef && ResolveImageRefOrNull(item) is { LocalPath: { Length: > 0 } } legacy)
            {
                var loaded = await LoadImageAttachmentAsync(legacy, cancellationToken).ConfigureAwait(false);
                files.Add(new ModelFile(FileRef.FromImageRef(legacy), Convert.FromBase64String(loaded.Base64Data)));
                continue;
            }

            if (FileRef.From(item) is { } file)
                files.Add(new ModelFile(file));
            else if (ResolveImageRefOrNull(item) is { } image)
                files.Add(new ModelFile(FileRef.FromImageRef(image)));
        }

        return await ModelFiles.PrepareAsync(files, cancellationToken).ConfigureAwait(false);
    }

    // The values the input holds, one per file: a list (native or JSON), the images of a WorkflowImagesRef, or the one value.
    private static IEnumerable<object?> Items(object? value)
    {
        switch (value)
        {
            case null:
                yield break;
            case string text when string.IsNullOrWhiteSpace(text):
                yield break;
            case string text when text.TrimStart().StartsWith('['):
                JsonElement parsed;
                try
                {
                    using var document = JsonDocument.Parse(text);
                    parsed = document.RootElement.Clone();
                }
                catch (JsonException)
                {
                    yield break;
                }
                foreach (var item in Items(parsed))
                    yield return item;
                break;
            case JsonElement { ValueKind: JsonValueKind.Array } array:
                foreach (var item in array.EnumerateArray())
                    yield return item.Clone();
                break;
            case JsonElement { ValueKind: JsonValueKind.Object } wrapper when (wrapper.TryGetProperty("images", out var inner) || wrapper.TryGetProperty("files", out inner)) && inner.ValueKind == JsonValueKind.Array:
                foreach (var item in inner.EnumerateArray())
                    yield return item.Clone();
                break;
            case WorkflowImagesRef images:
                foreach (var image in images.Images)
                    yield return image;
                break;
            case string or JsonElement or ImageRef or FileRef:
                yield return value;
                break;
            case System.Collections.IDictionary:
                yield return value;
                break;
            case System.Collections.IEnumerable many:
                foreach (var item in many)
                    yield return item;
                break;
            default:
                yield return value;
                break;
        }
    }
}
