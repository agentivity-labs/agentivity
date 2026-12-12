using System.Text.Json.Nodes;
using Agentivity.Domain.Common;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Image;

/// <summary>Retouches an image: brightness, contrast, saturation, then a blur or a sharpening; 0 changes nothing.</summary>
public sealed class ImageAdjustNode : ImageStepNode
{
    public new const string NodeType = "core.image.adjust";

    public ImageAdjustNode(ImageCacheService cache)
        : base(
            NodeType,
            cache,
            "Image Adjust",
            "Changes the brightness, contrast and saturation of an image, blurs or sharpens it, on the server.",
            "To retouch an image: lighter, more contrast, black and white (saturation -100), a soft blur behind a text, a sharper photo. Nothing is sent to any provider."
        )
    {
        DefineInput("brightness", ArgumentType.Number, "From -100 (darker) to 100 (lighter); 0 changes nothing.", 0, ui: new ArgumentUiMetadata { Group = "Colours", Order = 20 }, required: false);
        DefineInput("contrast", ArgumentType.Number, "From -100 to 100; 0 changes nothing.", 0, ui: new ArgumentUiMetadata { Group = "Colours", Order = 30 }, required: false);
        DefineInput("saturation", ArgumentType.Number, "From -100 (black and white) to 100 (vivid); 0 changes nothing.", 0, ui: new ArgumentUiMetadata { Group = "Colours", Order = 40 }, required: false);
        DefineInput("blur", ArgumentType.Number, "Blur radius in pixels; 0 for none.", 0, ui: new ArgumentUiMetadata { Group = "Detail", Order = 50 }, required: false);
        DefineInput("sharpen", ArgumentType.Number, "Sharpening, from 0 (none) to 100.", 0, ui: new ArgumentUiMetadata { Group = "Detail", Order = 60 }, required: false);
        DefineFileAndOutputs();
        DefineIcon(NodeIcon.Material(0xe429, "#0ea5e9"));
    }

    protected override JsonArray OperationsOf(NodeConfig config)
    {
        var operations = new JsonArray();
        var brightness = NumberOf(Value(config, "brightness")) ?? 0;
        var contrast = NumberOf(Value(config, "contrast")) ?? 0;
        var saturation = NumberOf(Value(config, "saturation")) ?? 0;
        if (brightness != 0 || contrast != 0 || saturation != 0)
            operations.Add(Operation("adjust", ("brightness", brightness), ("contrast", contrast), ("saturation", saturation)));
        if (NumberOf(Value(config, "blur")) is { } radius && radius > 0)
            operations.Add(Operation("blur", ("radius", radius)));
        if (NumberOf(Value(config, "sharpen")) is { } amount && amount > 0)
            operations.Add(Operation("sharpen", ("amount", amount)));
        return operations;
    }
}
