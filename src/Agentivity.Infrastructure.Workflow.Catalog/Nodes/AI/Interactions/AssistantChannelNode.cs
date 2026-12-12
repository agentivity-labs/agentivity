using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.AgUi;
using Agentivity.Infrastructure.Interactions.Chat;
using Agentivity.Infrastructure.Stores;
using Agentivity.Infrastructure.Workflow.AgUi;
using Agentivity.Infrastructure.Workflows.Interactions;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Infrastructure.Workflows.Resources;
using Agentivity.Observability.Contracts.Events;
using Agentivity.Infrastructure.Execution.Executions;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Interactions;

/// <summary>
/// The channel of what an AI assistant answers itself: a question goes as in a chat (<see cref="ChatChannel"/>), and the assistant
/// that started the execution reads it and answers it over MCP. Any other channel is answered by a person, where it asks.
/// </summary>
public sealed class AssistantChannelNode : ResourceNode, IInteractionChannel, IHumanInteractionChannel, IAgentHumanLoopCapabilityProvider, IAgUiCapabilityProvider
{
    public const string Type = "assistant";

    private readonly ChatChannel _channel;

    public string ChannelType => _channel.ChannelType;

    public AssistantChannelNode(IInteractionThreadStore chatStore, IRunEventBus? eventBus = null, IExecutionRecordStore? executionStore = null, IAgUiWidgetBundleRegistry? widgetRegistry = null, ILogger<AssistantChannelNode>? logger = null)
        : base("ai.interactions.assistant")
    {
        var widgets = widgetRegistry?
            .GetAll()
            .SelectMany(b => b.Widgets.Select(w => new ChatChannelWidget(w.TypeKey, w.Description, w.ParametersSchema)))
            .ToList();
        _channel = new ChatChannel(chatStore, eventBus, executionStore, widgets, widgetRegistry, logger, Type);

        ResourceNodeRegistry.Register(Name, ResourcePortCategory.InteractionChannel);

        DefineMetadata("AI Assistant Channel", "Lets the AI assistant that started an execution over MCP (Claude, ChatGPT…) answer its questions from the conversation it is in.", "ai.interactions", whenToUse: "When an execution is started from an AI assistant and what it asks can come from there: a document, a detail. For a decision that belongs to a person, use another channel: the assistant cannot answer those.");
        DefineEffects(NodeEffects.WritesInternal);
        ClearInputPorts();
        ClearOutputPorts();
        DefineResourceOutputPort("resource", "Channel", ResourcePortCategory.InteractionChannel, maxConnections: -1);

        DefineInput("default_thread_title", ArgumentType.Text, "Default thread title for newly created workflow conversations", "Main", ui: new ArgumentUiMetadata { Group = "Channel", Order = 20 }, required: false);
        DefineInput("workflow_author_name", ArgumentType.Text, "Display name used for workflow-authored messages", "Workflow", ui: new ArgumentUiMetadata { Group = "Display", Order = 30 }, required: false);
        DefineInput("timeout_minutes", ArgumentType.Number, "Response timeout in minutes (0 = no timeout)", 0, ui: new ArgumentUiMetadata { Group = "Settings", Order = 50 }, required: false);
        DefineInput("widget_bundles", ArgumentType.TextList, "Platform widget bundle IDs to activate for this run.", "[\"agentivity_artifacts\"]", ui: new ArgumentUiMetadata { Group = "Widgets", Order = 60 }, required: false);

        DefineIcon(NodeIcon.Material(0xe0b9, "#5b55e8"));
    }

    public IReadOnlyCollection<HumanInteractionOperation> GetSupportedOperations() => _channel.GetSupportedOperations();

    public AgentHumanLoopCapabilities GetAgentHumanLoopCapabilities(ChannelBinding channel, bool allowsAskMode = true) => _channel.GetAgentHumanLoopCapabilities(channel, allowsAskMode);

    public ValueTask<InteractionChannelDispatchResult> DispatchAsync(ChannelBinding channel, InteractionRequest request, CancellationToken cancellationToken = default) => _channel.DispatchAsync(channel, request, cancellationToken);

    public ValueTask<HumanInteractionExecutionResult> ExecuteAsync(ChannelBinding channel, InteractionRequest request, CancellationToken cancellationToken = default) => _channel.ExecuteAsync(channel, request, cancellationToken);

    public ValueTask<InteractionResponse?> TryResolveInboundAsync(InteractionRequest request, InteractionChannelInboundMessage inboundMessage, CancellationToken cancellationToken = default) => _channel.TryResolveInboundAsync(request, inboundMessage, cancellationToken);

    public IReadOnlyList<string> GetActiveBundleIds(IResourceBindingReader binding) => _channel.GetActiveBundleIds(binding);

    public IReadOnlyList<AgUiCustomWidgetDefinition> GetCustomWidgets(IResourceBindingReader binding) => _channel.GetCustomWidgets(binding);
}
