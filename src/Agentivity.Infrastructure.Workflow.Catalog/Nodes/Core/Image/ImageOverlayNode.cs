using System.Text.Json.Nodes;
using Agentivity.Domain.Common;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Image;

/// <summary>Lays another image over this one: a logo, a watermark, a badge.</summary>
public sealed class ImageOverlayNode : ImageStepNode
{
    public new const string NodeType = "core.image.overlay";

    private const string Laid = "overlay";

    public ImageOverlayNode(ImageCacheService cache)
        : base(
            NodeType,
            cache,
            "Image Overlay",
            "Lays another image over an image (a logo, a watermark), at a place and a width, on the server.",
            "To put a logo or a watermark on an image. Nothing is sent to any provider."
        )
    {
        DefineInput("overlay", ArgumentType.ImageRef, "The image to lay: a logo's address (https://…), a step's image, or an image in base64. A PNG keeps its transparency.", ui: new ArgumentUiMetadata { Group = "Overlay", Order = 20 }, required: true);
        DefineChoice("position", ImageTextNode.Positions, "Where it goes.", "bottom-right", ui: new ArgumentUiMetadata { Group = "Overlay", Order = 30 }, required: false);
        DefineInput("width", ArgumentType.Number, "Its width, in percent of the image's width.", 20, ui: new ArgumentUiMetadata { Group = "Overlay", Order = 40 }, required: false);
        DefineInput("margin", ArgumentType.Number, "Space from the edges, in percent of the image's shorter side.", 4, ui: new ArgumentUiMetadata { Group = "Overlay", Order = 50 }, required: false);
        DefineInput("opacity", ArgumentType.Number, "Its opacity, from 0 (invisible) to 100.", 100, ui: new ArgumentUiMetadata { Group = "Overlay", Order = 60 }, required: false);
        DefineFileAndOutputs();
        DefineIcon(NodeIcon.Material(0xe3f4, "#0ea5e9"));
    }

    protected override JsonArray OperationsOf(NodeConfig config) =>
    [
        Operation("overlay", ("image", Laid), ("position", TextOf(Value(config, "position"))), ("width", NumberOf(Value(config, "width"))), ("margin", NumberOf(Value(config, "margin"))), ("opacity", NumberOf(Value(config, "opacity")))),
    ];

    protected override IEnumerable<(string Name, object? Image)> OverlaysOf(NodeConfig config, JsonArray operations) => [(Laid, Value(config, "overlay"))];
}
