using System.Text.Json.Nodes;
using Agentivity.Domain.Common;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Image;

/// <summary>Frames an image: a border around it, then rounded corners, the frame included.</summary>
public sealed class ImageFrameNode : ImageStepNode
{
    public new const string NodeType = "core.image.frame";

    public ImageFrameNode(ImageCacheService cache)
        : base(
            NodeType,
            cache,
            "Image Frame",
            "Puts a border around an image and rounds its corners, on the server.",
            "To frame an image: a white or coloured border, rounded corners as on a card. Nothing is sent to any provider."
        )
    {
        DefineInput("border_width", ArgumentType.Number, "Width of the border, in pixels; 0 for none. The border makes the image larger.", 20, ui: new ArgumentUiMetadata { Group = "Border", Order = 20 }, required: false);
        DefineInput("border_color", ArgumentType.Text, "Colour of the border, as a hex code: #FFFFFF.", "#FFFFFF", ui: new ArgumentUiMetadata { Group = "Border", Order = 30 }, required: false);
        DefineInput("corner_radius", ArgumentType.Number, "Radius of the rounded corners, in pixels; 0 for square corners. Kept by PNG and WebP, not JPEG.", 0, ui: new ArgumentUiMetadata { Group = "Corners", Order = 40 }, required: false);
        DefineFileAndOutputs();
        DefineIcon(NodeIcon.Material(0xe3c6, "#0ea5e9"));
    }

    protected override JsonArray OperationsOf(NodeConfig config)
    {
        var operations = new JsonArray();
        if (NumberOf(Value(config, "border_width")) is { } width && width > 0)
            operations.Add(Operation("border", ("width", width), ("color", TextOf(Value(config, "border_color")))));
        if (NumberOf(Value(config, "corner_radius")) is { } radius && radius > 0)
            operations.Add(Operation("round", ("radius", radius)));
        return operations;
    }
}
