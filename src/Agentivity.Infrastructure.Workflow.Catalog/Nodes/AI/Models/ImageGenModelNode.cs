using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Infrastructure.Workflows.Resources;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Models;

public sealed class ImageGenModelNode : ResourceNode
{
    public ImageGenModelNode()
        : base("imagegen.model")
    {
        ResourceNodeRegistry.Register(Name, ResourcePortCategory.ImageGenModel);

        DefineMetadata("Image Gen Model", "An image provider that speaks the OpenAI images API (OpenAI, Recraft…), its model and settings.", "ai.models", whenToUse: "To choose the image provider, model, quality and style used by the AI Image Generator. Plug it into the AI Image Generator.");
        DefineEffects(NodeEffects.Costs);

        ClearInputPorts();
        ClearOutputPorts();
        DefineResourceOutputPort("resource", "Image Gen Model", ResourcePortCategory.ImageGenModel, maxConnections: -1);

        DefineCredentialsInput("credentials", "openai_image", "The provider's connection: its key, and its base URL for a provider other than OpenAI (Recraft: https://external.api.recraft.ai/v1)", ui: new ArgumentUiMetadata { Group = "Connection", Order = 10 }, required: true);
        DefineInput("model", ArgumentType.Text, "The model to draw with: gpt-image-1.5 at OpenAI; at another provider, one of its own (Recraft: recraftv3), or empty for its default", "gpt-image-1.5", ui: new ArgumentUiMetadata { Group = "Settings", Order = 20 }, required: false);
        DefineChoice("quality", [("low", "Low (fast)"), ("medium", "Medium"), ("high", "High")], "Image quality", "medium", ui: new ArgumentUiMetadata { Group = "Settings", Order = 30 }, required: false);
        DefineChoice("style", [("none", "As described"), ("vivid", "Vivid"), ("natural", "Natural")], "Look of the image, said to the model with the description", "none", ui: new ArgumentUiMetadata { Group = "Settings", Order = 40 }, required: false);

        DefineInput(
            "extra_parameters",
            ArgumentType.Text,
            "Parameters of the provider itself, as a JSON object put in the request as it is: e.g. {\"style\": \"digital_illustration\"} at Recraft. Over the settings above.",
            "",
            ui: new ArgumentUiMetadata { Group = "Settings", Order = 50, Multiline = true, Rows = 4 },
            required: false
        );

        DefineIcon(NodeIcon.Embedded("aimodel"));
    }
}
