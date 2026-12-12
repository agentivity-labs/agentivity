using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Webflow's Data API v2 (read 2026-11-19), with a site's API token: its sites, CMS collections and their items, and what its forms
/// received. An item's fields are given by their slug in fieldData; it is made as a draft, and goes live once published.
/// </summary>
public static class WebflowOperations
{
    public const string TemplateId = "webflow";
    internal const string Sites = "sites";
    internal const string Collections = "collections";

    private static readonly ConnectorPagination Pages = new("items", string.Empty, "offset", "limit", 100) { Offset = true };

    private static readonly ConnectorField Site = new("site_id", "The site", Place: ConnectorFieldPlace.None) { Required = true, List = Sites };
    private static readonly ConnectorField Collection = new("collection_id", "The collection", Place: ConnectorFieldPlace.None) { Required = true, List = Collections };
    private static readonly ConnectorField ItemId = new("item_id", "The item: its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField ItemName = new("name", "The item's name", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Slug = new("slug", "Its slug, in its address (made from its name when empty)", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField FieldData = new("field_data", "Its other fields, by slug: {\"post-body\": \"<p>Hello</p>\", \"author\": \"…\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "webflow",
        DisplayName = "Webflow",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.webflow.com/v2",
        ConnectionTest = new ConnectorSessionTest("sites", answer => (answer?["sites"] as JsonArray)?.Select(s => ConnectorJson.Text(s?["displayName"])).FirstOrDefault(n => n is not null) is { } site
            ? $"Connected to Webflow: {site}."
            : "Connected to Webflow, but the token reaches no site: give it the Sites scope."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = Sites, Path = "sites", Pagination = new ConnectorPagination("sites", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["displayName"]) },
            new ConnectorList { Id = Collections, Path = "sites/{site_id}/collections", DependsOn = "site_id", Pagination = new ConnectorPagination("collections", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["displayName"]) },
        ],
        Resources =
        [
            new ConnectorResource("site", "Site", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the sites the token reaches: their ID, name and domains.", Path = "sites", ResultPath = "sites" }]),
            new ConnectorResource(
                "collection",
                "Collection",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a site's CMS collections: their ID, name and slug.", Fields = [Site], ReadOnly = true, Run = async (call, ct) => Many(await call.Session.SendAsync(HttpMethod.Get, $"sites/{Id(call, "site_id")}/collections", null, null, retryAll: true, ct).ConfigureAwait(false), "collections") },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a collection with its fields: their slug, name and type, which an item's fields use.", Fields = [Site with { Required = false }, Collection], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"collections/{Id(call, "collection_id")}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                ]
            ),
            new ConnectorResource(
                "item",
                "Item",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a collection's items, drafts included, or only those live on the site.",
                        Fields = [Site with { Required = false }, Collection, new ConnectorField("live", "Only the items live on the site", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) => call.Session.PaginateAsync(HttpMethod.Get, $"collections/{Id(call, "collection_id")}/items{(call.Inputs.Flag("live") == true ? "/live" : "")}", [], null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an item: its fields, whether it is a draft, archived, and when it was published.", Fields = [Site with { Required = false }, Collection, ItemId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"collections/{Id(call, "collection_id")}/items/{Id(call, "item_id")}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds an item to a collection, as a draft unless said otherwise. It is live on the site once published.",
                        Fields = [Site with { Required = false }, Collection, ItemName with { Required = true }, Slug, FieldData, new ConnectorField("draft", "Keep it a draft", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None) { DefaultValue = true }],
                        Run = async (call, ct) =>
                        {
                            JsonObject item = new() { ["fieldData"] = Fields(call), ["isDraft"] = call.Inputs.Flag("draft") != false, ["isArchived"] = false };
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, $"collections/{Id(call, "collection_id")}/items", null, item, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes an item's fields: those given, the others stay as they are. A live item changes on the site once published again.",
                        Fields = [Site with { Required = false }, Collection, ItemId, ItemName, Slug, FieldData],
                        Run = async (call, ct) =>
                        {
                            JsonObject fields = Fields(call);
                            if (fields.Count == 0)
                                throw new ConnectorException("Nothing to change: give a name, a slug or fields.");
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Patch, $"collections/{Id(call, "collection_id")}/items/{Id(call, "item_id")}", null, new JsonObject { ["fieldData"] = fields }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "publish",
                        Label = "Publish",
                        Description = "Puts items live on the site, as they are now. The site itself need not be published again.",
                        Fields = [Site with { Required = false }, Collection, new ConnectorField("item_ids", "The items: their IDs, separated by commas", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, $"collections/{Id(call, "collection_id")}/items/publish", null, new JsonObject { ["itemIds"] = EmailConnectors.List(call.Inputs.Require("item_ids")) }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "form_submission",
                "Form submission",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists what a site's forms received, newest first: the form, when, and each field as sent.",
                        Fields = [Site],
                        Pagination = new ConnectorPagination("formSubmissions", string.Empty, "offset", "limit", 100) { Offset = true },
                        ReadOnly = true,
                        Run = (call, ct) => call.Session.PaginateAsync(HttpMethod.Get, $"sites/{Id(call, "site_id")}/form_submissions", [], null, new ConnectorPagination("formSubmissions", string.Empty, "offset", "limit", 100) { Offset = true }, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct),
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call, string name) => Uri.EscapeDataString(call.Inputs.Require(name));

    private static ConnectorOutcome Many(JsonNode? answer, string name) =>
        answer?[name] is JsonArray list ? new ConnectorOutcome(list.DeepClone(), list.Count) : new ConnectorOutcome(new JsonArray(), 0);

    private static JsonObject Fields(ConnectorCall call)
    {
        JsonObject fields = call.Inputs.Json("field_data") as JsonObject ?? [];
        if (call.Inputs.Text("name") is { } name)
            fields["name"] = name;
        if (call.Inputs.Text("slug") is { } slug)
            fields["slug"] = slug;
        return fields;
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        string? details = reply.Json?["details"] is JsonArray list && list.Count > 0 ? string.Join("; ", list.Select(d => ConnectorJson.Text(d?["message"]) ?? ConnectorJson.Text(d) ?? d?.ToJsonString())) : null;
        return reply.Status switch
        {
            401 => "Webflow refused the token. Make a new one in Webflow: Site settings, Apps & integrations, API access.",
            403 => $"Webflow does not allow this to this token{(said is null ? "" : $": {said}")}. Give it the scope it needs (Sites, CMS, Forms) when it is made.",
            404 => "Webflow cannot find this site, collection or item. Check its ID.",
            _ => said is null ? ConnectorJson.StatusMessage("Webflow", reply) : $"Webflow: {said}{(details is null ? "" : $" ({details})")}",
        };
    }
}

/// <summary>Webflow's API, shared by its step and its agent tool.</summary>
public sealed class WebflowService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(WebflowOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
