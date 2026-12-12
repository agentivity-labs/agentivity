using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Pipedrive's API (v2, v1 where v2 has no such path; read 2026-11-11), on the company's own domain, the API token sent in the
/// address (never logged): people, organizations, deals, activities and notes.
/// </summary>
public static class PipedriveOperations
{
    public const string TemplateId = "pipedrive";

    private const string Users = "users";
    private const string Stages = "stages";

    private static readonly ConnectorPagination Pages = new("data", "additional_data.next_cursor", "cursor", "limit", 500);
    private static readonly ConnectorPagination SearchPages = new("data.items", "additional_data.next_cursor", "cursor", "limit", 100);

    private static readonly ConnectorField Owner = new("owner", "The user who owns it") { List = Users, Target = "owner_id" };
    private static readonly ConnectorField PersonId = new("person_id", "The person's ID", ConnectorFieldKind.Number);
    private static readonly ConnectorField OrgId = new("org_id", "The organization's ID", ConnectorFieldKind.Number);
    private static readonly ConnectorField DealId = new("deal_id", "The deal's ID", ConnectorFieldKind.Number);
    private static readonly ConnectorField Term = new("search_text", "What to look for, two letters at least", Place: ConnectorFieldPlace.Query) { Required = true, Target = "term" };
    private static readonly ConnectorField Stage = new("stage", "The pipeline stage") { List = Stages, Target = "stage_id" };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "pipedrive",
        DisplayName = "Pipedrive",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://pipedrive.com",
        Site = new ConnectorSite("company_domain", ".pipedrive.com", "/api"),
        Auth = ConnectorAuth.InQuery(new Dictionary<string, string> { ["api_token"] = "token" }),
        ConnectionTest = new ConnectorSessionTest("v1/users/me", answer => $"Connected to Pipedrive as {ConnectorJson.Text(answer?["data"]?["name"]) ?? "this account"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = Users, Path = "v1/users", Pagination = new ConnectorPagination("data", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
            new ConnectorList { Id = Stages, Path = "v2/stages", Pagination = Pages, ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
        ],
        Resources =
        [
            new ConnectorResource(
                "person",
                "Person",
                [
                    new ConnectorOperation { Id = "create", Label = "Create", Description = "Adds a person.", Method = HttpMethod.Post, Path = "v2/persons", Fields = [new ConnectorField("name", "The person's name") { Required = true }, .. PersonFields], ShapeBody = Person },
                    new ConnectorOperation { Id = "update", Label = "Update", Description = "Changes a person. An email address or a phone number given replaces the old one.", Method = HttpMethod.Patch, Path = "v2/persons/{person}", Fields = [PersonPath, new ConnectorField("name", "The person's name"), .. PersonFields], ShapeBody = Person },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a person.", Path = "v2/persons/{person}", Fields = [PersonPath], ResultPath = "data" },
                    new ConnectorOperation { Id = "search", Label = "Search", Description = "Finds people by name, email address or phone number.", Path = "v2/persons/search", Fields = [Term], Pagination = SearchPages },
                ]
            ),
            new ConnectorResource(
                "organization",
                "Organization",
                [
                    new ConnectorOperation { Id = "create", Label = "Create", Description = "Adds an organization.", Method = HttpMethod.Post, Path = "v2/organizations", Fields = [new ConnectorField("organization_name", "The organization's name") { Required = true, Target = "name" }, Owner], ShapeBody = Ids, ResultPath = "data" },
                    new ConnectorOperation { Id = "search", Label = "Search", Description = "Finds organizations by name or address.", Path = "v2/organizations/search", Fields = [Term], Pagination = SearchPages },
                ]
            ),
            new ConnectorResource(
                "deal",
                "Deal",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a deal, for a person or an organization.",
                        Method = HttpMethod.Post,
                        Path = "v2/deals",
                        Fields = [new ConnectorField("title", "The deal's title") { Required = true }, .. DealFields, PersonId, OrgId],
                        ShapeBody = Ids,
                        ResultPath = "data",
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a deal, moves it to another stage, or marks it won or lost.",
                        Method = HttpMethod.Patch,
                        Path = "v2/deals/{deal}",
                        Fields = [DealPath, new ConnectorField("title", "The deal's title"), .. DealFields, new ConnectorField("status", "Its status", ConnectorFieldKind.Choice) { Choices = [("open", "Open"), ("won", "Won"), ("lost", "Lost")] }],
                        ShapeBody = Ids,
                        ResultPath = "data",
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a deal.", Path = "v2/deals/{deal}", Fields = [DealPath], ResultPath = "data" },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the deals, all or those of a stage.",
                        Path = "v2/deals",
                        Fields = [new ConnectorField("in_stage", "Only the deals of this stage", Place: ConnectorFieldPlace.Query) { List = Stages, Target = "stage_id" }],
                        Pagination = Pages,
                    },
                    new ConnectorOperation { Id = "search", Label = "Search", Description = "Finds deals by title.", Path = "v2/deals/search", Fields = [Term], Pagination = SearchPages },
                ]
            ),
            new ConnectorResource(
                "activity",
                "Activity",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds an activity (a call, a meeting, a task…) to a deal or a person.",
                        Method = HttpMethod.Post,
                        Path = "v2/activities",
                        Fields =
                        [
                            new ConnectorField("subject", "What it is") { Required = true },
                            new ConnectorField("type", "Its type, by Pipedrive's key: call, meeting, task, deadline, email, lunch") { DefaultValue = "task" },
                            new ConnectorField("due_date", "The day it is due: 2026-11-14"),
                            new ConnectorField("note", "A note on it", ConnectorFieldKind.LongText),
                            DealId,
                            PersonId with { Place = ConnectorFieldPlace.None },
                            Owner,
                        ],
                        ShapeBody = (call, body) =>
                        {
                            // The person of an activity is its main participant.
                            if (call.Inputs.Number("person_id") is { } person)
                                body["participants"] = new JsonArray(new JsonObject { ["person_id"] = person, ["primary"] = true });
                            return Ids(call, body);
                        },
                        ResultPath = "data",
                    },
                ]
            ),
            new ConnectorResource(
                "note",
                "Note",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a note to a deal, a person or an organization.",
                        Method = HttpMethod.Post,
                        Path = "v1/notes",
                        Fields = [new ConnectorField("content", "The note, as text or HTML", ConnectorFieldKind.LongText) { Required = true }, DealId, PersonId, OrgId],
                        ShapeBody = (_, body) => body["deal_id"] is not null || body["person_id"] is not null || body["org_id"] is not null ? body : throw new ConnectorException("A note goes on a deal, a person or an organization: give one of their IDs."),
                        ResultPath = "data",
                    },
                ]
            ),
        ],
    };

    private static ConnectorField PersonPath => new("person", "The person's ID", Place: ConnectorFieldPlace.Path) { Required = true };

    private static ConnectorField DealPath => new("deal", "The deal's ID", Place: ConnectorFieldPlace.Path) { Required = true };

    private static ConnectorField[] PersonFields =>
    [
        new ConnectorField("email", "The email address", Place: ConnectorFieldPlace.None),
        new ConnectorField("phone", "The phone number", Place: ConnectorFieldPlace.None),
        OrgId,
        Owner,
    ];

    private static ConnectorField[] DealFields =>
    [
        new ConnectorField("value", "The deal's value", ConnectorFieldKind.Number),
        new ConnectorField("currency", "The value's currency: EUR, USD"),
        Stage,
        Owner,
    ];

    private static JsonObject Person(ConnectorCall call, JsonObject body)
    {
        if (call.Inputs.Text("email") is { } email)
            body["emails"] = new JsonArray(new JsonObject { ["value"] = email, ["primary"] = true, ["label"] = "work" });
        if (call.Inputs.Text("phone") is { } phone)
            body["phones"] = new JsonArray(new JsonObject { ["value"] = phone, ["primary"] = true, ["label"] = "work" });
        return Ids(call, body);
    }

    // IDs chosen from a list come as text: Pipedrive wants numbers.
    private static JsonObject Ids(ConnectorCall call, JsonObject body)
    {
        foreach (string name in new[] { "owner_id", "stage_id" })
        {
            if (ConnectorJson.Text(body[name]) is { } id)
                body[name] = long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number) ? number : throw new ConnectorException($"'{id}' is not a Pipedrive ID: an ID is a number.");
        }

        return body;
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        if (reply.Status == 401)
            return "Pipedrive refused the API token. Copy it again from your profile: Personal preferences, API.";
        string? said = ConnectorJson.Text(reply.Json?["error"]);
        string? more = ConnectorJson.Text(reply.Json?["error_info"]);
        return said is null ? null : more is null ? $"Pipedrive: {said}" : $"Pipedrive: {said} ({more})";
    }
}

public sealed class PipedriveService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(PipedriveOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
