using System.Collections;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agentivity.Domain.Arguments;

/// <summary>
/// A file of the workspace, the one file type of the platform: what a person uploads, an image or a sound made by a step, a document
/// a workflow produces. It names the file (its id, the area of the file store that keeps it), never carries its bytes. An
/// <see cref="ImageRef"/> is a file of type image, and reads as one (<see cref="FromImageRef"/>, <see cref="ToImageRef"/>); a file
/// that is not ours (a public address on the web) has no area and says its <see cref="Url"/>.
/// </summary>
public sealed class FileRef
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    [JsonPropertyName("id")]
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>The area of the file store that keeps it (files, uploads, images, audio); null for a file that is not ours.</summary>
    [JsonPropertyName("area")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Area { get; set; }

    /// <summary>The name of the file, as a person sees it (never a path).</summary>
    [JsonPropertyName("name")]
    public string? Name { get; set; }

    [JsonPropertyName("mime_type")]
    public string? MimeType { get; set; }

    [JsonPropertyName("size_bytes")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? SizeBytes { get; set; }

    [JsonPropertyName("width")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Width { get; set; }

    [JsonPropertyName("height")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? Height { get; set; }

    /// <summary>A public http(s) address, for a file that is not ours; null for a file the workspace keeps.</summary>
    [JsonPropertyName("url")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Url { get; set; }

    /// <summary>The execution that produced or received the file, when there is one: who may see it may see the file.</summary>
    [JsonPropertyName("execution_id")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExecutionId { get; set; }

    /// <summary>Whether the file is an image (its type says so, or else its name).</summary>
    [JsonIgnore]
    public bool IsImage => (MimeType is { Length: > 0 } type ? type : GuessMimeType(Name)).StartsWith("image/", StringComparison.OrdinalIgnoreCase);

    /// <summary>The image as an <see cref="ImageRef"/> reads it: its id (where the workspace keeps it), its address when it is not ours.</summary>
    public ImageRef ToImageRef() =>
        new()
        {
            Id = Id,
            Url = Url,
            FileName = Name,
            MimeType = MimeType ?? GuessMimeType(Name),
            Width = Width,
            Height = Height,
            FileSizeBytes = SizeBytes,
        };

    /// <summary>
    /// An image as a file: kept by the workspace (the images it made, by their id) unless it is only an address on the web. An old
    /// reference with a local path or an address reads as before.
    /// </summary>
    public static FileRef FromImageRef(ImageRef image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var external = IsWebAddress(image.Url) && string.IsNullOrWhiteSpace(image.LocalPath);
        return new FileRef
        {
            Id = image.Id,
            Area = external ? null : "images",
            Name = image.FileName ?? (image.LocalPath is { Length: > 0 } path ? Path.GetFileName(path) : null),
            MimeType = image.MimeType ?? GuessMimeType(image.FileName ?? image.LocalPath ?? image.Url),
            SizeBytes = image.FileSizeBytes,
            Width = image.Width,
            Height = image.Height,
            Url = IsWebAddress(image.Url) ? image.Url : null,
        };
    }

    /// <summary>A sound the workspace made, as a file.</summary>
    public static FileRef FromAudioRef(AudioRef audio)
    {
        ArgumentNullException.ThrowIfNull(audio);
        return new FileRef
        {
            Id = audio.Id,
            Area = "audio",
            Name = audio.FileName,
            MimeType = audio.MimeType ?? GuessMimeType(audio.FileName),
            SizeBytes = audio.FileSizeBytes,
        };
    }

    /// <summary>An upload (its <c>fileId</c>, as <c>POST /api/v1/uploads</c> answers), as a file.</summary>
    public static FileRef FromUpload(string fileId, string? name = null, string? mimeType = null, long? sizeBytes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileId);
        return new FileRef { Id = fileId, Area = "uploads", Name = name, MimeType = mimeType ?? GuessMimeType(name), SizeBytes = sizeBytes };
    }

    /// <summary>A file on the web, at a public http(s) address: not ours, read from there.</summary>
    public static FileRef FromUrl(string url)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(url);
        var name = Uri.TryCreate(url, UriKind.Absolute, out var address) ? Path.GetFileName(address.AbsolutePath) : null;
        return new FileRef { Url = url, Name = string.IsNullOrWhiteSpace(name) ? null : name, MimeType = GuessMimeType(name) };
    }

    /// <summary>Whether <paramref name="text"/> looks like the id of a file of the workspace (32 hexadecimal digits).</summary>
    public static bool IsFileId(string? text) => text is { Length: 32 } && text.All(char.IsAsciiHexDigit);

    /// <summary>Whether <paramref name="text"/> is an absolute http(s) address.</summary>
    public static bool IsWebAddress(string? text) =>
        Uri.TryCreate(text, UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp);

    /// <summary>
    /// A file from what a step or a request gives, without reading anything: a <see cref="FileRef"/>, an <see cref="ImageRef"/>, an
    /// <see cref="AudioRef"/>, an upload (<c>{"fileId": …}</c>), the id of a file, a public address, or any of them in JSON (the
    /// first of a list). Null for anything else (a data URL is kept first: see the files of the workspace).
    /// </summary>
    public static FileRef? From(object? value)
    {
        switch (value)
        {
            case null:
                return null;
            case FileRef file:
                return file;
            case ImageRef image:
                return FromImageRef(image);
            case AudioRef audio:
                return FromAudioRef(audio);
            case WorkflowImagesRef { First: { } first }:
                return FromImageRef(first);
            case JsonElement element:
                return FromJson(element);
            case string text:
                return FromText(text);
            case IEnumerable list and not IDictionary:
                foreach (var item in list)
                    return From(item);
                return null;
            default:
                try
                {
                    return FromJson(JsonSerializer.SerializeToElement(value, value.GetType(), Json));
                }
                catch (Exception e) when (e is JsonException or NotSupportedException)
                {
                    return null;
                }
        }
    }

    /// <summary>The files of what a step or a request gives: a list of any of what <see cref="From"/> reads, or one of them.</summary>
    public static IReadOnlyList<FileRef> ListFrom(object? value)
    {
        switch (value)
        {
            case null:
                return [];
            case WorkflowImagesRef images:
                return [.. images.Images.Select(FromImageRef)];
            case JsonElement { ValueKind: JsonValueKind.Array } array:
                return [.. array.EnumerateArray().Select(e => FromJson(e)).OfType<FileRef>()];
            case JsonElement { ValueKind: JsonValueKind.Object } wrapper when Property(wrapper, "files", "images") is { ValueKind: JsonValueKind.Array } inner:
                return ListFrom(inner);
            case string text when text.TrimStart().StartsWith('['):
                try
                {
                    using var document = JsonDocument.Parse(text);
                    return ListFrom(document.RootElement.Clone());
                }
                catch (JsonException)
                {
                    return [];
                }
            case string or FileRef or ImageRef or AudioRef or JsonElement:
                return From(value) is { } single ? [single] : [];
            case IEnumerable list and not IDictionary:
                return [.. list.Cast<object?>().Select(From).OfType<FileRef>()];
            default:
                return From(value) is { } one ? [one] : [];
        }
    }

    /// <summary>
    /// The image of what an image input is given when it is a file (a <see cref="FileRef"/>, an upload, a file in JSON) of type
    /// image; null for anything else, which the image inputs read as they always did (an <see cref="ImageRef"/>, an address…).
    /// </summary>
    public static ImageRef? ImageOf(object? value)
    {
        var file = value switch
        {
            FileRef f => f,
            IEnumerable<FileRef> files => files.FirstOrDefault(),
            JsonElement { ValueKind: JsonValueKind.Object } element when LooksLikeFile(element) => FromJson(element),
            JsonElement { ValueKind: JsonValueKind.Array } array when array.GetArrayLength() > 0 && array[0] is { ValueKind: JsonValueKind.Object } first && LooksLikeFile(first) => FromJson(first),
            string text when text.TrimStart().StartsWith('{') && FromText(text) is { } parsed && TextLooksLikeFile(text) => parsed,
            _ => null,
        };
        return file is { IsImage: true } ? file.ToImageRef() : null;
    }

    /// <summary>The type of a file from its name (its extension); <c>application/octet-stream</c> when it does not say.</summary>
    public static string GuessMimeType(string? name) =>
        Path.GetExtension(name ?? string.Empty).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".gif" => "image/gif",
            ".webp" => "image/webp",
            ".svg" => "image/svg+xml",
            ".bmp" => "image/bmp",
            ".heic" => "image/heic",
            ".pdf" => "application/pdf",
            ".txt" => "text/plain",
            ".md" => "text/markdown",
            ".csv" => "text/csv",
            ".html" or ".htm" => "text/html",
            ".json" => "application/json",
            ".doc" => "application/msword",
            ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
            ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".ogg" => "audio/ogg",
            ".webm" => "audio/webm",
            ".flac" => "audio/flac",
            ".aac" => "audio/aac",
            ".zip" => "application/zip",
            _ => "application/octet-stream",
        };

    // A file in JSON, as one of the shapes above: a file, an upload ({fileId}), an image or a sound reference, an id or an address.
    private static FileRef? FromJson(JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.String:
                return FromText(element.GetString());
            case JsonValueKind.Array:
                return element.GetArrayLength() > 0 ? FromJson(element[0]) : null;
            case JsonValueKind.Object:
                break;
            default:
                return null;
        }

        if (Property(element, "fileId", "file_id") is { ValueKind: JsonValueKind.String } uploadId && uploadId.GetString() is { Length: > 0 } fileId)
        {
            return FromUpload(fileId, Text(element, "name", "file_name", "fileName"), Text(element, "mimeType", "mime_type"), Number(element, "size", "size_bytes", "sizeBytes"));
        }

        if (Property(element, "file") is { ValueKind: JsonValueKind.Object } wrapped)
            return FromJson(wrapped);

        if (Property(element, "images", "files") is { ValueKind: JsonValueKind.Array } list)
            return list.GetArrayLength() > 0 ? FromJson(list[0]) : null;

        if (LooksLikeFile(element))
        {
            try
            {
                return element.Deserialize<FileRef>(Json);
            }
            catch (JsonException)
            {
                return null;
            }
        }

        if (Property(element, "duration_seconds") is not null)
        {
            try
            {
                return element.Deserialize<AudioRef>(Json) is { } audio ? FromAudioRef(audio) : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        if (Property(element, "id", "url", "local_path") is not null)
        {
            try
            {
                return element.Deserialize<ImageRef>(Json) is { } image ? FromImageRef(image) : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }

    private static FileRef? FromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        text = text.Trim();
        if (IsFileId(text))
            return new FileRef { Id = text.ToLowerInvariant() };
        if (IsWebAddress(text))
            return FromUrl(text);
        if (text.StartsWith('{') || text.StartsWith('['))
        {
            try
            {
                using var document = JsonDocument.Parse(text);
                return FromJson(document.RootElement.Clone());
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }

    // What only a file says of itself (an image or a sound reference says none of it): its area, its size in bytes, or an upload's id.
    private static bool LooksLikeFile(JsonElement element) =>
        Property(element, "area", "size_bytes", "fileId", "file_id", "execution_id") is not null && Property(element, "local_path") is null;

    private static bool TextLooksLikeFile(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return document.RootElement.ValueKind == JsonValueKind.Object && LooksLikeFile(document.RootElement);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static JsonElement? Property(JsonElement element, params string[] names)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return null;
        foreach (var property in element.EnumerateObject())
        {
            if (names.Any(n => string.Equals(n, property.Name, StringComparison.OrdinalIgnoreCase)) && property.Value.ValueKind != JsonValueKind.Null)
                return property.Value;
        }

        return null;
    }

    private static string? Text(JsonElement element, params string[] names) => Property(element, names) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static long? Number(JsonElement element, params string[] names) => Property(element, names) is { ValueKind: JsonValueKind.Number } value && value.TryGetInt64(out var number) ? number : null;
}
