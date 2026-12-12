using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Core.Llm;
using Agentivity.Infrastructure.Workflow.Catalog.Services.Communication;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Agentivity.Infrastructure.Workflows.Interactions;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Infrastructure.Workflows.Resources;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Interactions;

/// <summary>
/// Connects an agent or an interaction step to e-mail. For an interaction step, it tells someone by e-mail that a workflow needs
/// their answer (the answer is still given in the app). For an agent, wired on its <c>channel</c> port, it is also a mailbox: it
/// can look for e-mails, read one, answer it, write a new one, and file what it handled. Step and tools share one
/// <see cref="EmailService"/>: SMTP to send (<c>credentials</c>), IMAP to read (<c>inbox</c>).
/// <para>
/// What the agent may do is decided here, not by its prompt: <c>allow_read</c>, <c>allow_send</c> and <c>allow_update</c>
/// gate the tools it is given at all, and <c>allowed_recipients</c> limits who it may write to. Each is enforced twice:
/// a tool that is not allowed is never advertised, and is refused if it is called anyway. Nothing here deletes an e-mail.
/// </para>
/// </summary>
public sealed class EmailChannelNode : ResourceNode, IInteractionChannel, IHumanInteractionChannel, IAgentHumanLoopCapabilityProvider, IAgentTool
{
    public const string Type = "ai.interactions.email";

    private static readonly HumanInteractionOperation[] SupportedOperations = [HumanInteractionOperation.Send];
    private readonly IEmailSender _sender;
    private readonly EmailMailboxTools _mailbox;

    public string ChannelType => "email";

    public EmailChannelNode(CredentialsService credentialsService, ILogger<EmailChannelNode> logger)
        : this(new EmailService(credentialsService ?? throw new ArgumentNullException(nameof(credentialsService)), logger ?? throw new ArgumentNullException(nameof(logger)))) { }

    private EmailChannelNode(EmailService service)
        : this(service, service) { }

    internal EmailChannelNode(IEmailInbox inbox, IEmailSender sender)
        : base(Type)
    {
        _sender = sender ?? throw new ArgumentNullException(nameof(sender));
        _mailbox = new EmailMailboxTools(inbox, sender, "Email Channel", sendsByDefault: true);
        ResourceNodeRegistry.Register(Name, ResourcePortCategory.InteractionChannel);

        DefineMetadata(
            "Email Channel",
            "Connects an agent or an interaction step to e-mail: it tells people by e-mail that their answer is needed, and gives an agent a mailbox to search, read, answer, write and file e-mails, with the permissions you allow on this node.",
            "ai.interactions",
            whenToUse: "For an agent that works from a mailbox: a support desk answering requests, an assistant sorting what arrived, an agent that sends its result by e-mail. Also to tell someone by e-mail that a workflow needs their answer: the e-mail only notifies, the answer is still given in the app. An agent does not ask questions through it: to ask a person, use the Chat, Forms or Slack channel. For an agent that talks with the person in the chat and works on a mailbox (sorts the e-mails, drafts answers), give it the Chat Channel and the AI Agent Email Tool instead. Give only the permissions the job needs. In a fixed workflow, use the e-mail steps instead."
        );
        DefineEffects(NodeEffects.SendsMessage | NodeEffects.ReadsExternal | NodeEffects.WritesExternal);
        DefineApp(
            new NodeApp(
                "email",
                "E-mail",
                NodeAppRole.Channel,
                [
                    new NodeAppOperation("email.search", "E-mail: Search", "Lists the e-mails of the mailbox, newest first, optionally narrowed.", Reads: true, Switch: "allow_read"),
                    new NodeAppOperation("email.read", "E-mail: Read", "Reads one e-mail in full.", Reads: true, Switch: "allow_read"),
                    new NodeAppOperation("email.reply", "E-mail: Reply", "Answers an e-mail of the mailbox, in the same conversation.", Reads: false, Switch: "allow_send"),
                    new NodeAppOperation("email.send", "E-mail: Send", "Sends a new e-mail.", Reads: false, Switch: "allow_send"),
                    new NodeAppOperation("email.update", "E-mail: File", "Marks e-mails as read, flags them or moves them to a folder.", Reads: false, Switch: "allow_update"),
                ],
                []
            )
        );

        ClearInputPorts();
        ClearOutputPorts();
        DefineResourceOutputPort("resource", "Channel", ResourcePortCategory.InteractionChannel, maxConnections: -1);

        DefineCredentialsInput("credentials", "smtp", "The connection e-mails are sent with (SMTP): the notices of an interaction step, and the agent's answers and new e-mails.", ui: new ArgumentUiMetadata { Group = "Connection", Order = 10 }, required: true);
        DefineCredentialsInput("inbox", "imap", "The mailbox the agent reads (IMAP connection). Needed for reading, answering and filing.", ui: new ArgumentUiMetadata { Group = "Connection", Order = 11 }, required: false);
        DefineInput("folder", ArgumentType.Text, "The folder the agent works in", "INBOX", ui: new ArgumentUiMetadata { Group = "Connection", Order = 12 }, required: false);
        DefineInput("to", ArgumentType.Text, "Who is told by e-mail that an interaction step needs an answer: address(es)", ui: new ArgumentUiMetadata { Group = "Recipients", Order = 30 }, required: false);
        DefineInput("reply_to", ArgumentType.Text, "Reply-to address for responses", ui: new ArgumentUiMetadata { Group = "Recipients", Order = 40 }, required: false);
        DefineInput("timeout_minutes", ArgumentType.Number, "Response timeout in minutes (0 = no timeout)", 1440, ui: new ArgumentUiMetadata { Group = "Settings", Order = 50 }, required: false);
        DefineInput(
            "tool_name_prefix",
            ArgumentType.Text,
            "Prefix for the names of the agent's e-mail tools, e.g. \"support\" → support_search, support_read, support_reply, support_send, support_update.",
            EmailMailboxTools.DefaultPrefix,
            ui: new ArgumentUiMetadata { Group = "Tools", Order = 60 },
            required: false
        );
        DefineInput("max_body_chars", ArgumentType.Number, "The most characters of an e-mail's text handed to the agent", 12000, ui: new ArgumentUiMetadata { Group = "Tools", Order = 61 }, required: false);
        DefineInput("allow_read", ArgumentType.Boolean, "Let the agent search and read e-mails.", true, ui: new ArgumentUiMetadata { Group = "Permissions", Order = 70 }, required: false);
        DefineInput("allow_send", ArgumentType.Boolean, "Let the agent send e-mails (answers and new ones).", true, ui: new ArgumentUiMetadata { Group = "Permissions", Order = 71 }, required: false);
        DefineInput("allow_update", ArgumentType.Boolean, "Let the agent mark e-mails as read, flag them or move them to a folder.", true, ui: new ArgumentUiMetadata { Group = "Permissions", Order = 72 }, required: false);
        DefineInput(
            "allowed_recipients",
            ArgumentType.Text,
            "Who the agent may write to: addresses or domains separated by commas (anna@shop.com, @shop.com). Empty = anyone. An answer to an e-mail it read is always allowed.",
            "",
            ui: new ArgumentUiMetadata { Group = "Permissions", Order = 73 },
            required: false
        );

        DefineIcon(NodeIcon.Material(0xe0be, "#5b55e8"));
    }

    // ── The interaction channel ───────────────────────────────────────────────────────────────────

    public async ValueTask<InteractionChannelDispatchResult> DispatchAsync(ChannelBinding channel, InteractionRequest request, CancellationToken cancellationToken = default)
    {
        await NotifyAsync(channel, EmailFormatting.BuildInteractionSubject(request), EmailFormatting.BuildInteractionMessage(request), cancellationToken, request).ConfigureAwait(false);
        return new InteractionChannelDispatchResult(true, Metadata(channel));
    }

    public ValueTask<InteractionResponse?> TryResolveInboundAsync(InteractionRequest request, InteractionChannelInboundMessage inboundMessage, CancellationToken cancellationToken = default) => ValueTask.FromResult<InteractionResponse?>(null);

    public IReadOnlyCollection<HumanInteractionOperation> GetSupportedOperations() => SupportedOperations;

    // An e-mail only notifies: no reply comes back through it, so an agent is given no way to ask and wait here.
    public AgentHumanLoopCapabilities GetAgentHumanLoopCapabilities(ChannelBinding channel, bool allowsAskMode = true) => AgentHumanLoopCapabilities.None;

    public async ValueTask<HumanInteractionExecutionResult> ExecuteAsync(ChannelBinding channel, InteractionRequest request, CancellationToken cancellationToken = default)
    {
        if (request.Operation != HumanInteractionOperation.Send)
        {
            throw new InvalidOperationException($"Email channel does not support human interaction operation '{request.Operation}'.");
        }

        string body = string.IsNullOrWhiteSpace(request.Message) ? request.Description ?? string.Empty : request.Message;
        string subject = string.IsNullOrWhiteSpace(request.Title) ? "Human interaction" : request.Title;

        await NotifyAsync(channel, subject, body, cancellationToken, request).ConfigureAwait(false);

        Dictionary<string, object?> metadata = Metadata(channel);
        return HumanInteractionExecutionResult.Completed(
            new InteractionResponse
            {
                RequestId = request.Id,
                Outcome = InteractionOutcome.Submitted,
                Success = true,
                Channel = channel.ChannelType,
                Metadata = metadata,
            },
            metadata
        );
    }

    private async ValueTask NotifyAsync(ChannelBinding channel, string subject, string body, CancellationToken cancellationToken, InteractionRequest? request = null)
    {
        string recipients = channel.Properties.GetString("to")?.Trim() is { Length: > 0 } to ? to : throw new InvalidOperationException("The Email Channel has no one to tell: set 'to' (the address the e-mail goes to) on the node.");
        // The files the request shows (the photos, the PDF to approve) go with the e-mail, attached.
        var files = request is null ? [] : Agentivity.Infrastructure.Interactions.InteractionFiles.Of(request);
        var attachments = files.Count == 0 ? null : await EmailAttachments.ReadAsync(files, EmailAttachments.Smtp, "the SMTP server", cancellationToken).ConfigureAwait(false);
        var email = new OutgoingEmail(recipients, subject, body, IsHtml: false, ReplyTo: channel.Properties.GetString("reply_to"), Attachments: attachments);
        _ = await _sender.SendAsync(channel.Properties.RequireString("credentials"), email, cancellationToken).ConfigureAwait(false);
    }

    private static Dictionary<string, object?> Metadata(ChannelBinding channel) =>
        new(StringComparer.OrdinalIgnoreCase) { ["email.credentials_id"] = channel.Properties.RequireString("credentials"), ["email.recipients"] = channel.Properties.RequireString("to") };

    // ── The agent's mailbox tools ─────────────────────────────────────────────────────────────────

    public ValueTask<IReadOnlyList<JsonObject>> ListToolsAsync(ResourceBinding binding, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_mailbox.List(binding));
    }

    public ValueTask<JsonObject> CallToolAsync(ResourceBinding binding, string toolName, JsonElement arguments, CancellationToken cancellationToken = default) => _mailbox.CallAsync(binding, toolName, arguments, cancellationToken);

    /// <summary>Why the agent may not write to these addresses, or null when it may.</summary>
    internal static string? NotAllowed(ResourceBinding binding, string to, string? cc) => EmailMailboxTools.NotAllowed(binding, to, cc, "Email Channel");
}
