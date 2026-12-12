using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Domain.Common;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Core;
using Agentivity.Infrastructure.Storage.Files;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Display;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;
using SkiaSharp;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Image;

/// <summary>
/// A step that edits an image on the server with <see cref="ImageEditor"/>: the image in, its settings as declared inputs,
/// the image out in the file format chosen. Each step of the family does one thing (fit, crop, text…); a more complex edit
/// is a chain of them, each one showing its result. No provider sees the image.
/// </summary>
public abstract class ImageStepNode : ToolNode
{
    private readonly ImageCacheService _cache;
    private readonly string _displayName;

    protected ImageStepNode(string nodeType, ImageCacheService cache, string displayName, string description, string whenToUse)
        : base(nodeType)
    {
        _cache = cache ?? throw new ArgumentNullException(nameof(cache));
        _displayName = displayName;

        DefineMetadata(displayName, description, "core.image", whenToUse: whenToUse);
        DefineEffects(NodeEffects.None);

        ClearInputPorts();
        DefineInputPort("in", "In", "Entry point", maxConnections: 1);
        ClearOutputPorts();
        DefineOutputPort("out", "Out", "Default output port");

        DefineInput(
            "image",
            ArgumentType.ImageRef,
            "The image: an image generator's output (`{{ some_node.image }}`), another image step's, an address (https://…), or an image in base64.",
            ui: new ArgumentUiMetadata { Group = "Image", Order = 10 },
            required: true
        );
    }

    /// <summary>The file format and its quality, last of the inputs, then the outputs: what every step of the family gives.</summary>
    protected void DefineFileAndOutputs()
    {
        DefineChoice("format", [("auto", "As the image (JPEG stays JPEG, others PNG)"), ("png", "PNG"), ("jpeg", "JPEG"), ("webp", "WebP")], "File format of the image made.", "auto", ui: new ArgumentUiMetadata { Group = "File", Order = 900 }, required: false);
        DefineInput("quality", ArgumentType.Number, "Quality of a JPEG or WebP, from 1 to 100.", 90, ui: new ArgumentUiMetadata { Group = "File", Order = 910 }, required: false);

        DefineOutput("image", ArgumentType.ImageRef, "The edited image.");
        DefineOutput("width", ArgumentType.Number, "Its width in pixels.");
        DefineOutput("height", ArgumentType.Number, "Its height in pixels.");
    }

    /// <summary>What an input is given, or the default it declares: the editor shows the default, the step does it.</summary>
    protected object? Value(NodeConfig config, string name) =>
        config.Resolve(name) is { } given && !(given is string s && s.Length == 0) ? given : GetInputsWithMetadata().FirstOrDefault(i => i.Name == name)?.DefaultValue;

    /// <summary>The operations of <see cref="ImageEditor"/> this step does, from its inputs; none gives the image as it is.</summary>
    protected abstract JsonArray OperationsOf(NodeConfig config);

    /// <summary>The images the operations lay over this one, by the name they give them, with what each one is.</summary>
    protected virtual IEnumerable<(string Name, object? Image)> OverlaysOf(NodeConfig config, JsonArray operations) => [];

    public override async ValueTask<NodeResult> ExecuteAsync(NodeConfig config, WorkflowRunServices services, CancellationToken cancellationToken = default)
    {
        var prefix = $"{_displayName} '{config.Node.Id}'";
        var overlays = new Dictionary<string, SKImage>(StringComparer.Ordinal);
        try
        {
            var (bytes, mimeType) = await BytesOfAsync(config.Resolve("image"), cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("no image was given, or it is not one.");
            var operations = OperationsOf(config);
            foreach (var (name, value) in OverlaysOf(config, operations))
            {
                var overlay = await BytesOfAsync(value, cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException($"the image to lay ('{name}') is not one.");
                overlays[name] = Decoded(overlay.Bytes, "the image to lay");
            }

            services.PublishStatus("Editing the image...");
            using var source = Decoded(bytes, "the image");
            using var document = JsonDocument.Parse(operations.ToJsonString());
            var edited = ImageEditor.Apply(source, document.RootElement, name => overlays[name]);
            try
            {
                var (format, outMime) = FormatOf(TextOf(Value(config, "format")), mimeType);
                var quality = (int)Math.Clamp(NumberOf(Value(config, "quality")) ?? 90, 1, 100);
                using var data = edited.Encode(format, quality) ?? throw new InvalidOperationException($"the image could not be written as {outMime}.");

                var image = await _cache.CacheFromBytesAsync(data.ToArray(), outMime, cancellationToken: cancellationToken).ConfigureAwait(false);
                image.Width = edited.Width;
                image.Height = edited.Height;
                return NodeResult.Create().AddImageRef("image", image).AddNumber("width", edited.Width).AddNumber("height", edited.Height);
            }
            finally
            {
                if (!ReferenceEquals(edited, source))
                    edited.Dispose();
            }
        }
        catch (InvalidOperationException error) when (!error.Message.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{prefix}: {error.Message}", error);
        }
        finally
        {
            foreach (var overlay in overlays.Values)
                overlay.Dispose();
        }
    }

    /// <summary>One operation of the engine, with the values given: an input left empty is left out, for the engine's default.</summary>
    protected static JsonObject Operation(string op, params (string Name, object? Value)[] values)
    {
        var operation = new JsonObject { ["op"] = op };
        foreach (var (name, value) in values)
        {
            if (NodeOf(value) is { } node)
                operation[name] = node;
        }

        return operation;
    }

    /// <summary>A number given as a number, or as text (what a reference to another step often gives).</summary>
    protected static double? NumberOf(object? value) =>
        value switch
        {
            null => null,
            double d => d,
            int i => i,
            long l => l,
            decimal m => (double)m,
            JsonElement { ValueKind: JsonValueKind.Number } e => e.GetDouble(),
            JsonElement { ValueKind: JsonValueKind.String } e => double.TryParse(e.GetString()?.Trim().TrimEnd('%'), CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
            string s => double.TryParse(s.Trim().TrimEnd('%'), CultureInfo.InvariantCulture, out var parsed) ? parsed : null,
            _ => null,
        };

    /// <summary>A text, empty or blank being none.</summary>
    protected static string? TextOf(object? value)
    {
        var text = value switch
        {
            null => null,
            string s => s,
            JsonElement { ValueKind: JsonValueKind.String } e => e.GetString(),
            JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
            JsonElement e => e.GetRawText(),
            _ => Convert.ToString(value, CultureInfo.InvariantCulture),
        };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    protected static bool? BooleanOf(object? value) =>
        value switch
        {
            bool b => b,
            JsonElement { ValueKind: JsonValueKind.True } => true,
            JsonElement { ValueKind: JsonValueKind.False } => false,
            _ => bool.TryParse(TextOf(value), out var parsed) ? parsed : null,
        };

    private static JsonNode? NodeOf(object? value) =>
        value switch
        {
            null => null,
            JsonNode node => node,
            bool b => JsonValue.Create(b),
            double or int or long or decimal => JsonValue.Create(NumberOf(value)),
            JsonElement { ValueKind: JsonValueKind.True or JsonValueKind.False } e => JsonValue.Create(e.GetBoolean()),
            JsonElement { ValueKind: JsonValueKind.Number } e => JsonValue.Create(e.GetDouble()),
            _ => TextOf(value) is { } text ? JsonValue.Create(text) : null,
        };

    // The bytes of an image however it is given: a reference with its file, an address of this instance or of the web, base64.
    private async ValueTask<(byte[] Bytes, string MimeType)?> BytesOfAsync(object? value, CancellationToken cancellationToken)
    {
        if (ImageDisplayNode.Base64ImageOf(value) is { } inline)
            return (Convert.FromBase64String(inline.Base64), inline.MimeType);
        if (ImageDisplayNode.ResolveImageRefOrNull(value) is not { } image)
            return null;

        var mime = image.MimeType ?? "image/png";
        if (image.LocalPath is { Length: > 0 } local && System.IO.File.Exists(local))
        {
            // The person's image, or one the workflows made — never another file of the installation.
            InstallationFiles.Current.EnsureOutside(local);
            return (await System.IO.File.ReadAllBytesAsync(local, cancellationToken).ConfigureAwait(false), mime);
        }

        // An image the workflows made, kept in the files of the workspace (on disk or in an object store): by its address here, or its id.
        var id = image.Url is { } url && url.StartsWith("/api/v1/resources/", StringComparison.Ordinal) ? Path.GetFileNameWithoutExtension(url[(url.LastIndexOf('/') + 1)..]) : image.Id;
        if (id is { Length: > 0 } && await _cache.ReadBytesAsync(id, cancellationToken).ConfigureAwait(false) is { } kept)
            return (kept, mime);
        // A file of the workspace that is an image (an upload, a file a step produced), by its id.
        if (id is { Length: > 0 } && FileStores.Current is { } files && await files.ReadByIdAsync(id, FileAreas.ImageSources, cancellationToken).ConfigureAwait(false) is { } file)
            return (file, mime);
        if (image.Url is { Length: > 0 } address && Uri.TryCreate(address, UriKind.Absolute, out _))
        {
            var cached = await _cache.CacheFromUrlAsync(address, cancellationToken: cancellationToken).ConfigureAwait(false);
            return await _cache.ReadBytesAsync(cached.Id, cancellationToken).ConfigureAwait(false) is { } fetched ? (fetched, cached.MimeType ?? mime) : null;
        }
        return null;
    }

    private static SKImage Decoded(byte[] bytes, string what) =>
        SKImage.FromEncodedData(bytes) ?? throw new InvalidOperationException($"{what} cannot be read: PNG, JPEG, WebP and GIF are, SVG is not.");

    internal static (SKEncodedImageFormat Format, string MimeType) FormatOf(string? format, string sourceMimeType) =>
        (format ?? "auto").Trim().ToLowerInvariant() switch
        {
            "png" => (SKEncodedImageFormat.Png, "image/png"),
            "jpeg" or "jpg" => (SKEncodedImageFormat.Jpeg, "image/jpeg"),
            "webp" => (SKEncodedImageFormat.Webp, "image/webp"),
            "auto" or "" => sourceMimeType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) ? (SKEncodedImageFormat.Jpeg, "image/jpeg") : (SKEncodedImageFormat.Png, "image/png"),
            _ => throw new InvalidOperationException($"the format '{format}' is auto, png, jpeg or webp."),
        };
}
