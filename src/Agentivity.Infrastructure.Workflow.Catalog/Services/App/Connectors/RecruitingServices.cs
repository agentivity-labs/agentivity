using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Greenhouse's Harvest API v3 (read 2026-11-19), with Harvest v3 API credentials: Greenhouse gives a token for their client ID and
/// secret, as a user when one is named. Candidates found and added (with their application to a job), notes, applications listed and
/// moved, jobs and users. A list gives its first page, 500 at most: Greenhouse names the next one only in a header. Greenhouse sets
/// webhooks in its own settings only: no trigger.
/// </summary>
public static class GreenhouseOperations
{
    public const string TemplateId = "greenhouse";

    private static readonly ConnectorField CandidateId = new("candidate_id", "The candidate: their Greenhouse ID", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "greenhouse",
        DisplayName = "Greenhouse",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://harvest.greenhouse.io/v3",
        TokenIssuer = new ConnectorTokenIssuer(["client_id", "client_secret", "user_id"], IssueAsync),
        ConnectionTest = new ConnectorSessionTest("users?per_page=1", _ => "Connected to Greenhouse: the Harvest credentials give a token."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "candidate",
                "Candidate",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the candidates, the newest first, or finds one by email address: their name, company, title, emails and tags.",
                        Fields = [new ConnectorField("email", "Only this email address", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = (call, ct) => FirstPageAsync(call, "candidates", call.Inputs.Text("email") is { } email ? new() { ["email"] = email } : [], ct),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a candidate with their applications, emails, phones and tags.", Fields = [CandidateId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, "candidates", new Dictionary<string, string> { ["ids"] = call.Inputs.Require("candidate_id") }, null, retryAll: true, ct).ConfigureAwait(false)) is JsonArray list && list.Count > 0 ? list[0]?.DeepClone() : throw new ConnectorException("Greenhouse has no such candidate.", 404), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a candidate and their application to a job, or as a prospect when no job is given.",
                        Fields =
                        [
                            new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None),
                            new ConnectorField("phone", "Their phone number", Place: ConnectorFieldPlace.None),
                            new ConnectorField("company", "Their current company", Place: ConnectorFieldPlace.None),
                            new ConnectorField("title", "Their current title", Place: ConnectorFieldPlace.None),
                            new ConnectorField("job_id", "The job they apply to: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None),
                            new ConnectorField("tags", "Tags, separated by commas", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject candidate = new() { ["first_name"] = call.Inputs.Require("first_name"), ["last_name"] = call.Inputs.Require("last_name") };
                            foreach (string name in new[] { "company", "title" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    candidate[name] = value;
                            }

                            if (call.Inputs.Text("email") is { } email)
                                candidate["email_addresses"] = new JsonArray(new JsonObject { ["value"] = email, ["type"] = "personal" });
                            if (call.Inputs.Text("phone") is { } phone)
                                candidate["phone_numbers"] = new JsonArray(new JsonObject { ["value"] = phone, ["type"] = "mobile" });
                            if (call.Inputs.Text("tags") is { } tags)
                                candidate["tags"] = EmailConnectors.List(tags);
                            candidate["application"] = call.Inputs.Number("job_id") is { } job ? new JsonObject { ["job_id"] = job } : new JsonObject { ["prospect"] = true };
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "candidates", null, candidate, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "note",
                        Label = "Add note",
                        Description = "Adds a note to a candidate's activity feed, seen by the hiring team unless private.",
                        Fields = [CandidateId, new ConnectorField("body", "The note", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }, new ConnectorField("visibility", "Who sees it", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("public", "The hiring team"), ("private", "Its writer and admins"), ("admin_only", "Admins only")], DefaultValue = "public" }],
                        Run = async (call, ct) =>
                        {
                            JsonObject note = new() { ["note_type"] = "NOTE", ["candidate_id"] = long.TryParse(call.Inputs.Require("candidate_id"), out long id) ? id : throw new ConnectorException("A Greenhouse ID is a number."), ["body"] = call.Inputs.Require("body"), ["visibility"] = call.Inputs.Text("visibility") ?? "public" };
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "notes", null, note, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "application",
                "Application",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the applications, of a job or a candidate: their stage, status (in process, rejected, hired) and when they were made.",
                        Fields = [new ConnectorField("job_id", "Only this job's", ConnectorFieldKind.Number, ConnectorFieldPlace.None), new ConnectorField("candidate_filter", "Only this candidate's: their ID", Place: ConnectorFieldPlace.None), new ConnectorField("status", "Only those", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("in_process", "In process"), ("rejected", "Rejected"), ("hired", "Hired")] }],
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Number("job_id") is { } job)
                                query["job_ids"] = job.ToString(CultureInfo.InvariantCulture);
                            if (call.Inputs.Text("candidate_filter") is { } candidate)
                                query["candidate_ids"] = candidate;
                            if (call.Inputs.Text("status") is { } status)
                                query["status"] = status;
                            return FirstPageAsync(call, "applications", query, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "move",
                        Label = "Move",
                        Description = "Moves an application to its job's next stage, or to the stage given. The stage it is in must be said, as Greenhouse checks it.",
                        Fields = [new ConnectorField("application_id", "The application: its ID", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("from_stage_id", "The stage it is in: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true }, new ConnectorField("to_stage_id", "The stage it goes to (the next one when empty)", ConnectorFieldKind.Number, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject move = new() { ["from_stage_id"] = call.Inputs.Number("from_stage_id") ?? throw new ConnectorException("Give the stage the application is in.") };
                            if (call.Inputs.Number("to_stage_id") is { } to)
                                move["to_stage_id"] = to;
                            await call.Session.SendAsync(HttpMethod.Post, $"applications/{Uri.EscapeDataString(call.Inputs.Require("application_id"))}/move", null, move, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["moved"] = true, ["application_id"] = call.Inputs.Require("application_id") }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("job", "Job", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the jobs: their ID, name, status (open, closed, draft), departments and offices.", Fields = [new ConnectorField("job_status", "Only those", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("open", "Open"), ("closed", "Closed"), ("draft", "Draft")] }], ReadOnly = true, Run = (call, ct) => FirstPageAsync(call, "jobs", call.Inputs.Text("job_status") is { } status ? new() { ["status"] = status } : [], ct) }]),
            new ConnectorResource("user", "User", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the Greenhouse users: their ID, name and email address.", ReadOnly = true, Run = (call, ct) => FirstPageAsync(call, "users", [], ct) }]),
        ],
    };

    private static async Task<ConnectorOutcome> FirstPageAsync(ConnectorCall call, string path, Dictionary<string, string> query, CancellationToken ct)
    {
        query["per_page"] = Math.Min(500, call.Inputs.All ? 500 : Math.Max(call.Inputs.Limit, 1)).ToString(CultureInfo.InvariantCulture);
        JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, path, query, null, retryAll: true, ct).ConfigureAwait(false);
        return answer is JsonArray list ? new ConnectorOutcome(list.DeepClone(), list.Count, HasMore: list.Count >= 500) : new ConnectorOutcome(answer?.DeepClone(), 1);
    }

    private static async Task<ConnectorIssuedToken> IssueAsync(ConnectorTokenRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue("client_id", out string? clientId) || !request.Fields.TryGetValue("client_secret", out string? secret))
            throw new ConnectorException("The Greenhouse connection needs the Harvest v3 credentials' client ID and secret.");
        List<KeyValuePair<string, string>> form = [new("grant_type", "client_credentials")];
        if (request.Fields.TryGetValue("user_id", out string? user))
            form.Add(new("sub", user));
        using HttpRequestMessage ask = new(HttpMethod.Post, "https://auth.greenhouse.io/token") { Content = new FormUrlEncodedContent(form) };
        ask.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        using HttpResponseMessage response = await request.Http.SendAsync(ask, ct).ConfigureAwait(false);
        JsonNode? answer = ConnectorJson.TryParse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!response.IsSuccessStatusCode || ConnectorJson.Text(answer?["access_token"]) is not { } token)
            throw new ConnectorException("Greenhouse did not give a token. Check the Harvest v3 credentials' client ID and secret.", (int)response.StatusCode);
        int seconds = answer?["expires_in"] is JsonValue lasts && lasts.TryGetValue(out int s) ? s : 3_600;
        return new ConnectorIssuedToken(token, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]) ?? ConnectorJson.Text(reply.Json?["errors"]?[0]?["message"]) ?? ConnectorJson.Text(reply.Json?["error"]);
        return reply.Status switch
        {
            401 => "Greenhouse refused the token. Check the Harvest v3 credentials.",
            403 => $"Greenhouse does not allow this to these credentials{(said is null ? "" : $": {said}")}. Give them the scope it needs.",
            422 => $"Greenhouse refused it{(said is null ? "" : $": {said}")}.",
            _ => said is null ? ConnectorJson.StatusMessage("Greenhouse", reply) : $"Greenhouse: {said}",
        };
    }
}

/// <summary>
/// Workable's API v3 (read 2026-11-19), on the account's own address (acme.workable.com), with an access token made in its settings:
/// jobs, their candidates found, added, moved, commented and disqualified, and the account's members (whom a change is written as).
/// A list's next page is a whole address in paging.next.
/// </summary>
public static class WorkableOperations
{
    public const string TemplateId = "workable";
    internal const string Jobs = "jobs";

    private static readonly ConnectorField CandidateId = new("candidate_id", "The candidate: their Workable ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Member = new("member_id", "The member it is done as: their ID, as List members gives it", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "workable",
        DisplayName = "Workable",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://workable.com",
        Site = new ConnectorSite("subdomain", ".workable.com", "/spi/v3"),
        ConnectionTest = new ConnectorSessionTest("accounts", answer => $"Connected to Workable: {ConnectorJson.Text(answer?["accounts"]?[0]?["name"]) ?? "this account"}."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = Jobs, Path = "jobs?state=published&limit=100", Pagination = new ConnectorPagination("jobs", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "shortcode", Label = item => ConnectorJson.Text(item["full_title"]) ?? ConnectorJson.Text(item["title"]) }],
        Resources =
        [
            new ConnectorResource("job", "Job", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the jobs: their shortcode, title, state (published, draft, closed, archived), place and application address.", Fields = [new ConnectorField("state", "Only those", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("published", "Published"), ("draft", "Draft"), ("closed", "Closed"), ("archived", "Archived")] }], Pagination = new ConnectorPagination("jobs", string.Empty, string.Empty, "limit", 100), ReadOnly = true, Run = (call, ct) => PagesAsync(call, "jobs", "jobs", call.Inputs.Text("state") is { } state ? new() { ["state"] = state } : [], ct) }]),
            new ConnectorResource(
                "candidate",
                "Candidate",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the candidates, of a job or a stage, or finds one by email address: their name, email, stage, job and whether disqualified.",
                        Fields = [new ConnectorField("shortcode", "Only this job's", Place: ConnectorFieldPlace.None) { List = Jobs }, new ConnectorField("stage", "Only this stage's, by its slug: applied, interview…", Place: ConnectorFieldPlace.None), new ConnectorField("email", "Only this email address", Place: ConnectorFieldPlace.None)],
                        Pagination = new ConnectorPagination("candidates", string.Empty, string.Empty, "limit", 100),
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            foreach (string name in new[] { "shortcode", "stage", "email" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    query[name] = value;
                            }

                            return PagesAsync(call, "candidates", "candidates", query, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a candidate: their resume's details, answers, stage, tags and job.", Fields = [CandidateId], ReadOnly = true, Run = async (call, ct) => { JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, $"candidates/{Id(call)}", null, null, retryAll: true, ct).ConfigureAwait(false); return new ConnectorOutcome((answer?["candidate"] ?? answer)?.DeepClone(), 1); } },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a candidate to a job, as sourced (no email to them) unless said otherwise, at a stage when one is given.",
                        Fields =
                        [
                            new ConnectorField("shortcode", "The job: its shortcode", Place: ConnectorFieldPlace.None) { Required = true, List = Jobs },
                            new ConnectorField("name", "Their name", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("phone", "Their phone number", Place: ConnectorFieldPlace.None),
                            new ConnectorField("summary", "A summary of their profile", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("stage", "The stage they start in, by its slug", Place: ConnectorFieldPlace.None),
                            new ConnectorField("applied", "As if they applied: Workable thanks them by email", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject candidate = new() { ["name"] = call.Inputs.Require("name"), ["email"] = call.Inputs.Require("email") };
                            foreach (string name in new[] { "phone", "summary" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    candidate[name] = value;
                            }

                            Dictionary<string, string>? query = call.Inputs.Text("stage") is { } stage ? new() { ["stage"] = stage } : null;
                            JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, $"jobs/{Uri.EscapeDataString(call.Inputs.Require("shortcode"))}/candidates", query, new JsonObject { ["sourced"] = call.Inputs.Flag("applied") != true, ["candidate"] = candidate }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome((made?["candidate"] ?? made)?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "move",
                        Label = "Move",
                        Description = "Moves a candidate to another stage of their job, as a member.",
                        Fields = [CandidateId, Member, new ConnectorField("target_stage", "The stage, by its slug: interview, offer…", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            await call.Session.SendAsync(HttpMethod.Post, $"candidates/{Id(call)}/move", null, new JsonObject { ["member_id"] = call.Inputs.Require("member_id"), ["target_stage"] = call.Inputs.Require("target_stage") }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["moved"] = true, ["candidate_id"] = call.Inputs.Require("candidate_id"), ["stage"] = call.Inputs.Require("target_stage") }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "comment",
                        Label = "Comment",
                        Description = "Writes a comment on a candidate, as a member: seen by the hiring team.",
                        Fields = [CandidateId, Member, new ConnectorField("body", "The comment", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"candidates/{Id(call)}/comments", null, new JsonObject { ["member_id"] = call.Inputs.Require("member_id"), ["comment"] = new JsonObject { ["body"] = call.Inputs.Require("body") } }, retryAll: false, ct).ConfigureAwait(false))?.DeepClone() ?? new JsonObject { ["commented"] = true }, 1),
                    },
                    new ConnectorOperation
                    {
                        Id = "disqualify",
                        Label = "Disqualify",
                        Description = "Disqualifies a candidate, as a member, with a note: the hiring team sees it, and the candidate may be told.",
                        Fields = [CandidateId, Member, new ConnectorField("note", "Why, for the hiring team", ConnectorFieldKind.LongText, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject disqualify = new() { ["member_id"] = call.Inputs.Require("member_id") };
                            if (call.Inputs.Text("note") is { } note)
                                disqualify["disqualify_note"] = note;
                            await call.Session.SendAsync(HttpMethod.Post, $"candidates/{Id(call)}/disqualify", null, disqualify, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["disqualified"] = true, ["candidate_id"] = call.Inputs.Require("candidate_id") }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("member", "Member", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the account's members: their ID, name, email address and roles, whom a move or a comment is written as.", Path = "members", ResultPath = "members" }]),
        ],
    };

    private static string Id(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("candidate_id"));

    // Each page names the next by its whole address: its since_id is read from it, and asked again here.
    private static async Task<ConnectorOutcome> PagesAsync(ConnectorCall call, string path, string items, Dictionary<string, string> query, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        JsonArray found = [];
        string? since = null;
        do
        {
            Dictionary<string, string> page = new(query) { ["limit"] = Math.Min(100, wanted - found.Count).ToString(CultureInfo.InvariantCulture) };
            if (since is not null)
                page["since_id"] = since;
            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, path, page, null, retryAll: true, ct).ConfigureAwait(false);
            foreach (JsonNode? item in answer?[items] as JsonArray ?? [])
                found.Add(item?.DeepClone());
            since = ConnectorJson.Text(answer?["paging"]?["next"]) is { } next && Uri.TryCreate(next, UriKind.Absolute, out Uri? address) ? System.Web.HttpUtility.ParseQueryString(address.Query)["since_id"] : null;
        }
        while (since is not null && found.Count < wanted);

        return new ConnectorOutcome(found, found.Count, HasMore: since is not null);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]);
        string? details = reply.Json?["validation_errors"] is JsonObject errors ? string.Join("; ", errors.Select(e => $"{e.Key}: {ConnectorJson.Text(e.Value) ?? e.Value?.ToJsonString()}")) : null;
        return reply.Status switch
        {
            401 => "Workable refused the token. Make one in Workable: Settings, Integrations, Generate new token, with the scopes it needs.",
            404 => "Workable cannot find this job or candidate. Check its shortcode or ID.",
            _ => said is null ? ConnectorJson.StatusMessage("Workable", reply) : $"Workable: {said}{(details is null ? "" : $" ({details})")}",
        };
    }
}

/// <summary>Greenhouse's API, shared by its step and its agent tool.</summary>
public sealed class GreenhouseService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GreenhouseOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Workable's API, shared by its step and its agent tool.</summary>
public sealed class WorkableService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(WorkableOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
