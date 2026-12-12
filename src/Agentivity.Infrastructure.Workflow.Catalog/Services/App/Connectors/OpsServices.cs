using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// PagerDuty's REST API v2 (read 2026-11-20), in the US or in Europe, with an API key, and the email address of the user a change is
/// made as (PagerDuty asks it in From): incidents (listed, read, opened, acknowledged, resolved, noted), who is on call, services and
/// users, and an alert sent to a service's integration (Events API v2), which PagerDuty turns into an incident by its own rules.
/// </summary>
public static class PagerDutyOperations
{
    public const string TemplateId = "pagerduty";
    internal const string Services = "services";

    private static readonly ConnectorPagination Pages = new(string.Empty, string.Empty, "offset", "limit", 100) { Offset = true, MaxItems = 10_000 };
    private static readonly ConnectorField IncidentId = new("incident_id", "The incident: its ID (P…)", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "pagerduty",
        DisplayName = "PagerDuty",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.pagerduty.com",
        Region = new ConnectorRegion("region", [("us", "https://api.pagerduty.com"), ("eu", "https://api.eu.pagerduty.com")]),
        OtherBaseUrls = ["https://events.pagerduty.com/v2", "https://events.eu.pagerduty.com/v2"],
        Auth = ConnectorAuth.InHeader("Authorization", "Token token="),
        Headers = new Dictionary<string, string> { ["Accept"] = "application/vnd.pagerduty+json;version=2" },
        FieldHeaders = new Dictionary<string, string> { ["From"] = "email" },
        SessionFields = ["region"],
        ConnectionTest = new ConnectorSessionTest("users?limit=1", answer => ConnectorJson.Text(answer?["users"]?[0]?["name"]) is { } user ? $"Connected to PagerDuty: users such as {user}." : "Connected to PagerDuty."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = Services, Path = "services?limit=100", Pagination = new ConnectorPagination("services", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) }],
        Resources =
        [
            new ConnectorResource(
                "incident",
                "Incident",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the incidents, those still open unless said: their ID, number, title, status, urgency, service and who is on it.",
                        Fields = [new ConnectorField("statuses", "Only these, separated by commas: triggered, acknowledged, resolved", Place: ConnectorFieldPlace.None) { Placeholder = "triggered,acknowledged" }, new ConnectorField("service_id", "Only this service's", Place: ConnectorFieldPlace.None) { List = Services }],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            string path = "incidents?" + string.Join('&', EmailConnectors.List(call.Inputs.Text("statuses") ?? "triggered,acknowledged").Select(s => $"statuses%5B%5D={Uri.EscapeDataString(ConnectorJson.Text(s) ?? string.Empty)}"));
                            if (call.Inputs.Text("service_id") is { } service)
                                path += $"&service_ids%5B%5D={Uri.EscapeDataString(service)}";
                            return call.Session.PaginateAsync(HttpMethod.Get, path, [], null, Pages with { ItemsPath = "incidents" }, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an incident: its title, status, urgency, service, assignees, escalation policy and address.", Fields = [IncidentId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"incidents/{Id(call)}", null, null, retryAll: true, ct).ConfigureAwait(false))?["incident"]?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Opens an incident on a service: its on-call people are paged by its escalation policy.",
                        Fields =
                        [
                            new ConnectorField("title", "What is wrong", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("service_id", "The service", Place: ConnectorFieldPlace.None) { Required = true, List = Services },
                            new ConnectorField("urgency", "Its urgency", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("high", "High"), ("low", "Low")], DefaultValue = "high" },
                            new ConnectorField("details", "What is known, for the responders", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("incident_key", "A key of your own: an incident with the same key is not opened twice", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject incident = new() { ["type"] = "incident", ["title"] = call.Inputs.Require("title"), ["service"] = new JsonObject { ["id"] = call.Inputs.Require("service_id"), ["type"] = "service_reference" }, ["urgency"] = call.Inputs.Text("urgency") ?? "high" };
                            if (call.Inputs.Text("details") is { } details)
                                incident["body"] = new JsonObject { ["type"] = "incident_body", ["details"] = details };
                            if (call.Inputs.Text("incident_key") is { } key)
                                incident["incident_key"] = key;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "incidents", null, new JsonObject { ["incident"] = incident }, retryAll: false, ct).ConfigureAwait(false))?["incident"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation { Id = "acknowledge", Label = "Acknowledge", Description = "Acknowledges an incident: its escalation stops, as the connection's user.", Fields = [IncidentId], Run = (call, ct) => StatusAsync(call, "acknowledged", ct) },
                    new ConnectorOperation { Id = "resolve", Label = "Resolve", Description = "Resolves an incident, as the connection's user.", Fields = [IncidentId], Run = (call, ct) => StatusAsync(call, "resolved", ct) },
                    new ConnectorOperation { Id = "note", Label = "Add note", Description = "Adds a note to an incident's timeline, as the connection's user.", Fields = [IncidentId, new ConnectorField("note", "The note", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }], Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"incidents/{Id(call)}/notes", null, new JsonObject { ["note"] = new JsonObject { ["content"] = call.Inputs.Require("note") } }, retryAll: false, ct).ConfigureAwait(false))?["note"]?.DeepClone(), 1) },
                ]
            ),
            new ConnectorResource(
                "alert",
                "Alert",
                [
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send",
                        Description = "Sends an alert to a service's Events API v2 integration, by its routing key: PagerDuty opens, groups or resolves incidents by the service's rules.",
                        Fields =
                        [
                            new ConnectorField("routing_key", "The integration's routing key (Integration Key)", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("summary", "What is wrong, in one line", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("source", "Where: a host, a service, a job", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("severity", "How bad", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("critical", "Critical"), ("error", "Error"), ("warning", "Warning"), ("info", "Info")], DefaultValue = "error" },
                            new ConnectorField("event_action", "What it says", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("trigger", "Something is wrong"), ("acknowledge", "Someone is on it"), ("resolve", "It is fixed")], DefaultValue = "trigger" },
                            new ConnectorField("dedup_key", "A key of your own: alerts with the same key are one incident", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject alert = new()
                            {
                                ["routing_key"] = call.Inputs.Require("routing_key"),
                                ["event_action"] = call.Inputs.Text("event_action") ?? "trigger",
                                ["payload"] = new JsonObject { ["summary"] = call.Inputs.Require("summary"), ["source"] = call.Inputs.Require("source"), ["severity"] = call.Inputs.Text("severity") ?? "error" },
                            };
                            if (call.Inputs.Text("dedup_key") is { } dedup)
                                alert["dedup_key"] = dedup;
                            string events = call.Session.FieldOrNull("region") == "eu" ? "https://events.eu.pagerduty.com/v2/enqueue" : "https://events.pagerduty.com/v2/enqueue";
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, events, null, alert, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "oncall",
                "On call",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists who is on call now, or between two times: the person, the schedule, the escalation policy and its level.",
                        Path = "oncalls",
                        Fields = [new ConnectorField("since", "From: 2026-11-20T08:00:00Z (now when empty)", Place: ConnectorFieldPlace.Query), new ConnectorField("until", "To: 2026-11-21T08:00:00Z", Place: ConnectorFieldPlace.Query), new ConnectorField("earliest", "Only the first on call of each policy and level", ConnectorFieldKind.Boolean, ConnectorFieldPlace.Query)],
                        Pagination = new ConnectorPagination("oncalls", string.Empty, "offset", "limit", 100) { Offset = true },
                    },
                ]
            ),
            new ConnectorResource("service", "Service", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the services: their ID, name, status and escalation policy.", Path = "services", Pagination = new ConnectorPagination("services", string.Empty, "offset", "limit", 100) { Offset = true } }]),
            new ConnectorResource("user", "User", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the users: their ID, name, email address and role.", Path = "users", Pagination = new ConnectorPagination("users", string.Empty, "offset", "limit", 100) { Offset = true } }]),
        ],
    };

    private static string Id(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("incident_id"));

    private static async Task<ConnectorOutcome> StatusAsync(ConnectorCall call, string status, CancellationToken ct) =>
        new((await call.Session.SendAsync(HttpMethod.Put, $"incidents/{Id(call)}", null, new JsonObject { ["incident"] = new JsonObject { ["type"] = "incident_reference", ["status"] = status } }, retryAll: false, ct).ConfigureAwait(false))?["incident"]?.DeepClone(), 1);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        JsonNode? error = reply.Json?["error"];
        string? said = error?["errors"] is JsonArray errors && errors.Count > 0 ? string.Join("; ", errors.Select(ConnectorJson.Text)) : ConnectorJson.Text(error?["message"]) ?? ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "PagerDuty refused the API key. Make one in PagerDuty: Integrations, API Access Keys; and check the region.",
            403 => $"PagerDuty does not allow this to this key{(said is null ? "" : $": {said}")}. A read-only key changes nothing.",
            400 when said?.Contains("From", StringComparison.OrdinalIgnoreCase) == true => "PagerDuty needs the email address of the user the change is made as: give it on the connection.",
            404 => "PagerDuty cannot find this incident or service. Check its ID.",
            _ => said is null ? ConnectorJson.StatusMessage("PagerDuty", reply) : $"PagerDuty: {said}",
        };
    }
}

/// <summary>
/// Bitbucket Cloud's API 2.0 (read 2026-11-20), with a repository's, project's or workspace's access token: repositories, pull
/// requests (listed, read, opened, commented) and pipelines (listed, run). A list's next page is a whole address in next.
/// </summary>
public static class BitbucketOperations
{
    public const string TemplateId = "bitbucket";
    private const string Api = "https://api.bitbucket.org/2.0/";

    private static readonly ConnectorField Workspace = new("workspace", "The workspace: its slug, as in bitbucket.org/acme", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Repository = new("repository", "The repository: its slug, as in bitbucket.org/acme/website", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField PullRequestId = new("pull_request_id", "The pull request: its number", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "bitbucket",
        DisplayName = "Bitbucket",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.bitbucket.org/2.0",
        SessionFields = ["workspace"],
        ConnectionTest = new ConnectorSessionTest("repositories?role=member&pagelen=1", answer => $"Connected to Bitbucket: {ConnectorJson.Text(answer?["values"]?[0]?["full_name"]) ?? "this token"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource("repository", "Repository", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a workspace's repositories, the latest changed first: their slug, name, language and main branch.", Fields = [Workspace], Pagination = new ConnectorPagination("values", string.Empty, string.Empty, "pagelen", 100), ReadOnly = true, Run = (call, ct) => PagesAsync(call, $"repositories/{Slug(call, "workspace")}", new() { ["sort"] = "-updated_on" }, ct) }]),
            new ConnectorResource(
                "pull_request",
                "Pull request",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a repository's pull requests, the open ones unless said: their number, title, branches, author and state.",
                        Fields = [Workspace, Repository, new ConnectorField("state", "Which ones", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("OPEN", "Open"), ("MERGED", "Merged"), ("DECLINED", "Declined")], DefaultValue = "OPEN" }],
                        Pagination = new ConnectorPagination("values", string.Empty, string.Empty, "pagelen", 50),
                        ReadOnly = true,
                        Run = (call, ct) => PagesAsync(call, $"{Repo(call)}/pullrequests", new() { ["state"] = call.Inputs.Text("state") ?? "OPEN" }, ct),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a pull request: its title, description, branches, author, reviewers and state.", Fields = [Workspace, Repository, PullRequestId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"{Repo(call)}/pullrequests/{Number(call)}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Opens a pull request from a branch into another (the main branch unless said).",
                        Fields = [Workspace, Repository, new ConnectorField("title", "Its title", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("source_branch", "The branch it brings", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("destination_branch", "The branch it goes into (the main branch when empty)", Place: ConnectorFieldPlace.None), new ConnectorField("description", "Its description, in Markdown", ConnectorFieldKind.LongText, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject pull = new() { ["title"] = call.Inputs.Require("title"), ["source"] = new JsonObject { ["branch"] = new JsonObject { ["name"] = call.Inputs.Require("source_branch") } } };
                            if (call.Inputs.Text("destination_branch") is { } destination)
                                pull["destination"] = new JsonObject { ["branch"] = new JsonObject { ["name"] = destination } };
                            if (call.Inputs.Text("description") is { } description)
                                pull["description"] = description;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"{Repo(call)}/pullrequests", null, pull, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation { Id = "comment", Label = "Comment", Description = "Writes a comment on a pull request.", Fields = [Workspace, Repository, PullRequestId, new ConnectorField("comment", "The comment, in Markdown", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }], Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"{Repo(call)}/pullrequests/{Number(call)}/comments", null, new JsonObject { ["content"] = new JsonObject { ["raw"] = call.Inputs.Require("comment") } }, retryAll: false, ct).ConfigureAwait(false))?.DeepClone() ?? new JsonObject { ["commented"] = true }, 1) },
                ]
            ),
            new ConnectorResource(
                "pipeline",
                "Pipeline",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a repository's pipelines, the latest first: their number, branch, state and result.", Fields = [Workspace, Repository], Pagination = new ConnectorPagination("values", string.Empty, string.Empty, "pagelen", 100), ReadOnly = true, Run = (call, ct) => PagesAsync(call, $"{Repo(call)}/pipelines/", new() { ["sort"] = "-created_on" }, ct) },
                    new ConnectorOperation
                    {
                        Id = "run",
                        Label = "Run",
                        Description = "Runs a repository's pipeline on a branch.",
                        Fields = [Workspace, Repository, new ConnectorField("branch", "The branch: main", Place: ConnectorFieldPlace.None) { Required = true, Placeholder = "main" }],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"{Repo(call)}/pipelines/", null, new JsonObject { ["target"] = new JsonObject { ["type"] = "pipeline_ref_target", ["ref_type"] = "branch", ["ref_name"] = call.Inputs.Require("branch") } }, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1),
                    },
                ]
            ),
        ],
    };

    private static string Slug(ConnectorCall call, string name) => Uri.EscapeDataString((call.Inputs.Text(name) ?? (name == "workspace" ? call.Session.FieldOrNull("workspace") : null) ?? throw new ConnectorException($"Give the {name}.")).Trim('/'));

    internal static string Repo(ConnectorCall call) => $"repositories/{Slug(call, "workspace")}/{Slug(call, "repository")}";

    private static string Number(ConnectorCall call) => (call.Inputs.Number("pull_request_id") ?? throw new ConnectorException("Give the pull request's number.")).ToString(CultureInfo.InvariantCulture);

    // Each page names the next by its whole address, on Bitbucket's own host: it is followed as given.
    private static async Task<ConnectorOutcome> PagesAsync(ConnectorCall call, string path, Dictionary<string, string> query, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        query["pagelen"] = Math.Min(50, wanted).ToString(CultureInfo.InvariantCulture);
        JsonArray found = [];
        string? next = path;
        IReadOnlyDictionary<string, string>? parameters = query;
        while (next is not null && found.Count < wanted)
        {
            JsonNode? page = await call.Session.SendAsync(HttpMethod.Get, next, parameters, null, retryAll: true, ct).ConfigureAwait(false);
            foreach (JsonNode? item in page?["values"] as JsonArray ?? [])
                found.Add(item?.DeepClone());
            next = ConnectorJson.Text(page?["next"]) is { } address && address.StartsWith(Api, StringComparison.Ordinal) ? address[Api.Length..] : null;
            parameters = null;
        }

        while (found.Count > wanted)
            found.RemoveAt(found.Count - 1);
        return new ConnectorOutcome(found, found.Count, HasMore: next is not null);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]?["message"]);
        string? detail = ConnectorJson.Text(reply.Json?["error"]?["detail"]);
        return reply.Status switch
        {
            401 => "Bitbucket refused the token. Make an access token in Bitbucket: the repository's or workspace's settings, Access tokens.",
            403 => $"Bitbucket does not allow this to this token{(said is null ? "" : $": {said}")}. Give it the scope it needs (repository, pullrequest:write, pipeline:write, webhook).",
            404 => "Bitbucket cannot find this workspace, repository or pull request, or the token does not reach it.",
            _ => said is null ? ConnectorJson.StatusMessage("Bitbucket", reply) : $"Bitbucket: {said}{(detail is null ? "" : $" ({detail})")}",
        };
    }
}

/// <summary>PagerDuty's API, shared by its step and its agent tool.</summary>
public sealed class PagerDutyService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(PagerDutyOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Bitbucket's API, shared by its step and its agent tool.</summary>
public sealed class BitbucketService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(BitbucketOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
