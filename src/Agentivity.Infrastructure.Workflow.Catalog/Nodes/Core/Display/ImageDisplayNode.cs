using System.Text.Json;
using Agentivity.Domain.Common;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Interactions;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Interactions;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Infrastructure.Workflows.Resources;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Display;

/// <summary>
/// Renders whatever image is bound to <c>value</c> directly on the node — drop it after an image
/// generator (e.g. <c>ai.media.ai_image_gen</c>) to preview the result on the canvas instead of
/// opening the run inspector. Purely a viewer: the image passes straight through to <c>out</c>.
/// <para>
/// It takes an image reference, a plain address, or an image in base64 (stored as a file first, so that it can be shown and
/// downloaded like any other). Given a channel (the run's Chat Channel), it shows the image in the run's chat as well.
/// </para>
/// </summary>
public sealed class ImageDisplayNode : DisplayNode
{
    private readonly ImageCacheService? _cache;

    public ImageDisplayNode(ImageCacheService? cache = null)
        : base(
            "core.display.image",
            "Image Viewer",
            "Displays a generated or referenced image directly on the node, and in the chat when a channel is connected.",
            "core.display",
            "To see an image made by an earlier step, such as an image generator, right on the canvas, or in the run's chat. It passes the image on unchanged."
        )
    {
        _cache = cache;

        DefineResourceInputPort("channel", "Channel", ResourcePortCategory.InteractionChannel, "Optional: the Chat Channel to show the image in as well");
        DefineInput(
            "value",
            ArgumentType.ImageRef,
            "The image to display: an image generator's output (`{{ some_node.image }}`), an address (https://…), or an image in base64.",
            defaultValue: null,
            ui: new ArgumentUiMetadata { Group = "Display", Order = 20 },
            required: true
        );
        DefineInput("caption", ArgumentType.Text, "Optional: the text under the image in the chat.", "", ui: new ArgumentUiMetadata { Group = "Display", Order = 30 }, required: false);
        DefineOutput("value", ArgumentType.ImageRef, "The same image reference, passed through unchanged.");

        DefineIcon(NodeIcon.Material(0xe3f4, "#3b82f6"));
    }

    protected override object? ResolveValue(NodeConfig config) => ResolveImageRefOrNull(config.Resolve("value"));

    protected override async ValueTask<object?> ResolveValueAsync(NodeConfig config, WorkflowRunServices services, CancellationToken cancellationToken)
    {
        var resolved = config.Resolve("value");
        var image = ResolveImageRefOrNull(resolved) ?? await StoreBase64Async(resolved, cancellationToken).ConfigureAwait(false);
        if (image?.Url is { Length: > 0 } && ResourceResolver.TryResolve(config, "channel", ResourcePortCategory.InteractionChannel) is { } channel)
            await ShowInChatAsync(config, services, channel, image, cancellationToken).ConfigureAwait(false);
        return image;
    }

    protected override void WriteValueOutput(NodeResult result, object? value) => result.AddImageRef("value", value as ImageRef);

    // The image as a message of the channel: the chat's own picture widget, which shows it and offers it to download.
    private static async ValueTask ShowInChatAsync(NodeConfig config, WorkflowRunServices services, ResourceBinding binding, ImageRef image, CancellationToken cancellationToken)
    {
        var channelType = NodeInstanceRegistry.GetAs<IHumanInteractionChannel>(binding.SourceNode.NodeType)?.ChannelType ?? binding.GetString("channel_type");
        if (channelType is null)
            return;

        var caption = config.Resolve("caption")?.ToString();
        var content = new
        {
            content = new object[]
            {
                // A block is the widget's type beside its own fields: the channel puts the fields in the widget's props.
                new
                {
                    type = "ImageGallery",
                    title = string.IsNullOrWhiteSpace(caption) ? "Image" : caption,
                    images = new[] { new { url = image.Url, alt = string.IsNullOrWhiteSpace(caption) ? image.FileName : caption, download = image.FileName ?? "image" } },
                    columns = 1,
                },
            },
        };
        var request = new InteractionRequest
        {
            Id = Guid.NewGuid(),
            RunId = services.RunId,
            NodeId = config.Node.Id,
            Kind = InteractionKind.Message,
            Operation = HumanInteractionOperation.Send,
            ChannelType = channelType,
            Title = string.IsNullOrWhiteSpace(caption) ? "Image" : caption,
            ExecutionId = services.ExecutionId,
            StreamId = services.StreamId,
            Metadata = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["human_review.tool_arguments_json"] = JsonSerializer.Serialize(content) },
        };
        var channel = new ChannelBinding(ChannelType: channelType, Credentials: binding.GetString("credentials"), Respondent: binding.GetString("respondent"), Properties: binding);
        await HumanInteractionChannelDispatcher.ExecuteAsync(channel, request, cancellationToken).ConfigureAwait(false);
    }

    // An image given in base64 (a data: address, or the bare bytes) is stored as a file: an address shows it, and downloads it.
    private async ValueTask<ImageRef?> StoreBase64Async(object? resolved, CancellationToken cancellationToken)
    {
        if (_cache is null || Base64ImageOf(resolved) is not { } image)
            return null;
        return await _cache.CacheFromBase64Async(image.Base64, image.MimeType, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>An image given in base64, bare or as a data: address; null for anything else.</summary>
    internal static (string Base64, string MimeType)? Base64ImageOf(object? resolved)
    {
        var text = (resolved is JsonElement { ValueKind: JsonValueKind.String } element ? element.GetString() : resolved as string)?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;

        var mimeType = "image/png";
        if (text.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            var comma = text.IndexOf(',');
            if (comma < 0 || !text[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                return null;
            mimeType = text[5..comma].Split(';')[0];
            text = text[(comma + 1)..];
        }

        return text.Length < 16 || !System.Buffers.Text.Base64.IsValid(text) ? null : (text, mimeType);
    }

    /// <summary>
    /// Same tolerant shapes <c>WordPressPublishMediaNode.ResolveImageRef</c> accepts (a bound
    /// value can arrive as a native <see cref="ImageRef"/>, a <see cref="JsonElement"/>, or a raw
    /// JSON string depending on how the producing node wrote it), and a plain address — nullable here since a Display
    /// node has nothing sensible to throw for: an unwired or not-yet-run input just shows empty.
    /// </summary>
    internal static ImageRef? ResolveImageRefOrNull(object? resolved)
    {
        if (resolved is ImageRef imageRef)
            return imageRef;

        // A file of the workspace (an upload, a file a step produced) that is an image.
        if (FileRef.ImageOf(resolved) is { } fromFile)
            return fromFile;

        if (resolved is List<ImageRef> { Count: > 0 } images)
            return images[0];

        if (resolved is JsonElement { ValueKind: JsonValueKind.Object } jsonObject)
            return JsonSerializer.Deserialize<ImageRef>(jsonObject.GetRawText());

        if (resolved is JsonElement { ValueKind: JsonValueKind.Array } jsonArray)
            return JsonSerializer.Deserialize<List<ImageRef>>(jsonArray.GetRawText()) is { Count: > 0 } list ? list[0] : null;

        if (resolved is JsonElement { ValueKind: JsonValueKind.String } jsonString)
            resolved = jsonString.GetString();

        if (resolved is string text && !string.IsNullOrWhiteSpace(text))
        {
            text = text.Trim();
            if (Uri.TryCreate(text, UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp))
                return ImageRef.FromUrl(text);
            if (text.StartsWith("/api/v1/resources/", StringComparison.Ordinal))
                return new ImageRef { Url = text, FileName = text[(text.LastIndexOf('/') + 1)..] };
            try
            {
                return text.StartsWith('{') ? JsonSerializer.Deserialize<ImageRef>(text) : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        return null;
    }
}
