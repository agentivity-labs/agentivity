using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Core.Llm;
using Agentivity.Infrastructure.Core.Llm.Recovery;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Models;

/// <summary>
/// LLM model node for the models reached through OpenRouter (OpenAI-compatible API), on the person's own OpenRouter account.
/// Credential template: <c>openrouter</c>.
/// </summary>
public sealed class OpenRouterModelNode : BaseLlmModelNode
{
    public OpenRouterModelNode(ILlmClientFactory llmClientFactory, ILogger<OpenRouterModelNode> logger, IOptions<LlmRecoveryOptions>? recoveryOptions = null)
        : base("ai.llm.model.openrouter", "openrouter", LlmApiFlavor.OpenAI, llmClientFactory, logger, recoveryOptions)
    {
        DefineMetadata("OpenRouter Model", "Models of many providers through one OpenRouter account.", "ai.models", whenToUse: "To give an AI Agent, an LLM Prompt or another AI step a model through your OpenRouter account.");
        DefineEffects(NodeEffects.Costs);
    }
}
