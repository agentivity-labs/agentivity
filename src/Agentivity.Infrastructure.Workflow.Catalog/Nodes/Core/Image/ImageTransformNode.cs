using System.Text.Json.Nodes;
using Agentivity.Domain.Common;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Image;

/// <summary>Turns an image (any angle, the corners filled) and flips it as in a mirror.</summary>
public sealed class ImageTransformNode : ImageStepNode
{
    public new const string NodeType = "core.image.transform";

    public ImageTransformNode(ImageCacheService cache)
        : base(
            NodeType,
            cache,
            "Image Transform",
            "Rotates an image by an angle and flips it as in a mirror, on the server.",
            "To turn a photo the right way up, or mirror it. Nothing is sent to any provider."
        )
    {
        DefineInput("rotate", ArgumentType.Number, "Angle to turn, in degrees, clockwise; 0 for none.", 0, ui: new ArgumentUiMetadata { Group = "Transform", Order = 20 }, required: false);
        DefineInput("background", ArgumentType.Text, "Colour of the corners an angle leaves, as a hex code; empty for transparent.", "", ui: new ArgumentUiMetadata { Group = "Transform", Order = 30 }, required: false);
        DefineChoice("flip", [("none", "None"), ("horizontal", "Left to right"), ("vertical", "Upside down")], "Flips it as in a mirror, after turning it.", "none", ui: new ArgumentUiMetadata { Group = "Transform", Order = 40 }, required: false);
        DefineFileAndOutputs();
        DefineIcon(NodeIcon.Material(0xe41a, "#0ea5e9"));
    }

    protected override JsonArray OperationsOf(NodeConfig config)
    {
        var operations = new JsonArray();
        if (NumberOf(Value(config, "rotate")) is { } degrees && degrees % 360 != 0)
            operations.Add(Operation("rotate", ("degrees", degrees), ("background", TextOf(Value(config, "background")))));
        var flip = (TextOf(Value(config, "flip")) ?? "none").ToLowerInvariant();
        if (flip != "none")
            operations.Add(Operation("flip", ("direction", flip)));
        return operations;
    }
}
