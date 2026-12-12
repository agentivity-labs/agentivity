using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Attio's REST API v2 (read 2026-11-12), with a workspace access token: records of any object (people, companies, deals and your
/// own), notes and tasks on them. Attio wraps a body in data; a record's values are lists
/// of values with their history, simplified here to what each is now.
/// </summary>
public static class AttioOperations
{
    public const string TemplateId = "attio";
    internal const string Objects = "objects";

    private static readonly ConnectorPagination QueryPages = new("data", string.Empty, "offset", "limit", 500) { Offset = true, InBody = true };

    private static readonly ConnectorField ObjectSlug = new("object", "The object: people, companies, deals, or one of yours, by its slug", Place: ConnectorFieldPlace.None) { Required = true, List = Objects, Placeholder = "people" };
    private static readonly ConnectorField RecordId = new("record_id", "The record: its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Values = new("values", "Its values, by attribute slug: {\"name\": \"Acme\", \"domains\": [\"acme.com\"]}. List attributes to know them.", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "attio",
        DisplayName = "Attio",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.attio.com/v2",
        ConnectionTest = new ConnectorSessionTest("self", answer => $"Connected to Attio: {ConnectorJson.Text(answer?["workspace_name"]) ?? "this workspace"}."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = Objects, Path = "objects", Pagination = new ConnectorPagination("data", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "api_slug", Label = item => ConnectorJson.Text(item["plural_noun"]) ?? ConnectorJson.Text(item["api_slug"]) }],
        Resources =
        [
            new ConnectorResource(
                "record",
                "Record",
                [
                    new ConnectorOperation
                    {
                        Id = "query",
                        Label = "Search",
                        Description = "Finds an object's records, with Attio's filter and order. Each record comes with its values as they are now.",
                        Fields =
                        [
                            ObjectSlug,
                            new ConnectorField("filter", "Attio's filter: {\"email_addresses\": \"anna@acme.co\"}, or {\"name\": {\"$contains\": \"Acme\"}}. All records when empty.", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                            new ConnectorField("sorts", "Attio's order: [{\"attribute\": \"name\", \"direction\": \"asc\"}]", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                        ],
                        Pagination = QueryPages,
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            JsonObject body = [];
                            if (call.Inputs.Json("filter") is JsonObject filter)
                                body["filter"] = filter;
                            if (call.Inputs.Json("sorts") is JsonArray sorts)
                                body["sorts"] = sorts;
                            ConnectorOutcome found = await call.Session.PaginateAsync(HttpMethod.Post, $"objects/{Slug(call)}/records/query", [], body, QueryPages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct).ConfigureAwait(false);
                            return found with { Result = new JsonArray([.. (found.Result as JsonArray ?? []).Select(r => (JsonNode?)Plain(r as JsonObject))]) };
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a record, with its values as they are now.", Fields = [ObjectSlug, RecordId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome(Plain(await RecordAsync(call.Session, Slug(call), Uri.EscapeDataString(call.Inputs.Require("record_id")), ct).ConfigureAwait(false)), 1) },
                    new ConnectorOperation { Id = "create", Label = "Create", Description = "Adds a record. Attio refuses one whose unique value (an email address, a domain) another record has: use Create or update then.", Fields = [ObjectSlug, Values], Run = (call, ct) => SendAsync(call, HttpMethod.Post, $"objects/{Slug(call)}/records", ValuesOf(call), ct) },
                    new ConnectorOperation
                    {
                        Id = "upsert",
                        Label = "Create or update",
                        Description = "Updates the record whose value of the matching attribute is the one given (email_addresses for people, domains for companies), or adds it when there is none.",
                        Fields = [ObjectSlug, new ConnectorField("matching_attribute", "The attribute that finds the record: email_addresses, domains, or a unique one of yours", Place: ConnectorFieldPlace.None) { Required = true, Placeholder = "email_addresses" }, Values],
                        Run = (call, ct) => SendAsync(call, HttpMethod.Put, $"objects/{Slug(call)}/records?matching_attribute={Uri.EscapeDataString(call.Inputs.Require("matching_attribute"))}", ValuesOf(call), ct),
                    },
                    new ConnectorOperation { Id = "update", Label = "Update", Description = "Changes the values given of a record; a list of values gets those given added.", Fields = [ObjectSlug, RecordId, Values], Run = (call, ct) => SendAsync(call, HttpMethod.Patch, $"objects/{Slug(call)}/records/{Uri.EscapeDataString(call.Inputs.Require("record_id"))}", ValuesOf(call), ct) },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a record, for good.", Fields = [ObjectSlug, RecordId], Run = (call, ct) => SendAsync(call, HttpMethod.Delete, $"objects/{Slug(call)}/records/{Uri.EscapeDataString(call.Inputs.Require("record_id"))}", null, ct) },
                ]
            ),
            new ConnectorResource(
                "note",
                "Note",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Add",
                        Description = "Adds a note to a record: a call's summary, an email's gist.",
                        Fields = [ObjectSlug, RecordId, new ConnectorField("title", "The note's title", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("content", "The note, in plain text", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = (call, ct) => SendAsync(call, HttpMethod.Post, "notes", new JsonObject
                        {
                            ["parent_object"] = call.Inputs.Require("object"),
                            ["parent_record_id"] = call.Inputs.Require("record_id"),
                            ["title"] = call.Inputs.Require("title"),
                            ["format"] = "plaintext",
                            ["content"] = call.Inputs.Require("content"),
                        }, ct),
                    },
                ]
            ),
            new ConnectorResource(
                "task",
                "Task",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Add",
                        Description = "Adds a task, linked to a record when one is given.",
                        Fields =
                        [
                            new ConnectorField("content", "The task", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("deadline_at", "When it is due: ISO 8601, 2026-11-20T17:00:00Z", Place: ConnectorFieldPlace.None),
                            ObjectSlug with { Required = false },
                            RecordId with { Required = false },
                            new ConnectorField("assignee_email", "Who does it: a workspace member's email address", Place: ConnectorFieldPlace.None),
                        ],
                        Run = (call, ct) =>
                        {
                            JsonObject task = new()
                            {
                                ["content"] = call.Inputs.Require("content"),
                                ["format"] = "plaintext",
                                ["is_completed"] = false,
                                ["deadline_at"] = call.Inputs.Text("deadline_at"),
                                ["linked_records"] = call.Inputs.Text("record_id") is { } record
                                    ? new JsonArray(new JsonObject { ["target_object"] = call.Inputs.Require("object"), ["target_record_id"] = record })
                                    : new JsonArray(),
                                ["assignees"] = call.Inputs.Text("assignee_email") is { } email
                                    ? new JsonArray(new JsonObject { ["workspace_member_email_address"] = email })
                                    : new JsonArray(),
                            };
                            return SendAsync(call, HttpMethod.Post, "tasks", task, ct);
                        },
                    },
                ]
            ),
            new ConnectorResource("attribute", "Attribute", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists an object's attributes: their slug, title and type, which a record's values use.", Fields = [ObjectSlug], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"objects/{Slug(call)}/attributes", null, null, retryAll: true, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1) }]),
        ],
    };

    private static string Slug(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("object"));

    private static JsonObject ValuesOf(ConnectorCall call) =>
        call.Inputs.Json("values") is JsonObject values ? new JsonObject { ["values"] = values } : throw new ConnectorException("values is an object: {\"name\": \"Acme\"}.");

    internal static async Task<JsonObject?> RecordAsync(ConnectorSession session, string objectOrId, string recordId, CancellationToken ct) =>
        (await session.SendAsync(HttpMethod.Get, $"objects/{objectOrId}/records/{recordId}", null, null, retryAll: true, ct).ConfigureAwait(false))?["data"] as JsonObject;

    private static async Task<ConnectorOutcome> SendAsync(ConnectorCall call, HttpMethod method, string path, JsonObject? body, CancellationToken ct)
    {
        JsonNode? answer = await call.Session.SendAsync(method, path, null, body is null ? null : new JsonObject { ["data"] = body }, retryAll: method == HttpMethod.Get, ct).ConfigureAwait(false);
        return new ConnectorOutcome(answer?["data"] is JsonObject record && record["values"] is not null ? Plain(record) : answer?["data"]?.DeepClone(), 1);
    }

    /// <summary>A record as an agent reads it: its ID, its address, and each value as it is now (a list when the attribute holds several).</summary>
    internal static JsonObject? Plain(JsonObject? record)
    {
        if (record is null)
            return null;
        JsonObject values = [];
        foreach ((string slug, JsonNode? history) in record["values"] as JsonObject ?? [])
        {
            JsonNode?[] now = [.. (history as JsonArray ?? []).OfType<JsonObject>().Where(v => v["active_until"] is null).Select(Value)];
            values[slug] = now.Length switch
            {
                0 => null,
                1 => now[0],
                _ => new JsonArray(now),
            };
        }

        return new JsonObject
        {
            ["record_id"] = ConnectorJson.Text(record["id"]?["record_id"]),
            ["object_id"] = ConnectorJson.Text(record["id"]?["object_id"]),
            ["web_url"] = ConnectorJson.Text(record["web_url"]),
            ["created_at"] = ConnectorJson.Text(record["created_at"]),
            ["values"] = values,
        };
    }

    // What a value is, by its type: a name's full name, an email address, a choice's title, a linked record's ID.
    private static JsonNode? Value(JsonObject value) =>
        ConnectorJson.Text(value["attribute_type"]) switch
        {
            "personal-name" => value["full_name"]?.DeepClone(),
            "email-address" => value["email_address"]?.DeepClone(),
            "domain" => value["domain"]?.DeepClone(),
            "phone-number" => (value["phone_number"] ?? value["original_phone_number"])?.DeepClone(),
            "select" => value["option"]?["title"]?.DeepClone(),
            "status" => value["status"]?["title"]?.DeepClone(),
            "currency" => value["currency_value"]?.DeepClone(),
            "record-reference" => value["target_record_id"]?.DeepClone(),
            "actor-reference" => value["referenced_actor_id"]?.DeepClone(),
            "location" => new JsonArray([.. new[] { "line_1", "locality", "region", "postcode", "country_code" }.Select(k => value[k]?.DeepClone()).Where(v => v is not null)]) is { Count: > 0 } parts ? string.Join(", ", parts.Select(p => ConnectorJson.Text(p))) : null,
            _ => value["value"]?.DeepClone(),
        };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "Attio refused the token. Make a new one in Attio: Workspace settings, Developers, Access tokens.",
            403 => $"This Attio token lacks a permission{(said is null ? "" : $": {said}")}. Give it the scope in Attio: Workspace settings, Developers, your token.",
            404 => "Attio cannot find this object or record. Check its slug or ID.",
            _ => said is null ? ConnectorJson.StatusMessage("Attio", reply) : $"Attio: {said}",
        };
    }
}

/// <summary>Attio's API, shared by its step and its agent tool.</summary>
public sealed class AttioService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(AttioOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
