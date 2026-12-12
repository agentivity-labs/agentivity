using System.Text.Json;
using Agentivity.Domain.Arguments;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Interactions;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Interactions;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Infrastructure.Workflows.Resources;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Interactions;

/// <summary>
/// Shows a person a card through the connected channel: a title, a short text, rows of label and value, and, when the step
/// offers choices, buttons it then waits on. In the chat it is the chat's own recap and choice widgets; another channel sends
/// it as text. What is shown and what is asked are the step's inputs: no agent decides them.
/// </summary>
public sealed class CardInteractionNode : BaseNode
{
    public const string NodeType = "interaction.card";

    private readonly InteractionStore _store;

    public CardInteractionNode(InteractionStore store, ILogger<CardInteractionNode> logger)
        : base(NodeType)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        ArgumentNullException.ThrowIfNull(logger);

        DefineMetadata(
            "Card",
            "Shows a card to a person through the connected channel: a title, rows of label and value, and buttons when a choice is wanted.",
            "interaction",
            whenToUse: "To show a recap as a clean card in the chat (what is about to be done, the settings that will be used, a result), and, with choices, wait for the button the person clicks before going on: Continue or Change, Approve or Reject. Without choices it shows the card and goes on. For an answer typed in fields, use Form Interaction; for a free message, Human Interaction."
        );
        DefineEffects(NodeEffects.SendsMessage);

        DefineInputPort("in", "In", "Entry point", maxConnections: 1);
        DefineOutputPort("out", "Out", "The card was shown, and the choice made when it offers some");
        DefineResourceInputPort("channel", "Channel", ResourcePortCategory.InteractionChannel, "Interaction channel the card is shown in (the chat, Slack, email…)");

        DefineInput("title", ArgumentType.Text, "The title of the card.", ui: new ArgumentUiMetadata { Group = "Card", Order = 10 }, required: true);
        DefineInput("message", ArgumentType.Text, "A short text under the rows.", ui: new ArgumentUiMetadata { Group = "Card", Order = 20, Multiline = true, Rows = 3 }, required: false);
        DefineInput("files", ArgumentType.FilesRef, "Files shown with it: the photos, the PDF to approve. The chat shows the images and opens the documents", ui: new ArgumentUiMetadata { Group = "Card", Order = 25 }, required: false);
        DefineList(
            "rows",
            "The rows of the card, in their order.",
            [
                new ListEntryProperty("label", "text", "What the row is: Prompt, Size, Model…", Required: true),
                new ListEntryProperty("value", "multiline", "What it shows, often taken from an earlier step: {{writer.response.prompt}}.", Required: true),
                new ListEntryProperty("section", "text", "A heading the row is shown under; rows with the same one are grouped."),
            ],
            ui: new ArgumentUiMetadata { Group = "Card", Order = 30 },
            required: false
        );
        DefineInput("choices", ArgumentType.TextList, "The choices offered, one button each (Continue, Change). None: the card is only shown and the workflow goes on.", ui: new ArgumentUiMetadata { Group = "Choice", Order = 40 }, required: false);
        DefineInput("timeout_minutes", ArgumentType.Number, "How long to wait for the choice, in minutes (0 = the channel's own).", 0, ui: new ArgumentUiMetadata { Group = "Choice", Order = 50 }, required: false);

        DefineOutput("choice", ArgumentType.Text, "The choice clicked, as written in choices; empty when the card offers none, or the person wrote something else.");
        DefineOutput("reply", ArgumentType.Text, "What the person answered, as given.");
        DefineOutput("responded_by", ArgumentType.Text, "Who answered.");

        DefineIcon(NodeIcon.Material(0xe8f9, "#14b8a6"));
    }

    public override async ValueTask<NodeResult> ExecuteAsync(NodeConfig config, WorkflowRunServices services, CancellationToken cancellationToken = default)
    {
        var args = GetInputs(config);
        var card = CardOf(args);

        var responseKey = $"__interaction_response_{config.Node.Id}";
        if (config.State.TryGetValue(responseKey, out var existing) && existing is InteractionResponse answered)
        {
            config.State.Remove(responseKey);
            return Answer(card, answered);
        }

        var binding = ResourceResolver.Require(config, "channel", ResourcePortCategory.InteractionChannel);
        var channelType = NodeInstanceRegistry.GetAs<IHumanInteractionChannel>(binding.SourceNode.NodeType)?.ChannelType ?? binding.GetString("channel_type") ?? throw new InvalidOperationException($"Cannot determine channel type for resource node '{binding.SourceNode.NodeType}'.");
        var channel = new ChannelBinding(ChannelType: channelType, Credentials: binding.GetString("credentials"), Respondent: binding.GetString("respondent"), Properties: binding);
        var minutes = Math.Max(0, args.GetInt("timeout_minutes") ?? 0) is > 0 and var own ? own : channel.Properties.GetInt("timeout_minutes") ?? 0;

        var request = new InteractionRequest
        {
            Id = Guid.NewGuid(),
            RunId = services.RunId,
            NodeId = config.Node.Id,
            Kind = card.Choices.Count > 0 ? InteractionKind.Choice : InteractionKind.Notification,
            Operation = card.Choices.Count > 0 ? HumanInteractionOperation.SendAndWait : HumanInteractionOperation.Send,
            ChannelType = channel.ChannelType,
            Title = card.Title,
            Message = card.ToText(),
            Respondent = channel.Respondent,
            ExecutionId = services.ExecutionId,
            StreamId = services.StreamId,
            Timeout = minutes > 0 ? TimeSpan.FromMinutes(minutes) : null,
            Metadata = HumanInteractionNode.WithFiles(args, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { [InteractionCard.Key] = card.ToJson() }),
        };

        var dispatch = await HumanInteractionChannelDispatcher.ExecuteAsync(channel, request, cancellationToken).ConfigureAwait(false);
        if (dispatch.AwaitResponse)
        {
            await _store.SaveRequestAsync(dispatch.Request, cancellationToken).ConfigureAwait(false);
            throw new WorkflowSuspendedException(dispatch.Request);
        }

        return NodeResult.Create().AddText("choice", string.Empty).AddText("reply", string.Empty).AddText("responded_by", string.Empty);
    }

    /// <summary>The card the inputs describe. A row without a label, or a card without a title, stops the step: it is not shown half made.</summary>
    internal static InteractionCard CardOf(ArgumentInputValues args)
    {
        var title = args.GetText("title")?.Trim();
        if (string.IsNullOrEmpty(title))
            throw new InvalidOperationException("The card has no title.");

        var rows = new List<InteractionCardRow>();
        var given = args.GetJsonElement("rows") ?? (args.GetText("rows") is { Length: > 0 } text ? JsonSerializer.SerializeToElement(text) : null);
        foreach (var (entry, index) in (ListEntries.Read(given, "rows") ?? []).Select((e, i) => (e, i + 1)))
        {
            var label = Text(entry, "label")?.Trim();
            if (string.IsNullOrEmpty(label))
                throw new InvalidOperationException($"Row {index} of the card has no label.");
            rows.Add(new InteractionCardRow(label, Text(entry, "value") ?? string.Empty, Text(entry, "section") is { Length: > 0 } section ? section.Trim() : null));
        }

        var choices = args.GetStringList("choices", []).Select(c => c.Trim()).Where(c => c.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new InteractionCard(title, args.GetText("message"), rows, choices);
    }

    private static NodeResult Answer(InteractionCard card, InteractionResponse response) =>
        NodeResult.Create().AddText("choice", card.ChoiceOf(response.ResponseText) ?? string.Empty).AddText("reply", response.ResponseText ?? string.Empty).AddText("responded_by", response.RespondedBy ?? string.Empty);

    // A row's value may come from a step as a number or a yes/no: it is shown as written.
    private static string? Text(JsonElement entry, string name) =>
        entry.TryGetProperty(name, out var v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => v.ToString(),
            }
            : null;
}
