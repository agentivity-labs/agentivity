using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Zoho CRM's API v8 (read 2026-11-19), in the data center of the account (Europe, the US, India…), with a Self Client made in Zoho's
/// API Console: Zoho gives a token for its client ID and secret and the organization's ID, that lasts an hour (or for a renewal token
/// when one is given). Records of any module (leads, contacts, accounts, deals) listed, searched, kept and noted, and leads converted.
/// A record's fields are given by their API name: {"Last_Name": "Martin", "Email": "anna@acme.co"}.
/// </summary>
public static class ZohoCrmOperations
{
    public const string TemplateId = "zoho_crm";
    private const string Scopes = "ZohoCRM.modules.ALL,ZohoCRM.users.READ,ZohoCRM.settings.READ,ZohoCRM.notifications.ALL";

    private static readonly ConnectorField Module = new("module", "The module", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Required = true, Choices = [("Leads", "Leads"), ("Contacts", "Contacts"), ("Accounts", "Accounts"), ("Deals", "Deals")], DefaultValue = "Leads" };
    private static readonly ConnectorField RecordId = new("record_id", "The record: its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Data = new("data", "Its fields, by API name: {\"Last_Name\": \"Martin\", \"Email\": \"anna@acme.co\", \"Company\": \"Acme\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorPagination Pages = new("data", "info.next_page_token", "page_token", "per_page", 200) { HasMorePath = "info.more_records" };

    internal static readonly Dictionary<string, string> Shown = new()
    {
        ["Leads"] = "First_Name,Last_Name,Email,Phone,Company,Lead_Status,Lead_Source,Owner,Created_Time,Modified_Time",
        ["Contacts"] = "First_Name,Last_Name,Email,Phone,Account_Name,Title,Owner,Created_Time,Modified_Time",
        ["Accounts"] = "Account_Name,Website,Phone,Industry,Billing_City,Owner,Created_Time,Modified_Time",
        ["Deals"] = "Deal_Name,Stage,Amount,Closing_Date,Account_Name,Contact_Name,Owner,Created_Time,Modified_Time",
    };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "zoho_crm",
        DisplayName = "Zoho CRM",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://www.zohoapis.eu/crm/v8",
        Region = new ConnectorRegion("data_center", [("eu", "https://www.zohoapis.eu/crm/v8"), ("us", "https://www.zohoapis.com/crm/v8"), ("in", "https://www.zohoapis.in/crm/v8"), ("au", "https://www.zohoapis.com.au/crm/v8"), ("jp", "https://www.zohoapis.jp/crm/v8"), ("ca", "https://www.zohoapis.ca/crm/v8"), ("cn", "https://www.zohoapis.com.cn/crm/v8")]),
        Auth = new ConnectorAuth("Zoho-oauthtoken"),
        TokenIssuer = new ConnectorTokenIssuer(["client_id", "client_secret", "org_id", "refresh_token"], IssueAsync),
        ConnectionTest = new ConnectorSessionTest("users?type=CurrentUser", answer => $"Connected to Zoho CRM as {ConnectorJson.Text(answer?["users"]?[0]?["full_name"]) ?? ConnectorJson.Text(answer?["users"]?[0]?["email"]) ?? "the Self Client's organization"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "record",
                "Record",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a module's records, the latest changed first, with their main fields.",
                        Fields = [Module, new ConnectorField("fields", "The fields to give, by API name, separated by commas (the main ones when empty)", Place: ConnectorFieldPlace.None)],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) => call.Session.PaginateAsync(HttpMethod.Get, ModuleOf(call), new() { ["fields"] = FieldsOf(call), ["sort_by"] = "Modified_Time", ["sort_order"] = "desc" }, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds records by email address, phone, words, or Zoho's criteria: (Lead_Status:equals:Qualified) and (City:equals:Lyon).",
                        Fields =
                        [
                            Module,
                            new ConnectorField("email", "Only this email address", Place: ConnectorFieldPlace.None),
                            new ConnectorField("word", "Or these words", Place: ConnectorFieldPlace.None),
                            new ConnectorField("criteria", "Or Zoho's criteria", Place: ConnectorFieldPlace.None) { Placeholder = "(Lead_Status:equals:Qualified)" },
                        ],
                        Pagination = new ConnectorPagination("data", string.Empty, "page", "per_page", 200, MaxItems: 2000) { PageNumber = true },
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Text("criteria") is { } criteria)
                                query["criteria"] = criteria;
                            else if (call.Inputs.Text("email") is { } email)
                                query["email"] = email;
                            else if (call.Inputs.Text("word") is { } word)
                                query["word"] = word;
                            else
                                throw new ConnectorException("Give an email address, words or criteria to search with.");
                            return call.Session.PaginateAsync(HttpMethod.Get, $"{ModuleOf(call)}/search", query, null, new ConnectorPagination("data", string.Empty, "page", "per_page", 200, MaxItems: 2000) { PageNumber = true }, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a record with all its fields.", Fields = [Module, RecordId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"{ModuleOf(call)}/{Id(call)}", null, null, retryAll: true, ct).ConfigureAwait(false))?["data"]?[0]?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "upsert",
                        Label = "Create or update",
                        Description = "Adds a record, or updates the one with the same email address (or the fields said), and runs the module's workflow rules.",
                        Fields = [Module, Data, new ConnectorField("match_fields", "The fields that find the same record, separated by commas: Email (the default)", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject body = new()
                            {
                                ["data"] = new JsonArray(Record(call)),
                                ["duplicate_check_fields"] = EmailConnectors.List(call.Inputs.Text("match_fields") ?? (ModuleOf(call) is "Accounts" ? "Account_Name" : ModuleOf(call) is "Deals" ? "Deal_Name" : "Email")),
                                ["trigger"] = new JsonArray("workflow"),
                            };
                            return Saved(await call.Session.SendAsync(HttpMethod.Post, $"{ModuleOf(call)}/upsert", null, body, retryAll: false, ct).ConfigureAwait(false));
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes the fields given of a record; the others stay as they are.",
                        Fields = [Module, RecordId, Data],
                        Run = async (call, ct) => Saved(await call.Session.SendAsync(HttpMethod.Put, $"{ModuleOf(call)}/{Id(call)}", null, new JsonObject { ["data"] = new JsonArray(Record(call)), ["trigger"] = new JsonArray("workflow") }, retryAll: false, ct).ConfigureAwait(false)),
                    },
                    new ConnectorOperation
                    {
                        Id = "note",
                        Label = "Add note",
                        Description = "Adds a note to a record.",
                        Fields = [Module, RecordId, new ConnectorField("note", "The note", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }, new ConnectorField("title", "Its title", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject note = new() { ["Parent_Id"] = new JsonObject { ["module"] = new JsonObject { ["api_name"] = ModuleOf(call) }, ["id"] = call.Inputs.Require("record_id") }, ["Note_Content"] = call.Inputs.Require("note") };
                            if (call.Inputs.Text("title") is { } title)
                                note["Note_Title"] = title;
                            return Saved(await call.Session.SendAsync(HttpMethod.Post, $"{ModuleOf(call)}/{Id(call)}/Notes", null, new JsonObject { ["data"] = new JsonArray(note) }, retryAll: false, ct).ConfigureAwait(false));
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "lead",
                "Lead",
                [
                    new ConnectorOperation
                    {
                        Id = "convert",
                        Label = "Convert",
                        Description = "Turns a lead into a contact and an account, and a deal when one is named.",
                        Fields =
                        [
                            new ConnectorField("lead_id", "The lead: its ID", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("deal_name", "The deal to make with it", Place: ConnectorFieldPlace.None),
                            new ConnectorField("deal_stage", "Its stage, by name: Qualification", Place: ConnectorFieldPlace.None),
                            new ConnectorField("closing_date", "When it should close: 2026-12-31", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject conversion = new() { ["overwrite"] = true, ["notify_lead_owner"] = true };
                            if (call.Inputs.Text("deal_name") is { } deal)
                            {
                                conversion["Deals"] = new JsonObject
                                {
                                    ["Deal_Name"] = deal,
                                    ["Stage"] = call.Inputs.Text("deal_stage") ?? "Qualification",
                                    ["Closing_Date"] = call.Inputs.Text("closing_date") ?? DateTime.UtcNow.AddDays(30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                                };
                            }

                            JsonNode? done = await call.Session.SendAsync(HttpMethod.Post, $"Leads/{Uri.EscapeDataString(call.Inputs.Require("lead_id"))}/actions/convert", null, new JsonObject { ["data"] = new JsonArray(conversion) }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(done?["data"]?[0]?["details"]?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static string ModuleOf(ConnectorCall call) => call.Inputs.Text("module") is "Contacts" or "Accounts" or "Deals" ? call.Inputs.Text("module")! : "Leads";

    private static string Id(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("record_id"));

    private static string FieldsOf(ConnectorCall call) => call.Inputs.Text("fields") ?? Shown[ModuleOf(call)];

    private static JsonObject Record(ConnectorCall call) => call.Inputs.Json("data") as JsonObject ?? throw new ConnectorException("Give the record's fields as a JSON object, by API name.");

    // Zoho answers each record apart, a refused one with its code: a refusal is said, a success gives its ID.
    private static ConnectorOutcome Saved(JsonNode? answer)
    {
        JsonNode? first = answer?["data"]?[0];
        if (ConnectorJson.Text(first?["status"]) == "error")
            throw new ConnectorException($"Zoho CRM refused it: {ConnectorJson.Text(first?["message"])} ({ConnectorJson.Text(first?["code"])}{(first?["details"]?["api_name"] is { } field ? $", {ConnectorJson.Text(field)}" : "")})");
        return new ConnectorOutcome(new JsonObject { ["id"] = ConnectorJson.Text(first?["details"]?["id"]), ["action"] = ConnectorJson.Text(first?["action"]), ["status"] = ConnectorJson.Text(first?["status"]) }, 1);
    }

    // A Self Client's token: by its renewal token when one is given, otherwise by its client credentials for the organization.
    private static async Task<ConnectorIssuedToken> IssueAsync(ConnectorTokenRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue("client_id", out string? clientId) || !request.Fields.TryGetValue("client_secret", out string? secret))
            throw new ConnectorException("The Zoho CRM connection needs the Self Client's client ID and secret.");
        string host = new Uri(request.BaseUrl).Host;
        string accounts = host.EndsWith(".ca", StringComparison.Ordinal) ? "https://accounts.zohocloud.ca" : "https://" + host.Replace("www.zohoapis.", "accounts.zoho.", StringComparison.Ordinal);
        List<KeyValuePair<string, string>> form = [new("client_id", clientId), new("client_secret", secret)];
        if (request.Fields.TryGetValue("refresh_token", out string? refresh))
        {
            form.AddRange([new("grant_type", "refresh_token"), new("refresh_token", refresh)]);
        }
        else
        {
            string org = request.Fields.TryGetValue("org_id", out string? given) ? given : throw new ConnectorException("Give the Zoho CRM organization's ID (Setup, Company Details), or a renewal token.");
            form.AddRange([new("grant_type", "client_credentials"), new("scope", Scopes), new("soid", $"ZohoCRM.{org}")]);
        }

        using FormUrlEncodedContent content = new(form);
        using HttpResponseMessage response = await request.Http.PostAsync($"{accounts}/oauth/v2/token", content, ct).ConfigureAwait(false);
        JsonNode? answer = ConnectorJson.TryParse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!response.IsSuccessStatusCode || ConnectorJson.Text(answer?["access_token"]) is not { } token)
        {
            string? said = ConnectorJson.Text(answer?["error"]);
            throw new ConnectorException($"Zoho did not give a token for this Self Client{(said is null ? "" : $": {said}")}. Check its client ID and secret, the organization's ID and the data center.", (int)response.StatusCode);
        }

        int seconds = answer?["expires_in"] is JsonValue lasts && lasts.TryGetValue(out int s) ? s : 3_600;
        return new ConnectorIssuedToken(token, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        JsonNode? error = reply.Json?["data"]?[0] ?? reply.Json;
        string? said = ConnectorJson.Text(error?["message"]);
        string? code = ConnectorJson.Text(error?["code"]);
        return (reply.Status, code) switch
        {
            (401, "OAUTH_SCOPE_MISMATCH") => "The Self Client's token lacks a scope this needs: make it again with ZohoCRM.modules.ALL, ZohoCRM.users.READ, ZohoCRM.settings.READ and ZohoCRM.notifications.ALL.",
            (401, _) => "Zoho CRM refused the token. Check the Self Client and the data center.",
            (_, "INVALID_URL_PATTERN" or "INVALID_MODULE") => "Zoho CRM has no such module.",
            _ => said is null ? ConnectorJson.StatusMessage("Zoho CRM", reply) : $"Zoho CRM: {said}{(code is null ? "" : $" ({code})")}",
        };
    }
}

/// <summary>
/// Close's API v1 (read 2026-11-19), with an API key (HTTP Basic, the key as the user): leads with their contacts, opportunities,
/// notes and tasks. An opportunity's value is written in cents.
/// </summary>
public static class CloseOperations
{
    public const string TemplateId = "close";
    internal const string LeadStatuses = "lead_statuses";
    internal const string OpportunityStatuses = "opportunity_statuses";

    private static readonly ConnectorField LeadId = new("lead_id", "The lead: its ID (lead_…)", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorPagination Pages = new("data", string.Empty, "_skip", "_limit", 100) { Offset = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "close",
        DisplayName = "Close",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.close.com/api/v1",
        Auth = ConnectorAuth.BasicToken(string.Empty),
        ConnectionTest = new ConnectorSessionTest("me/", answer => $"Connected to Close as {string.Join(' ', new[] { ConnectorJson.Text(answer?["first_name"]), ConnectorJson.Text(answer?["last_name"]) }.Where(n => !string.IsNullOrWhiteSpace(n)))} ({ConnectorJson.Text(answer?["organizations"]?[0]?["name"]) ?? "its organization"})."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = LeadStatuses, Path = "status/lead/", Pagination = new ConnectorPagination("data", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["label"]) },
            new ConnectorList { Id = OpportunityStatuses, Path = "status/opportunity/", Pagination = new ConnectorPagination("data", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => $"{ConnectorJson.Text(item["label"])} ({ConnectorJson.Text(item["status_type"])})" },
        ],
        Resources =
        [
            new ConnectorResource(
                "lead",
                "Lead",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the leads, the latest changed first: their name, status, contacts and address.", Path = "lead/?_order_by=-date_updated", Pagination = Pages },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a lead with its contacts, opportunities, tasks and custom fields.", Fields = [LeadId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"lead/{Id(call, "lead_id")}/", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a lead (a company) with its first contact.",
                        Fields =
                        [
                            new ConnectorField("name", "The lead's name: the company", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("contact_name", "Its contact's name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("contact_email", "Its contact's email address", Place: ConnectorFieldPlace.None),
                            new ConnectorField("contact_phone", "Its contact's phone number", Place: ConnectorFieldPlace.None),
                            new ConnectorField("status_id", "Its status", Place: ConnectorFieldPlace.None) { List = LeadStatuses },
                            new ConnectorField("url", "Its website", Place: ConnectorFieldPlace.None),
                            new ConnectorField("description", "What it is about", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject lead = new() { ["name"] = call.Inputs.Require("name") };
                            foreach (string name in new[] { "status_id", "url", "description" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    lead[name] = value;
                            }

                            if (call.Inputs.Text("contact_name") is not null || call.Inputs.Text("contact_email") is not null)
                            {
                                JsonObject contact = new() { ["name"] = call.Inputs.Text("contact_name") ?? call.Inputs.Text("contact_email") };
                                if (call.Inputs.Text("contact_email") is { } email)
                                    contact["emails"] = new JsonArray(new JsonObject { ["email"] = email, ["type"] = "office" });
                                if (call.Inputs.Text("contact_phone") is { } phone)
                                    contact["phones"] = new JsonArray(new JsonObject { ["phone"] = phone, ["type"] = "office" });
                                lead["contacts"] = new JsonArray(contact);
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "lead/", null, lead, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a lead: its status, name, description, or custom fields. What is left empty stays as it is.",
                        Fields = [LeadId, new ConnectorField("status_id", "Its status", Place: ConnectorFieldPlace.None) { List = LeadStatuses }, new ConnectorField("name", "Its name", Place: ConnectorFieldPlace.None), new ConnectorField("description", "What it is about", ConnectorFieldKind.LongText, ConnectorFieldPlace.None), new ConnectorField("custom", "Custom fields, by ID: {\"custom.cf_abc\": \"Pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject lead = call.Inputs.Json("custom") as JsonObject ?? [];
                            foreach (string name in new[] { "status_id", "name", "description" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    lead[name] = value;
                            }

                            return lead.Count > 0
                                ? new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Put, $"lead/{Id(call, "lead_id")}/", null, lead, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1)
                                : throw new ConnectorException("Nothing to change: give a status, a name, a description or custom fields.");
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "opportunity",
                "Opportunity",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds an opportunity to a lead: its value, status and how likely it is.",
                        Fields =
                        [
                            LeadId,
                            new ConnectorField("value", "Its value, in the currency's units: 4800.00", Place: ConnectorFieldPlace.None),
                            new ConnectorField("value_period", "How it is paid", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("one_time", "Once"), ("monthly", "Monthly"), ("annual", "Yearly")], DefaultValue = "one_time" },
                            new ConnectorField("opportunity_status_id", "Its status", Place: ConnectorFieldPlace.None) { List = OpportunityStatuses },
                            new ConnectorField("confidence", "How likely it is, from 0 to 100", ConnectorFieldKind.Number, ConnectorFieldPlace.None),
                            new ConnectorField("note", "A note about it", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject opportunity = new() { ["lead_id"] = call.Inputs.Require("lead_id"), ["value_period"] = call.Inputs.Text("value_period") ?? "one_time" };
                            if (call.Inputs.Text("value") is { } value)
                                opportunity["value"] = decimal.TryParse(value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal units) ? (long)Math.Round(units * 100m) : throw new ConnectorException($"'{value}' is not an amount: write it as 4800.00.");
                            if (call.Inputs.Text("opportunity_status_id") is { } status)
                                opportunity["status_id"] = status;
                            if (call.Inputs.Number("confidence") is { } confidence)
                                opportunity["confidence"] = confidence;
                            if (call.Inputs.Text("note") is { } note)
                                opportunity["note"] = note;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "opportunity/", null, opportunity, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("note", "Note", [new ConnectorOperation { Id = "create", Label = "Add", Description = "Adds a note to a lead.", Fields = [LeadId, new ConnectorField("note", "The note", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }], Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "activity/note/", null, new JsonObject { ["lead_id"] = call.Inputs.Require("lead_id"), ["note"] = call.Inputs.Require("note") }, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1) }]),
            new ConnectorResource(
                "task",
                "Task",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Add",
                        Description = "Adds a task on a lead, for its owner or a user.",
                        Fields = [LeadId, new ConnectorField("text", "What to do", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("date", "When: 2026-11-25", Place: ConnectorFieldPlace.None), new ConnectorField("assigned_to", "Who does it: their user ID (user_…)", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject task = new() { ["_type"] = "lead", ["lead_id"] = call.Inputs.Require("lead_id"), ["text"] = call.Inputs.Require("text") };
                            foreach (string name in new[] { "date", "assigned_to" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    task[name] = value;
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "task/", null, task, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call, string name) => Uri.EscapeDataString(call.Inputs.Require(name));

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]) ?? (reply.Json?["field-errors"] is JsonObject fields && fields.Count > 0 ? string.Join("; ", fields.Select(f => $"{f.Key}: {ConnectorJson.Text(f.Value)}")) : null) ?? ConnectorJson.Text(reply.Json?["errors"]?[0]);
        return reply.Status switch
        {
            401 => "Close refused the API key. Make one in Close: Settings, Developer, API keys.",
            402 => "Close's plan of this organization does not allow this.",
            404 => "Close cannot find this lead. Check its ID (lead_…).",
            _ => said is null ? ConnectorJson.StatusMessage("Close", reply) : $"Close: {said}",
        };
    }
}

/// <summary>
/// Copper's Developer API v1 (read 2026-11-19), with an API key and its owner's email address: people, companies, leads and
/// opportunities searched, read, made and changed, notes and tasks. Copper works with Google Workspace; a search pages by number.
/// </summary>
public static class CopperOperations
{
    public const string TemplateId = "copper";

    private static readonly ConnectorField Kind = new("kind", "What it is", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Required = true, Choices = [("people", "Person"), ("companies", "Company"), ("leads", "Lead"), ("opportunities", "Opportunity")], DefaultValue = "people" };
    private static readonly ConnectorField RecordId = new("record_id", "Its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorPagination Pages = new(string.Empty, string.Empty, "page_number", "page_size", 200, InBody: true) { PageNumber = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "copper",
        DisplayName = "Copper",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.copper.com/developer_api/v1",
        Auth = ConnectorAuth.InHeader("X-PW-AccessToken"),
        Headers = new Dictionary<string, string> { ["X-PW-Application"] = "developer_api" },
        FieldHeaders = new Dictionary<string, string> { ["X-PW-UserEmail"] = "email" },
        ConnectionTest = new ConnectorSessionTest("users/me", answer => $"Connected to Copper as {ConnectorJson.Text(answer?["name"]) ?? ConnectorJson.Text(answer?["email"]) ?? "this user"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "record",
                "Record",
                [
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds people, companies, leads or opportunities: by name, by email address (people and leads), or all of them, the latest changed first.",
                        Fields = [Kind, new ConnectorField("name", "Only those with this name", Place: ConnectorFieldPlace.None), new ConnectorField("email", "Only this email address (people, leads)", Place: ConnectorFieldPlace.None)],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            JsonObject search = new() { ["sort_by"] = "date_modified", ["sort_direction"] = "desc" };
                            if (call.Inputs.Text("name") is { } name)
                                search["name"] = name;
                            if (call.Inputs.Text("email") is { } email)
                                search["emails"] = new JsonArray(email);
                            return call.Session.PaginateAsync(HttpMethod.Post, $"{KindOf(call)}/search", [], search, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a person, company, lead or opportunity with all its fields.", Fields = [Kind, RecordId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"{KindOf(call)}/{Id(call)}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a person, company, lead or opportunity. For a person or a lead, an email address is written as Copper wants it.",
                        Fields =
                        [
                            Kind,
                            new ConnectorField("name", "Its name", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("email", "The email address (people, leads)", Place: ConnectorFieldPlace.None),
                            new ConnectorField("fields", "Other fields, as Copper names them: {\"title\": \"CEO\", \"monetary_value\": 4800}", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject record = call.Inputs.Json("fields") as JsonObject ?? [];
                            record["name"] = call.Inputs.Require("name");
                            if (call.Inputs.Text("email") is { } email)
                            {
                                if (KindOf(call) == "leads")
                                    record["email"] = new JsonObject { ["email"] = email, ["category"] = "work" };
                                else
                                    record["emails"] = new JsonArray(new JsonObject { ["email"] = email, ["category"] = "work" });
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, KindOf(call), null, record, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes the fields given of a person, company, lead or opportunity; the others stay as they are.",
                        Fields = [Kind, RecordId, new ConnectorField("fields", "The fields, as Copper names them: {\"status\": \"Won\", \"monetary_value\": 4800}", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Put, $"{KindOf(call)}/{Id(call)}", null, call.Inputs.Json("fields") as JsonObject ?? throw new ConnectorException("Give the fields as a JSON object."), retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1),
                    },
                    new ConnectorOperation
                    {
                        Id = "note",
                        Label = "Add note",
                        Description = "Adds a note to a person, company, lead or opportunity.",
                        Fields = [Kind, RecordId, new ConnectorField("note", "The note", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            JsonNode? types = await call.Session.SendAsync(HttpMethod.Get, "activity_types", null, null, retryAll: true, ct).ConfigureAwait(false);
                            JsonNode? note = (types?["user"] as JsonArray)?.FirstOrDefault(t => ConnectorJson.Text(t?["name"]) == "Note") ?? (types?["user"] as JsonArray)?.FirstOrDefault();
                            JsonObject activity = new()
                            {
                                ["parent"] = new JsonObject { ["type"] = Singular(KindOf(call)), ["id"] = long.TryParse(call.Inputs.Require("record_id"), out long id) ? id : throw new ConnectorException("A Copper ID is a number.") },
                                ["type"] = new JsonObject { ["category"] = "user", ["id"] = note?["id"]?.DeepClone() ?? 0 },
                                ["details"] = call.Inputs.Require("note"),
                            };
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "activities", null, activity, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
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
                        Description = "Adds a task, on a record when one is given.",
                        Fields = [new ConnectorField("name", "What to do", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("due_date", "When: 2026-11-25", Place: ConnectorFieldPlace.None), Kind with { Required = false, Description = "What it is about" }, RecordId with { Required = false, Description = "Its ID" }],
                        Run = async (call, ct) =>
                        {
                            JsonObject task = new() { ["name"] = call.Inputs.Require("name") };
                            if (call.Inputs.Text("due_date") is { } due)
                                task["due_date"] = DateTimeOffset.TryParse(due, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at) ? at.ToUnixTimeSeconds() : throw new ConnectorException($"'{due}' is not a date: 2026-11-25.");
                            if (call.Inputs.Text("record_id") is { } record && long.TryParse(record, out long id))
                                task["related_resource"] = new JsonObject { ["id"] = id, ["type"] = Singular(KindOf(call)) };
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "tasks", null, task, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static string KindOf(ConnectorCall call) => call.Inputs.Text("kind") is "companies" or "leads" or "opportunities" ? call.Inputs.Text("kind")! : "people";

    internal static string Singular(string kind) => kind switch { "people" => "person", "companies" => "company", "opportunities" => "opportunity", _ => "lead" };

    internal static string Plural(string type) => type switch { "person" => "people", "company" => "companies", "opportunity" => "opportunities", _ => "leads" };

    private static string Id(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("record_id"));

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "Copper refused the API key and email address. Make a key in Copper: Settings, Integrations, API Keys; and give its owner's email address.",
            404 => "Copper cannot find this record. Check its kind and ID.",
            _ => said is null ? ConnectorJson.StatusMessage("Copper", reply) : $"Copper: {said}",
        };
    }
}

/// <summary>Zoho CRM's API, shared by its step and its agent tool.</summary>
public sealed class ZohoCrmService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(ZohoCrmOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Close's API, shared by its step and its agent tool.</summary>
public sealed class CloseService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(CloseOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Copper's API, shared by its step and its agent tool.</summary>
public sealed class CopperService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(CopperOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
