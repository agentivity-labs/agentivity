using System.Text.Json.Nodes;
using Agentivity.Domain.Common;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Image;

/// <summary>Crops an image: the largest part of a shape around a point (its subject), or a rectangle in pixels.</summary>
public sealed class ImageCropNode : ImageStepNode
{
    public new const string NodeType = "core.image.crop";

    public ImageCropNode(ImageCacheService cache)
        : base(
            NodeType,
            cache,
            "Image Crop",
            "Crops an image to a shape around its subject, or to a rectangle in pixels, on the server.",
            "To keep the part of an image that matters: a square or a portrait cut around its subject, or an exact rectangle. Nothing is sent to any provider."
        )
    {
        DefineChoice(
            "shape",
            [("1:1", "Square (1:1)"), ("4:5", "Portrait (4:5)"), ("3:4", "Portrait (3:4)"), ("2:3", "Portrait (2:3)"), ("9:16", "Tall (9:16)"), ("16:9", "Wide (16:9)"), ("3:2", "Landscape (3:2)"), ("4:3", "Landscape (4:3)"), ("area", "The rectangle below, in pixels")],
            "The shape kept: the largest part of it around the focus, or the rectangle below.",
            "1:1",
            ui: new ArgumentUiMetadata { Group = "Crop", Order = 20 },
            required: false
        );
        DefineInput("focus_x", ArgumentType.Number, "Where the crop centres across, in percent of the width.", 50, ui: new ArgumentUiMetadata { Group = "Crop", Order = 30 }, required: false);
        DefineInput("focus_y", ArgumentType.Number, "Where the crop centres down, in percent of the height.", 50, ui: new ArgumentUiMetadata { Group = "Crop", Order = 40 }, required: false);
        DefineInput("x", ArgumentType.Number, "Left of the rectangle, in pixels.", 0, ui: new ArgumentUiMetadata { Group = "Rectangle", Order = 50 }, required: false);
        DefineInput("y", ArgumentType.Number, "Top of the rectangle, in pixels.", 0, ui: new ArgumentUiMetadata { Group = "Rectangle", Order = 60 }, required: false);
        DefineInput("width", ArgumentType.Number, "Width of the rectangle, in pixels; the rest of the image when empty.", ui: new ArgumentUiMetadata { Group = "Rectangle", Order = 70 }, required: false);
        DefineInput("height", ArgumentType.Number, "Height of the rectangle, in pixels; the rest of the image when empty.", ui: new ArgumentUiMetadata { Group = "Rectangle", Order = 80 }, required: false);
        DefineFileAndOutputs();
        DefineIcon(NodeIcon.Material(0xe3be, "#0ea5e9"));
    }

    protected override JsonArray OperationsOf(NodeConfig config)
    {
        var shape = TextOf(Value(config, "shape")) ?? "1:1";
        if (shape.Equals("area", StringComparison.OrdinalIgnoreCase))
            return [Operation("crop", ("x", NumberOf(Value(config, "x")) ?? 0), ("y", NumberOf(Value(config, "y")) ?? 0), ("width", NumberOf(Value(config, "width"))), ("height", NumberOf(Value(config, "height"))))];
        return [Operation("crop", ("aspect", shape), ("focus_x", NumberOf(Value(config, "focus_x"))), ("focus_y", NumberOf(Value(config, "focus_y"))))];
    }
}
