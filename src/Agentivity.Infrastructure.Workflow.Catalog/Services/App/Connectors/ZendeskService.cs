using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Zendesk Support's API v2 (read 2026-11-13), on the account's own address (acme.zendesk.com), with an agent's email address and
/// an API token (HTTP Basic, email/token as the user): tickets, their comments, and people. Zendesk wraps each body in ticket or user.
/// </summary>
public static class ZendeskOperations
{
    public const string TemplateId = "zendesk";

    private static readonly ConnectorPagination TicketPages = new("tickets", "meta.after_cursor", "page[after]", "page[size]", 100) { HasMorePath = "meta.has_more" };
    private static readonly ConnectorPagination CommentPages = new("comments", "meta.after_cursor", "page[after]", "page[size]", 100) { HasMorePath = "meta.has_more" };

    // A search gives 100 a page, 1,000 at most, by page number.
    private static readonly ConnectorPagination SearchPages = new("results", string.Empty, "page", "per_page", 100, MaxItems: 1000) { PageNumber = true };
    private static readonly ConnectorPagination UserPages = new("users", string.Empty, "page", "per_page", 100) { PageNumber = true };

    private static readonly ConnectorField TicketId = new("ticket_id", "The ticket: its number", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Subject = new("subject", "The ticket's subject", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Status = new("status", "Its status", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("new", "New"), ("open", "Open"), ("pending", "Pending"), ("hold", "On hold"), ("solved", "Solved"), ("closed", "Closed")] };
    private static readonly ConnectorField Priority = new("priority", "Its priority", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("low", "Low"), ("normal", "Normal"), ("high", "High"), ("urgent", "Urgent")] };
    private static readonly ConnectorField Tags = new("tags", "Its tags, separated by commas: they replace those it has", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Assignee = new("assignee_email", "The agent it is assigned to, by email address", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Comment = new("comment", "The comment, in plain text", ConnectorFieldKind.LongText, ConnectorFieldPlace.None);
    private static readonly ConnectorField Public = new("public", "Seen by the customer (sent by email); a private note otherwise", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None) { DefaultValue = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "zendesk",
        DisplayName = "Zendesk",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://zendesk.com",
        Site = new ConnectorSite("subdomain", ".zendesk.com", "/api/v2"),
        Auth = ConnectorAuth.Basic("email", "/token"),
        ConnectionTest = new ConnectorSessionTest("users/me", answer => ConnectorJson.Text(answer?["user"]?["id"]) is null or "0" ? "Zendesk answered, but not as a signed-in person: check the email address and the token." : $"Connected to Zendesk as {ConnectorJson.Text(answer?["user"]?["name"]) ?? "this agent"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "ticket",
                "Ticket",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the tickets, the most recently changed first: their number, subject, status, priority, requester and assignee.", Path = "tickets?sort=-updated_at", Pagination = TicketPages },
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds tickets with Zendesk's search: status:open priority:urgent, requester:anna@acme.co, tags:refund, created>2026-11-01. At most 1,000.",
                        Fields = [new ConnectorField("query", "What to look for, as typed in Zendesk's search", Place: ConnectorFieldPlace.None) { Required = true, Placeholder = "status:open priority:urgent" }],
                        Pagination = SearchPages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            string query = call.Inputs.Require("query");
                            if (!query.Contains("type:", StringComparison.OrdinalIgnoreCase))
                                query = "type:ticket " + query;
                            return call.Session.PaginateAsync(HttpMethod.Get, "search", new() { ["query"] = query }, null, SearchPages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a ticket: its subject, description, status, priority, tags, requester and assignee.", Path = "tickets/{ticket_id}", Fields = [TicketId], ResultPath = "ticket" },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Opens a ticket for a customer, by their email address: Zendesk adds them as a person when they are new.",
                        Fields =
                        [
                            new ConnectorField("requester_email", "The customer's email address", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("requester_name", "The customer's name, for one Zendesk does not know yet", Place: ConnectorFieldPlace.None),
                            Subject with { Required = true },
                            Comment with { Required = true, Description = "What the customer asks: the ticket's first comment" },
                            Status,
                            Priority,
                            Tags,
                            Assignee,
                        ],
                        Run = (call, ct) =>
                        {
                            JsonObject ticket = Ticket(call);
                            JsonObject requester = new() { ["email"] = call.Inputs.Require("requester_email") };
                            if (call.Inputs.Text("requester_name") is { } name)
                                requester["name"] = name;
                            ticket["requester"] = requester;
                            ticket["comment"] = new JsonObject { ["body"] = call.Inputs.Require("comment"), ["public"] = true };
                            return SendAsync(call, HttpMethod.Post, "tickets", new JsonObject { ["ticket"] = ticket }, "ticket", ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a ticket: its subject, status, priority, tags or agent. What is left empty stays as it is.",
                        Fields = [TicketId, Subject, Status, Priority, Tags, Assignee],
                        Run = (call, ct) =>
                        {
                            JsonObject ticket = Ticket(call);
                            return ticket.Count > 0
                                ? SendAsync(call, HttpMethod.Put, $"tickets/{Id(call, "ticket_id")}", new JsonObject { ["ticket"] = ticket }, "ticket", ct)
                                : throw new ConnectorException("Nothing to change: give a subject, a status, a priority, tags or an agent.");
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "comment",
                        Label = "Reply or add note",
                        Description = "Adds a comment to a ticket: a reply the customer gets by email, or a private note for the agents. A status may be set with it.",
                        Fields = [TicketId, Comment with { Required = true }, Public, Status],
                        Run = (call, ct) =>
                        {
                            JsonObject ticket = new() { ["comment"] = new JsonObject { ["body"] = call.Inputs.Require("comment"), ["public"] = call.Inputs.Flag("public") != false } };
                            if (call.Inputs.Text("status") is { } status)
                                ticket["status"] = status;
                            return SendAsync(call, HttpMethod.Put, $"tickets/{Id(call, "ticket_id")}", new JsonObject { ["ticket"] = ticket }, "ticket", ct);
                        },
                    },
                    new ConnectorOperation { Id = "comments", Label = "List comments", Description = "Lists a ticket's comments, oldest first: replies and private notes, with who wrote them.", Path = "tickets/{ticket_id}/comments", Fields = [TicketId], Pagination = CommentPages },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a ticket. Zendesk keeps it 30 days among the deleted tickets, where it can be restored.", Method = HttpMethod.Delete, Path = "tickets/{ticket_id}", Fields = [TicketId] },
                ]
            ),
            new ConnectorResource(
                "user",
                "Person",
                [
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds people by name or email address: customers and agents.",
                        Path = "users/search",
                        Fields = [new ConnectorField("user_query", "A name or an email address", Place: ConnectorFieldPlace.Query) { Required = true, Target = "query" }],
                        Pagination = UserPages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a person: their name, email address, role and organization.", Path = "users/{user_id}", Fields = [new ConnectorField("user_id", "The person: their ID", Place: ConnectorFieldPlace.Path) { Required = true }], ResultPath = "user" },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a customer (an end user).",
                        Fields = [new ConnectorField("name", "Their name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None), new ConnectorField("phone", "Their phone number", Place: ConnectorFieldPlace.None)],
                        Run = (call, ct) =>
                        {
                            JsonObject user = new() { ["name"] = call.Inputs.Require("name"), ["role"] = "end-user" };
                            foreach (string name in new[] { "email", "phone" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    user[name] = value;
                            }

                            return SendAsync(call, HttpMethod.Post, "users", new JsonObject { ["user"] = user }, "user", ct);
                        },
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call, string name) => Uri.EscapeDataString(call.Inputs.Require(name));

    private static JsonObject Ticket(ConnectorCall call)
    {
        JsonObject ticket = [];
        foreach (string name in new[] { "subject", "status", "priority", "assignee_email" })
        {
            if (call.Inputs.Text(name) is { } value)
                ticket[name] = value;
        }

        if (call.Inputs.Text("tags") is { } tags)
            ticket["tags"] = EmailConnectors.List(tags);
        return ticket;
    }

    private static async Task<ConnectorOutcome> SendAsync(ConnectorCall call, HttpMethod method, string path, JsonObject body, string result, CancellationToken ct) =>
        new((await call.Session.SendAsync(method, path, null, body, retryAll: false, ct).ConfigureAwait(false))?[result]?.DeepClone(), 1);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? details = reply.Json?["details"] is JsonObject fields && fields.Count > 0
            ? string.Join("; ", fields.Select(f => $"{f.Key}: {ConnectorJson.Text((f.Value as JsonArray)?[0]?["description"]) ?? f.Value?.ToJsonString()}"))
            : null;
        string? said = details ?? (reply.Json?["error"] is JsonObject error ? ConnectorJson.Text(error["message"]) : ConnectorJson.Text(reply.Json?["description"]) ?? ConnectorJson.Text(reply.Json?["error"]));
        return reply.Status switch
        {
            401 => "Zendesk refused the email address and token. Make a token in Zendesk: Admin Center, Apps and integrations, APIs, API tokens; and check the email address is the agent's.",
            403 => $"Zendesk does not allow this to this agent{(said is null ? "" : $": {said}")}.",
            404 => "Zendesk cannot find this ticket or person. Check its number, and the account's address.",
            _ => said is null ? ConnectorJson.StatusMessage("Zendesk", reply) : $"Zendesk: {said}",
        };
    }
}

/// <summary>Zendesk's API, shared by its step and its agent tool.</summary>
public sealed class ZendeskService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(ZendeskOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
