using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// ActiveCampaign's API v3 (read 2026-11-19), on the account's own address (acme.api-us1.com), with the account's API key sent in
/// Api-Token: contacts, their tags, lists and notes, and deals. ActiveCampaign wraps each body in the object's name; a deal's value is
/// written in cents. A tag is given by name: it is found, or made when new.
/// </summary>
public static class ActiveCampaignOperations
{
    public const string TemplateId = "activecampaign";
    internal const string Lists = "lists";
    internal const string Pipelines = "pipelines";
    internal const string Stages = "stages";

    private static readonly ConnectorField Contact = new("contact", "The contact: their ID, or their email address", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField DealId = new("deal_id", "The deal: its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Title = new("title", "The deal's title", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Value = new("value", "Its value, in the currency's units: 1200.50", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Pipeline = new("pipeline", "Its pipeline", Place: ConnectorFieldPlace.None) { List = Pipelines };
    private static readonly ConnectorField Stage = new("stage", "Its stage in the pipeline", Place: ConnectorFieldPlace.None) { List = Stages };
    private static readonly ConnectorField DealStatus = new("deal_status", "Whether it is open, won or lost", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("0", "Open"), ("1", "Won"), ("2", "Lost")] };

    private static ConnectorPagination Pages(string items) => new(items, string.Empty, "offset", "limit", 100) { Offset = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "activecampaign",
        DisplayName = "ActiveCampaign",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api-us1.com",
        Site = new ConnectorSite("account", ".api-us1.com", "/api/3"),
        Auth = ConnectorAuth.InHeader("Api-Token"),
        ConnectionTest = new ConnectorSessionTest("users/me", answer => $"Connected to ActiveCampaign as {ConnectorJson.Text(answer?["user"]?["username"]) ?? ConnectorJson.Text(answer?["user"]?["email"]) ?? "this account"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = Lists, Path = "lists", Pagination = Pages("lists"), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
            new ConnectorList { Id = Pipelines, Path = "dealGroups", Pagination = Pages("dealGroups"), ValuePath = "id", Label = item => ConnectorJson.Text(item["title"]) },
            new ConnectorList { Id = Stages, Path = "dealStages?filters[d_groupid]={pipeline}", DependsOn = "pipeline", Pagination = Pages("dealStages"), ValuePath = "id", Label = item => ConnectorJson.Text(item["title"]) },
        ],
        Resources =
        [
            new ConnectorResource(
                "contact",
                "Contact",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the contacts, or finds them by email address, words, list or tag.",
                        Path = "contacts",
                        Fields =
                        [
                            new ConnectorField("email", "Only this email address", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("search", "Only those with these words in their name, email or phone", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("listid", "Only those on this list", Place: ConnectorFieldPlace.Query) { Label = "List", List = Lists },
                        ],
                        Pagination = Pages("contacts"),
                    },
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads a contact, with their lists, tags and custom field values.",
                        Fields = [Contact],
                        ReadOnly = true,
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"contacts/{await ContactIdAsync(call, ct).ConfigureAwait(false)}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1),
                    },
                    new ConnectorOperation
                    {
                        Id = "sync",
                        Label = "Create or update",
                        Description = "Adds a contact, or updates the one with this email address.",
                        Fields =
                        [
                            new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("phone", "Their phone number", Place: ConnectorFieldPlace.None),
                            new ConnectorField("field_values", "Custom fields, by field ID: {\"1\": \"Pro\", \"4\": \"Paris\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject contact = new() { ["email"] = call.Inputs.Require("email") };
                            foreach ((string field, string name) in new[] { ("first_name", "firstName"), ("last_name", "lastName"), ("phone", "phone") })
                            {
                                if (call.Inputs.Text(field) is { } value)
                                    contact[name] = value;
                            }

                            if (call.Inputs.Json("field_values") is JsonObject values)
                                contact["fieldValues"] = new JsonArray([.. values.Select(v => (JsonNode?)new JsonObject { ["field"] = v.Key, ["value"] = ConnectorJson.Text(v.Value) ?? v.Value?.ToJsonString() })]);
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, "contact/sync", null, new JsonObject { ["contact"] = contact }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?["contact"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "add_tag",
                        Label = "Add tag",
                        Description = "Tags a contact, by the tag's name: a tag that does not exist yet is made. Automations that start on this tag start.",
                        Fields = [Contact, new ConnectorField("tag", "The tag's name", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            string contact = await ContactIdAsync(call, ct).ConfigureAwait(false);
                            string tag = await TagIdAsync(call, call.Inputs.Require("tag"), ct).ConfigureAwait(false);
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, "contactTags", null, new JsonObject { ["contactTag"] = new JsonObject { ["contact"] = contact, ["tag"] = tag } }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?["contactTag"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "subscribe",
                        Label = "Add to list",
                        Description = "Subscribes a contact to a list, or unsubscribes them from it.",
                        Fields =
                        [
                            Contact,
                            new ConnectorField("list", "The list", Place: ConnectorFieldPlace.None) { Required = true, List = Lists },
                            new ConnectorField("unsubscribe", "Unsubscribe them instead", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            string contact = await ContactIdAsync(call, ct).ConfigureAwait(false);
                            JsonObject link = new() { ["list"] = call.Inputs.Require("list"), ["contact"] = contact, ["status"] = call.Inputs.Flag("unsubscribe") == true ? 2 : 1 };
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, "contactLists", null, new JsonObject { ["contactList"] = link }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?["contactList"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "note",
                        Label = "Add note",
                        Description = "Adds a note to a contact.",
                        Fields = [Contact, new ConnectorField("note", "The note", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            string contact = await ContactIdAsync(call, ct).ConfigureAwait(false);
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, "notes", null, new JsonObject { ["note"] = new JsonObject { ["note"] = call.Inputs.Require("note"), ["reltype"] = "Subscriber", ["relid"] = contact } }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?["note"]?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "deal",
                "Deal",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the deals: their title, value (in cents), currency, stage, owner and status.",
                        Path = "deals",
                        Fields = [new ConnectorField("search_deals", "Only those with these words in their title or contact", Place: ConnectorFieldPlace.Query) { Target = "filters[search]" }, new ConnectorField("pipeline_filter", "Only this pipeline's", Place: ConnectorFieldPlace.Query) { Target = "filters[group]", List = Pipelines }],
                        Pagination = Pages("deals"),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a deal.", Fields = [DealId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"deals/{Uri.EscapeDataString(call.Inputs.Require("deal_id"))}", null, null, retryAll: true, ct).ConfigureAwait(false))?["deal"]?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a deal for a contact, in a pipeline's stage.",
                        Fields =
                        [
                            Title with { Required = true },
                            Contact,
                            Value with { Required = true },
                            new ConnectorField("currency", "Its currency, in three letters", Place: ConnectorFieldPlace.None) { DefaultValue = "eur", Placeholder = "eur" },
                            Pipeline with { Required = true },
                            Stage with { Required = true },
                            new ConnectorField("owner", "The user who owns it: their ID (1 is the account's owner)", Place: ConnectorFieldPlace.None),
                            new ConnectorField("description", "Its description", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject deal = Deal(call);
                            deal["contact"] = await ContactIdAsync(call, ct).ConfigureAwait(false);
                            deal["currency"] ??= "eur";
                            deal["owner"] ??= "1";
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, "deals", null, new JsonObject { ["deal"] = deal }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?["deal"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a deal: its title, value, stage, or marks it won or lost. What is left empty stays as it is.",
                        Fields = [DealId, Title, Value, Pipeline, Stage, DealStatus],
                        Run = async (call, ct) =>
                        {
                            JsonObject deal = Deal(call);
                            if (deal.Count == 0)
                                throw new ConnectorException("Nothing to change: give a title, a value, a stage or a status.");
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Put, $"deals/{Uri.EscapeDataString(call.Inputs.Require("deal_id"))}", null, new JsonObject { ["deal"] = deal }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?["deal"]?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static JsonObject Deal(ConnectorCall call)
    {
        JsonObject deal = [];
        foreach ((string field, string name) in new[] { ("title", "title"), ("currency", "currency"), ("pipeline", "group"), ("stage", "stage"), ("owner", "owner"), ("description", "description"), ("deal_status", "status") })
        {
            if (call.Inputs.Text(field) is { } value)
                deal[name] = name == "status" ? int.Parse(value, CultureInfo.InvariantCulture) : value;
        }

        if (call.Inputs.Text("value") is { } amount)
        {
            deal["value"] = decimal.TryParse(amount, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal units)
                ? (long)Math.Round(units * 100m)
                : throw new ConnectorException($"'{amount}' is not an amount: write it as 1200.50.");
        }

        return deal;
    }

    // A contact given by email is found first: ActiveCampaign's links take its ID.
    private static async Task<string> ContactIdAsync(ConnectorCall call, CancellationToken ct)
    {
        string given = call.Inputs.Require("contact");
        if (!given.Contains('@', StringComparison.Ordinal))
            return Uri.EscapeDataString(given);
        JsonNode? found = await call.Session.SendAsync(HttpMethod.Get, "contacts", new Dictionary<string, string> { ["email"] = given }, null, retryAll: true, ct).ConfigureAwait(false);
        return ConnectorJson.Text(found?["contacts"]?[0]?["id"]) ?? throw new ConnectorException($"ActiveCampaign has no contact with the email address {given}.", 404);
    }

    private static async Task<string> TagIdAsync(ConnectorCall call, string name, CancellationToken ct)
    {
        JsonNode? found = await call.Session.SendAsync(HttpMethod.Get, "tags", new Dictionary<string, string> { ["search"] = name }, null, retryAll: true, ct).ConfigureAwait(false);
        if ((found?["tags"] as JsonArray)?.FirstOrDefault(t => string.Equals(ConnectorJson.Text(t?["tag"]), name, StringComparison.OrdinalIgnoreCase)) is { } tag)
            return ConnectorJson.Text(tag["id"])!;
        JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "tags", null, new JsonObject { ["tag"] = new JsonObject { ["tag"] = name, ["tagType"] = "contact", ["description"] = string.Empty } }, retryAll: false, ct).ConfigureAwait(false);
        return ConnectorJson.Text(made?["tag"]?["id"]) ?? throw new ConnectorException($"ActiveCampaign made the tag '{name}' without giving its ID.");
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = reply.Json?["errors"] is JsonArray errors && errors.Count > 0
            ? string.Join("; ", errors.Select(e => ConnectorJson.Text(e?["title"]) ?? ConnectorJson.Text(e?["detail"])).Where(t => t is not null))
            : ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 or 403 => "ActiveCampaign refused the key. Copy it again from ActiveCampaign: Settings, Developer, with the account's API URL.",
            404 => "ActiveCampaign cannot find this contact, deal or list. Check its ID.",
            _ => string.IsNullOrEmpty(said) ? ConnectorJson.StatusMessage("ActiveCampaign", reply) : $"ActiveCampaign: {said}",
        };
    }
}

/// <summary>ActiveCampaign's API, shared by its step and its agent tool.</summary>
public sealed class ActiveCampaignService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(ActiveCampaignOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
