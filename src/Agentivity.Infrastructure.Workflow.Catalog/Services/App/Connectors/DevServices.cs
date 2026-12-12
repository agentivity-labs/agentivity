using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// GitLab's REST API v4 (read 2026-11-20), on gitlab.com or a GitLab of one's own on the public web, with a personal, project or
/// group access token: projects, their issues and merge requests (read, made, closed, commented), and pipelines (listed, run). A
/// project is given by its ID or its path (acme/website); an issue or a merge request by its number in the project.
/// </summary>
public static class GitLabOperations
{
    public const string TemplateId = "gitlab";
    internal const string Projects = "projects";

    private static readonly ConnectorPagination Pages = new(string.Empty, string.Empty, "page", "per_page", 100) { PageNumber = true };
    private static readonly ConnectorField Project = new("project", "The project: its ID or its path, acme/website", Place: ConnectorFieldPlace.None) { Required = true, List = Projects };
    private static readonly ConnectorField IssueIid = new("issue_iid", "The issue: its number in the project (#42)", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField MergeRequestIid = new("merge_request_iid", "The merge request: its number in the project (!17)", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Body = new("body", "The comment, in Markdown", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "gitlab",
        DisplayName = "GitLab",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://gitlab.com/api/v4",
        Site = ConnectorSite.OwnHost("host", "/api/v4", defaultHost: "gitlab.com"),
        Auth = ConnectorAuth.InHeader("PRIVATE-TOKEN"),
        ConnectionTest = new ConnectorSessionTest("user", answer => $"Connected to GitLab as {ConnectorJson.Text(answer?["username"]) ?? ConnectorJson.Text(answer?["name"]) ?? "this token"}."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = Projects, Path = "projects?membership=true&simple=true&order_by=last_activity_at&per_page=100", Pagination = new ConnectorPagination(string.Empty, string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "path_with_namespace", Label = item => ConnectorJson.Text(item["name_with_namespace"]) }],
        Resources =
        [
            new ConnectorResource("project", "Project", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the projects the token's person is a member of, the latest active first, or those with these words.", Path = "projects?membership=true&simple=true&order_by=last_activity_at", Fields = [new ConnectorField("search", "Only those with these words", Place: ConnectorFieldPlace.Query)], Pagination = Pages }]),
            new ConnectorResource(
                "issue",
                "Issue",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a project's issues, the open ones unless said: their number, title, labels, assignees and address.",
                        Fields = [Project, new ConnectorField("state", "Which ones", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("opened", "Open"), ("closed", "Closed"), ("all", "All")], DefaultValue = "opened" }, new ConnectorField("labels", "Only those with these labels, separated by commas", Place: ConnectorFieldPlace.None), new ConnectorField("search", "Only those with these words", Place: ConnectorFieldPlace.None)],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["state"] = call.Inputs.Text("state") ?? "opened" };
                            foreach (string name in new[] { "labels", "search" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    query[name] = value;
                            }

                            return call.Session.PaginateAsync(HttpMethod.Get, $"projects/{ProjectOf(call)}/issues", query, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an issue: its title, description, labels, assignees, state and address.", Fields = [Project, IssueIid], ReadOnly = true, Run = (call, ct) => SendAsync(call, HttpMethod.Get, $"projects/{ProjectOf(call)}/issues/{Number(call, "issue_iid")}", null, ct) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Opens an issue in a project.",
                        Fields = [Project, new ConnectorField("title", "Its title", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("description", "Its description, in Markdown", ConnectorFieldKind.LongText, ConnectorFieldPlace.None), new ConnectorField("labels", "Its labels, separated by commas", Place: ConnectorFieldPlace.None)],
                        Run = (call, ct) =>
                        {
                            JsonObject issue = new() { ["title"] = call.Inputs.Require("title") };
                            foreach (string name in new[] { "description", "labels" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    issue[name] = value;
                            }

                            return SendAsync(call, HttpMethod.Post, $"projects/{ProjectOf(call)}/issues", issue, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes an issue, or closes or reopens it. What is left empty stays as it is.",
                        Fields = [Project, IssueIid, new ConnectorField("title", "Its title", Place: ConnectorFieldPlace.None), new ConnectorField("labels", "Its labels, separated by commas: they replace those it has", Place: ConnectorFieldPlace.None), new ConnectorField("state_event", "Close or reopen it", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("close", "Close"), ("reopen", "Reopen")] }],
                        Run = (call, ct) =>
                        {
                            JsonObject issue = [];
                            foreach (string name in new[] { "title", "labels", "state_event" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    issue[name] = value;
                            }

                            return issue.Count > 0 ? SendAsync(call, HttpMethod.Put, $"projects/{ProjectOf(call)}/issues/{Number(call, "issue_iid")}", issue, ct) : throw new ConnectorException("Nothing to change: give a title, labels, or close or reopen it.");
                        },
                    },
                    new ConnectorOperation { Id = "comment", Label = "Comment", Description = "Writes a comment on an issue.", Fields = [Project, IssueIid, Body], Run = (call, ct) => SendAsync(call, HttpMethod.Post, $"projects/{ProjectOf(call)}/issues/{Number(call, "issue_iid")}/notes", new JsonObject { ["body"] = call.Inputs.Require("body") }, ct) },
                ]
            ),
            new ConnectorResource(
                "merge_request",
                "Merge request",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a project's merge requests, the open ones unless said: their number, title, branches, author and address.",
                        Fields = [Project, new ConnectorField("mr_state", "Which ones", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("opened", "Open"), ("merged", "Merged"), ("closed", "Closed"), ("all", "All")], DefaultValue = "opened" }],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) => call.Session.PaginateAsync(HttpMethod.Get, $"projects/{ProjectOf(call)}/merge_requests", new() { ["state"] = call.Inputs.Text("mr_state") ?? "opened" }, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a merge request: its title, description, branches, state, whether it can be merged, and its address.", Fields = [Project, MergeRequestIid], ReadOnly = true, Run = (call, ct) => SendAsync(call, HttpMethod.Get, $"projects/{ProjectOf(call)}/merge_requests/{Number(call, "merge_request_iid")}", null, ct) },
                    new ConnectorOperation { Id = "comment", Label = "Comment", Description = "Writes a comment on a merge request.", Fields = [Project, MergeRequestIid, Body], Run = (call, ct) => SendAsync(call, HttpMethod.Post, $"projects/{ProjectOf(call)}/merge_requests/{Number(call, "merge_request_iid")}/notes", new JsonObject { ["body"] = call.Inputs.Require("body") }, ct) },
                ]
            ),
            new ConnectorResource(
                "pipeline",
                "Pipeline",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a project's pipelines, the latest first: their ID, branch, status (running, success, failed…) and address.",
                        Fields = [Project, new ConnectorField("status", "Only those", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("running", "Running"), ("success", "Succeeded"), ("failed", "Failed"), ("canceled", "Canceled")] }, new ConnectorField("ref", "Only this branch's or tag's", Place: ConnectorFieldPlace.None)],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            foreach (string name in new[] { "status", "ref" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    query[name] = value;
                            }

                            return call.Session.PaginateAsync(HttpMethod.Get, $"projects/{ProjectOf(call)}/pipelines", query, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "run",
                        Label = "Run",
                        Description = "Runs a project's pipeline on a branch or a tag, with variables of its own.",
                        Fields = [Project, new ConnectorField("ref", "The branch or tag: main", Place: ConnectorFieldPlace.None) { Required = true, Placeholder = "main" }, new ConnectorField("variables", "Its variables, by name: {\"DEPLOY_ENV\": \"staging\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None)],
                        Run = (call, ct) =>
                        {
                            JsonObject pipeline = new() { ["ref"] = call.Inputs.Require("ref") };
                            if (call.Inputs.Json("variables") is JsonObject variables)
                                pipeline["variables"] = new JsonArray([.. variables.Select(v => (JsonNode?)new JsonObject { ["key"] = v.Key, ["value"] = ConnectorJson.Text(v.Value) ?? v.Value?.ToJsonString(), ["variable_type"] = "env_var" })]);
                            return SendAsync(call, HttpMethod.Post, $"projects/{ProjectOf(call)}/pipeline", pipeline, ct);
                        },
                    },
                ]
            ),
        ],
    };

    internal static string ProjectOf(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("project").Trim().Trim('/'));

    private static string Number(ConnectorCall call, string name) => (call.Inputs.Number(name) ?? throw new ConnectorException($"Give the {name.Replace('_', ' ')}: a number.")).ToString(CultureInfo.InvariantCulture);

    private static async Task<ConnectorOutcome> SendAsync(ConnectorCall call, HttpMethod method, string path, JsonObject? body, CancellationToken ct) =>
        new((await call.Session.SendAsync(method, path, null, body, retryAll: method == HttpMethod.Get, ct).ConfigureAwait(false))?.DeepClone(), 1);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = reply.Json?["message"] is JsonObject fields ? string.Join("; ", fields.Select(f => $"{f.Key}: {ConnectorJson.Text((f.Value as JsonArray)?[0]) ?? f.Value?.ToJsonString()}")) : ConnectorJson.Text(reply.Json?["message"]) ?? ConnectorJson.Text(reply.Json?["error"]);
        return reply.Status switch
        {
            401 => "GitLab refused the token: it is wrong or expired. Make one in GitLab: your avatar, Preferences, Access tokens (api scope).",
            403 => $"GitLab does not allow this to this token{(said is null ? "" : $": {said}")}. Webhooks need a Maintainer of the project.",
            404 => "GitLab cannot find this project, issue or merge request, or the token's person cannot see it.",
            _ => said is null ? ConnectorJson.StatusMessage("GitLab", reply) : $"GitLab: {said}",
        };
    }
}

/// <summary>
/// Sentry's API (read 2026-11-20), in the organization's region (US or Europe), with an auth token: projects, issues (listed,
/// read, resolved, ignored, assigned) and an issue's latest event, with its stack trace. A list gives its first page, 100 at most.
/// </summary>
public static class SentryOperations
{
    public const string TemplateId = "sentry";
    internal const string OrganizationField = "organization";

    private static readonly ConnectorField IssueId = new("issue_id", "The issue: its ID (the number in its address)", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "sentry",
        DisplayName = "Sentry",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://us.sentry.io/api/0",
        Region = new ConnectorRegion("region", [("us", "https://us.sentry.io/api/0"), ("de", "https://de.sentry.io/api/0")]),
        SessionFields = [OrganizationField],
        ConnectionTest = new ConnectorSessionTest("organizations/", answer => $"Connected to Sentry: {ConnectorJson.Text(answer?[0]?["name"]) ?? "this token"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource("project", "Project", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the organization's projects: their ID, slug, name and platform.", ReadOnly = true, Run = async (call, ct) => Many(await call.Session.SendAsync(HttpMethod.Get, $"organizations/{Org(call.Session)}/projects/", null, null, retryAll: true, ct).ConfigureAwait(false)) }]),
            new ConnectorResource(
                "issue",
                "Issue",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the issues (grouped errors), the unresolved ones unless said, the latest seen first: their ID, title, culprit, count, users and address.",
                        Fields = [new ConnectorField("query", "Sentry's search: is:unresolved (the default), is:unresolved level:error, assigned:me", Place: ConnectorFieldPlace.None), new ConnectorField("project_id", "Only this project's: its ID", Place: ConnectorFieldPlace.None), new ConnectorField("period", "Seen in the last: 24h, 14d", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["query"] = call.Inputs.Text("query") ?? "is:unresolved", ["sort"] = "date", ["limit"] = Math.Min(100, call.Inputs.All ? 100 : Math.Max(call.Inputs.Limit, 1)).ToString(CultureInfo.InvariantCulture) };
                            if (call.Inputs.Text("project_id") is { } project)
                                query["project"] = project;
                            if (call.Inputs.Text("period") is { } period)
                                query["statsPeriod"] = period;
                            return Many(await call.Session.SendAsync(HttpMethod.Get, $"organizations/{Org(call.Session)}/issues/", query, null, retryAll: true, ct).ConfigureAwait(false));
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an issue: its title, culprit, level, status, count, users, first and last seen, and address.", Fields = [IssueId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"organizations/{Org(call.Session)}/issues/{Id(call)}/", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation { Id = "latest_event", Label = "Read latest event", Description = "Reads an issue's latest event: its message, stack trace, tags, context and release, to find the cause.", Fields = [IssueId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"organizations/{Org(call.Session)}/issues/{Id(call)}/events/latest/", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Resolves, ignores or reopens an issue, or assigns it to someone. What is left empty stays as it is.",
                        Fields = [IssueId, new ConnectorField("status", "Its status", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("resolved", "Resolved"), ("resolvedInNextRelease", "Resolved in the next release"), ("ignored", "Ignored"), ("unresolved", "Unresolved")] }, new ConnectorField("assigned_to", "Who handles it: a username, an email address, or team:<id>", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject change = [];
                            if (call.Inputs.Text("status") is { } status)
                                change["status"] = status;
                            if (call.Inputs.Text("assigned_to") is { } who)
                                change["assignedTo"] = who;
                            return change.Count > 0
                                ? new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Put, $"organizations/{Org(call.Session)}/issues/{Id(call)}/", null, change, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1)
                                : throw new ConnectorException("Nothing to change: give a status or someone to assign it to.");
                        },
                    },
                ]
            ),
        ],
    };

    internal static string Org(ConnectorSession session) => Uri.EscapeDataString(session.FieldOrNull(OrganizationField) ?? throw new ConnectorException("Give the Sentry organization's slug on the connection: acme for acme.sentry.io."));

    private static string Id(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("issue_id"));

    private static ConnectorOutcome Many(JsonNode? answer) => answer is JsonArray list ? new ConnectorOutcome(list.DeepClone(), list.Count) : new ConnectorOutcome(answer?.DeepClone(), 1);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["detail"]) ?? ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "Sentry refused the token. Make one in Sentry: Settings, Auth Tokens (or an internal integration's token).",
            403 => $"Sentry does not allow this to this token{(said is null ? "" : $": {said}")}. Give it the scopes it needs (event:read, event:write, project:read, project:write).",
            404 => "Sentry cannot find this issue or organization. Check its ID, the organization's slug and the region (US or Europe).",
            _ => said is null ? ConnectorJson.StatusMessage("Sentry", reply) : $"Sentry: {said}",
        };
    }
}

/// <summary>
/// Vercel's REST API (read 2026-11-20), with an access token, for a team when its ID is given: projects, deployments (listed, read,
/// redeployed, promoted to production, canceled) and a project's environment variables (their names, never their values).
/// </summary>
public static class VercelOperations
{
    public const string TemplateId = "vercel";
    internal const string Projects = "projects";

    private static readonly ConnectorField DeploymentId = new("deployment_id", "The deployment: its ID (dpl_…) or its address", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Project = new("project_id", "The project: its ID or name", Place: ConnectorFieldPlace.None) { List = Projects };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "vercel",
        DisplayName = "Vercel",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.vercel.com",
        FieldQueries = new Dictionary<string, string> { ["teamId"] = "team_id" },
        ConnectionTest = new ConnectorSessionTest("v2/user", answer => $"Connected to Vercel as {ConnectorJson.Text(answer?["user"]?["username"]) ?? ConnectorJson.Text(answer?["user"]?["email"]) ?? "this token"}."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = Projects, Path = "v10/projects?limit=100", Pagination = new ConnectorPagination("projects", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) }],
        Resources =
        [
            new ConnectorResource("project", "Project", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the projects: their ID, name, framework and latest deployments.", Path = "v10/projects", Fields = [new ConnectorField("search", "Only those with these words", Place: ConnectorFieldPlace.Query)], Pagination = new ConnectorPagination("projects", "pagination.next", "from", "limit", 100) }]),
            new ConnectorResource(
                "deployment",
                "Deployment",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the deployments, the latest first, of a project or all: their ID, address, state (building, ready, error…), target and branch.",
                        Path = "v7/deployments",
                        Fields = [Project with { Place = ConnectorFieldPlace.Query, Target = "projectId" }, new ConnectorField("state", "Only those", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Choices = [("READY", "Ready"), ("ERROR", "Error"), ("BUILDING", "Building"), ("CANCELED", "Canceled")] }, new ConnectorField("target", "Only production or preview", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Choices = [("production", "Production"), ("preview", "Preview")] }],
                        Pagination = new ConnectorPagination("deployments", "pagination.next", "until", "limit", 100),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a deployment: its state, address, target, branch, commit and build's errors.", Fields = [DeploymentId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"v13/deployments/{Id(call)}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "redeploy",
                        Label = "Redeploy",
                        Description = "Deploys again what a deployment holds, as a preview or to production.",
                        Fields = [DeploymentId, new ConnectorField("name", "The project's name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("to_production", "To production", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject deployment = new() { ["name"] = call.Inputs.Require("name"), ["deploymentId"] = call.Inputs.Require("deployment_id") };
                            if (call.Inputs.Flag("to_production") == true)
                                deployment["target"] = "production";
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "v13/deployments", new Dictionary<string, string> { ["forceNew"] = "1" }, deployment, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "promote",
                        Label = "Promote to production",
                        Description = "Makes a ready deployment the project's production, without building it again.",
                        Fields = [Project with { Required = true }, DeploymentId],
                        Run = async (call, ct) =>
                        {
                            await call.Session.SendAsync(HttpMethod.Post, $"v10/projects/{Uri.EscapeDataString(call.Inputs.Require("project_id"))}/promote/{Id(call)}", null, [], retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["promoted"] = true, ["deployment_id"] = call.Inputs.Require("deployment_id") }, 1);
                        },
                    },
                    new ConnectorOperation { Id = "cancel", Label = "Cancel", Description = "Stops a deployment that is building.", Fields = [DeploymentId], Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Patch, $"v12/deployments/{Id(call)}/cancel", null, null, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                ]
            ),
            new ConnectorResource(
                "env",
                "Environment variable",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a project's environment variables: their name, the environments they are for, and their kind. Never their values.",
                        Fields = [Project with { Required = true }],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, $"v10/projects/{Uri.EscapeDataString(call.Inputs.Require("project_id"))}/env", null, null, retryAll: true, ct).ConfigureAwait(false);
                            // An agent never needs a secret's value: only what exists, and where.
                            JsonArray names = [.. (answer?["envs"] as JsonArray ?? []).OfType<JsonObject>().Select(e => (JsonNode?)new JsonObject { ["key"] = ConnectorJson.Text(e["key"]), ["target"] = e["target"]?.DeepClone(), ["type"] = ConnectorJson.Text(e["type"]) })];
                            return new ConnectorOutcome(names, names.Count);
                        },
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("deployment_id"));

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]?["message"]);
        string? code = ConnectorJson.Text(reply.Json?["error"]?["code"]);
        return reply.Status switch
        {
            401 or 403 when code is "forbidden" or null => $"Vercel refused the token{(said is null ? "" : $": {said}")}. Make one in Vercel: Account Settings, Tokens, for the team it works on (and give the team's ID).",
            404 => "Vercel cannot find this project or deployment, or the token's team does not have it.",
            _ => said is null ? ConnectorJson.StatusMessage("Vercel", reply) : $"Vercel: {said}",
        };
    }
}

/// <summary>GitLab's API, shared by its step and its agent tool.</summary>
public sealed class GitLabService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GitLabOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Sentry's API, shared by its step and its agent tool.</summary>
public sealed class SentryService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(SentryOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Vercel's API, shared by its step and its agent tool.</summary>
public sealed class VercelService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(VercelOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
