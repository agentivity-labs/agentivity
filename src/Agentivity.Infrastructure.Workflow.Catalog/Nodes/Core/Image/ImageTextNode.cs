using System.Text.Json.Nodes;
using Agentivity.Domain.Common;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Image;

/// <summary>Writes a text over an image, wrapped to its width: a title, a caption, a call to action.</summary>
public sealed class ImageTextNode : ImageStepNode
{
    public new const string NodeType = "core.image.text";

    /// <summary>Where a text or an image is laid on the image.</summary>
    internal static (string Value, string Label)[] Positions =>
    [
        ("top-left", "Top left"),
        ("top", "Top"),
        ("top-right", "Top right"),
        ("left", "Left"),
        ("center", "Centre"),
        ("right", "Right"),
        ("bottom-left", "Bottom left"),
        ("bottom", "Bottom"),
        ("bottom-right", "Bottom right"),
    ];

    public ImageTextNode(ImageCacheService cache)
        : base(
            NodeType,
            cache,
            "Image Text",
            "Writes a text over an image (a title, a caption), wrapped to its width, on the server.",
            "To put a title or a caption on an image itself, in the words given, exactly: an image model would misspell it. Nothing is sent to any provider."
        )
    {
        DefineInput("text", ArgumentType.Text, "The text to write. A new line starts a new line.", ui: new ArgumentUiMetadata { Group = "Text", Order = 20, Multiline = true, Rows = 3 }, required: true);
        DefineChoice("position", Positions, "Where the text goes.", "bottom", ui: new ArgumentUiMetadata { Group = "Text", Order = 30 }, required: false);
        DefineInput("size", ArgumentType.Number, "Size of the letters, in percent of the image's height.", 6, ui: new ArgumentUiMetadata { Group = "Text", Order = 40 }, required: false);
        DefineInput("bold", ArgumentType.Boolean, "Bold letters.", true, ui: new ArgumentUiMetadata { Group = "Text", Order = 50 }, required: false);
        DefineInput("color", ArgumentType.Text, "Colour of the letters, as a hex code: #FFFFFF.", "#FFFFFF", ui: new ArgumentUiMetadata { Group = "Look", Order = 60 }, required: false);
        DefineInput("background", ArgumentType.Text, "A band behind the text, as a hex code with its transparency last (#00000080); empty for none.", "", ui: new ArgumentUiMetadata { Group = "Look", Order = 70 }, required: false);
        DefineInput("shadow", ArgumentType.Boolean, "A shadow under the letters, when there is no band.", true, ui: new ArgumentUiMetadata { Group = "Look", Order = 80 }, required: false);
        DefineInput("margin", ArgumentType.Number, "Space from the edges, in percent of the image's shorter side.", 5, ui: new ArgumentUiMetadata { Group = "Look", Order = 90 }, required: false);
        DefineInput("max_width", ArgumentType.Number, "Widest a line may be, in percent of the image's width.", 90, ui: new ArgumentUiMetadata { Group = "Look", Order = 100 }, required: false);
        DefineFileAndOutputs();
        DefineIcon(NodeIcon.Material(0xe262, "#0ea5e9"));
    }

    protected override JsonArray OperationsOf(NodeConfig config) =>
    [
        Operation(
            "text",
            ("text", TextOf(Value(config, "text")) ?? throw new InvalidOperationException("there is no text to write.")),
            ("position", TextOf(Value(config, "position"))),
            ("size", NumberOf(Value(config, "size"))),
            ("bold", BooleanOf(Value(config, "bold"))),
            ("color", TextOf(Value(config, "color"))),
            ("background", TextOf(Value(config, "background"))),
            ("shadow", BooleanOf(Value(config, "shadow"))),
            ("margin", NumberOf(Value(config, "margin"))),
            ("max_width", NumberOf(Value(config, "max_width")))
        ),
    ];
}
