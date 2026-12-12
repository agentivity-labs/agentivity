using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Interactions;
using Agentivity.Infrastructure.Workflow.Catalog.Services.Communication;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Infrastructure.Workflows.Resources;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Tools;

/// <summary>
/// Gives an agent a mailbox to work on, on its tools: look for e-mails, read one, and, when allowed, answer, write and file them. The
/// agent talks with the person elsewhere (in the chat, through its channel): the mailbox is what it works on, like a Data Table. An
/// agent people reach by e-mail takes the Email Channel instead. Same tools as the channel (<see cref="EmailMailboxTools"/>); here
/// reading is on by default, and anything that sends or changes something is off until it is allowed.
/// </summary>
public sealed class AIAgentEmailToolNode : ResourceNode, IAgentTool
{
    public const string Type = "ai.tools.email";

    private readonly EmailMailboxTools _mailbox;

    public AIAgentEmailToolNode(CredentialsService credentialsService, ILogger<AIAgentEmailToolNode> logger)
        : this(new EmailService(credentialsService ?? throw new ArgumentNullException(nameof(credentialsService)), logger ?? throw new ArgumentNullException(nameof(logger)))) { }

    private AIAgentEmailToolNode(EmailService service)
        : this(service, service) { }

    internal AIAgentEmailToolNode(IEmailInbox inbox, IEmailSender sender)
        : base(Type)
    {
        _mailbox = new EmailMailboxTools(inbox, sender, "Email Tool", sendsByDefault: false);
        ResourceNodeRegistry.Register(Name, ResourcePortCategory.AIAgentTool);

        DefineMetadata(
            "AI Agent Email Tool",
            "Gives an agent a mailbox to work on: it can look for e-mails and read them, and, when you allow it, answer, write and file them.",
            "ai.tools.apps",
            whenToUse: "For an agent that works on a mailbox while it talks with the person in the chat: sorts what arrived, sums it up, drafts answers. Reading is on by default; allow sending and filing only when the job needs it. For an agent that people reach by e-mail, use the Email Channel instead. In a fixed workflow, use the e-mail steps."
        );
        DefineEffects(NodeEffects.ReadsExternal | NodeEffects.SendsMessage | NodeEffects.WritesExternal);
        DefineApp(
            new NodeApp(
                "email",
                "E-mail",
                NodeAppRole.AgentTool,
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
        DefineResourceOutputPort("resource", "AI Agent Email Tool", ResourcePortCategory.AIAgentTool, maxConnections: -1);

        DefineCredentialsInput("inbox", "imap", "The mailbox the agent reads (IMAP connection).", ui: new ArgumentUiMetadata { Group = "Connection", Order = 10 }, required: true);
        DefineInput("folder", ArgumentType.Text, "The folder the agent works in", "INBOX", ui: new ArgumentUiMetadata { Group = "Connection", Order = 11 }, required: false);
        DefineCredentialsInput("credentials", "smtp", "The connection answers and new e-mails are sent with (SMTP). Needed only when sending is allowed.", ui: new ArgumentUiMetadata { Group = "Connection", Order = 12 }, required: false);
        DefineInput(
            "tool_name_prefix",
            ArgumentType.Text,
            "Prefix for the names of the agent's e-mail tools, e.g. \"support\" → support_search, support_read, support_reply, support_send, support_update. Required when an agent has more than one mailbox.",
            EmailMailboxTools.DefaultPrefix,
            ui: new ArgumentUiMetadata { Group = "Tools", Order = 20 },
            required: false
        );
        DefineInput("max_body_chars", ArgumentType.Number, "The most characters of an e-mail's text handed to the agent", 12000, ui: new ArgumentUiMetadata { Group = "Tools", Order = 21 }, required: false);
        DefineInput("allow_read", ArgumentType.Boolean, "Let the agent search and read e-mails.", true, ui: new ArgumentUiMetadata { Group = "Permissions", Order = 30 }, required: false);
        DefineInput("allow_send", ArgumentType.Boolean, "Let the agent send e-mails (answers and new ones).", false, ui: new ArgumentUiMetadata { Group = "Permissions", Order = 31 }, required: false);
        DefineInput("allow_update", ArgumentType.Boolean, "Let the agent mark e-mails as read, flag them or move them to a folder.", false, ui: new ArgumentUiMetadata { Group = "Permissions", Order = 32 }, required: false);
        DefineInput(
            "allowed_recipients",
            ArgumentType.Text,
            "Who the agent may write to: addresses or domains separated by commas (anna@shop.com, @shop.com). Empty = anyone. An answer to an e-mail it read is always allowed.",
            "",
            ui: new ArgumentUiMetadata { Group = "Permissions", Order = 33 },
            required: false
        );

        DefineIcon(NodeIcon.Material(0xe0be, "#5b55e8"));
    }

    public ValueTask<IReadOnlyList<JsonObject>> ListToolsAsync(ResourceBinding binding, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_mailbox.List(binding));
    }

    public ValueTask<JsonObject> CallToolAsync(ResourceBinding binding, string toolName, JsonElement arguments, CancellationToken cancellationToken = default) => _mailbox.CallAsync(binding, toolName, arguments, cancellationToken);
}
