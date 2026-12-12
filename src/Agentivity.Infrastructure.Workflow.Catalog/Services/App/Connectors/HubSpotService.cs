using System.Globalization;
using System.Text.Json.Nodes;

using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>HubSpot's CRM, on its dated paths: the v3 paths lose support in September 2027.</summary>
public static class HubSpotOperations
{
    public const string TemplateId = "hubspot";

    private const string Version = "2026-09";
    private const string Objects = $"crm/objects/{Version}";

    private static readonly ConnectorPagination Pages = new("results", "paging.next.after", "after", "limit", 100);
    private static readonly ConnectorPagination SearchPages = new("results", "paging.next.after", "after", "limit", 200, InBody: true);

    private static readonly ConnectorField RecordId = new("record_id", "The record's ID", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField CustomProperties = new("properties", "Any other properties, by internal name, custom ones included: {\"lifecyclestage\": \"lead\"}", ConnectorFieldKind.Json);
    private static readonly ConnectorField ReadProperties = new("properties_to_read", "Which properties to read, by internal name, separated by commas", Place: ConnectorFieldPlace.Query) { Target = "properties" };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "hubspot",
        DisplayName = "HubSpot",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.hubapi.com",
        ConnectionTest = new ConnectorSessionTest($"{Objects}/contacts?limit=1", _ => "Connected to HubSpot. The key can read contacts."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = "owners",
                Path = $"crm/owners/{Version}",
                Pagination = Pages,
                ValuePath = "id",
                Label = item => string.Join(' ', new[] { ConnectorJson.Text(item["firstName"]), ConnectorJson.Text(item["lastName"]) }.Where(n => !string.IsNullOrEmpty(n))) is { Length: > 0 } name ? name : ConnectorJson.Text(item["email"]),
            },
        ],
        Resources =
        [
            Records(
                "contact",
                "Contact",
                "contacts",
                [
                    Property("email", "The email address", required: true),
                    Property("first_name", "The first name", target: "firstname"),
                    Property("last_name", "The last name", target: "lastname"),
                    Property("phone", "The phone number"),
                    Owner,
                ],
                upsertBy: "email"
            ),
            Records(
                "company",
                "Company",
                "companies",
                [
                    Property("company_name", "The company's name", required: true, target: "name"),
                    Property("domain", "The company's web domain"),
                    Owner,
                ]
            ),
            Records(
                "deal",
                "Deal",
                "deals",
                [
                    Property("deal_name", "The deal's name", required: true, target: "dealname"),
                    Property("amount", "The deal's amount"),
                    Property("deal_stage", "The deal's stage, by internal ID", target: "dealstage"),
                    Owner,
                ]
            ),
            Records(
                "ticket",
                "Ticket",
                "tickets",
                [
                    Property("subject", "The ticket's subject", required: true),
                    Property("ticket_stage", "The ticket's stage, by internal ID", required: true, target: "hs_pipeline_stage"),
                    Property("description", "The ticket's text", target: "content"),
                    Owner,
                ]
            ),
            new ConnectorResource(
                "list",
                "Contact list",
                [
                    new ConnectorOperation
                    {
                        Id = "members",
                        Label = "Read members",
                        Description = "Lists the records in a contact list.",
                        Path = $"crm/lists/{Version}/{{list_id}}/memberships",
                        Fields = [new ConnectorField("list_id", "The list's ID", Place: ConnectorFieldPlace.Path) { Required = true }],
                        Pagination = Pages,
                    },
                ]
            ),
            new ConnectorResource("activity", "Note or task", [Activity("note", "Add a note", "notes", 202, 190, 214, 228), Activity("task", "Add a task", "tasks", 204, 192, 216, 230)]),
        ],
    };

    private static ConnectorField Owner => Property("owner", "The person who owns the record", target: "hubspot_owner_id") with { List = "owners" };

    private static ConnectorField Property(string name, string description, bool required = false, string? target = null) =>
        new(name, description) { Required = required, Target = $"properties.{target ?? name}" };

    private static ConnectorResource Records(string id, string label, string collection, IReadOnlyList<ConnectorField> properties, string? upsertBy = null)
    {
        string path = $"{Objects}/{collection}";
        ConnectorField[] optional = properties.Select(p => p with { Required = false }).ToArray();
        List<ConnectorOperation> operations =
        [
            new()
            {
                Id = "create",
                Label = "Create",
                Description = $"Creates a {label.ToLowerInvariant()}.",
                Method = HttpMethod.Post,
                Path = path,
                Fields = [.. properties, CustomProperties],
                ShapeBody = (_, body) => WithAssociations(body),
            },
            new()
            {
                Id = "update",
                Label = "Update",
                Description = $"Changes the properties of a {label.ToLowerInvariant()}.",
                Method = HttpMethod.Patch,
                Path = $"{path}/{{record_id}}",
                Fields = [RecordId, .. optional, CustomProperties],
            },
            new()
            {
                Id = "get",
                Label = "Read",
                Description = $"Reads a {label.ToLowerInvariant()} by ID.",
                Path = $"{path}/{{record_id}}",
                Fields = [RecordId, ReadProperties],
            },
            new()
            {
                Id = "list",
                Label = "List",
                Description = $"Lists {collection}.",
                Path = path,
                Fields = [ReadProperties],
                Pagination = Pages,
            },
            new()
            {
                Id = "search",
                Label = "Search",
                Description = $"Finds {collection} by words or by filters. HubSpot gives at most 10,000 results.",
                Method = HttpMethod.Post,
                Path = $"{path}/search",
                ReadOnly = true,
                Fields =
                [
                    new ConnectorField("search_text", "The words to look for") { Target = "query" },
                    new ConnectorField("filter_groups", "HubSpot filters: [{\"filters\":[{\"propertyName\":\"email\",\"operator\":\"EQ\",\"value\":\"anna@acme.co\"}]}]", ConnectorFieldKind.Json) { Target = "filterGroups" },
                    ReadProperties with { Place = ConnectorFieldPlace.None },
                ],
                ShapeBody = (call, body) =>
                {
                    if (call.Inputs.Text("properties_to_read") is { } names)
                    {
                        body["properties"] = new JsonArray(names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(n => (JsonNode?)n).ToArray());
                    }

                    return body;
                },
                Pagination = SearchPages,
            },
            new()
            {
                Id = "delete",
                Label = "Delete",
                Description = $"Moves a {label.ToLowerInvariant()} to HubSpot's recycling bin.",
                Method = HttpMethod.Delete,
                Path = $"{path}/{{record_id}}",
                Fields = [RecordId],
            },
        ];

        if (upsertBy is not null)
        {
            operations.Insert(1, new ConnectorOperation
            {
                Id = "upsert",
                Label = "Create or update",
                Description = $"Updates the {label.ToLowerInvariant()} with this {upsertBy}, or creates it.",
                Method = HttpMethod.Post,
                Path = $"{path}/batch/upsert",
                Fields = [.. properties, CustomProperties],
                ShapeBody = (call, body) => new JsonObject
                {
                    ["inputs"] = new JsonArray(new JsonObject { ["id"] = call.Inputs.Require(upsertBy), ["idProperty"] = upsertBy, ["properties"] = body["properties"]?.DeepClone() }),
                },
            });
        }

        return new ConnectorResource(id, label, operations);
    }

    private static JsonObject WithAssociations(JsonObject body)
    {
        body["associations"] ??= new JsonArray();
        return body;
    }

    private static ConnectorOperation Activity(string id, string label, string collection, int toContact, int toCompany, int toDeal, int toTicket) =>
        new()
        {
            Id = id,
            Label = label,
            Description = id == "note" ? "Adds a note to a contact, a company, a deal or a ticket." : "Adds a task to a contact, a company, a deal or a ticket.",
            Method = HttpMethod.Post,
            Path = $"{Objects}/{collection}",
            Fields =
            [
                new ConnectorField("activity_text", "The note, or the task's title", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true },
                new ConnectorField("attach_to", "What it goes on", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Required = true, DefaultValue = "contact", Choices = [("contact", "Contact"), ("company", "Company"), ("deal", "Deal"), ("ticket", "Ticket")] },
                new ConnectorField("attach_to_id", "The ID of that record", Place: ConnectorFieldPlace.None) { Required = true },
            ],
            ShapeBody = (call, _) =>
            {
                int association = call.Inputs.Require("attach_to") switch
                {
                    "contact" => toContact,
                    "company" => toCompany,
                    "deal" => toDeal,
                    "ticket" => toTicket,
                    string other => throw new ConnectorException($"HubSpot cannot attach to '{other}'."),
                };

                JsonObject properties = new() { ["hs_timestamp"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture) };
                properties[id == "note" ? "hs_note_body" : "hs_task_subject"] = call.Inputs.Require("activity_text");
                return new JsonObject
                {
                    ["properties"] = properties,
                    ["associations"] = new JsonArray(new JsonObject
                    {
                        ["to"] = new JsonObject { ["id"] = call.Inputs.Require("attach_to_id") },
                        ["types"] = new JsonArray(new JsonObject { ["associationCategory"] = "HUBSPOT_DEFINED", ["associationTypeId"] = association }),
                    }),
                };
            },
        };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300 || reply.Status == 401)
        {
            return null;
        }

        string? message = ConnectorJson.Text(reply.Json?["message"]);
        return ConnectorJson.Text(reply.Json?["category"]) switch
        {
            "MISSING_SCOPES" => $"This key lacks a permission. {message}",
            "RATE_LIMITS" when ConnectorJson.Text(reply.Json?["policyName"]) == "DAILY" => "This HubSpot account has used its API calls for today.",
            _ => message is null ? null : $"HubSpot: {message}",
        };
    }
}

/// <summary>HubSpot's API, shared by its step and its agent tool.</summary>
public sealed class HubSpotService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(HubSpotOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
