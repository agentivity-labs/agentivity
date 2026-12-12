using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Lucca's API v3 (read 2026-11-19), on the account's own address (acme.ilucca.net), with an API key whose role says what it may
/// read: people, departments, legal entities, absences and leave requests (Lucca Absences). Read only. Lucca's newer API, which has
/// webhooks, does not give absences: no trigger yet.
/// </summary>
public static class LuccaOperations
{
    public const string TemplateId = "lucca";

    private const int PageSize = 1000;
    private const string UserFields = "id,firstName,lastName,mail,jobTitle,department.name,legalEntity.name,manager.name,dtContractStart,dtContractEnd";

    private static readonly ConnectorField From = new("from", "From: 2026-11-01", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField To = new("to", "To: 2026-11-30", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Owners = new("user_ids", "Whose: their Lucca IDs, separated by commas", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Department = new("department_id", "Or a department's people: its ID", Place: ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "lucca",
        DisplayName = "Lucca",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://ilucca.net",
        Site = new ConnectorSite("tenant", ".ilucca.net", "/api/v3"),
        Auth = ConnectorAuth.InHeader("Authorization", "lucca application="),
        ConnectionTest = new ConnectorSessionTest("legalentities?fields=id,name&paging=0,1", answer => $"Connected to Lucca: {ConnectorJson.Text(answer?["data"]?["items"]?[0]?["name"]) ?? "this account"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "user",
                "Person",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the people working now (or those who left too): their name, email address, job, department, entity, manager and contract dates.",
                        Fields = [new ConnectorField("with_former", "With those who left", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None), Department],
                        Pagination = new ConnectorPagination("data.items", string.Empty, string.Empty, string.Empty, PageSize),
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["fields"] = UserFields };
                            if (call.Inputs.Flag("with_former") == true)
                                query["formerEmployees"] = "true";
                            if (call.Inputs.Text("department_id") is { } department)
                                query["departmentId"] = department;
                            return PagesAsync(call, "users", query, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a person: their name, email address, job, department, entity, manager and contract dates.", Fields = [new ConnectorField("user_id", "The person: their Lucca ID", Place: ConnectorFieldPlace.None) { Required = true }], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"users/{Uri.EscapeDataString(call.Inputs.Require("user_id"))}", new Dictionary<string, string> { ["fields"] = UserFields }, null, retryAll: true, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1) },
                ]
            ),
            new ConnectorResource(
                "leave",
                "Absence",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the half-days of absence between two days, of some people or of a department: who, when, morning or afternoon, which account (paid leave, RTT…), confirmed or not.",
                        Fields = [From, To, Owners, Department],
                        Pagination = new ConnectorPagination("data.items", string.Empty, string.Empty, string.Empty, PageSize),
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["date"] = $"between,{call.Inputs.Require("from")},{call.Inputs.Require("to")}", ["fields"] = "id,date,isAM,value,leaveAccount.name,leavePeriod.ownerId,leavePeriod.owner.name,leavePeriod.isConfirmed,comment" };
                            if (call.Inputs.Text("user_ids") is { } owners)
                                query["leavePeriod.ownerId"] = owners.Replace(" ", "", StringComparison.Ordinal);
                            else if (call.Inputs.Text("department_id") is { } department)
                                query["leavePeriod.owner.departmentId"] = department;
                            else
                                throw new ConnectorException("Lucca lists absences of some people or of a department: give their IDs, or the department's.");
                            return PagesAsync(call, "leaves", query, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "requests",
                        Label = "List requests",
                        Description = "Lists the leave requests: who asked, for when, which account, and their status (pending, approved, denied, cancelled).",
                        Fields = [new ConnectorField("status", "Only those", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("0", "Pending"), ("2", "Approved"), ("3", "Denied"), ("4", "Cancelled")] }, Owners],
                        Pagination = new ConnectorPagination("data.items", string.Empty, string.Empty, string.Empty, PageSize),
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["fields"] = "id,owner.name,ownerId,startsOn,startsAM,endsOn,endsAM,status,leaveAccount.name,createdAt,comment" };
                            if (call.Inputs.Text("status") is { } status)
                                query["status"] = status;
                            if (call.Inputs.Text("user_ids") is { } owners)
                                query["ownerId"] = owners.Replace(" ", "", StringComparison.Ordinal);
                            return PagesAsync(call, "leaveRequests", query, ct);
                        },
                    },
                ]
            ),
            new ConnectorResource("department", "Department", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the departments: their ID, name, the department above, and its head.", ReadOnly = true, Pagination = new ConnectorPagination("data.items", string.Empty, string.Empty, string.Empty, PageSize), Run = (call, ct) => PagesAsync(call, "departments", new() { ["fields"] = "id,name,parentId,head.name,isActive" }, ct) }]),
            new ConnectorResource("legal_entity", "Legal entity", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the legal entities: their ID, name and country.", ReadOnly = true, Pagination = new ConnectorPagination("data.items", string.Empty, string.Empty, string.Empty, PageSize), Run = (call, ct) => PagesAsync(call, "legalentities", new() { ["fields"] = "id,name,countryId" }, ct) }]),
        ],
    };

    // Lucca's pages: paging=offset,limit, the last one shorter than asked.
    private static async Task<ConnectorOutcome> PagesAsync(ConnectorCall call, string path, Dictionary<string, string> query, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 50_000 : Math.Max(call.Inputs.Limit, 1);
        JsonArray found = [];
        while (true)
        {
            int size = Math.Min(PageSize, wanted - found.Count);
            query["paging"] = $"{found.Count.ToString(CultureInfo.InvariantCulture)},{size.ToString(CultureInfo.InvariantCulture)}";
            JsonArray page = (await call.Session.SendAsync(HttpMethod.Get, path, query, null, retryAll: true, ct).ConfigureAwait(false))?["data"]?["items"] as JsonArray ?? [];
            foreach (JsonNode? item in page)
                found.Add(item?.DeepClone());
            if (page.Count < size || found.Count >= wanted)
                return new ConnectorOutcome(found, found.Count, HasMore: page.Count == size && found.Count >= wanted);
        }
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["Message"]) ?? ConnectorJson.Text(reply.Json?["message"]) ?? ConnectorJson.Text(reply.Json?["title"]);
        return reply.Status switch
        {
            401 => "Lucca refused the API key. Check it in Lucca: Settings, API keys, and the account's address.",
            403 => $"Lucca does not allow this to this key{(said is null ? "" : $": {said}")}. Give its role the access it needs (Directory, Absences).",
            _ => said is null ? ConnectorJson.StatusMessage("Lucca", reply) : $"Lucca: {said}",
        };
    }
}

/// <summary>
/// BambooHR's API v1 (read 2026-11-19), on the company's own address (acme.bamboohr.com), with an API key (HTTP Basic, the key as the
/// user): employees listed, read, added and changed, time off (requests, who is out, a request made), and the applicant tracking's
/// jobs and applications. BambooHR answers XML unless JSON is asked: it always is.
/// </summary>
public static class BambooHrOperations
{
    public const string TemplateId = "bamboohr";
    internal const string EmployeeFields = "firstName,lastName,displayName,workEmail,jobTitle,department,division,location,supervisor,hireDate,status,employeeNumber";

    private static readonly ConnectorField EmployeeId = new("employee_id", "The employee: their BambooHR ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Fields = new("fields", "Their fields, by BambooHR name: {\"firstName\": \"Anna\", \"lastName\": \"Martin\", \"jobTitle\": \"Designer\", \"hireDate\": \"2026-12-01\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "bamboohr",
        DisplayName = "BambooHR",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://bamboohr.com",
        Site = new ConnectorSite("company_domain", ".bamboohr.com", "/api/v1"),
        Auth = ConnectorAuth.BasicToken("x"),
        Headers = new Dictionary<string, string> { ["Accept"] = "application/json" },
        ConnectionTest = new ConnectorSessionTest("company_information", answer => $"Connected to BambooHR: {ConnectorJson.Text(answer?["displayName"]) ?? ConnectorJson.Text(answer?["legalName"]) ?? "this company"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "employee",
                "Employee",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the company's current employees, as its directory shows them: name, job, department, location, email address.", Path = "employees/directory?onlyCurrent=true", ResultPath = "employees" },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an employee: their name, email address, job, department, location, manager, hire date and status.", Fields = [EmployeeId, new ConnectorField("field_names", "The fields to give, by BambooHR name, separated by commas (the main ones when empty)", Place: ConnectorFieldPlace.None)], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"employees/{Id(call)}", new Dictionary<string, string> { ["fields"] = call.Inputs.Text("field_names") ?? EmployeeFields }, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds an employee: their first and last name at least, and the fields given.",
                        Fields = [Fields],
                        Run = async (call, ct) =>
                        {
                            JsonObject employee = call.Inputs.Json("fields") as JsonObject ?? throw new ConnectorException("Give the employee's fields as a JSON object.");
                            if (ConnectorJson.Text(employee["firstName"]) is null || ConnectorJson.Text(employee["lastName"]) is null)
                                throw new ConnectorException("BambooHR needs the employee's firstName and lastName.");
                            JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "employees", null, employee, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(made?.DeepClone() ?? new JsonObject { ["created"] = true }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes the fields given of an employee; the others stay as they are. A field BambooHR does not know is passed over.",
                        Fields = [EmployeeId, Fields],
                        Run = async (call, ct) =>
                        {
                            await call.Session.SendAsync(HttpMethod.Post, $"employees/{Id(call)}", null, call.Inputs.Json("fields") as JsonObject ?? throw new ConnectorException("Give the fields as a JSON object."), retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["updated"] = true, ["employee_id"] = call.Inputs.Require("employee_id") }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "time_off",
                "Time off",
                [
                    new ConnectorOperation
                    {
                        Id = "requests",
                        Label = "List requests",
                        Description = "Lists the time off requests between two days: who, when, which kind, how much, and their status (requested, approved, denied…).",
                        Path = "time_off/requests",
                        Fields =
                        [
                            new ConnectorField("start", "From: 2026-11-01", Place: ConnectorFieldPlace.Query) { Required = true },
                            new ConnectorField("end", "To: 2026-11-30", Place: ConnectorFieldPlace.Query) { Required = true },
                            new ConnectorField("status", "Only those, separated by commas: requested, approved, denied, canceled", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("employee_filter", "Only this employee's: their ID", Place: ConnectorFieldPlace.Query) { Target = "employeeId" },
                        ],
                    },
                    new ConnectorOperation { Id = "whos_out", Label = "Who is out", Description = "Lists who is out, and the holidays, between two days (the next 14 days when empty).", Path = "time_off/whos_out", Fields = [new ConnectorField("start", "From: 2026-11-01", Place: ConnectorFieldPlace.Query), new ConnectorField("end", "To: 2026-11-30", Place: ConnectorFieldPlace.Query)] },
                    new ConnectorOperation
                    {
                        Id = "request",
                        Label = "Request time off",
                        Description = "Makes a time off request for an employee, to be approved in BambooHR.",
                        Fields =
                        [
                            EmployeeId,
                            new ConnectorField("start", "From: 2026-11-01", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("end", "To: 2026-11-30", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("time_off_type_id", "Its kind: the time off type's ID in BambooHR", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("note", "A note from the employee", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject request = new() { ["status"] = "requested", ["start"] = call.Inputs.Require("start"), ["end"] = call.Inputs.Require("end"), ["timeOffTypeId"] = call.Inputs.Require("time_off_type_id") };
                            if (call.Inputs.Text("note") is { } note)
                                request["notes"] = new JsonArray(new JsonObject { ["from"] = "employee", ["note"] = note });
                            await call.Session.SendAsync(HttpMethod.Put, $"employees/{Id(call)}/time_off/request", null, request, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["requested"] = true, ["employee_id"] = call.Inputs.Require("employee_id") }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "applicant",
                "Applicant tracking",
                [
                    new ConnectorOperation { Id = "jobs", Label = "List jobs", Description = "Lists the open jobs: their ID, title, department, hiring lead and how many applied.", Path = "applicant_tracking/jobs?statusGroups=Open" },
                    new ConnectorOperation
                    {
                        Id = "applications",
                        Label = "List applications",
                        Description = "Lists the active applications, of a job or all: the applicant's name and email, the job, the date and the status.",
                        Path = "applicant_tracking/applications?applicationStatus=ALL_ACTIVE",
                        Fields = [new ConnectorField("job_id", "Only this job's: its ID", Place: ConnectorFieldPlace.Query) { Target = "jobId" }],
                        ResultPath = "applications",
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("employee_id"));

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["errors"]?["error"]) ?? ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "BambooHR refused the API key. Make one in BambooHR: your name, API Keys; and check the company's domain.",
            403 => $"BambooHR does not allow this to this key{(said is null ? "" : $": {said}")}. The key has its user's access.",
            404 => "BambooHR cannot find this employee or company. Check the ID and the company's domain.",
            _ => said is null ? ConnectorJson.StatusMessage("BambooHR", reply) : $"BambooHR: {said}",
        };
    }
}

/// <summary>
/// Personio's API v2 (read 2026-11-19), with a client ID and secret: Personio gives a token for them that lasts a day. People,
/// absences (listed and requested) and their kinds, and the recruiting's applications. A list pages by a cursor in its next address.
/// </summary>
public static class PersonioOperations
{
    public const string TemplateId = "personio";
    internal const string AbsenceTypes = "absence_types";

    private static readonly ConnectorField PersonId = new("person_id", "The person: their Personio ID", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "personio",
        DisplayName = "Personio",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.personio.de",
        TokenIssuer = new ConnectorTokenIssuer(["client_id", "client_secret"], IssueAsync),
        ConnectionTest = new ConnectorSessionTest("v2/persons?limit=1", _ => "Connected to Personio: the client ID and secret give a token."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = AbsenceTypes, Path = "v2/absence-types", Pagination = new ConnectorPagination("_data", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) }],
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
                        Description = "Lists the people, or finds one by email address: their ID, name, email, status and custom attributes.",
                        Fields = [new ConnectorField("email", "Only this email address", Place: ConnectorFieldPlace.None)],
                        Pagination = new ConnectorPagination("_data", string.Empty, "cursor", "limit", 50),
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Text("email") is { } email)
                                query["email"] = email;
                            return PagesAsync(call, "v2/persons", query, 50, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a person with their custom attributes and employments.", Fields = [PersonId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"v2/persons/{Uri.EscapeDataString(call.Inputs.Require("person_id"))}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                ]
            ),
            new ConnectorResource(
                "absence",
                "Absence",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the absences starting between two days, of a person or all: who, which kind, when, and their status.",
                        Fields = [new ConnectorField("from", "Starting from: 2026-11-01", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("to", "Starting until: 2026-11-30", Place: ConnectorFieldPlace.None) { Required = true }, PersonId with { Required = false, Description = "Only this person's: their ID" }],
                        Pagination = new ConnectorPagination("_data", string.Empty, "cursor", "limit", 100),
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["starts_from.date_time.gte"] = $"{call.Inputs.Require("from")}T00:00:00", ["starts_from.date_time.lte"] = $"{call.Inputs.Require("to")}T23:59:59" };
                            if (call.Inputs.Text("person_id") is { } person)
                                query["person.id"] = person;
                            return PagesAsync(call, "v2/absence-periods", query, 100, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Request",
                        Description = "Makes an absence for a person, to be approved as Personio's rules say.",
                        Fields =
                        [
                            PersonId,
                            new ConnectorField("absence_type_id", "Its kind", Place: ConnectorFieldPlace.None) { Required = true, List = AbsenceTypes },
                            new ConnectorField("starts", "From: 2026-12-22", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("ends", "To: 2026-12-31", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("comment", "A comment", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject absence = new()
                            {
                                ["person"] = new JsonObject { ["id"] = call.Inputs.Require("person_id") },
                                ["absence_type"] = new JsonObject { ["id"] = call.Inputs.Require("absence_type_id") },
                                ["starts_from"] = new JsonObject { ["date_time"] = $"{call.Inputs.Require("starts")}T00:00:00", ["type"] = null },
                                ["ends_at"] = new JsonObject { ["date_time"] = $"{call.Inputs.Require("ends")}T00:00:00", ["type"] = null },
                            };
                            if (call.Inputs.Text("comment") is { } comment)
                                absence["comment"] = comment;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "v2/absence-periods", null, absence, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation { Id = "types", Label = "List kinds", Description = "Lists the kinds of absence (paid leave, sick leave…): their ID and name.", Path = "v2/absence-types", ResultPath = "_data" },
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
                        Description = "Lists the recruiting's applications, or a candidate's by email address: the candidate, the job, the stage and the channel.",
                        Fields = [new ConnectorField("candidate_email", "Only this candidate's", Place: ConnectorFieldPlace.None)],
                        Pagination = new ConnectorPagination("_data", string.Empty, "cursor", "limit", 200),
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Text("candidate_email") is { } email)
                                query["candidate.email"] = email;
                            return PagesAsync(call, "v2/recruiting/applications", query, 200, ct);
                        },
                    },
                ]
            ),
        ],
    };

    // Each page names the next by its address: its cursor is read from it, and asked again here.
    private static async Task<ConnectorOutcome> PagesAsync(ConnectorCall call, string path, Dictionary<string, string> query, int pageSize, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 50_000 : Math.Max(call.Inputs.Limit, 1);
        JsonArray found = [];
        string? cursor = null;
        do
        {
            Dictionary<string, string> page = new(query) { ["limit"] = Math.Min(pageSize, wanted - found.Count).ToString(CultureInfo.InvariantCulture) };
            if (cursor is not null)
                page["cursor"] = cursor;
            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, path, page, null, retryAll: true, ct).ConfigureAwait(false);
            foreach (JsonNode? item in answer?["_data"] as JsonArray ?? [])
                found.Add(item?.DeepClone());
            cursor = ConnectorJson.Text(answer?["_meta"]?["links"]?["next"]?["href"]) is { } next && Uri.TryCreate(new Uri("https://api.personio.de"), next, out Uri? address) ? System.Web.HttpUtility.ParseQueryString(address.Query)["cursor"] : null;
        }
        while (cursor is not null && found.Count < wanted);

        return new ConnectorOutcome(found, found.Count, HasMore: cursor is not null);
    }

    private static async Task<ConnectorIssuedToken> IssueAsync(ConnectorTokenRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue("client_id", out string? clientId) || !request.Fields.TryGetValue("client_secret", out string? secret))
            throw new ConnectorException("The Personio connection needs the API credentials' client ID and secret.");
        using FormUrlEncodedContent form = new([new("grant_type", "client_credentials"), new("client_id", clientId), new("client_secret", secret)]);
        using HttpResponseMessage response = await request.Http.PostAsync(request.BaseUrl.TrimEnd('/') + "/v2/auth/token", form, ct).ConfigureAwait(false);
        JsonNode? answer = ConnectorJson.TryParse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!response.IsSuccessStatusCode || ConnectorJson.Text(answer?["access_token"]) is not { } token)
        {
            string? said = ConnectorJson.Text(answer?["error_description"]) ?? ConnectorJson.Text(answer?["error"]);
            throw new ConnectorException($"Personio did not give a token{(said is null ? "" : $": {said}")}. Check the API credentials' client ID and secret.", (int)response.StatusCode);
        }

        int seconds = answer?["expires_in"] is JsonValue lasts && lasts.TryGetValue(out int s) ? s : 86_400;
        return new ConnectorIssuedToken(token, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["errors"]?[0]?["detail"]) ?? ConnectorJson.Text(reply.Json?["errors"]?[0]?["title"]);
        return reply.Status switch
        {
            401 => "Personio refused the token. Check the API credentials' client ID and secret.",
            403 => $"Personio does not allow this to these API credentials{(said is null ? "" : $": {said}")}. Give them the scope it needs (persons, absences, recruiting, webhooks).",
            _ => said is null ? ConnectorJson.StatusMessage("Personio", reply) : $"Personio: {said}",
        };
    }
}

/// <summary>Lucca's API, shared by its step and its agent tool.</summary>
public sealed class LuccaService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(LuccaOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>BambooHR's API, shared by its step and its agent tool.</summary>
public sealed class BambooHrService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(BambooHrOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Personio's API, shared by its step and its agent tool.</summary>
public sealed class PersonioService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(PersonioOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
