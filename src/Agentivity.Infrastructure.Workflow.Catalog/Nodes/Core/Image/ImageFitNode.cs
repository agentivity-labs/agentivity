using System.Text.Json.Nodes;
using Agentivity.Domain.Common;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Image;

/// <summary>
/// Puts an image to a platform's format or to a size: the whole image with the space left filled (by itself blurred, a colour
/// or nothing), or filling the format cropped around a point, or within it at its own shape, or stretched to it.
/// </summary>
public sealed class ImageFitNode : ImageStepNode
{
    public new const string NodeType = "core.image.fit";

    /// <summary>The platforms' formats, then a size of one's own.</summary>
    internal static (string Value, string Label)[] Sizes =>
    [
        ("instagram_square", "Instagram post, square (1080×1080)"),
        ("instagram_portrait", "Instagram post, portrait (1080×1350)"),
        ("story", "Story, Reel, TikTok (1080×1920)"),
        ("linkedin", "LinkedIn post (1200×627)"),
        ("linkedin_square", "LinkedIn post, square (1200×1200)"),
        ("x", "X post (1600×900)"),
        ("facebook", "Facebook post (1200×630)"),
        ("youtube_thumbnail", "YouTube thumbnail (1280×720)"),
        ("pinterest", "Pinterest pin (1000×1500)"),
        ("custom", "Width and height below"),
    ];

    public ImageFitNode(ImageCacheService cache)
        : base(
            NodeType,
            cache,
            "Image Fit",
            "Puts an image to a platform's format (Instagram, story, LinkedIn, X…) or to a size, on the server.",
            "To make an image the size a platform asks for: the whole image with the space left filled by itself blurred, or filling the format cropped around its subject. Nothing is sent to any provider."
        )
    {
        DefineChoice("size", Sizes, "The format: a platform's, or custom for the width and height below.", "instagram_square", ui: new ArgumentUiMetadata { Group = "Format", Order = 20 }, required: false);
        DefineInput("width", ArgumentType.Number, "Width in pixels, for a custom size.", ui: new ArgumentUiMetadata { Group = "Format", Order = 30, RequiredWhen = new Dictionary<string, IReadOnlyList<string>> { ["size"] = ["custom"] } }, required: false);
        DefineInput("height", ArgumentType.Number, "Height in pixels, for a custom size.", ui: new ArgumentUiMetadata { Group = "Format", Order = 40, RequiredWhen = new Dictionary<string, IReadOnlyList<string>> { ["size"] = ["custom"] } }, required: false);
        DefineChoice(
            "mode",
            [("pad", "Whole image, the space left filled"), ("cover", "Fill the format, cropped around the focus"), ("contain", "Whole image at its own shape, within the size"), ("stretch", "Stretched to the size")],
            "How the image takes the format.",
            "pad",
            ui: new ArgumentUiMetadata { Group = "Format", Order = 50 },
            required: false
        );
        DefineChoice("fill", [("blur", "The image itself, blurred"), ("color", "The colour below"), ("transparent", "Nothing (transparent)")], "What fills the space left, in the Whole image mode.", "blur", ui: new ArgumentUiMetadata { Group = "Format", Order = 60 }, required: false);
        DefineInput("fill_color", ArgumentType.Text, "The colour of the space left, as a hex code: #FFFFFF.", "#FFFFFF", ui: new ArgumentUiMetadata { Group = "Format", Order = 70 }, required: false);
        DefineInput("focus_x", ArgumentType.Number, "Where the crop centres across, in percent of the width (Fill mode).", 50, ui: new ArgumentUiMetadata { Group = "Focus", Order = 80 }, required: false);
        DefineInput("focus_y", ArgumentType.Number, "Where the crop centres down, in percent of the height (Fill mode).", 50, ui: new ArgumentUiMetadata { Group = "Focus", Order = 90 }, required: false);
        DefineFileAndOutputs();
        DefineIcon(NodeIcon.Material(0xe3be, "#0ea5e9"));
    }

    protected override JsonArray OperationsOf(NodeConfig config)
    {
        var chosen = TextOf(Value(config, "size")) ?? "instagram_square";
        string size;
        if (chosen.Equals("custom", StringComparison.OrdinalIgnoreCase))
        {
            if (NumberOf(Value(config, "width")) is not > 0 || NumberOf(Value(config, "height")) is not > 0)
                throw new InvalidOperationException("a custom size takes a width and a height, in pixels.");
            size = $"{(int)NumberOf(Value(config, "width"))!.Value}x{(int)NumberOf(Value(config, "height"))!.Value}";
        }
        else
        {
            size = chosen;
        }

        var mode = (TextOf(Value(config, "mode")) ?? "pad").ToLowerInvariant();
        if (mode == "pad")
        {
            var fill = (TextOf(Value(config, "fill")) ?? "blur").ToLowerInvariant();
            var background = fill switch
            {
                "blur" => "blur",
                "transparent" => "transparent",
                "color" => TextOf(Value(config, "fill_color")) ?? "#FFFFFF",
                _ => throw new InvalidOperationException($"the fill '{fill}' is blur, color or transparent."),
            };
            return [Operation("fit", ("size", size), ("background", background))];
        }

        if (mode is not ("cover" or "contain" or "stretch"))
            throw new InvalidOperationException($"the mode '{mode}' is pad, cover, contain or stretch.");
        return [Operation("resize", ("size", size), ("fit", mode), ("focus_x", Value(config, "focus_x")), ("focus_y", Value(config, "focus_y")))];
    }
}
