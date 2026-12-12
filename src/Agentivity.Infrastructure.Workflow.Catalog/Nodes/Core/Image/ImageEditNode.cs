using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Domain.Common;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Image;

/// <summary>
/// Makes an image ready to post, on the server, by a JSON list of operations done in their order (see <see cref="ImageEditor"/>).
/// Replaced by the steps of the family, one per thing to do with its settings as declared inputs (Image Fit, Image Crop,
/// Image Text…): it still runs in the workflows that have it, and is no longer offered.
/// </summary>
public sealed class ImageEditNode : ImageStepNode
{
    public new const string NodeType = "core.image.edit";

    public ImageEditNode(ImageCacheService cache)
        : base(
            NodeType,
            cache,
            "Image Edit",
            "Crops, resizes, fits to a platform's format, adjusts, writes a text and lays a logo on an image, on the server.",
            "To make an image ready to post without another tool: fit it to an Instagram post, a story or LinkedIn, crop it on its subject, add a title or a logo, change its file format. Nothing is sent to any provider."
        )
    {
        DefineInput(
            "operations",
            ArgumentType.Text,
            $$"""
            The operations, as a JSON list done in its order: {{ImageEditor.OperationNames}}. For example
            [{"op": "fit", "size": "story"}, {"op": "text", "text": "5 tips", "position": "top", "size": 7}, {"op": "overlay", "image": "https://…/logo.png", "width": 15}].
            Sizes: "1080x1350" or {{string.Join(", ", ImageEditor.Formats.Keys)}}.
            """,
            "[]",
            ui: new ArgumentUiMetadata { Group = "Image", Order = 20, Multiline = true, Rows = 8 },
            required: false
        );
        DefineFileAndOutputs();
        DefineReplacedBy(ImageFitNode.NodeType);
        DefineIcon(NodeIcon.Material(0xe3be, "#0ea5e9"));
    }

    protected override JsonArray OperationsOf(NodeConfig config)
    {
        var text = TextOf(config.Resolve("operations")) ?? "[]";
        try
        {
            return JsonNode.Parse(text) as JsonArray ?? throw new InvalidOperationException("The operations are a JSON list: [{\"op\": \"fit\", \"size\": \"story\"}, …].");
        }
        catch (JsonException error)
        {
            throw new InvalidOperationException($"the operations are not JSON: {error.Message}", error);
        }
    }

    // An overlay names its image by an address or a step's image, written in the list.
    protected override IEnumerable<(string Name, object? Image)> OverlaysOf(NodeConfig config, JsonArray operations)
    {
        using var document = JsonDocument.Parse(operations.ToJsonString());
        return [.. ImageEditor.OverlaysOf(document.RootElement).Select(name => (name, (object?)name))];
    }
}
