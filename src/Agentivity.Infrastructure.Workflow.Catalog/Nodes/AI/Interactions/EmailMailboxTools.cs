using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Core.Llm;
using Agentivity.Infrastructure.Workflow.Catalog.Services.Communication;
using Agentivity.Infrastructure.Workflows.Resources;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Interactions;

/// <summary>
/// The mailbox an agent works on: look for e-mails, read one, answer it, write a new one, file what it handled. Given by the Email
/// Channel (an agent people reach by e-mail) and by the AI Agent Email Tool (an agent that works on a mailbox and talks to the person
/// elsewhere, in the chat): one set of tools, so the two say and do the same.
/// <para>
/// What the agent may do is decided on the node, not by its prompt: <c>allow_read</c>, <c>allow_send</c> and <c>allow_update</c>
/// gate the tools it is given at all, and <c>allowed_recipients</c> limits who it may write to. Each is enforced twice: a tool that is
/// not allowed is never advertised, and is refused if it is called anyway. Nothing here deletes an e-mail.
/// </para>
/// </summary>
/// <param name="owner">The node's name as the agent is told it ("Email Channel", "Email Tool").</param>
/// <param name="sendsByDefault">Whether sending is allowed when <c>allow_send</c> is not set (and filing, with <c>allow_update</c>).</param>
internal sealed class EmailMailboxTools(IEmailInbox inbox, IEmailSender sender, string owner, bool sendsByDefault)
{
    public const string DefaultPrefix = "email";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly IEmailInbox _inbox = inbox ?? throw new ArgumentNullException(nameof(inbox));
    private readonly IEmailSender _sender = sender ?? throw new ArgumentNullException(nameof(sender));

    private static string Prefix(ResourceBinding binding) => binding.GetString("tool_name_prefix")?.Trim() is { Length: > 0 } prefix ? prefix : DefaultPrefix;

    private bool Allowed(ResourceBinding binding, string key) => binding.GetBool(key) ?? (key == "allow_read" || sendsByDefault);

    private static string? Connection(ResourceBinding binding, string key) => binding.GetString(key)?.Trim() is { Length: > 0 } id ? id : null;

    /// <summary>What this instance can really do: a permission only counts when the connection it needs is there.</summary>
    private (bool Read, bool Send, bool Reply, bool Update) Abilities(ResourceBinding binding)
    {
        bool hasInbox = Connection(binding, "inbox") is not null;
        bool hasOutbox = Connection(binding, "credentials") is not null;
        bool send = hasOutbox && Allowed(binding, "allow_send");
        return (Read: hasInbox && Allowed(binding, "allow_read"), Send: send, Reply: send && hasInbox, Update: hasInbox && Allowed(binding, "allow_update"));
    }

    public IReadOnlyList<JsonObject> List(ResourceBinding binding)
    {
        string prefix = Prefix(binding);
        var can = Abilities(binding);
        var tools = new List<JsonObject>();

        if (can.Read)
        {
            tools.Add(LlmToolDefinitionJson.Create(
                $"{prefix}_search",
                "List the e-mails of the mailbox, newest first, optionally narrowed. Returns for each: id, from, subject, date, whether it was read, a short preview and its attachments. Use the id with the other tools.",
                """
                {
                  "type": "object",
                  "properties": {
                    "unread_only": { "type": "boolean", "description": "Only the e-mails not read yet (default true)." },
                    "from": { "type": "string", "description": "Only from an address or a name containing this." },
                    "subject_contains": { "type": "string", "description": "Only with this in the subject." },
                    "text_contains": { "type": "string", "description": "Only with this in the text." },
                    "since": { "type": "string", "description": "Only received on or after this date, as 2026-01-31." },
                    "limit": { "type": "integer", "description": "How many at most (default 10, up to 50)." }
                  },
                  "additionalProperties": false
                }
                """
            ));
            tools.Add(LlmToolDefinitionJson.Create(
                $"{prefix}_read",
                "Read one e-mail in full by its id: who sent it, when, its subject, its whole text and the names of its attachments.",
                """
                {
                  "type": "object",
                  "properties": { "id": { "type": "string", "description": "The id given by the search." } },
                  "required": ["id"],
                  "additionalProperties": false
                }
                """
            ));
        }

        if (can.Reply)
        {
            tools.Add(LlmToolDefinitionJson.Create(
                $"{prefix}_reply",
                "Answer an e-mail of the mailbox. It goes to whoever sent it, with its subject, in the same conversation: give only the id and the text of the answer.",
                """
                {
                  "type": "object",
                  "properties": {
                    "id": { "type": "string", "description": "The id of the e-mail to answer." },
                    "body": { "type": "string", "description": "The text of the answer." },
                    "is_html": { "type": "boolean", "description": "Whether the text is HTML (default false)." },
                    "attachments": { "type": "array", "items": { "type": "string" }, "description": "Optional. Ids of files sent with it: a PDF you made, photos of the conversation." },
                    "mark_as_read": { "type": "boolean", "description": "Mark the answered e-mail as read (default true)." }
                  },
                  "required": ["id", "body"],
                  "additionalProperties": false
                }
                """,
                requiresHumanReview: false
            ));
        }

        if (can.Send)
        {
            tools.Add(LlmToolDefinitionJson.Create(
                $"{prefix}_send",
                "Send a new e-mail. To answer an e-mail of the mailbox, use the reply tool instead.",
                """
                {
                  "type": "object",
                  "properties": {
                    "to": { "type": "string", "description": "Recipient address(es), separated by commas." },
                    "cc": { "type": "string", "description": "Addresses that receive a copy." },
                    "subject": { "type": "string" },
                    "body": { "type": "string" },
                    "attachments": { "type": "array", "items": { "type": "string" }, "description": "Optional. Ids of files sent with it: a PDF you made, photos of the conversation." },
                    "is_html": { "type": "boolean", "description": "Whether the body is HTML (default false)." }
                  },
                  "required": ["to", "subject", "body"],
                  "additionalProperties": false
                }
                """
            ));
        }

        if (can.Update)
        {
            tools.Add(LlmToolDefinitionJson.Create(
                $"{prefix}_update",
                "Mark e-mails as read or unread, flag or unflag them, or move them to another folder of the mailbox. Nothing is ever deleted.",
                """
                {
                  "type": "object",
                  "properties": {
                    "ids": { "type": "array", "items": { "type": "string" }, "description": "The ids given by the search." },
                    "action": { "type": "string", "enum": ["mark_read", "mark_unread", "flag", "unflag", "move"] },
                    "target_folder": { "type": "string", "description": "For move: the folder to move them to. It must exist." }
                  },
                  "required": ["ids", "action"],
                  "additionalProperties": false
                }
                """
            ));
        }

        return tools;
    }

    public async ValueTask<JsonObject> CallAsync(ResourceBinding binding, string toolName, JsonElement arguments, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        string prefix = Prefix(binding);
        string operation = toolName.StartsWith(prefix + "_", StringComparison.OrdinalIgnoreCase) ? toolName[(prefix.Length + 1)..].ToLowerInvariant() : string.Empty;
        var can = Abilities(binding);
        string? folder = binding.GetString("folder");
        int maxBody = Math.Max(binding.GetInt("max_body_chars") ?? 12000, 200);

        try
        {
            switch (operation)
            {
                case "search" when can.Read:
                {
                    var query = new EmailQuery(
                        UnreadOnly: Bool(arguments, "unread_only") ?? true,
                        From: Text(arguments, "from"),
                        SubjectContains: Text(arguments, "subject_contains"),
                        TextContains: Text(arguments, "text_contains"),
                        Since: Date(arguments, "since"),
                        Limit: Math.Clamp(Int(arguments, "limit") ?? 10, 1, 50)
                    );
                    IReadOnlyList<EmailMessage> found = await _inbox.SearchAsync(Connection(binding, "inbox")!, folder, query, maxBodyChars: 0, markAsRead: false, cancellationToken).ConfigureAwait(false);
                    return Result(new { count = found.Count, emails = found.Select(Listed) });
                }

                case "read" when can.Read:
                {
                    string id = Text(arguments, "id") ?? throw new InvalidOperationException("'id' is required.");
                    EmailMessage? email = await _inbox.GetAsync(Connection(binding, "inbox")!, folder, id, maxBody, markAsRead: false, cancellationToken).ConfigureAwait(false);
                    return email is null ? Error($"There is no e-mail '{id}' in this folder. Use an id given by {prefix}_search.") : Result(EmailMapping.ToJson(email));
                }

                case "reply" when can.Reply:
                {
                    string id = Text(arguments, "id") ?? throw new InvalidOperationException("'id' is required.");
                    string body = Text(arguments, "body") ?? throw new InvalidOperationException("'body' is required.");
                    EmailMessage? original = await _inbox.GetAsync(Connection(binding, "inbox")!, folder, id, maxBodyChars: 1, markAsRead: false, cancellationToken).ConfigureAwait(false);
                    if (original is null)
                    {
                        return Error($"There is no e-mail '{id}' in this folder. Use an id given by {prefix}_search.");
                    }

                    // An answer goes to whoever wrote: that is allowed whatever the list of recipients says.
                    OutgoingEmail reply = EmailMapping.ReplyTo(original, body, Bool(arguments, "is_html") ?? false, await AttachmentsAsync(arguments, cancellationToken).ConfigureAwait(false));
                    string messageId = await _sender.SendAsync(Connection(binding, "credentials")!, reply, cancellationToken).ConfigureAwait(false);
                    if ((Bool(arguments, "mark_as_read") ?? true) && can.Update)
                    {
                        _ = await _inbox.UpdateAsync(Connection(binding, "inbox")!, folder, [id], EmailUpdate.MarkRead, cancellationToken: cancellationToken).ConfigureAwait(false);
                    }

                    return Result(new { sent = true, to = reply.To, subject = reply.Subject, message_id = messageId, attachments = reply.Attachments?.Select(a => a.Name) });
                }

                case "send" when can.Send:
                {
                    string to = Text(arguments, "to") ?? throw new InvalidOperationException("'to' is required.");
                    string? cc = Text(arguments, "cc");
                    if (NotAllowed(binding, to, cc, owner) is { } refused)
                    {
                        return Error(refused);
                    }

                    var email = new OutgoingEmail(
                        To: to,
                        Subject: Text(arguments, "subject") ?? throw new InvalidOperationException("'subject' is required."),
                        Body: Text(arguments, "body") ?? string.Empty,
                        IsHtml: Bool(arguments, "is_html") ?? false,
                        Cc: cc,
                        Attachments: await AttachmentsAsync(arguments, cancellationToken).ConfigureAwait(false)
                    );
                    string messageId = await _sender.SendAsync(Connection(binding, "credentials")!, email, cancellationToken).ConfigureAwait(false);
                    return Result(new { sent = true, to, subject = email.Subject, message_id = messageId, attachments = email.Attachments?.Select(a => a.Name) });
                }

                case "update" when can.Update:
                {
                    List<string> ids = arguments.TryGetProperty("ids", out JsonElement list) && list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray().Select(i => i.ToString()).Where(i => i.Length > 0)] : [];
                    int updated = await _inbox
                        .UpdateAsync(Connection(binding, "inbox")!, folder, ids, EmailMapping.ParseUpdate(Text(arguments, "action")), Text(arguments, "target_folder"), cancellationToken)
                        .ConfigureAwait(false);
                    return Result(new { updated });
                }

                case "search" or "read" or "reply" or "send" or "update":
                    return Error($"'{toolName}' is not allowed on this {owner} (it is switched off, or the connection it needs is not set).");

                default:
                    return Error($"Tool '{toolName}' is not exposed by this node.");
            }
        }
        catch (InvalidOperationException ex)
        {
            // What the mailbox or the agent got wrong is said to the agent, which can correct itself or tell the person.
            return Error(ex.Message);
        }
    }

    // The files the agent sends with an e-mail, by their ids.
    private static Task<IReadOnlyList<EmailAttachment>> AttachmentsAsync(JsonElement arguments, CancellationToken cancellationToken) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty("attachments", out JsonElement files) && files.ValueKind == JsonValueKind.Array
            ? EmailAttachments.ReadAsync(files.Clone(), EmailAttachments.Smtp, "the SMTP server", cancellationToken)
            : Task.FromResult<IReadOnlyList<EmailAttachment>>([]);

    /// <summary>
    /// Why the agent may not write to these addresses, or null when it may. The list holds addresses (anna@shop.com) and
    /// domains (@shop.com or shop.com); every recipient must match one of them.
    /// </summary>
    internal static string? NotAllowed(ResourceBinding binding, string to, string? cc, string owner)
    {
        List<string> allowed = [.. EmailMapping.SplitAddresses(binding.GetString("allowed_recipients")).Select(a => a.ToLowerInvariant())];
        if (allowed.Count == 0)
        {
            return null;
        }

        foreach (string recipient in EmailMapping.SplitAddresses(to).Concat(EmailMapping.SplitAddresses(cc)))
        {
            // "Anna <anna@shop.com>" → anna@shop.com
            string address = (recipient.Contains('<') && recipient.Contains('>') ? recipient[(recipient.IndexOf('<') + 1)..recipient.LastIndexOf('>')] : recipient).Trim().ToLowerInvariant();
            string domain = address.Contains('@') ? address[address.LastIndexOf('@')..] : string.Empty;
            bool ok = allowed.Any(a => a == address || (a.StartsWith('@') ? a == domain : !a.Contains('@') && "@" + a == domain));
            if (!ok)
            {
                return $"This {owner} may not write to '{address}'. It may only write to: {string.Join(", ", allowed)}. Answering an e-mail that was received is always allowed (use the reply tool).";
            }
        }

        return null;
    }

    private static object Listed(EmailMessage email) =>
        new
        {
            id = email.Id,
            from = email.From,
            subject = email.Subject,
            date = email.Date == default ? null : email.Date.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            is_read = email.IsRead,
            preview = email.Preview,
            attachments = email.Attachments.Select(a => a.Name),
        };

    private static JsonObject Result(object payload) => McpToolResultJson.CreateTextResult(JsonSerializer.Serialize(payload, SerializerOptions), false);

    private static JsonObject Error(string message) => McpToolResultJson.CreateTextResult(message, true);

    private static string? Text(JsonElement arguments, string name) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(value.GetString()) ? value.GetString()!.Trim() : null;

    private static bool? Bool(JsonElement arguments, string name) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out JsonElement value) && value.ValueKind is JsonValueKind.True or JsonValueKind.False ? value.GetBoolean() : null;

    private static int? Int(JsonElement arguments, string name) =>
        arguments.ValueKind == JsonValueKind.Object && arguments.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number) ? number : null;

    private static DateTimeOffset? Date(JsonElement arguments, string name) =>
        Text(arguments, name) is { } text
            ? DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed)
                ? parsed
                : throw new InvalidOperationException($"'{text}' is not a date. Write it as 2026-01-31.")
            : null;
}
