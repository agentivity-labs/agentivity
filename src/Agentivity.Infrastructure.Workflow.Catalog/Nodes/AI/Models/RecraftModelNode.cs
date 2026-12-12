using System.Globalization;
using System.Text.Json;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Infrastructure.Workflows.Resources;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Models;

/// <summary>
/// Recraft as the image provider of an AI Image Generator: its options as real fields (model, style, a brand style made from
/// reference images, colours, vector output) rather than a JSON object. Recraft speaks the OpenAI images API, so the generator
/// asks it the same way; this step only says what to put in the request. Names as in Recraft's API reference, read on 2026-11-03
/// (https://www.recraft.ai/docs/api-reference/endpoints).
/// </summary>
public sealed class RecraftModelNode : ResourceNode
{
    public const string NodeType = "imagegen.recraft";

    public RecraftModelNode()
        : base(NodeType)
    {
        ResourceNodeRegistry.Register(Name, ResourcePortCategory.ImageGenModel);

        DefineMetadata(
            "Recraft Model",
            "Recraft as the image provider of an AI Image Generator: model, style, brand style, colours, vector output.",
            "ai.models",
            whenToUse: "To draw with Recraft: illustrations, brand-consistent images, vector art (SVG). Connect it to an AI Image Generator."
        );
        DefineEffects(NodeEffects.Costs);

        ClearInputPorts();
        ClearOutputPorts();
        DefineResourceOutputPort("resource", "Image Gen Model", ResourcePortCategory.ImageGenModel, maxConnections: -1);

        DefineCredentialsInput("credentials", "recraft", "Your Recraft API key", ui: new ArgumentUiMetadata { Group = "Connection", Order = 10 }, required: true);
        DefineChoice(
            "model",
            [
                ("recraftv4_1", "Recraft V4.1"),
                ("recraftv4_1_vector", "Recraft V4.1, vector (SVG)"),
                ("recraftv4_1_pro", "Recraft V4.1 Pro (2K)"),
                ("recraftv4_1_pro_vector", "Recraft V4.1 Pro, vector (SVG)"),
                ("recraftv4_1_flash", "Recraft V4.1 Flash (fast, no style)"),
                ("recraftv4_styles", "Recraft V4 Styles (with a style of yours)"),
                ("recraftv4_styles_vector", "Recraft V4 Styles, vector (SVG)"),
                ("recraftv4_styles_pro", "Recraft V4 Styles Pro (2K)"),
                ("recraftv4_styles_pro_vector", "Recraft V4 Styles Pro, vector (SVG)"),
                ("recraftv3", "Recraft V3"),
                ("recraftv3_vector", "Recraft V3, vector (SVG)"),
                ("recraftv2", "Recraft V2"),
                ("recraftv2_vector", "Recraft V2, vector (SVG)"),
            ],
            "The model. A vector one draws an SVG.",
            "recraftv4_1",
            ui: new ArgumentUiMetadata { Group = "Settings", Order = 20 },
            required: false
        );
        DefineChoice(
            "aspect_ratio",
            [("auto", "From the description"), ("1:1", "1:1"), ("16:9", "16:9"), ("9:16", "9:16"), ("3:2", "3:2"), ("2:3", "2:3"), ("4:3", "4:3"), ("3:4", "3:4"), ("5:4", "5:4"), ("4:5", "4:5"), ("2:1", "2:1"), ("1:2", "1:2"), ("14:10", "14:10"), ("10:14", "10:14"), ("6:10", "6:10")],
            "Shape of the image. Over the size of the generator.",
            "auto",
            ui: new ArgumentUiMetadata { Group = "Settings", Order = 30 },
            required: false
        );
        DefineInput("style", ArgumentType.Text, "A style of Recraft, for the V3 and V2 models: e.g. Photorealism, Illustration, Hand-drawn, Vector art, Line art.", "", ui: new ArgumentUiMetadata { Group = "Style", Order = 40 }, required: false);
        DefineInput(
            "style_id",
            ArgumentType.Text,
            "Your own style, made from reference images: choose it in the list of your Recraft account, or make one there from images; an ID (36 characters) can also be typed. A style works only with the model it was made for (V4 Styles when made here without saying), and not with Flash nor together with a style.",
            "",
            ui: new ArgumentUiMetadata { Group = "Style", Order = 50, LiveList = $"{RecraftOperations.Definition.Id}/{RecraftOperations.StyleList}", LiveListCredentials = "credentials" },
            required: false
        );
        DefineInput("colors", ArgumentType.Text, "Colours to use, as hex codes separated by commas: #1B2B3C, #F5A623 (10 at most).", "", ui: new ArgumentUiMetadata { Group = "Style", Order = 60 }, required: false);
        DefineInput("background_color", ArgumentType.Text, "Background colour, as a hex code: #FFFFFF.", "", ui: new ArgumentUiMetadata { Group = "Style", Order = 70 }, required: false);
        DefineInput("negative_prompt", ArgumentType.Text, "What not to draw, for the V3 and V2 models.", "", ui: new ArgumentUiMetadata { Group = "Style", Order = 80 }, required: false);
        DefineChoice("image_format", [("webp", "WebP"), ("png", "PNG")], "File format of a raster image (a vector one is SVG).", "png", ui: new ArgumentUiMetadata { Group = "Settings", Order = 90 }, required: false);
        DefineInput(
            "extra_parameters",
            ArgumentType.Text,
            "Other parameters of Recraft, as a JSON object put in the request as it is: e.g. {\"controls\": {\"artistic_level\": 2}}. Over the fields above.",
            "",
            ui: new ArgumentUiMetadata { Group = "Settings", Order = 100, Multiline = true, Rows = 4 },
            required: false
        );

        DefineIcon(NodeIcon.Material(0xe40a, "#0F0F0F"));
    }

    /// <summary>What the fields of a Recraft Model put in the request, with Recraft's own names; an error that says which field is wrong.</summary>
    public static IReadOnlyDictionary<string, JsonElement> ParametersOf(ResourceBinding binding)
    {
        var parameters = new Dictionary<string, object>(StringComparer.Ordinal);
        if (Text(binding, "aspect_ratio") is { } ratio && ratio != "auto")
            parameters["size"] = ratio;
        if (Text(binding, "style") is { } style)
            parameters["style"] = style;
        if (Text(binding, "style_id") is { } styleId)
        {
            // Recraft answers a name with "can't decode JSON body: uuid: incorrect UUID length": said here in plain words.
            if (!Guid.TryParse(styleId, out _))
                throw new InvalidOperationException($"Style id of the Recraft Model takes the id of a Recraft style (36 characters), not its name: '{styleId}'. Choose the style in the list of the field.");
            parameters["style_id"] = styleId;
        }
        if (Text(binding, "negative_prompt") is { } negative)
            parameters["negative_prompt"] = negative;
        if (!(Text(binding, "model") ?? "recraftv4_1").EndsWith("_vector", StringComparison.Ordinal))
            parameters["image_format"] = Text(binding, "image_format") ?? "png";

        var controls = new Dictionary<string, object>(StringComparer.Ordinal);
        if (Text(binding, "colors") is { } colors)
        {
            var list = colors.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(c => new { rgb = Rgb(c, "colors") }).ToList();
            if (list.Count > 10)
                throw new InvalidOperationException("Recraft takes 10 colours at most.");
            if (list.Count > 0)
                controls["colors"] = list;
        }

        if (Text(binding, "background_color") is { } background)
            controls["background_color"] = new { rgb = Rgb(background, "background_color") };
        if (controls.Count > 0)
            parameters["controls"] = controls;

        using var document = JsonDocument.Parse(JsonSerializer.Serialize(parameters));
        return document.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.Clone(), StringComparer.Ordinal);
    }

    private static string? Text(ResourceBinding binding, string key) => binding.GetString(key)?.Trim() is { Length: > 0 } value ? value : null;

    private static int[] Rgb(string hex, string field)
    {
        var value = hex.Trim().TrimStart('#');
        if (value.Length == 3)
            value = string.Concat(value.Select(c => $"{c}{c}"));
        if (value.Length != 6 || !int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var number))
            throw new InvalidOperationException($"'{hex}' in {field} of the Recraft Model is not a colour: write it as a hex code, such as #1B2B3C.");
        return [(number >> 16) & 0xFF, (number >> 8) & 0xFF, number & 0xFF];
    }
}
