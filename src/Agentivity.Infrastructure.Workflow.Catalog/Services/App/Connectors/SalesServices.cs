using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// folk's API v1 (read 2026-11-19), with a workspace's API key: people and companies listed, read, added and changed, the groups they
/// are sorted in, and notes. A list pages by a cursor, 100 at most a page.
/// </summary>
public static class FolkOperations
{
    public const string TemplateId = "folk";
    internal const string Groups = "groups";

    private static readonly ConnectorPagination Pages = new("data.items", "data.pagination.nextLink", "cursor", "limit", 100);
    private static readonly ConnectorField PersonId = new("person_id", "The person: their ID (per_…)", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Group = new("group_id", "A group", Place: ConnectorFieldPlace.None) { List = Groups };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "folk",
        DisplayName = "folk",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.folk.app/v1",
        ConnectionTest = new ConnectorSessionTest("users/me", answer => $"Connected to folk as {ConnectorJson.Text(answer?["data"]?["fullName"]) ?? ConnectorJson.Text(answer?["data"]?["email"]) ?? "this workspace"}."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = Groups, Path = "groups", Pagination = new ConnectorPagination("data.items", string.Empty, string.Empty, "limit", 100), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) }],
        Resources =
        [
            new ConnectorResource(
                "person",
                "Person",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the people, or finds one by email address: their name, job, emails, phones, companies and groups.",
                        Fields = [new ConnectorField("email", "Only this email address", Place: ConnectorFieldPlace.None)],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Text("email") is { } email)
                                query["filter[emails][eq]"] = email;
                            return PagesAsync(call, "people", query, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a person with their custom fields per group.", Fields = [PersonId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"people/{Uri.EscapeDataString(call.Inputs.Require("person_id"))}", null, null, retryAll: true, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a person, in a group when one is given, with their company by name. folk merges them with a person already there.",
                        Fields =
                        [
                            new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None),
                            new ConnectorField("phone", "Their phone number", Place: ConnectorFieldPlace.None),
                            new ConnectorField("job_title", "Their job", Place: ConnectorFieldPlace.None),
                            new ConnectorField("company", "Their company, by name", Place: ConnectorFieldPlace.None),
                            Group,
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject person = Person(call);
                            if (person.Count == 0)
                                throw new ConnectorException("Give the person's name or email address.");
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "people", null, person, retryAll: false, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a person, or adds them to a group. What is left empty stays as it is.",
                        Fields = [PersonId, new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None), new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None), new ConnectorField("job_title", "Their job", Place: ConnectorFieldPlace.None), Group],
                        Run = async (call, ct) =>
                        {
                            JsonObject person = Person(call);
                            return person.Count > 0
                                ? new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Patch, $"people/{Uri.EscapeDataString(call.Inputs.Require("person_id"))}", null, person, retryAll: false, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1)
                                : throw new ConnectorException("Nothing to change: give a name, a job or a group.");
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "company",
                "Company",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the companies: their name, website, emails and groups.", Pagination = Pages, ReadOnly = true, Run = (call, ct) => PagesAsync(call, "companies", [], ct) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a company, in a group when one is given.",
                        Fields = [new ConnectorField("name", "Its name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("website", "Its website", Place: ConnectorFieldPlace.None), Group],
                        Run = async (call, ct) =>
                        {
                            JsonObject company = new() { ["name"] = call.Inputs.Require("name") };
                            if (call.Inputs.Text("website") is { } site)
                                company["urls"] = new JsonArray(site);
                            if (call.Inputs.Text("group_id") is { } group)
                                company["groups"] = new JsonArray(new JsonObject { ["id"] = group });
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "companies", null, company, retryAll: false, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("group", "Group", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the workspace's groups: their ID and name.", Pagination = Pages, ReadOnly = true, Run = (call, ct) => PagesAsync(call, "groups", [], ct) }]),
            new ConnectorResource(
                "note",
                "Note",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Add",
                        Description = "Adds a note to a person or a company, seen by the workspace unless it is private.",
                        Fields = [new ConnectorField("entity_id", "The person or company: its ID (per_… or com_…)", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("content", "The note, in Markdown", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }, new ConnectorField("private", "Seen by its writer only", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject note = new() { ["entity"] = new JsonObject { ["id"] = call.Inputs.Require("entity_id") }, ["content"] = call.Inputs.Require("content"), ["visibility"] = call.Inputs.Flag("private") == true ? "private" : "public" };
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "notes", null, note, retryAll: false, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static JsonObject Person(ConnectorCall call)
    {
        JsonObject person = [];
        foreach ((string field, string name) in new[] { ("first_name", "firstName"), ("last_name", "lastName"), ("job_title", "jobTitle") })
        {
            if (call.Inputs.Text(field) is { } value)
                person[name] = value;
        }

        if (call.Inputs.Text("email") is { } email)
            person["emails"] = new JsonArray(email);
        if (call.Inputs.Text("phone") is { } phone)
            person["phones"] = new JsonArray(phone);
        if (call.Inputs.Text("company") is { } company)
            person["companies"] = new JsonArray(new JsonObject { ["name"] = company });
        if (call.Inputs.Text("group_id") is { } group)
            person["groups"] = new JsonArray(new JsonObject { ["id"] = group });
        return person;
    }

    // The next page is a whole address: its cursor is read from it, and asked again here.
    private static async Task<ConnectorOutcome> PagesAsync(ConnectorCall call, string path, Dictionary<string, string> query, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        JsonArray found = [];
        string? cursor = null;
        do
        {
            Dictionary<string, string> page = new(query) { ["limit"] = Math.Min(100, wanted - found.Count).ToString(System.Globalization.CultureInfo.InvariantCulture) };
            if (cursor is not null)
                page["cursor"] = cursor;
            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, path, page, null, retryAll: true, ct).ConfigureAwait(false);
            foreach (JsonNode? item in answer?["data"]?["items"] as JsonArray ?? [])
                found.Add(item?.DeepClone());
            cursor = ConnectorJson.Text(answer?["data"]?["pagination"]?["nextLink"]) is { } next && Uri.TryCreate(next, UriKind.Absolute, out Uri? address) ? System.Web.HttpUtility.ParseQueryString(address.Query)["cursor"] : null;
        }
        while (cursor is not null && found.Count < wanted);

        return new ConnectorOutcome(found, found.Count, HasMore: cursor is not null);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]?["message"]);
        return reply.Status switch
        {
            401 => "folk refused the API key. Make one in folk: Settings, API.",
            404 => "folk cannot find this person, company or group. Check its ID.",
            _ => said is null ? ConnectorJson.StatusMessage("folk", reply) : $"folk: {said}",
        };
    }
}

/// <summary>
/// lemlist's API (read 2026-11-19), with an API key (HTTP Basic, the key as the password): campaigns, their leads added, read,
/// paused and resumed, and what happened in them (sent, opened, replied…). lemlist sends the emails and LinkedIn steps of a
/// campaign itself: a lead added to a campaign starts getting them.
/// </summary>
public static class LemlistOperations
{
    public const string TemplateId = "lemlist";
    internal const string Campaigns = "campaigns";

    private static readonly ConnectorField Campaign = new("campaign_id", "The campaign", Place: ConnectorFieldPlace.None) { Required = true, List = Campaigns };
    private static readonly ConnectorField LeadId = new("lead_id", "The lead: their ID (lea_…)", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "lemlist",
        DisplayName = "lemlist",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.lemlist.com/api",
        Auth = ConnectorAuth.BasicAs(string.Empty),
        ConnectionTest = new ConnectorSessionTest("team", answer => $"Connected to lemlist: {ConnectorJson.Text(answer?["name"]) ?? "this team"}."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = Campaigns, Path = "campaigns?version=v2&limit=100&sortBy=createdAt&sortOrder=desc", Pagination = new ConnectorPagination(string.Empty, string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "_id", Label = item => $"{ConnectorJson.Text(item["name"])} ({ConnectorJson.Text(item["status"])})" }],
        Resources =
        [
            new ConnectorResource("campaign", "Campaign", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the campaigns, the newest first: their ID, name and status (running, paused, ended…).", Path = "campaigns?version=v2&sortBy=createdAt&sortOrder=desc", Pagination = new ConnectorPagination(string.Empty, string.Empty, "offset", "limit", 100) { Offset = true } }]),
            new ConnectorResource(
                "lead",
                "Lead",
                [
                    new ConnectorOperation
                    {
                        Id = "add",
                        Label = "Add to campaign",
                        Description = "Adds a person to a campaign: lemlist starts sending them its emails and steps. A person already in another campaign is left there unless told otherwise.",
                        Fields =
                        [
                            Campaign,
                            new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("company_name", "Their company", Place: ConnectorFieldPlace.None),
                            new ConnectorField("icebreaker", "A first line written for them", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("linkedin_url", "Their LinkedIn address", Place: ConnectorFieldPlace.None),
                            new ConnectorField("variables", "Variables of your own, by name: {\"offer\": \"Pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                            new ConnectorField("allow_other_campaigns", "Add them even when they are in another campaign", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject lead = call.Inputs.Json("variables") as JsonObject ?? [];
                            lead["email"] = call.Inputs.Require("email");
                            foreach ((string field, string name) in new[] { ("first_name", "firstName"), ("last_name", "lastName"), ("company_name", "companyName"), ("icebreaker", "icebreaker"), ("linkedin_url", "linkedinUrl") })
                            {
                                if (call.Inputs.Text(field) is { } value)
                                    lead[name] = value;
                            }

                            Dictionary<string, string> query = new() { ["deduplicate"] = call.Inputs.Flag("allow_other_campaigns") == true ? "false" : "true" };
                            try
                            {
                                return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"campaigns/{Uri.EscapeDataString(call.Inputs.Require("campaign_id"))}/leads/", query, lead, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                            }
                            catch (ConnectorException already) when (already.Status is 400 or 409 && already.Message.Contains("ALREADY", StringComparison.OrdinalIgnoreCase))
                            {
                                throw new ConnectorException(already.Message.Contains("OTHER", StringComparison.OrdinalIgnoreCase) ? "This person is in another campaign already: lemlist leaves them there." : "This person is in this campaign already.", already.Status);
                            }
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Find by email", Description = "Finds a person's leads by email address: in which campaigns, their state, whether paused, and their variables.", Fields = [new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None) { Required = true }], ReadOnly = true, Run = async (call, ct) => Many(await call.Session.SendAsync(HttpMethod.Get, "leads", new Dictionary<string, string> { ["email"] = call.Inputs.Require("email"), ["version"] = "v2" }, null, retryAll: true, ct).ConfigureAwait(false)) },
                    new ConnectorOperation { Id = "pause", Label = "Pause", Description = "Stops a lead's steps in a campaign until resumed.", Fields = [LeadId, Campaign with { Required = false, Description = "Only in this campaign" }], Run = (call, ct) => LeadActionAsync(call, "pause", ct) },
                    new ConnectorOperation { Id = "resume", Label = "Resume", Description = "Starts a paused lead's steps again.", Fields = [LeadId, Campaign with { Required = false, Description = "Only in this campaign" }], Run = (call, ct) => LeadActionAsync(call, "start", ct) },
                    new ConnectorOperation
                    {
                        Id = "remove",
                        Label = "Remove from campaign",
                        Description = "Takes a person out of a campaign: they get none of its next steps.",
                        Fields = [Campaign, new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Delete, $"campaigns/{Uri.EscapeDataString(call.Inputs.Require("campaign_id"))}/leads/{Uri.EscapeDataString(call.Inputs.Require("email"))}", null, null, retryAll: false, ct).ConfigureAwait(false))?.DeepClone() ?? new JsonObject { ["removed"] = true }, 1),
                    },
                ]
            ),
            new ConnectorResource(
                "activity",
                "Activity",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists what happened in the campaigns, the latest first: emails sent, opened, clicked, replied, bounced, LinkedIn steps…",
                        Fields = [Campaign with { Required = false, Description = "Only this campaign's" }, new ConnectorField("type", "Only this kind: emailsReplied, emailsOpened, linkedinReplied…", Place: ConnectorFieldPlace.None)],
                        Pagination = new ConnectorPagination(string.Empty, string.Empty, "offset", "limit", 100) { Offset = true },
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["version"] = "v2" };
                            if (call.Inputs.Text("campaign_id") is { } campaign)
                                query["campaignId"] = campaign;
                            if (call.Inputs.Text("type") is { } type)
                                query["type"] = type;
                            return call.Session.PaginateAsync(HttpMethod.Get, "activities", query, null, new ConnectorPagination(string.Empty, string.Empty, "offset", "limit", 100) { Offset = true }, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                ]
            ),
        ],
    };

    private static ConnectorOutcome Many(JsonNode? answer) => answer is JsonArray list ? new ConnectorOutcome(list.DeepClone(), list.Count) : new ConnectorOutcome(answer?.DeepClone(), answer is null ? 0 : 1);

    private static async Task<ConnectorOutcome> LeadActionAsync(ConnectorCall call, string action, CancellationToken ct)
    {
        Dictionary<string, string> query = [];
        if (call.Inputs.Text("campaign_id") is { } campaign)
            query["campaignId"] = campaign;
        return Many(await call.Session.SendAsync(HttpMethod.Post, $"leads/{action}/{Uri.EscapeDataString(call.Inputs.Require("lead_id"))}", query, [], retryAll: false, ct).ConfigureAwait(false));
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]) ?? ConnectorJson.Text(reply.Json?["message"]) ?? (reply.Json is null && reply.Text.Length is > 0 and < 300 ? reply.Text : null);
        return reply.Status switch
        {
            401 => "lemlist refused the API key. Make one in lemlist: Settings, Integrations, API.",
            403 => $"lemlist does not allow this to this key{(said is null ? "" : $": {said}")}. Its user needs the right to edit integrations for the triggers.",
            404 => "lemlist cannot find this campaign or lead.",
            _ => said is null ? ConnectorJson.StatusMessage("lemlist", reply) : $"lemlist: {said}",
        };
    }
}

/// <summary>folk's API, shared by its step and its agent tool.</summary>
public sealed class FolkService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(FolkOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>lemlist's API, shared by its step and its agent tool.</summary>
public sealed class LemlistService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(LemlistOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
