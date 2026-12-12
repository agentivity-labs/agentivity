using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Help Scout's Mailbox API 2.0 (read 2026-11-20), with an app of one's own (Your Profile, My apps): Help Scout gives a token for its
/// app ID and secret that lasts two days. Conversations of the mailboxes (listed, read, opened, replied to, noted, closed), customers
/// and mailboxes. Help Scout says what it made by an ID in a header, not in the answer.
/// </summary>
public static class HelpScoutOperations
{
    public const string TemplateId = "helpscout";
    internal const string Mailboxes = "mailboxes";

    private static readonly ConnectorField ConversationId = new("conversation_id", "The conversation: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Text = new("text", "The text; HTML is allowed", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "helpscout",
        DisplayName = "Help Scout",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.helpscout.net/v2",
        OtherBaseUrls = ["https://api.helpscout.net/v3"],
        TokenIssuer = new ConnectorTokenIssuer(["client_id", "client_secret"], IssueAsync),
        ConnectionTest = new ConnectorSessionTest("users/me", answer => $"Connected to Help Scout as {string.Join(' ', new[] { ConnectorJson.Text(answer?["firstName"]), ConnectorJson.Text(answer?["lastName"]) }.Where(n => !string.IsNullOrWhiteSpace(n)))}."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = Mailboxes, Path = "mailboxes", Pagination = new ConnectorPagination("_embedded.mailboxes", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) }],
        Resources =
        [
            new ConnectorResource(
                "conversation",
                "Conversation",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the conversations, the active ones unless said, of a mailbox or all: their number, subject, status, customer and preview.",
                        Fields = [new ConnectorField("mailbox_id", "Only this mailbox's", Place: ConnectorFieldPlace.None) { List = Mailboxes }, new ConnectorField("status", "Which ones", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("active", "Active"), ("pending", "Pending"), ("closed", "Closed"), ("all", "All")], DefaultValue = "active" }, new ConnectorField("query", "Help Scout's search: (email:\"anna@acme.co\"), (subject:\"refund\")", Place: ConnectorFieldPlace.None)],
                        Pagination = new ConnectorPagination("_embedded.conversations", string.Empty, "page", string.Empty, 25) { PageNumber = true },
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["status"] = call.Inputs.Text("status") ?? "active" };
                            if (call.Inputs.Text("mailbox_id") is { } mailbox)
                                query["mailbox"] = mailbox;
                            if (call.Inputs.Text("query") is { } search)
                                query["query"] = search;
                            return call.Session.PaginateAsync(HttpMethod.Get, "conversations", query, null, new ConnectorPagination("_embedded.conversations", string.Empty, "page", string.Empty, 25) { PageNumber = true }, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a conversation with its threads: what the customer wrote, the replies and the notes.", Fields = [ConversationId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"conversations/{Id(call)}", new Dictionary<string, string> { ["embed"] = "threads" }, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Opens a conversation in a mailbox, with what the customer wrote (or a first reply to them).",
                        Fields =
                        [
                            new ConnectorField("mailbox_id", "The mailbox", Place: ConnectorFieldPlace.None) { Required = true, List = Mailboxes },
                            new ConnectorField("customer_email", "The customer's email address", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("subject", "Its subject", Place: ConnectorFieldPlace.None) { Required = true },
                            Text with { Description = "What the customer wrote" },
                            new ConnectorField("as_reply", "Write it as a reply to the customer, sent to them", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject customer = new() { ["email"] = call.Inputs.Require("customer_email") };
                            bool reply = call.Inputs.Flag("as_reply") == true;
                            JsonObject conversation = new()
                            {
                                ["subject"] = call.Inputs.Require("subject"),
                                ["type"] = "email",
                                ["mailboxId"] = long.TryParse(call.Inputs.Require("mailbox_id"), out long mailbox) ? mailbox : throw new ConnectorException("A Help Scout mailbox's ID is a number."),
                                ["status"] = "active",
                                ["customer"] = customer,
                                ["threads"] = new JsonArray(new JsonObject { ["type"] = reply ? "reply" : "customer", ["customer"] = customer.DeepClone(), ["text"] = call.Inputs.Require("text") }),
                            };
                            await call.Session.SendAsync(HttpMethod.Post, "conversations", null, conversation, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["created"] = true, ["customer_email"] = call.Inputs.Require("customer_email") }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "reply",
                        Label = "Reply",
                        Description = "Replies to the customer of a conversation: they get it by email.",
                        Fields = [ConversationId, Text, new ConnectorField("customer_id", "The customer: their ID (the conversation's when empty)", ConnectorFieldKind.Number, ConnectorFieldPlace.None), new ConnectorField("close", "Close the conversation with it", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            long? customer = call.Inputs.Number("customer_id");
                            if (customer is null)
                            {
                                JsonNode? conversation = await call.Session.SendAsync(HttpMethod.Get, $"conversations/{Id(call)}", null, null, retryAll: true, ct).ConfigureAwait(false);
                                customer = conversation?["primaryCustomer"]?["id"] is JsonValue id && id.TryGetValue(out long found) ? found : throw new ConnectorException("Help Scout gave the conversation without its customer.");
                            }

                            JsonObject reply = new() { ["customer"] = new JsonObject { ["id"] = customer }, ["text"] = call.Inputs.Require("text") };
                            if (call.Inputs.Flag("close") == true)
                                reply["status"] = "closed";
                            await call.Session.SendAsync(HttpMethod.Post, $"conversations/{Id(call)}/reply", null, reply, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["replied"] = true, ["conversation_id"] = call.Inputs.Number("conversation_id") }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "note",
                        Label = "Add note",
                        Description = "Adds a note to a conversation, seen by the team only.",
                        Fields = [ConversationId, Text with { Description = "The note" }],
                        Run = async (call, ct) =>
                        {
                            await call.Session.SendAsync(HttpMethod.Post, $"conversations/{Id(call)}/notes", null, new JsonObject { ["text"] = call.Inputs.Require("text") }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["noted"] = true, ["conversation_id"] = call.Inputs.Number("conversation_id") }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "status",
                        Label = "Change status",
                        Description = "Moves a conversation to active, pending or closed.",
                        Fields = [ConversationId, new ConnectorField("new_status", "Its status", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Required = true, Choices = [("active", "Active"), ("pending", "Pending"), ("closed", "Closed")] }],
                        Run = async (call, ct) =>
                        {
                            await call.Session.SendAsync(HttpMethod.Patch, $"conversations/{Id(call)}", null, new JsonObject { ["op"] = "replace", ["path"] = "/status", ["value"] = call.Inputs.Require("new_status") }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["status"] = call.Inputs.Require("new_status"), ["conversation_id"] = call.Inputs.Number("conversation_id") }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("customer", "Customer", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the customers, or finds one by email address: their ID, name, emails and organization.", Fields = [new ConnectorField("email", "Only this email address", Place: ConnectorFieldPlace.None)], ReadOnly = true, Run = async (call, ct) => Many((await call.Session.SendAsync(HttpMethod.Get, "https://api.helpscout.net/v3/customers", call.Inputs.Text("email") is { } email ? new Dictionary<string, string> { ["email"] = email } : null, null, retryAll: true, ct).ConfigureAwait(false))?["_embedded"]?["customers"]) }]),
            new ConnectorResource("mailbox", "Mailbox", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the mailboxes: their ID, name and email address.", Path = "mailboxes", ResultPath = "_embedded.mailboxes" }]),
        ],
    };

    private static string Id(ConnectorCall call) => (call.Inputs.Number("conversation_id") ?? throw new ConnectorException("Give the conversation's ID: a number.")).ToString(CultureInfo.InvariantCulture);

    private static ConnectorOutcome Many(JsonNode? list) => list is JsonArray items ? new ConnectorOutcome(items.DeepClone(), items.Count) : new ConnectorOutcome(new JsonArray(), 0);

    private static async Task<ConnectorIssuedToken> IssueAsync(ConnectorTokenRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue("client_id", out string? clientId) || !request.Fields.TryGetValue("client_secret", out string? secret))
            throw new ConnectorException("The Help Scout connection needs the app's ID and secret.");
        using FormUrlEncodedContent form = new([new("grant_type", "client_credentials"), new("client_id", clientId), new("client_secret", secret)]);
        using HttpResponseMessage response = await request.Http.PostAsync("https://api.helpscout.net/v2/oauth2/token", form, ct).ConfigureAwait(false);
        JsonNode? answer = ConnectorJson.TryParse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!response.IsSuccessStatusCode || ConnectorJson.Text(answer?["access_token"]) is not { } token)
            throw new ConnectorException("Help Scout did not give a token. Check the app's ID and secret (Your Profile, My apps), and that its user is active.", (int)response.StatusCode);
        int seconds = answer?["expires_in"] is JsonValue lasts && lasts.TryGetValue(out int s) ? s : 172_800;
        return new ConnectorIssuedToken(token, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = reply.Json?["_embedded"]?["errors"] is JsonArray errors && errors.Count > 0 ? string.Join("; ", errors.Select(e => $"{ConnectorJson.Text(e?["path"])}: {ConnectorJson.Text(e?["message"])}")) : ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "Help Scout refused the token. Check the app's ID and secret.",
            404 => "Help Scout cannot find this conversation or mailbox. Check its ID.",
            _ => said is null ? ConnectorJson.StatusMessage("Help Scout", reply) : $"Help Scout: {said}",
        };
    }
}

/// <summary>
/// Crisp's REST API v1 (read 2026-11-20), with a workspace's API token (its identifier and key, the website tier): conversations
/// (listed, read, their messages, a message or a note sent as an operator, resolved) and people profiles. Crisp sets its webhooks in
/// its dashboard or its Marketplace only: no trigger.
/// </summary>
public static class CrispOperations
{
    public const string TemplateId = "crisp";
    internal const string WebsiteField = "website_id";

    private static readonly ConnectorField SessionId = new("session_id", "The conversation: its session ID (session_…)", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "crisp",
        DisplayName = "Crisp",
        CredentialsTemplateId = TemplateId,
        TokenField = "key",
        BaseUrl = "https://api.crisp.chat/v1",
        Auth = ConnectorAuth.Basic("identifier"),
        Headers = new Dictionary<string, string> { ["X-Crisp-Tier"] = "website" },
        SessionFields = [WebsiteField],
        ConnectionTest = new ConnectorSessionTest("website/{website_id}", answer => $"Connected to Crisp: {ConnectorJson.Text(answer?["data"]?["name"]) ?? "this workspace"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "conversation",
                "Conversation",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the conversations, the latest first, or those not resolved, or those with these words: their session ID, state, last message and visitor.",
                        Fields = [new ConnectorField("unresolved", "Only those not resolved", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None), new ConnectorField("search", "Only those with these words", Place: ConnectorFieldPlace.None)],
                        Pagination = new ConnectorPagination("data", string.Empty, string.Empty, string.Empty, 50),
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            int wanted = call.Inputs.All ? 1000 : Math.Max(call.Inputs.Limit, 1);
                            Dictionary<string, string> query = new() { ["per_page"] = "50" };
                            if (call.Inputs.Flag("unresolved") == true)
                                query["filter_not_resolved"] = "1";
                            if (call.Inputs.Text("search") is { } words)
                            {
                                query["search_query"] = words;
                                query["search_type"] = "text";
                            }

                            JsonArray found = [];
                            for (int page = 1; found.Count < wanted; page++)
                            {
                                JsonArray items = (await call.Session.SendAsync(HttpMethod.Get, $"{Website(call.Session)}/conversations/{page}", query, null, retryAll: true, ct).ConfigureAwait(false))?["data"] as JsonArray ?? [];
                                foreach (JsonNode? item in items.Take(wanted - found.Count))
                                    found.Add(item?.DeepClone());
                                if (items.Count < 50)
                                    break;
                            }

                            return new ConnectorOutcome(found, found.Count);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a conversation: its state, visitor, assignee and meta data.", Fields = [SessionId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"{Website(call.Session)}/conversation/{Session(call)}", null, null, retryAll: true, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1) },
                    new ConnectorOperation { Id = "messages", Label = "Read messages", Description = "Reads a conversation's latest messages: who wrote, what, and when.", Fields = [SessionId], ReadOnly = true, Run = async (call, ct) => { JsonNode? data = (await call.Session.SendAsync(HttpMethod.Get, $"{Website(call.Session)}/conversation/{Session(call)}/messages", null, null, retryAll: true, ct).ConfigureAwait(false))?["data"]; return new ConnectorOutcome(data?.DeepClone(), data is JsonArray list ? list.Count : 0); } },
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send message",
                        Description = "Writes to the visitor as an operator, in the chat, or a note seen by the team only.",
                        Fields = [SessionId, new ConnectorField("content", "The message", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }, new ConnectorField("as_note", "A note for the team, not sent to the visitor", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject message = new() { ["type"] = call.Inputs.Flag("as_note") == true ? "note" : "text", ["from"] = "operator", ["origin"] = "chat", ["content"] = call.Inputs.Require("content") };
                            await call.Session.SendAsync(HttpMethod.Post, $"{Website(call.Session)}/conversation/{Session(call)}/message", null, message, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["sent"] = true, ["session_id"] = call.Inputs.Require("session_id") }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "state",
                        Label = "Change state",
                        Description = "Resolves a conversation, or moves it back to pending or unresolved.",
                        Fields = [SessionId, new ConnectorField("state", "Its state", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Required = true, Choices = [("resolved", "Resolved"), ("unresolved", "Unresolved"), ("pending", "Pending")], DefaultValue = "resolved" }],
                        Run = async (call, ct) =>
                        {
                            await call.Session.SendAsync(HttpMethod.Patch, $"{Website(call.Session)}/conversation/{Session(call)}/state", null, new JsonObject { ["state"] = call.Inputs.Require("state") }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["state"] = call.Inputs.Require("state"), ["session_id"] = call.Inputs.Require("session_id") }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "people",
                "Person",
                [
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a person's profile by their email address or ID: name, company, segments and data.", Fields = [new ConnectorField("people_id", "The person: their email address or ID", Place: ConnectorFieldPlace.None) { Required = true }], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"{Website(call.Session)}/people/profile/{Uri.EscapeDataString(call.Inputs.Require("people_id"))}", null, null, retryAll: true, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a person's profile.",
                        Fields = [new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("nickname", "Their name", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"{Website(call.Session)}/people/profile", null, new JsonObject { ["email"] = call.Inputs.Require("email"), ["person"] = new JsonObject { ["nickname"] = call.Inputs.Require("nickname") } }, retryAll: false, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1),
                    },
                ]
            ),
        ],
    };

    private static string Website(ConnectorSession session) => $"website/{Uri.EscapeDataString(session.FieldOrNull(WebsiteField) ?? throw new ConnectorException("Give the Crisp workspace's website ID on the connection."))}";

    private static string Session(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("session_id"));

    private static string? Failure(ConnectorReply reply)
    {
        // Crisp answers error: false and a reason (listed, resolved…) when all is well.
        bool failed = reply.Json?["error"] is JsonValue flag && flag.TryGetValue(out bool error) && error;
        if (reply.Status is >= 200 and < 300 && !failed)
            return null;
        string? reason = ConnectorJson.Text(reply.Json?["reason"]);
        return (reply.Status, reason) switch
        {
            (401, _) => "Crisp refused the API token. Make one in Crisp: Settings, Workspace Settings, Advanced configuration, API Token.",
            (403, "ip_not_whitelisted") => "Crisp refuses this server's address: take the API token's IP allowlist off, or add this instance's address.",
            (404, _) or (_, "not_found") => "Crisp cannot find this conversation or person. Check its ID and the website ID.",
            _ => reason is null ? ConnectorJson.StatusMessage("Crisp", reply) : $"Crisp: {reason}",
        };
    }
}

/// <summary>
/// Gorgias's REST API (read 2026-11-20), on the account's own address (acme.gorgias.com), with an admin's email address and API key
/// (HTTP Basic): tickets (listed, read, opened, replied to by email, noted, changed) and customers. A reply's email is sent soon after.
/// </summary>
public static class GorgiasOperations
{
    public const string TemplateId = "gorgias";

    private static readonly ConnectorField TicketId = new("ticket_id", "The ticket: its number", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorPagination Pages = new("data", "meta.next_cursor", "cursor", "limit", 100);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "gorgias",
        DisplayName = "Gorgias",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://gorgias.com",
        Site = new ConnectorSite("domain", ".gorgias.com", "/api"),
        Auth = ConnectorAuth.Basic("email"),
        SessionFields = ["email"],
        ConnectionTest = new ConnectorSessionTest("account", answer => $"Connected to Gorgias: {ConnectorJson.Text(answer?["domain"]) ?? "this account"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "ticket",
                "Ticket",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the tickets, the latest changed first: their number, subject, status, channel, customer, assignee and tags.", Path = "tickets?order_by=updated_datetime:desc", Fields = [new ConnectorField("customer_id", "Only this customer's: their ID", Place: ConnectorFieldPlace.Query)], Pagination = Pages },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a ticket with its messages: what the customer wrote, the replies and the notes.", Fields = [TicketId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"tickets/{Id(call)}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Opens a ticket for a customer by email, with what they wrote.",
                        Fields = [new ConnectorField("customer_email", "The customer's email address", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("subject", "Its subject", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("body", "What the customer wrote", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }, new ConnectorField("tags", "Its tags, separated by commas", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            string email = call.Inputs.Require("customer_email");
                            JsonObject ticket = new()
                            {
                                ["customer"] = new JsonObject { ["email"] = email },
                                ["channel"] = "email",
                                ["via"] = "api",
                                ["subject"] = call.Inputs.Require("subject"),
                                ["messages"] = new JsonArray(new JsonObject { ["channel"] = "email", ["via"] = "api", ["from_agent"] = false, ["sender"] = new JsonObject { ["email"] = email }, ["subject"] = call.Inputs.Require("subject"), ["body_text"] = call.Inputs.Require("body") }),
                            };
                            if (call.Inputs.Text("tags") is { } tags)
                                ticket["tags"] = new JsonArray([.. EmailConnectors.List(tags).Select(t => (JsonNode?)new JsonObject { ["name"] = ConnectorJson.Text(t) })]);
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "tickets", null, ticket, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "reply",
                        Label = "Reply",
                        Description = "Replies to the customer of a ticket by email, as the connection's user, or adds an internal note.",
                        Fields = [TicketId, new ConnectorField("body", "The reply", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }, new ConnectorField("as_note", "An internal note, not sent to the customer", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            bool note = call.Inputs.Flag("as_note") == true;
                            JsonObject message = new() { ["channel"] = note ? "internal-note" : "email", ["via"] = "api", ["from_agent"] = true, ["body_text"] = call.Inputs.Require("body"), ["sender"] = new JsonObject { ["email"] = call.Session.FieldOrNull("email") } };
                            if (!note)
                            {
                                JsonNode? ticket = await call.Session.SendAsync(HttpMethod.Get, $"tickets/{Id(call)}", null, null, retryAll: true, ct).ConfigureAwait(false);
                                string customer = ConnectorJson.Text(ticket?["customer"]?["email"]) ?? throw new ConnectorException("Gorgias gave the ticket without its customer's email address.");
                                message["receiver"] = new JsonObject { ["email"] = customer };
                                message["subject"] = $"Re: {ConnectorJson.Text(ticket?["subject"])}";
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"tickets/{Id(call)}/messages", null, message, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Closes or reopens a ticket, or changes its priority or tags (they replace those it has). What is left empty stays as it is.",
                        Fields = [TicketId, new ConnectorField("status", "Its status", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("open", "Open"), ("closed", "Closed")] }, new ConnectorField("priority", "Its priority", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("critical", "Critical"), ("high", "High"), ("normal", "Normal"), ("low", "Low")] }, new ConnectorField("tags", "Its tags, separated by commas", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject ticket = [];
                            foreach (string name in new[] { "status", "priority" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    ticket[name] = value;
                            }

                            if (call.Inputs.Text("tags") is { } tags)
                                ticket["tags"] = new JsonArray([.. EmailConnectors.List(tags).Select(t => (JsonNode?)new JsonObject { ["name"] = ConnectorJson.Text(t) })]);
                            return ticket.Count > 0
                                ? new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Put, $"tickets/{Id(call)}", null, ticket, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1)
                                : throw new ConnectorException("Nothing to change: give a status, a priority or tags.");
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "customer",
                "Customer",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the customers, or finds one by email address.", Path = "customers", Fields = [new ConnectorField("email", "Only this email address", Place: ConnectorFieldPlace.Query)], Pagination = Pages },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a customer by their email address.",
                        Fields = [new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("name", "Their name", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            string email = call.Inputs.Require("email");
                            JsonObject customer = new() { ["email"] = email, ["channels"] = new JsonArray(new JsonObject { ["type"] = "email", ["address"] = email, ["preferred"] = true }) };
                            if (call.Inputs.Text("name") is { } name)
                                customer["name"] = name;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "customers", null, customer, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call) => (call.Inputs.Number("ticket_id") ?? throw new ConnectorException("Give the ticket's number.")).ToString(CultureInfo.InvariantCulture);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]?["msg"]) ?? ConnectorJson.Text(reply.Json?["error"]) ?? ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "Gorgias refused the email address and API key. Make a key in Gorgias: Settings, REST API (an admin's).",
            404 => "Gorgias cannot find this ticket or customer. Check its number and the account's address.",
            _ => said is null ? ConnectorJson.StatusMessage("Gorgias", reply) : $"Gorgias: {said}",
        };
    }
}

/// <summary>
/// Front's Core API (read 2026-11-20), with an API token made by an admin with the scopes it needs: conversations (listed, searched,
/// read, archived, reopened, assigned, commented, replied to), a new message sent from a channel, contacts and teammates. Front makes
/// webhooks in its own settings only: no trigger.
/// </summary>
public static class FrontOperations
{
    public const string TemplateId = "front";
    private const string Api = "https://api2.frontapp.com/";

    private static readonly ConnectorField ConversationId = new("conversation_id", "The conversation: its ID (cnv_…)", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "front",
        DisplayName = "Front",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api2.frontapp.com",
        ConnectionTest = new ConnectorSessionTest("me", answer => $"Connected to Front: {ConnectorJson.Text(answer?["name"]) ?? "this company"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "conversation",
                "Conversation",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the conversations, the open ones unless said: their ID, subject, status, assignee, tags and latest message.",
                        Fields = [new ConnectorField("statuses", "Only these, separated by commas: unassigned, assigned, archived", Place: ConnectorFieldPlace.None) { Placeholder = "unassigned,assigned" }],
                        Pagination = new ConnectorPagination("_results", string.Empty, string.Empty, "limit", 100),
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            string path = "conversations?" + string.Join('&', EmailConnectors.List(call.Inputs.Text("statuses") ?? "unassigned,assigned").Select(s => $"q%5Bstatuses%5D%5B%5D={Uri.EscapeDataString(ConnectorJson.Text(s) ?? string.Empty)}"));
                            return PagesAsync(call, path, ct);
                        },
                    },
                    new ConnectorOperation { Id = "search", Label = "Search", Description = "Finds conversations with Front's search: words, from:anna@acme.co, tag:tag_…, is:open.", Fields = [new ConnectorField("query", "What to look for", Place: ConnectorFieldPlace.None) { Required = true }], Pagination = new ConnectorPagination("_results", string.Empty, string.Empty, "limit", 100), ReadOnly = true, Run = (call, ct) => PagesAsync(call, $"conversations/search/{Uri.EscapeDataString(call.Inputs.Require("query"))}", ct) },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a conversation: its subject, status, recipient, assignee, tags and inboxes.", Fields = [ConversationId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"conversations/{Id(call)}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation { Id = "messages", Label = "Read messages", Description = "Reads a conversation's messages: who wrote, to whom, what, and when.", Fields = [ConversationId], ReadOnly = true, Pagination = new ConnectorPagination("_results", string.Empty, string.Empty, "limit", 100), Run = (call, ct) => PagesAsync(call, $"conversations/{Id(call)}/messages", ct) },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Archives or reopens a conversation, or assigns it to a teammate. What is left empty stays as it is.",
                        Fields = [ConversationId, new ConnectorField("status", "Its status", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("archived", "Archived"), ("open", "Open")] }, new ConnectorField("assignee_id", "The teammate it goes to: their ID (tea_…)", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject change = [];
                            foreach (string name in new[] { "status", "assignee_id" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    change[name] = value;
                            }

                            if (change.Count == 0)
                                throw new ConnectorException("Nothing to change: give a status or a teammate.");
                            await call.Session.SendAsync(HttpMethod.Patch, $"conversations/{Id(call)}", null, change, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["updated"] = true, ["conversation_id"] = call.Inputs.Require("conversation_id") }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "comment",
                        Label = "Comment",
                        Description = "Writes a comment on a conversation, seen by the teammates only.",
                        Fields = [ConversationId, new ConnectorField("body", "The comment", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"conversations/{Id(call)}/comments", null, new JsonObject { ["body"] = call.Inputs.Require("body") }, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1),
                    },
                    new ConnectorOperation
                    {
                        Id = "reply",
                        Label = "Reply",
                        Description = "Replies in a conversation, to its recipient, as a teammate: the conversation is archived after it unless said.",
                        Fields = [ConversationId, new ConnectorField("body", "The reply; HTML is allowed", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }, new ConnectorField("author_id", "The teammate it is written as: their ID (tea_…)", Place: ConnectorFieldPlace.None), new ConnectorField("keep_open", "Keep the conversation open", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject reply = new() { ["body"] = call.Inputs.Require("body"), ["options"] = new JsonObject { ["archive"] = call.Inputs.Flag("keep_open") != true } };
                            if (call.Inputs.Text("author_id") is { } author)
                                reply["author_id"] = author;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"conversations/{Id(call)}/messages", null, reply, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("contact", "Contact", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the contacts: their ID, name, handles (emails, phones) and groups.", Pagination = new ConnectorPagination("_results", string.Empty, string.Empty, "limit", 100), ReadOnly = true, Run = (call, ct) => PagesAsync(call, "contacts", ct) }]),
            new ConnectorResource("teammate", "Teammate", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the teammates: their ID, name and email address, whom a reply or an assignment names.", Path = "teammates", ResultPath = "_results" }]),
        ],
    };

    private static string Id(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("conversation_id"));

    // Each page names the next by its whole address on Front's own host: it is followed as given.
    private static async Task<ConnectorOutcome> PagesAsync(ConnectorCall call, string path, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        JsonArray found = [];
        string? next = path;
        IReadOnlyDictionary<string, string>? query = new Dictionary<string, string> { ["limit"] = Math.Min(100, wanted).ToString(CultureInfo.InvariantCulture) };
        while (next is not null && found.Count < wanted)
        {
            JsonNode? page = await call.Session.SendAsync(HttpMethod.Get, next, query, null, retryAll: true, ct).ConfigureAwait(false);
            foreach (JsonNode? item in page?["_results"] as JsonArray ?? [])
                found.Add(item?.DeepClone());
            next = ConnectorJson.Text(page?["_pagination"]?["next"]) is { } address && address.StartsWith(Api, StringComparison.Ordinal) ? address[Api.Length..] : null;
            query = null;
        }

        while (found.Count > wanted)
            found.RemoveAt(found.Count - 1);
        return new ConnectorOutcome(found, found.Count, HasMore: next is not null);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["_error"]?["message"]) ?? ConnectorJson.Text(reply.Json?["_error"]?["title"]);
        return reply.Status switch
        {
            401 => "Front refused the API token. Make one in Front: Settings, Developers, API tokens (an admin's).",
            403 => $"Front does not allow this to this token{(said is null ? "" : $": {said}")}. Give it the scope it needs when it is made (read, write, send).",
            404 => "Front cannot find this conversation. Check its ID (cnv_…).",
            _ => said is null ? ConnectorJson.StatusMessage("Front", reply) : $"Front: {said}",
        };
    }
}

/// <summary>
/// LiveChat's Agent Chat API v3.6 (read 2026-11-20), with a personal access token (HTTP Basic, the account ID as the user): chats
/// (listed, archived ones searched, read, written to, ended). Every call is a POST to an action. An account hosted in Europe says so
/// by its region (fra).
/// </summary>
public static class LiveChatOperations
{
    public const string TemplateId = "livechat";

    private static readonly ConnectorField ChatId = new("chat_id", "The chat: its ID", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "livechat",
        DisplayName = "LiveChat",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.livechatinc.com/v3.6",
        Auth = ConnectorAuth.Basic("account_id"),
        FieldHeaders = new Dictionary<string, string> { ["X-Region"] = "region" },
        SessionFields = ["client_id"],
        ConnectionTest = new ConnectorSessionTest("agent/action/list_chats", answer => $"Connected to LiveChat: {ConnectorJson.Text(answer?["found_chats"]) ?? "its"} chat(s).") { Body = new JsonObject { ["limit"] = 1 } },
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "chat",
                "Chat",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the chats going on now: their ID, the customer, the last message and who handles them.", ReadOnly = true, Run = async (call, ct) => Many((await call.Session.SendAsync(HttpMethod.Post, "agent/action/list_chats", null, new JsonObject { ["limit"] = Math.Min(100, Math.Max(call.Inputs.Limit, 1)) }, retryAll: true, ct).ConfigureAwait(false))?["chats_summary"]) },
                    new ConnectorOperation
                    {
                        Id = "archives",
                        Label = "Search past chats",
                        Description = "Finds past chats, by words or between two days: their ID, customer, messages and tags.",
                        Fields = [new ConnectorField("query", "Only those with these words", Place: ConnectorFieldPlace.None), new ConnectorField("from", "From: 2026-11-01", Place: ConnectorFieldPlace.None), new ConnectorField("to", "To: 2026-11-20", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            JsonObject filters = [];
                            if (call.Inputs.Text("query") is { } words)
                                filters["query"] = words;
                            if (call.Inputs.Text("from") is { } from)
                                filters["from"] = $"{from}T00:00:00.000000Z";
                            if (call.Inputs.Text("to") is { } to)
                                filters["to"] = $"{to}T23:59:59.999999Z";
                            return Many((await call.Session.SendAsync(HttpMethod.Post, "agent/action/list_archives", null, new JsonObject { ["filters"] = filters, ["limit"] = Math.Min(100, Math.Max(call.Inputs.Limit, 1)) }, retryAll: true, ct).ConfigureAwait(false))?["chats"]);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a chat with its latest thread: the customer, the agents, and every message.", Fields = [ChatId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "agent/action/get_chat", null, new JsonObject { ["chat_id"] = call.Inputs.Require("chat_id") }, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send message",
                        Description = "Writes in a chat as the token's agent: to the customer, or seen by the agents only.",
                        Fields = [ChatId, new ConnectorField("text", "The message", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }, new ConnectorField("agents_only", "Seen by the agents only", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject message = new() { ["chat_id"] = call.Inputs.Require("chat_id"), ["event"] = new JsonObject { ["type"] = "message", ["text"] = call.Inputs.Require("text"), ["visibility"] = call.Inputs.Flag("agents_only") == true ? "agents" : "all" } };
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "agent/action/send_event", null, message, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "end",
                        Label = "End",
                        Description = "Ends a chat that is going on.",
                        Fields = [ChatId],
                        Run = async (call, ct) =>
                        {
                            await call.Session.SendAsync(HttpMethod.Post, "agent/action/deactivate_chat", null, new JsonObject { ["id"] = call.Inputs.Require("chat_id") }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["ended"] = true, ["chat_id"] = call.Inputs.Require("chat_id") }, 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static ConnectorOutcome Many(JsonNode? list) => list is JsonArray items ? new ConnectorOutcome(items.DeepClone(), items.Count) : new ConnectorOutcome(new JsonArray(), 0);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? type = ConnectorJson.Text(reply.Json?["error"]?["type"]);
        string? said = ConnectorJson.Text(reply.Json?["error"]?["message"]);
        return type switch
        {
            "authentication" or "authorization" => "LiveChat refused the account ID and token. Make a personal access token in LiveChat's Developer Console: Settings, Authorization.",
            "misdirected_request" => "The LiveChat account is hosted in another region: give fra as the region on the connection (or take it away).",
            "missing_access" => $"LiveChat does not allow this to this token{(said is null ? "" : $": {said}")}. Give it the scopes it needs when it is made.",
            "not_found" => "LiveChat cannot find this chat. Check its ID.",
            _ => said is null ? ConnectorJson.StatusMessage("LiveChat", reply) : $"LiveChat: {said}",
        };
    }
}

/// <summary>Help Scout's API, shared by its step and its agent tool.</summary>
public sealed class HelpScoutService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(HelpScoutOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Crisp's API, shared by its step and its agent tool.</summary>
public sealed class CrispService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(CrispOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Gorgias's API, shared by its step and its agent tool.</summary>
public sealed class GorgiasService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GorgiasOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Front's API, shared by its step and its agent tool.</summary>
public sealed class FrontService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(FrontOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>LiveChat's API, shared by its step and its agent tool.</summary>
public sealed class LiveChatService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(LiveChatOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
