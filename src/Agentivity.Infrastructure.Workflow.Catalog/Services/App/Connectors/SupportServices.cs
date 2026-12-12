using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Freshdesk's API v2 (read 2026-11-13), on the help desk's own address (acme.freshdesk.com), with an agent's API key sent as the
/// user of HTTP Basic: tickets, their replies and notes, and contacts. A status is a number (2 open, 3 pending, 4 resolved, 5
/// closed), a priority too (1 low to 4 urgent). Freshdesk takes webhooks only from its automation rules, not from the API: no trigger.
/// </summary>
public static class FreshdeskOperations
{
    public const string TemplateId = "freshdesk";

    private static readonly ConnectorPagination Pages = new(string.Empty, string.Empty, "page", "per_page", 100) { PageNumber = true };

    // A search gives 30 a page, 10 pages at most, and takes no page size.
    private static readonly ConnectorPagination SearchPages = new("results", string.Empty, "page", string.Empty, 30, MaxItems: 300) { PageNumber = true };

    private static readonly ConnectorField TicketId = new("ticket_id", "The ticket: its number", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField ContactId = new("contact_id", "The contact: its ID", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Subject = new("subject", "The ticket's subject");
    private static readonly ConnectorField Description = new("description", "What the customer asks, in HTML", ConnectorFieldKind.LongText);
    private static readonly ConnectorField Status = new("status", "Its status", ConnectorFieldKind.Choice) { Choices = [("2", "Open"), ("3", "Pending"), ("4", "Resolved"), ("5", "Closed")] };
    private static readonly ConnectorField Priority = new("priority", "Its priority", ConnectorFieldKind.Choice) { Choices = [("1", "Low"), ("2", "Medium"), ("3", "High"), ("4", "Urgent")] };
    private static readonly ConnectorField Tags = new("tags", "Tags, separated by commas");
    private static readonly ConnectorField Type = new("type", "Its type, by name as set in Freshdesk: Question, Incident, Problem…");
    private static readonly ConnectorField ResponderId = new("responder_id", "The agent it is assigned to: their ID", ConnectorFieldKind.Number);
    private static readonly ConnectorField Body = new("body", "The text, in HTML", ConnectorFieldKind.LongText) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "freshdesk",
        DisplayName = "Freshdesk",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://freshdesk.com",
        Site = new ConnectorSite("domain", ".freshdesk.com", "/api/v2"),
        Auth = ConnectorAuth.BasicToken("X"),
        ConnectionTest = new ConnectorSessionTest("agents/me", answer => $"Connected to Freshdesk as {ConnectorJson.Text(answer?["contact"]?["name"]) ?? ConnectorJson.Text(answer?["contact"]?["email"]) ?? "this agent"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "ticket",
                "Ticket",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the tickets, newest first: of the last 30 days, or changed since a date. Their number, subject, status, priority and requester.",
                        Path = "tickets",
                        Fields =
                        [
                            new ConnectorField("filter", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Choices = [("new_and_my_open", "New, and open ones assigned to me"), ("watching", "Those I watch"), ("spam", "Spam"), ("deleted", "Deleted")] },
                            new ConnectorField("updated_since", "Only those changed since: 2026-11-01T00:00:00Z", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("requester_email", "Only this requester's, by email address", Place: ConnectorFieldPlace.Query) { Target = "email" },
                        ],
                        Pagination = Pages,
                    },
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds tickets with Freshdesk's query language: \"status:2 AND priority:4\", \"tag:'refund'\", \"created_at:>'2026-11-01'\". At most 300.",
                        Fields = [new ConnectorField("query", "The query, without the outer quotes", Place: ConnectorFieldPlace.None) { Required = true, Placeholder = "status:2 AND priority:4" }],
                        Pagination = SearchPages,
                        ReadOnly = true,
                        Run = (call, ct) => call.Session.PaginateAsync(HttpMethod.Get, "search/tickets", new() { ["query"] = $"\"{call.Inputs.Require("query").Trim('"')}\"" }, null, SearchPages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a ticket with its conversation: replies and notes.", Path = "tickets/{ticket_id}?include=conversations", Fields = [TicketId] },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Opens a ticket for a customer, by their email address.",
                        Method = HttpMethod.Post,
                        Path = "tickets",
                        Fields =
                        [
                            new ConnectorField("email", "The requester's email address") { Required = true },
                            Subject with { Required = true },
                            Description with { Required = true },
                            Status with { DefaultValue = "2" },
                            Priority with { DefaultValue = "1" },
                            Type,
                            Tags,
                            ResponderId,
                        ],
                        ShapeBody = (_, body) => Ticket(body, creating: true),
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a ticket: its status, priority, type, tags or agent. What is left empty stays as it is.",
                        Method = HttpMethod.Put,
                        Path = "tickets/{ticket_id}",
                        Fields = [TicketId, Subject, Status, Priority, Type, Tags, ResponderId],
                        ShapeBody = (_, body) => Ticket(body, creating: false),
                    },
                    new ConnectorOperation { Id = "reply", Label = "Reply", Description = "Replies to the customer on a ticket: they get it by email.", Method = HttpMethod.Post, Path = "tickets/{ticket_id}/reply", Fields = [TicketId, Body] },
                    new ConnectorOperation
                    {
                        Id = "note",
                        Label = "Add note",
                        Description = "Adds a note to a ticket, private to the agents unless said otherwise.",
                        Method = HttpMethod.Post,
                        Path = "tickets/{ticket_id}/notes",
                        Fields = [TicketId, Body, new ConnectorField("private", "Seen by the agents only", ConnectorFieldKind.Boolean) { DefaultValue = true }],
                    },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Moves a ticket to Freshdesk's trash, where it can be restored.", Method = HttpMethod.Delete, Path = "tickets/{ticket_id}", Fields = [TicketId] },
                ]
            ),
            new ConnectorResource(
                "contact",
                "Contact",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the contacts, or finds one by email address or phone.",
                        Path = "contacts",
                        Fields = [new ConnectorField("contact_email", "Only this email address", Place: ConnectorFieldPlace.Query) { Target = "email" }, new ConnectorField("phone", "Only this phone number", Place: ConnectorFieldPlace.Query)],
                        Pagination = Pages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a contact.", Path = "contacts/{contact_id}", Fields = [ContactId] },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a contact. Freshdesk refuses an email address another contact has.",
                        Method = HttpMethod.Post,
                        Path = "contacts",
                        Fields = [new ConnectorField("name", "Their name") { Required = true }, new ConnectorField("contact_email", "Their email address") { Target = "email" }, new ConnectorField("phone", "Their phone number"), new ConnectorField("job_title", "Their job title")],
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a contact. What is left empty stays as it is.",
                        Method = HttpMethod.Put,
                        Path = "contacts/{contact_id}",
                        Fields = [ContactId, new ConnectorField("name", "Their name"), new ConnectorField("contact_email", "Their email address") { Target = "email" }, new ConnectorField("phone", "Their phone number"), new ConnectorField("job_title", "Their job title")],
                    },
                ]
            ),
        ],
    };

    private static JsonObject Ticket(JsonObject body, bool creating)
    {
        foreach (string name in new[] { "status", "priority" })
        {
            if (ConnectorJson.Text(body[name]) is { } number)
                body[name] = int.Parse(number, CultureInfo.InvariantCulture);
        }

        if (ConnectorJson.Text(body["tags"]) is { } tags)
            body["tags"] = EmailConnectors.List(tags);
        if (creating)
            body["source"] ??= 2; // The portal: a ticket made by a workflow did not come by email or phone.
        return body;
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = reply.Json?["errors"] is JsonArray errors && errors.Count > 0
            ? string.Join("; ", errors.OfType<JsonObject>().Select(e => $"{ConnectorJson.Text(e["field"])}: {ConnectorJson.Text(e["message"])}"))
            : ConnectorJson.Text(reply.Json?["message"]) ?? ConnectorJson.Text(reply.Json?["description"]);
        return reply.Status switch
        {
            401 => "Freshdesk refused the API key. Copy it again from Freshdesk: your profile picture, Profile settings, View API key.",
            403 => $"Freshdesk does not allow this to this agent{(said is null ? "" : $": {said}")}.",
            404 => "Freshdesk cannot find this ticket or contact. Check its number, and the help desk's address.",
            _ => said is null ? ConnectorJson.StatusMessage("Freshdesk", reply) : $"Freshdesk: {said}",
        };
    }
}

/// <summary>Freshdesk's API, shared by its step and its agent tool.</summary>
public sealed class FreshdeskService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(FreshdeskOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
