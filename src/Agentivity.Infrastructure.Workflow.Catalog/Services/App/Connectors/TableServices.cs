using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Coda's API v1 (read 2026-11-20; Coda now calls itself Superhuman Docs, its API is the same), with an API token: docs, their
/// tables, and their rows (listed, read, added or updated by key columns, changed, deleted), and a row's button pushed. Coda applies
/// a change a few seconds after it answers. It has no webhooks for a change: no trigger.
/// </summary>
public static class CodaOperations
{
    public const string TemplateId = "coda";
    internal const string DocList = "docs";
    internal const string TableList = "tables";

    private static readonly ConnectorField Doc = new("doc", "The doc: its ID", Place: ConnectorFieldPlace.Path) { Required = true, List = DocList };
    private static readonly ConnectorField Table = new("table", "The table: its name or ID", Place: ConnectorFieldPlace.Path) { Required = true, List = TableList };
    private static readonly ConnectorField Row = new("row", "The row: its ID (i-…) or the value of its display column", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Values = new("values", "The values, by column name: {\"Name\": \"Anna\", \"Status\": \"Lead\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorPagination Pages = new("items", "nextPageToken", "pageToken", "limit", 100);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "coda",
        DisplayName = "Coda",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://coda.io/apis/v1",
        ConnectionTest = new ConnectorSessionTest("whoami", answer => $"Connected to Coda as {ConnectorJson.Text(answer?["name"]) ?? ConnectorJson.Text(answer?["loginId"]) ?? "this user"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = DocList, Path = "docs", Pagination = Pages, ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
            new ConnectorList { Id = TableList, Path = "docs/{doc}/tables", DependsOn = "doc", Pagination = Pages, ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
        ],
        Resources =
        [
            new ConnectorResource("doc", "Doc", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the docs the token reaches: their ID, name, owner and address. Filters by words in the name.", Path = "docs", Fields = [new ConnectorField("query", "Only those with these words", Place: ConnectorFieldPlace.Query)], Pagination = Pages }]),
            new ConnectorResource("table", "Table", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a doc's tables and views: their ID, name and number of rows.", Path = "docs/{doc}/tables", Fields = [Doc], Pagination = Pages }]),
            new ConnectorResource(
                "row",
                "Row",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a table's rows, with their values by column name: all of them, or those whose column has a value.",
                        Path = "docs/{doc}/tables/{table}/rows?useColumnNames=true&valueFormat=simpleWithArrays",
                        Fields = [Doc, Table, new ConnectorField("query", "Only the rows whose column has this value: \"Status\":\"Done\"", Place: ConnectorFieldPlace.Query), new ConnectorField("sort_by", "In which order", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Target = "sortBy", Choices = [("createdAt", "Added"), ("updatedAt", "Changed"), ("natural", "As shown in the doc")] }],
                        Pagination = Pages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a row, with its values by column name.", Path = "docs/{doc}/tables/{table}/rows/{row}?useColumnNames=true&valueFormat=simpleWithArrays", Fields = [Doc, Table, Row] },
                    new ConnectorOperation
                    {
                        Id = "upsert",
                        Label = "Add or update",
                        Description = "Adds a row, or updates the rows whose key columns have the same values when key columns are given. Coda applies it a few seconds after.",
                        Fields = [Doc, Table, Values, new ConnectorField("key_columns", "The key columns, by name, separated by commas: Email", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject body = new() { ["rows"] = new JsonArray(new JsonObject { ["cells"] = Cells(call) }) };
                            if (call.Inputs.Text("key_columns") is { } keys)
                                body["keyColumns"] = EmailConnectors.List(keys);
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"{TablePath(call)}/rows", null, body, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes the values given of a row; the other columns keep theirs. Coda applies it a few seconds after.",
                        Fields = [Doc, Table, Row, Values],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Put, $"{TablePath(call)}/rows/{Uri.EscapeDataString(call.Inputs.Require("row"))}", null, new JsonObject { ["row"] = new JsonObject { ["cells"] = Cells(call) } }, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1),
                    },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a row.", Method = HttpMethod.Delete, Path = "docs/{doc}/tables/{table}/rows/{row}", Fields = [Doc, Table, Row] },
                    new ConnectorOperation { Id = "push_button", Label = "Push button", Description = "Pushes the button of a row's button column: what the doc's maker set it to do.", Method = HttpMethod.Post, Path = "docs/{doc}/tables/{table}/rows/{row}/buttons/{column}", Fields = [Doc, Table, Row, new ConnectorField("column", "The button's column: its name or ID", Place: ConnectorFieldPlace.Path) { Required = true }] },
                ]
            ),
        ],
    };

    private static string TablePath(ConnectorCall call) => $"docs/{Uri.EscapeDataString(call.Inputs.Require("doc"))}/tables/{Uri.EscapeDataString(call.Inputs.Require("table"))}";

    private static JsonArray Cells(ConnectorCall call) =>
        call.Inputs.Json("values") is JsonObject values && values.Count > 0
            ? [.. values.Select(v => (JsonNode)new JsonObject { ["column"] = v.Key, ["value"] = v.Value?.DeepClone() })]
            : throw new ConnectorException("Give the values by column name: {\"Name\": \"Anna\"}.");

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "Coda refused the API token. Make one in Coda: Account settings, API settings.",
            403 => $"Coda does not allow this to this token{(said is null ? "" : $": {said}")}. It may be read only, or for another doc.",
            404 => "Coda cannot find this doc, table or row. Check its ID or name.",
            _ => said is null ? ConnectorJson.StatusMessage("Coda", reply) : $"Coda: {said}",
        };
    }
}

/// <summary>
/// SmartSuite's API v1 (read 2026-11-20), with a user's API key and the workspace's ID: solutions, their tables, and their records
/// (listed with a filter, read, added, changed, deleted), each value keyed by its field's slug. Five calls a second. Its webhooks (a
/// service of their own) only say that something changed: the events are then read.
/// </summary>
public static class SmartSuiteOperations
{
    public const string TemplateId = "smartsuite";
    public const string WorkspaceField = "workspace_id";
    public const string Webhooks = "https://webhooks.smartsuite.com/smartsuite.webhooks.engine.Webhooks";
    internal const string SolutionList = "solutions";
    internal const string TableList = "tables";

    private static readonly ConnectorField Table = new("table", "The table: its ID", Place: ConnectorFieldPlace.Path) { Required = true, List = TableList };
    private static readonly ConnectorField Solution = new("solution", "The solution", Place: ConnectorFieldPlace.None) { List = SolutionList };
    private static readonly ConnectorField RecordId = new("record_id", "The record: its ID", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Fields = new("fields", "The values, by field slug: {\"title\": \"Anna\", \"status\": {\"value\": \"ready\"}}", ConnectorFieldKind.Json) { Required = true };
    private static readonly ConnectorPagination Records = new("items", string.Empty, "offset", "limit", 100) { Offset = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "smartsuite",
        DisplayName = "SmartSuite",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://app.smartsuite.com/api/v1",
        OtherBaseUrls = [Webhooks],
        Auth = ConnectorAuth.InHeader("Authorization", "Token "),
        FieldHeaders = new Dictionary<string, string> { ["ACCOUNT-ID"] = WorkspaceField },
        SessionFields = [WorkspaceField],
        ConnectionTest = new ConnectorSessionTest("solutions/?fields=id&fields=name", answer => $"Connected to SmartSuite: {(answer as JsonArray)?.Count ?? 0} solution(s)."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = SolutionList, Path = "solutions/", Pagination = new ConnectorPagination(string.Empty, string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
            new ConnectorList { Id = TableList, Path = "applications/?solution={solution}", DependsOn = "solution", Pagination = new ConnectorPagination(string.Empty, string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
        ],
        Resources =
        [
            new ConnectorResource("solution", "Solution", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the solutions: their ID, name and number of records.", Path = "solutions/" }]),
            new ConnectorResource("table", "Table", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a solution's tables, with their fields: each one's slug, label and type.", Path = "applications/", Fields = [Solution with { Place = ConnectorFieldPlace.Query, Required = true }] }]),
            new ConnectorResource(
                "record",
                "Record",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a table's records: all of them, or those its filter keeps, in the order said.",
                        Fields = [Solution, Table, new ConnectorField("filter", "SmartSuite's filter: {\"operator\": \"and\", \"fields\": [{\"field\": \"status\", \"comparison\": \"is\", \"value\": \"ready\"}]}", ConnectorFieldKind.Json, ConnectorFieldPlace.None), new ConnectorField("sort", "Its order: [{\"field\": \"title\", \"direction\": \"asc\"}]", ConnectorFieldKind.Json, ConnectorFieldPlace.None)],
                        Pagination = Records,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            JsonObject body = new() { ["hydrated"] = true };
                            if (call.Inputs.Json("filter") is { } filter)
                                body["filter"] = filter.DeepClone();
                            if (call.Inputs.Json("sort") is { } sort)
                                body["sort"] = sort.DeepClone();
                            return call.Session.PaginateAsync(HttpMethod.Post, $"applications/{Uri.EscapeDataString(call.Inputs.Require("table"))}/records/list/", [], body, Records, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a record.", Path = "applications/{table}/records/{record_id}/?hydrated=true", Fields = [Solution, Table, RecordId] },
                    new ConnectorOperation { Id = "create", Label = "Create", Description = "Adds a record to a table.", Method = HttpMethod.Post, Fields = [Solution, Table, Fields with { Place = ConnectorFieldPlace.None }], Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"applications/{Uri.EscapeDataString(call.Inputs.Require("table"))}/records/", null, Values(call), retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation { Id = "update", Label = "Update", Description = "Changes the fields given; the other fields keep their value.", Fields = [Solution, Table, RecordId, Fields with { Place = ConnectorFieldPlace.None }], Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Patch, $"applications/{Uri.EscapeDataString(call.Inputs.Require("table"))}/records/{Uri.EscapeDataString(call.Inputs.Require("record_id"))}/", null, Values(call), retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a record: it goes to SmartSuite's trash, from which it can be restored.", Method = HttpMethod.Delete, Path = "applications/{table}/records/{record_id}/", Fields = [Solution, Table, RecordId] },
                ]
            ),
        ],
    };

    private static JsonObject Values(ConnectorCall call) => call.Inputs.Json("fields") is JsonObject fields && fields.Count > 0 ? fields.DeepClone().AsObject() : throw new ConnectorException("Give the values by field slug: {\"title\": \"Anna\"}.");

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["err"]) ?? ConnectorJson.Text(reply.Json?["detail"]) ?? ConnectorJson.Text(reply.Json?["message"])
            ?? (reply.Json is JsonObject fields && fields.Count > 0 ? string.Join("; ", fields.Select(f => $"{f.Key}: {(f.Value is JsonArray list ? string.Join(", ", list.Select(ConnectorJson.Text)) : ConnectorJson.Text(f.Value))}")) : null);
        return reply.Status switch
        {
            401 => "SmartSuite refused the API key. Copy it again from SmartSuite (your profile, API Key) with the workspace's ID.",
            403 => $"SmartSuite does not allow this to this user{(said is null ? "" : $": {said}")}.",
            404 => "SmartSuite cannot find this table or record. Check its ID and the workspace's.",
            429 => "SmartSuite takes five calls a second at most, and waits 30 seconds past them. Try again in a moment.",
            _ => said is null ? ConnectorJson.StatusMessage("SmartSuite", reply) : $"SmartSuite: {said}",
        };
    }
}

/// <summary>
/// Supabase's Data API (PostgREST, read 2026-11-20) on the project's own address, with its API key (apikey header): a secret key (sb_secret_…) reaches every table, a publishable one what row level security allows:
/// a table's rows (listed with PostgREST's filters, read, added or upserted, changed, deleted, each change bounded by its filter) and a
/// database function called. Supabase makes its webhooks in its dashboard or in SQL only: no trigger.
/// </summary>
public static class SupabaseOperations
{
    public const string TemplateId = "supabase";

    private static readonly ConnectorField Table = new("table", "The table or view: its name", Place: ConnectorFieldPlace.None) { Required = true, List = "tables" };
    private static readonly ConnectorField Filter = new("filter", "PostgREST's filter: status=eq.active&age=gte.18", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Rows = new("rows", "The row, by column: {\"name\": \"Anna\"}, or several in an array", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorPagination Pages = new(string.Empty, string.Empty, "offset", "limit", 500) { Offset = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "supabase",
        DisplayName = "Supabase",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://supabase.co/rest/v1",
        // The connection kind the Supabase storage node has used since before this step: its address and its key.
        Site = ConnectorSite.OwnHost("supabase_url", "/rest/v1"),
        TokenField = "api_key",
        Auth = ConnectorAuth.InHeader("apikey"),
        // Its root is the API's description: what tables it serves.
        ConnectionTest = new ConnectorSessionTest(string.Empty, answer => $"Connected to Supabase: {Tables(answer).Count} table(s) and view(s)."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = "tables", Path = string.Empty, Pagination = new ConnectorPagination("definitions", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "name", Label = item => ConnectorJson.Text(item["name"]) }],
        Resources =
        [
            new ConnectorResource("table", "Table", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the tables and views the API serves, with their columns.", ReadOnly = true, Run = async (call, ct) => { JsonArray tables = Tables(await call.Session.SendAsync(HttpMethod.Get, string.Empty, null, null, retryAll: true, ct).ConfigureAwait(false)); return new ConnectorOutcome(tables, tables.Count); } }]),
            new ConnectorResource(
                "row",
                "Row",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a table's rows: all of them, or those its filter keeps, with the columns and order said.",
                        Fields = [Table, Filter, new ConnectorField("select", "The columns: id,name,email (all when empty)", Place: ConnectorFieldPlace.None), new ConnectorField("order", "Their order: created_at.desc", Place: ConnectorFieldPlace.None)],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = Query(call);
                            query["select"] = call.Inputs.Text("select") ?? "*";
                            if (call.Inputs.Text("order") is { } order)
                                query["order"] = order;
                            return call.Session.PaginateAsync(HttpMethod.Get, Path(call), query, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "insert",
                        Label = "Insert",
                        Description = "Adds rows to a table, or updates those whose unique column has the same value when told to upsert.",
                        Fields = [Table, Rows, new ConnectorField("on_conflict", "Upsert on this unique column: email (the primary key when empty and upserting)", Place: ConnectorFieldPlace.None), new ConnectorField("upsert", "Update the row that already has the same key", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonNode rows = call.Inputs.Json("rows") is JsonObject or JsonArray ? call.Inputs.Json("rows")!.DeepClone() : throw new ConnectorException("Give the row by column: {\"name\": \"Anna\"}.");
                            bool upsert = call.Inputs.Flag("upsert") == true || call.Inputs.Text("on_conflict") is not null;
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Text("on_conflict") is { } column)
                                query["on_conflict"] = column;
                            string prefer = upsert ? "return=representation,resolution=merge-duplicates" : "return=representation";
                            return Many(await Send(call, HttpMethod.Post, query, rows, prefer, ct).ConfigureAwait(false));
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes the columns given of the rows its filter keeps; at most as many rows as said (one unless said).",
                        Fields = [Table, Filter with { Required = true }, new ConnectorField("values", "The new values, by column: {\"status\": \"done\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true }, new ConnectorField("max_rows", "At most this many rows", ConnectorFieldKind.Number, ConnectorFieldPlace.None)],
                        Run = async (call, ct) => Many(await Send(call, HttpMethod.Patch, Query(call), call.Inputs.Json("values") as JsonObject ?? throw new ConnectorException("Give the new values by column."), Bounded(call), ct).ConfigureAwait(false)),
                    },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete",
                        Description = "Deletes the rows its filter keeps; at most as many rows as said (one unless said).",
                        Fields = [Table, Filter with { Required = true }, new ConnectorField("max_rows", "At most this many rows", ConnectorFieldKind.Number, ConnectorFieldPlace.None)],
                        Run = async (call, ct) => Many(await Send(call, HttpMethod.Delete, Query(call), null, Bounded(call), ct).ConfigureAwait(false)),
                    },
                ]
            ),
            new ConnectorResource(
                "function",
                "Function",
                [
                    new ConnectorOperation
                    {
                        Id = "call",
                        Label = "Call",
                        Description = "Calls a database function (rpc) with its arguments by name, and gives what it returns.",
                        Fields = [new ConnectorField("function", "The function: its name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("arguments", "Its arguments, by name: {\"user_id\": 42}", ConnectorFieldKind.Json, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, $"rpc/{Uri.EscapeDataString(call.Inputs.Require("function"))}", null, call.Inputs.Json("arguments") as JsonObject ?? [], retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?.DeepClone(), answer is JsonArray list ? list.Count : 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static string Path(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("table"));

    // PostgREST's filters are its own query: status=eq.active&age=gte.18, each kept as written.
    private static Dictionary<string, string> Query(ConnectorCall call)
    {
        Dictionary<string, string> query = [];
        foreach (string part in (call.Inputs.Text("filter") ?? string.Empty).TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
                throw new ConnectorException($"'{part}' is not a filter: write status=eq.active.");
            query[Uri.UnescapeDataString(part[..equals])] = Uri.UnescapeDataString(part[(equals + 1)..]);
        }

        return query;
    }

    // A change stops when it would reach more rows than said: a filter written too wide changes nothing.
    private static string Bounded(ConnectorCall call) => call.Inputs.Text("filter") is null ? throw new ConnectorException("Give a filter: a change without one would reach every row.") : $"return=representation,handling=strict,max-affected={Math.Max(call.Inputs.Number("max_rows") ?? 1, 1).ToString(CultureInfo.InvariantCulture)}";

    private static Task<JsonNode?> Send(ConnectorCall call, HttpMethod method, Dictionary<string, string> query, JsonNode? body, string prefer, CancellationToken ct) =>
        call.Session.SendAsync(method, Path(call), query, body, new Dictionary<string, string> { ["Prefer"] = prefer }, retryAll: false, ct);

    private static ConnectorOutcome Many(JsonNode? answer) => answer is JsonArray rows ? new ConnectorOutcome(rows.DeepClone(), rows.Count) : new ConnectorOutcome(answer?.DeepClone() ?? new JsonArray(), answer is null ? 0 : 1);

    private static JsonArray Tables(JsonNode? description) =>
        [.. (description?["definitions"] as JsonObject ?? []).Select(d => (JsonNode)new JsonObject { ["name"] = d.Key, ["columns"] = new JsonArray([.. (d.Value?["properties"] as JsonObject ?? []).Select(p => (JsonNode?)p.Key)]) })];

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? code = ConnectorJson.Text(reply.Json?["code"]);
        string? said = ConnectorJson.Text(reply.Json?["message"]) is { } message ? ConnectorJson.Text(reply.Json?["hint"]) is { } hint ? $"{message} ({hint})" : message : null;
        return (reply.Status, code) switch
        {
            (_, "PGRST124") => "Supabase changed nothing: the filter reaches more rows than said. Narrow it, or raise max_rows.",
            (401, _) => "Supabase refused the key. Give the project's secret key (Settings, API Keys).",
            (403, _) or (_, "42501") => $"Supabase does not allow this to this key{(said is null ? "" : $": {said}")}. A publishable key is bound by the tables' row level security: give the secret key.",
            (404, _) or (_, "42P01" or "PGRST205") => "Supabase cannot find this table or function. Check its name and that the API serves its schema.",
            _ => said is null ? ConnectorJson.StatusMessage("Supabase", reply) : $"Supabase: {said}",
        };
    }
}

/// <summary>
/// Baserow's REST API (read 2026-11-20), on baserow.io or a Baserow of one's own reachable on the public web, with a database token:
/// the tables it reaches, their fields, and their rows (listed with a search or filters, read, added one or many, changed, deleted),
/// by field name. A database token makes no webhook (Baserow asks a person's sign-in for that): no trigger.
/// </summary>
public static class BaserowOperations
{
    public const string TemplateId = "baserow";

    private static readonly ConnectorField Table = new("table_id", "The table: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.Path) { Required = true, List = "tables" };
    private static readonly ConnectorField RowId = new("row_id", "The row: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Fields = new("fields", "The values, by field name: {\"Name\": \"Anna\", \"Status\": \"Lead\"}", ConnectorFieldKind.Json) { Required = true };
    private static readonly ConnectorPagination Pages = new("results", string.Empty, "page", "size", 200) { PageNumber = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "baserow",
        DisplayName = "Baserow",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.baserow.io/api",
        Site = ConnectorSite.OwnHost("host", "/api", defaultHost: "api.baserow.io"),
        Auth = ConnectorAuth.InHeader("Authorization", "Token "),
        ConnectionTest = new ConnectorSessionTest("database/tables/all-tables/", answer => $"Connected to Baserow: {(answer as JsonArray)?.Count ?? 0} table(s)."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = "tables", Path = "database/tables/all-tables/", Pagination = new ConnectorPagination(string.Empty, string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) }],
        Resources =
        [
            new ConnectorResource("table", "Table", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the tables the token reaches: their ID, name and database.", Path = "database/tables/all-tables/" }]),
            new ConnectorResource("field", "Field", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a table's fields: their ID, name and type.", Path = "database/fields/table/{table_id}/", Fields = [Table] }]),
            new ConnectorResource(
                "row",
                "Row",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a table's rows by field name: all of them, those with these words, or those its filters keep.",
                        Path = "database/rows/table/{table_id}/?user_field_names=true",
                        Fields = [Table, new ConnectorField("search", "Only those with these words", Place: ConnectorFieldPlace.Query), new ConnectorField("filters", "Baserow's filters: {\"filter_type\": \"AND\", \"filters\": [{\"field\": \"Status\", \"type\": \"equal\", \"value\": \"Lead\"}]}", Place: ConnectorFieldPlace.Query), new ConnectorField("order_by", "Their order, by field name: -Created,Name", Place: ConnectorFieldPlace.Query), new ConnectorField("view_id", "A view of the table: its filters and its order apply", Place: ConnectorFieldPlace.Query)],
                        Pagination = Pages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a row by field name.", Path = "database/rows/table/{table_id}/{row_id}/?user_field_names=true", Fields = [Table, RowId] },
                    new ConnectorOperation { Id = "create", Label = "Create", Description = "Adds a row to a table.", Method = HttpMethod.Post, Path = "database/rows/table/{table_id}/?user_field_names=true", Fields = [Table, Fields] },
                    new ConnectorOperation
                    {
                        Id = "create_many",
                        Label = "Create many",
                        Description = "Adds several rows to a table, 200 at most in one call.",
                        Fields = [Table, new ConnectorField("rows", "The rows, each one by field name: [{\"Name\": \"Anna\"}, {\"Name\": \"Ben\"}]", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            JsonArray rows = call.Inputs.Json("rows") as JsonArray is { Count: > 0 and <= 200 } given ? given : throw new ConnectorException("Give the rows as an array, 200 at most.");
                            JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, $"database/rows/table/{call.Inputs.Number("table_id")}/batch/", new Dictionary<string, string> { ["user_field_names"] = "true" }, new JsonObject { ["items"] = rows.DeepClone() }, retryAll: false, ct).ConfigureAwait(false);
                            JsonArray items = made?["items"] as JsonArray ?? [];
                            return new ConnectorOutcome(items.DeepClone(), items.Count);
                        },
                    },
                    new ConnectorOperation { Id = "update", Label = "Update", Description = "Changes the fields given; the other fields keep their value.", Method = HttpMethod.Patch, Path = "database/rows/table/{table_id}/{row_id}/?user_field_names=true", Fields = [Table, RowId, Fields] },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a row: it can be restored from Baserow's trash.", Method = HttpMethod.Delete, Path = "database/rows/table/{table_id}/{row_id}/", Fields = [Table, RowId] },
                ]
            ),
        ],
    };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? code = ConnectorJson.Text(reply.Json?["error"]);
        string? said = reply.Json?["detail"] switch
        {
            JsonObject fields => string.Join("; ", fields.Select(f => $"{f.Key}: {(f.Value is JsonArray list ? string.Join(", ", list.Select(e => ConnectorJson.Text(e?["error"]) ?? ConnectorJson.Text(e))) : ConnectorJson.Text(f.Value))}")),
            JsonNode detail => ConnectorJson.Text(detail),
            null => null,
        };
        return (reply.Status, code) switch
        {
            (401, _) => "Baserow refused the database token. Make one in Baserow: the workspace's Settings, Database tokens.",
            (_, "ERROR_NO_PERMISSION_TO_TABLE" or "ERROR_PERMISSION_DENIED") => "Baserow does not allow this to this token: give it this table, and the permission (create, read, update, delete) in its settings.",
            (404, _) or (_, "ERROR_TABLE_DOES_NOT_EXIST" or "ERROR_ROW_DOES_NOT_EXIST") => "Baserow cannot find this table or row. Check its ID.",
            _ => said is null ? ConnectorJson.StatusMessage("Baserow", reply) : $"Baserow: {said}",
        };
    }
}

/// <summary>
/// NocoDB's APIs (read 2026-11-20), on app.nocodb.com or a NocoDB of one's own reachable on the public web, with an API token
/// (xc-token): bases and tables (v2), and records (v3: listed with a filter, read, added, updated by merge fields, changed, deleted).
/// Its webhooks are made by API, with a header of ours that proves their calls.
/// </summary>
public static class NocoDbOperations
{
    public const string TemplateId = "nocodb";
    internal const string BaseList = "bases";
    internal const string TableList = "tables";

    private static readonly ConnectorField Base = new("base", "The base: its ID (p…)", Place: ConnectorFieldPlace.Path) { Required = true, List = BaseList };
    private static readonly ConnectorField Table = new("table", "The table: its ID (m…)", Place: ConnectorFieldPlace.Path) { Required = true, List = TableList };
    private static readonly ConnectorField RecordId = new("record_id", "The record: its ID", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Fields = new("fields", "The values, by field name: {\"Name\": \"Anna\", \"Status\": \"Lead\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorPagination Pages = new("records", string.Empty, "page", "pageSize", 100) { PageNumber = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "nocodb",
        DisplayName = "NocoDB",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://app.nocodb.com/api",
        Site = ConnectorSite.OwnHost("host", "/api", defaultHost: "app.nocodb.com"),
        Auth = ConnectorAuth.InHeader("xc-token"),
        ConnectionTest = new ConnectorSessionTest("v2/meta/bases/", answer => $"Connected to NocoDB: {(answer?["list"] as JsonArray)?.Count ?? 0} base(s)."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = BaseList, Path = "v2/meta/bases/", Pagination = new ConnectorPagination("list", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["title"]) },
            new ConnectorList { Id = TableList, Path = "v2/meta/bases/{base}/tables", DependsOn = "base", Pagination = new ConnectorPagination("list", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["title"]) },
        ],
        Resources =
        [
            new ConnectorResource("base", "Base", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the bases the token reaches: their ID and title.", Path = "v2/meta/bases/", ResultPath = "list" }]),
            new ConnectorResource("table", "Table", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a base's tables: their ID and title.", Path = "v2/meta/bases/{base}/tables", Fields = [Base], ResultPath = "list" }]),
            new ConnectorResource(
                "record",
                "Record",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a table's records: all of them, or those its filter keeps, in the order said.",
                        Path = "v3/data/{base}/{table}/records",
                        Fields = [Base, Table, new ConnectorField("where", "NocoDB's filter: (Status,eq,Lead)~and(Age,gte,18)", Place: ConnectorFieldPlace.Query), new ConnectorField("sort", "Their order: [{\"field\": \"Name\", \"direction\": \"asc\"}]", Place: ConnectorFieldPlace.Query), new ConnectorField("fields_shown", "Only these fields, separated by commas", Place: ConnectorFieldPlace.Query) { Target = "fields" }],
                        Pagination = Pages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a record.", Path = "v3/data/{base}/{table}/records/{record_id}", Fields = [Base, Table, RecordId] },
                    new ConnectorOperation { Id = "create", Label = "Create", Description = "Adds a record to a table.", Fields = [Base, Table, Fields], Run = async (call, ct) => First(await call.Session.SendAsync(HttpMethod.Post, $"{Records(call)}", null, new JsonObject { ["fields"] = Values(call) }, retryAll: false, ct).ConfigureAwait(false)) },
                    new ConnectorOperation
                    {
                        Id = "upsert",
                        Label = "Create or update",
                        Description = "Updates the record whose merge fields have the same values, or adds a new one if none does.",
                        Fields = [Base, Table, new ConnectorField("merge_on", "The fields used to find the record, by name, one to three, separated by commas", Place: ConnectorFieldPlace.None) { Required = true, Placeholder = "Email" }, Fields],
                        Run = async (call, ct) => First(await call.Session.SendAsync(HttpMethod.Post, $"{Records(call)}/upsert", null, new JsonObject { ["fieldsToMergeOn"] = EmailConnectors.List(call.Inputs.Require("merge_on")), ["records"] = new JsonArray(new JsonObject { ["fields"] = Values(call) }) }, retryAll: false, ct).ConfigureAwait(false)),
                    },
                    new ConnectorOperation { Id = "update", Label = "Update", Description = "Changes the fields given; the other fields keep their value.", Fields = [Base, Table, RecordId, Fields], Run = async (call, ct) => First(await call.Session.SendAsync(HttpMethod.Patch, Records(call), null, new JsonArray(new JsonObject { ["id"] = Id(call), ["fields"] = Values(call) }), NoHeaders, retryAll: false, ct).ConfigureAwait(false)) },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a record.", Fields = [Base, Table, RecordId], Run = async (call, ct) => First(await call.Session.SendAsync(HttpMethod.Delete, Records(call), null, new JsonArray(new JsonObject { ["id"] = Id(call) }), NoHeaders, retryAll: false, ct).ConfigureAwait(false)) },
                ]
            ),
        ],
    };

    private static readonly IReadOnlyDictionary<string, string> NoHeaders = new Dictionary<string, string>();

    private static string Records(ConnectorCall call) => $"v3/data/{Uri.EscapeDataString(call.Inputs.Require("base"))}/{Uri.EscapeDataString(call.Inputs.Require("table"))}/records";

    // A record's ID is a number unless the table's key is not.
    private static JsonNode Id(ConnectorCall call) => long.TryParse(call.Inputs.Require("record_id"), NumberStyles.None, CultureInfo.InvariantCulture, out long number) ? number : call.Inputs.Require("record_id");

    private static JsonObject Values(ConnectorCall call) => call.Inputs.Json("fields") is JsonObject fields && fields.Count > 0 ? fields.DeepClone().AsObject() : throw new ConnectorException("Give the values by field name: {\"Name\": \"Anna\"}.");

    private static ConnectorOutcome First(JsonNode? answer) => new((answer?["records"] as JsonArray)?.FirstOrDefault()?.DeepClone() ?? (answer as JsonArray)?.FirstOrDefault()?.DeepClone() ?? answer?.DeepClone(), 1);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]) ?? ConnectorJson.Text(reply.Json?["msg"]) ?? (reply.Json is JsonValue text ? ConnectorJson.Text(text) : null);
        return reply.Status switch
        {
            401 => "NocoDB refused the API token. Make one in NocoDB: Account Settings, Tokens.",
            403 => $"NocoDB does not allow this to this token{(said is null ? "" : $": {said}")}. Give it the scope it needs (records, webhooks) and this base.",
            404 or 422 => $"NocoDB cannot find this base, table or record{(said is null ? "" : $": {said}")}. Check its ID.",
            429 => "NocoDB takes five calls a second at most. Try again in a moment.",
            _ => said is null ? ConnectorJson.StatusMessage("NocoDB", reply) : $"NocoDB: {said}",
        };
    }
}

/// <summary>Supabase's API, shared by its step and its agent tool.</summary>
public sealed class SupabaseService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(SupabaseOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Baserow's API, shared by its step and its agent tool.</summary>
public sealed class BaserowService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(BaserowOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>NocoDB's API, shared by its step and its agent tool.</summary>
public sealed class NocoDbService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(NocoDbOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Coda's API, shared by its step and its agent tool.</summary>
public sealed class CodaService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(CodaOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>SmartSuite's API, shared by its step and its agent tool.</summary>
public sealed class SmartSuiteService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(SmartSuiteOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
