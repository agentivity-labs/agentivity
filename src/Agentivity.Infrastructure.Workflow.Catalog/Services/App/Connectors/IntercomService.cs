using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Intercom's REST API, version 2.14 (read 2026-11-13), with the access token of an app of the workspace: contacts (users and
/// leads), their notes, and conversations. Whatever is written in a conversation is written by a teammate (an admin), named by its ID.
/// Intercom subscribes webhooks in its Developer Hub only, not by the API: no trigger. A workspace is hosted in the US, Europe or Australia.
/// </summary>
public static class IntercomOperations
{
    public const string TemplateId = "intercom";
    internal const string Admins = "admins";

    private const int PageSize = 150;

    private static readonly ConnectorField ContactId = new("contact_id", "The contact: its Intercom ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField ConversationId = new("conversation_id", "The conversation: its ID, as in its address", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField AdminId = new("admin_id", "The teammate it is written as", Place: ConnectorFieldPlace.None) { Required = true, List = Admins };
    private static readonly ConnectorField Body = new("body", "The text; HTML is allowed", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Email = new("email", "Their email address", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Name = new("name", "Their name", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Phone = new("phone", "Their phone number", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField ExternalId = new("external_id", "Their ID in your own system", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Attributes = new("custom_attributes", "Custom attributes, by name: {\"plan\": \"pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None);
    private static readonly ConnectorField Query = new("search_query", "Intercom's search query as JSON, for what the other fields cannot say: {\"field\": \"created_at\", \"operator\": \">\", \"value\": 1767225600}", ConnectorFieldKind.Json, ConnectorFieldPlace.None);

    private static readonly ConnectorPagination Searches = new(string.Empty, string.Empty, string.Empty, string.Empty, PageSize);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "intercom",
        DisplayName = "Intercom",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.intercom.io",
        Region = new ConnectorRegion("region", [("us", "https://api.intercom.io"), ("eu", "https://api.eu.intercom.io"), ("au", "https://api.au.intercom.io")]),
        Headers = new Dictionary<string, string> { ["Intercom-Version"] = "2.14", ["Accept"] = "application/json" },
        ConnectionTest = new ConnectorSessionTest("me", answer => $"Connected to Intercom{(ConnectorJson.Text(answer?["app"]?["name"]) is { } app ? $" ({app})" : "")} as {ConnectorJson.Text(answer?["name"]) ?? "this app"}."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = Admins, Path = "admins", Pagination = new ConnectorPagination("admins", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => $"{ConnectorJson.Text(item["name"])} ({ConnectorJson.Text(item["email"])})" }],
        Resources =
        [
            new ConnectorResource(
                "contact",
                "Contact",
                [
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds contacts by email address, or with an Intercom search query: their ID, role, name, email address and attributes.",
                        Fields = [Email with { Description = "Only this email address" }, Query],
                        Pagination = Searches,
                        ReadOnly = true,
                        Run = (call, ct) => SearchAsync(call, "contacts/search", "data", Search(call, "email"), ct),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a contact: their name, email address, role, company, tags and attributes.", ReadOnly = true, Fields = [ContactId], Run = (call, ct) => SendAsync(call, HttpMethod.Get, $"contacts/{Id(call, "contact_id")}", null, ct) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a contact: a user (who signed up) or a lead.",
                        Fields = [new ConnectorField("role", "What they are", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("user", "User"), ("lead", "Lead")], DefaultValue = "user" }, Email, Name, Phone, ExternalId, Attributes],
                        Run = (call, ct) =>
                        {
                            JsonObject contact = Contact(call);
                            contact["role"] = call.Inputs.Text("role") ?? "user";
                            return contact.ContainsKey("email") || contact.ContainsKey("external_id")
                                ? SendAsync(call, HttpMethod.Post, "contacts", contact, ct)
                                : throw new ConnectorException("Give the contact's email address or their ID in your own system.");
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a contact. What is left empty stays as it is.",
                        Fields = [ContactId, Email, Name, Phone, ExternalId, Attributes],
                        Run = (call, ct) =>
                        {
                            JsonObject contact = Contact(call);
                            return contact.Count > 0 ? SendAsync(call, HttpMethod.Put, $"contacts/{Id(call, "contact_id")}", contact, ct) : throw new ConnectorException("Nothing to change: give an email address, a name, a phone number or attributes.");
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "note",
                        Label = "Add note",
                        Description = "Adds a note to a contact, seen by the teammates only.",
                        Fields = [ContactId, Body, AdminId],
                        Run = (call, ct) => SendAsync(call, HttpMethod.Post, $"contacts/{Id(call, "contact_id")}/notes", new JsonObject { ["body"] = call.Inputs.Require("body"), ["admin_id"] = call.Inputs.Require("admin_id") }, ct),
                    },
                ]
            ),
            new ConnectorResource(
                "conversation",
                "Conversation",
                [
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds conversations by their state (open, snoozed, closed), or with an Intercom search query.",
                        Fields = [new ConnectorField("state", "Only those in this state", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("open", "Open"), ("snoozed", "Snoozed"), ("closed", "Closed")] }, Query],
                        Pagination = Searches,
                        ReadOnly = true,
                        Run = (call, ct) => SearchAsync(call, "conversations/search", "conversations", Search(call, "state"), ct),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a conversation with its messages, as plain text.", ReadOnly = true, Fields = [ConversationId], Run = (call, ct) => SendAsync(call, HttpMethod.Get, $"conversations/{Id(call, "conversation_id")}?display_as=plaintext", null, ct) },
                    new ConnectorOperation
                    {
                        Id = "reply",
                        Label = "Reply",
                        Description = "Replies to the customer in a conversation, as a teammate.",
                        Fields = [ConversationId, Body, AdminId],
                        Run = (call, ct) => PartAsync(call, "reply", new JsonObject { ["message_type"] = "comment", ["body"] = call.Inputs.Require("body") }, ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "note",
                        Label = "Add note",
                        Description = "Adds a note to a conversation, seen by the teammates only.",
                        Fields = [ConversationId, Body, AdminId],
                        Run = (call, ct) => PartAsync(call, "reply", new JsonObject { ["message_type"] = "note", ["body"] = call.Inputs.Require("body") }, ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "assign",
                        Label = "Assign",
                        Description = "Assigns a conversation to a teammate.",
                        Fields = [ConversationId, AdminId, new ConnectorField("assignee_id", "The teammate it goes to", Place: ConnectorFieldPlace.None) { Required = true, List = Admins }],
                        Run = (call, ct) => PartAsync(call, "parts", new JsonObject { ["message_type"] = "assignment", ["assignee_id"] = call.Inputs.Require("assignee_id") }, ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "close",
                        Label = "Close",
                        Description = "Closes a conversation, with a last message to the customer when one is given.",
                        Fields = [ConversationId, AdminId, Body with { Required = false, Description = "A last message to the customer" }],
                        Run = (call, ct) =>
                        {
                            JsonObject part = new() { ["message_type"] = "close" };
                            if (call.Inputs.Text("body") is { } body)
                                part["body"] = body;
                            return PartAsync(call, "parts", part, ct);
                        },
                    },
                ]
            ),
            new ConnectorResource("admin", "Teammate", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the teammates: their ID, name and email address, to write or assign as one.", Path = "admins", ResultPath = "admins" }]),
        ],
    };

    private static string Id(ConnectorCall call, string name) => Uri.EscapeDataString(call.Inputs.Require(name));

    private static JsonObject Contact(ConnectorCall call)
    {
        JsonObject contact = [];
        foreach (string name in new[] { "email", "name", "phone", "external_id" })
        {
            if (call.Inputs.Text(name) is { } value)
                contact[name] = value;
        }

        if (call.Inputs.Json("custom_attributes") is JsonObject attributes)
            contact["custom_attributes"] = attributes;
        return contact;
    }

    // The query given as JSON, or the one field, equal to its value.
    private static JsonNode Search(ConnectorCall call, string field) =>
        call.Inputs.Json("search_query") is { } given ? given
        : call.Inputs.Text(field) is { } value ? new JsonObject { ["field"] = field, ["operator"] = "=", ["value"] = value }
        : throw new ConnectorException($"Give {(field == "email" ? "an email address" : "a state")}, or a search query.");

    // Intercom's searches page by a cursor inside the body: pagination.starting_after, given back in pages.next.
    private static async Task<ConnectorOutcome> SearchAsync(ConnectorCall call, string path, string items, JsonNode query, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        JsonArray found = [];
        string? cursor = null;
        do
        {
            JsonObject pagination = new() { ["per_page"] = Math.Min(PageSize, wanted - found.Count) };
            if (cursor is not null)
                pagination["starting_after"] = cursor;
            JsonNode? page = await call.Session.SendAsync(HttpMethod.Post, path, null, new JsonObject { ["query"] = query.DeepClone(), ["pagination"] = pagination }, retryAll: true, ct).ConfigureAwait(false);
            foreach (JsonNode? item in page?[items] as JsonArray ?? [])
                found.Add(item?.DeepClone());
            cursor = ConnectorJson.Text(page?["pages"]?["next"]?["starting_after"]);
        }
        while (cursor is not null && found.Count < wanted);

        return new ConnectorOutcome(found, found.Count, HasMore: cursor is not null);
    }

    private static Task<ConnectorOutcome> PartAsync(ConnectorCall call, string kind, JsonObject part, CancellationToken ct)
    {
        part["type"] = "admin";
        part["admin_id"] = call.Inputs.Require("admin_id");
        return SendAsync(call, HttpMethod.Post, $"conversations/{Id(call, "conversation_id")}/{kind}", part, ct);
    }

    private static async Task<ConnectorOutcome> SendAsync(ConnectorCall call, HttpMethod method, string path, JsonObject? body, CancellationToken ct) =>
        new((await call.Session.SendAsync(method, path, null, body, retryAll: method == HttpMethod.Get, ct).ConfigureAwait(false))?.DeepClone(), 1);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["errors"]?[0]?["message"]);
        return reply.Status switch
        {
            401 => "Intercom refused the token. Copy it again from Intercom: Settings, Integrations, Developer Hub, your app, Authentication.",
            403 => $"Intercom does not allow this to this token{(said is null ? "" : $": {said}")}. Check the app's permissions in the Developer Hub.",
            404 => "Intercom cannot find this contact or conversation. Check its ID.",
            409 => $"Intercom: {said ?? "a contact with this email address or ID exists already"}.",
            _ => said is null ? ConnectorJson.StatusMessage("Intercom", reply) : $"Intercom: {said}",
        };
    }
}

/// <summary>Intercom's API, shared by its step and its agent tool.</summary>
public sealed class IntercomService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(IntercomOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
