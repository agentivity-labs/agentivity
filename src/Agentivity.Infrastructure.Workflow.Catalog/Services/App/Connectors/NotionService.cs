using System.Text.Json.Nodes;

using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>Notion's API. A database holds data sources, and its pages live in those: that is where the fields are.</summary>
public static class NotionOperations
{
    public const string TemplateId = "notion";

    private const int MaxTextLength = 2000;
    private const int MaxBlocksPerCall = 100;

    private static readonly ConnectorPagination Pages = new("results", "next_cursor", "start_cursor", "page_size", 100);
    private static readonly ConnectorPagination BodyPages = Pages with { InBody = true };

    private static readonly ConnectorField Database = new("database", "The database, by name in the list or by its data source ID", Place: ConnectorFieldPlace.None) { Required = true, List = "databases" };
    private static readonly ConnectorField PageId = new("page_id", "The page's ID", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Values = new("values", "The fields by their names, as plain values: {\"Name\": \"Launch\", \"Status\": \"Done\", \"Tags\": [\"Q4\"]}", ConnectorFieldKind.Json, ConnectorFieldPlace.None);
    private static readonly ConnectorField RawProperties = new("properties", "Fields in Notion's own format, for what plain values cannot say", ConnectorFieldKind.Json, ConnectorFieldPlace.None);
    private static readonly ConnectorField Content = new("content", "The text. Each line becomes a paragraph", ConnectorFieldKind.LongText, ConnectorFieldPlace.None);
    private static readonly ConnectorField Blocks = new("blocks", "Notion blocks, as JSON, for headings, lists and the like", ConnectorFieldKind.Json, ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "notion",
        DisplayName = "Notion",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.notion.com/v1",
        Headers = new Dictionary<string, string> { ["Notion-Version"] = "2026-03-11" },
        ConnectionTest = new ConnectorSessionTest("users/me", answer => $"Connected to Notion as {ConnectorJson.Text(ConnectorJson.Read(answer, "name")) ?? "this integration"}. Share each page with it in Notion."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = "databases",
                Method = HttpMethod.Post,
                Path = "search",
                Body = new JsonObject { ["filter"] = new JsonObject { ["property"] = "object", ["value"] = "data_source" } },
                Pagination = BodyPages,
                ValuePath = "id",
                Label = item => PlainText(item["title"]) ?? ConnectorJson.Text(item["name"]),
            },
        ],
        Resources =
        [
            new ConnectorResource(
                "database_page",
                "Database page",
                [
                    new ConnectorOperation { Id = "create", Label = "Create", Description = "Adds a page to a database, with its fields and content.", Fields = [Database, Values, RawProperties, Content], Run = CreateInDatabaseAsync },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a page and its fields.", Path = "pages/{page_id}", Fields = [PageId] },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the pages of a database, filtered and sorted if asked.",
                        Fields =
                        [
                            Database,
                            new ConnectorField("filter", "A Notion filter, as JSON", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                            new ConnectorField("sorts", "Notion sorts, as JSON", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                        ],
                        Pagination = BodyPages,
                        Run = ListDatabaseAsync,
                    },
                    new ConnectorOperation { Id = "update", Label = "Update", Description = "Changes the fields of a database page.", Fields = [PageId with { Place = ConnectorFieldPlace.None }, Values, RawProperties], Run = UpdateAsync },
                ]
            ),
            new ConnectorResource(
                "database",
                "Database",
                [
                    new ConnectorOperation
                    {
                        Id = "fields",
                        Label = "Read fields",
                        Description = "Reads a database's fields and their types.",
                        Path = "data_sources/{database}",
                        Fields = [Database with { Place = ConnectorFieldPlace.Path }],
                        ResultPath = "properties",
                    },
                ]
            ),
            new ConnectorResource(
                "page",
                "Page",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a page under another page.",
                        Fields =
                        [
                            new ConnectorField("parent_page_id", "The ID of the page it goes under", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("title", "The page's title", Place: ConnectorFieldPlace.None) { Required = true },
                            Content,
                        ],
                        Run = CreatePageAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds pages shared with the connection, by title.",
                        Method = HttpMethod.Post,
                        Path = "search",
                        ReadOnly = true,
                        Fields = [new ConnectorField("search_text", "The words to look for") { Target = "query" }],
                        ShapeBody = (_, body) =>
                        {
                            body["filter"] = new JsonObject { ["property"] = "object", ["value"] = "page" };
                            return body;
                        },
                        Pagination = BodyPages,
                    },
                    new ConnectorOperation
                    {
                        Id = "archive",
                        Label = "Archive",
                        Description = "Moves a page to Notion's trash. It can be restored there.",
                        Method = HttpMethod.Patch,
                        Path = "pages/{page_id}",
                        Fields = [PageId],
                        ShapeBody = (_, body) =>
                        {
                            body["in_trash"] = true;
                            return body;
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "content",
                "Content",
                [
                    new ConnectorOperation { Id = "add", Label = "Add", Description = "Adds text or blocks at the end of a page.", Fields = [PageId with { Place = ConnectorFieldPlace.None }, Content, Blocks], Run = AddContentAsync },
                    new ConnectorOperation { Id = "read", Label = "Read", Description = "Reads the blocks of a page.", Path = "blocks/{page_id}/children", Fields = [PageId], Pagination = Pages },
                ]
            ),
        ],
    };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
        {
            return null;
        }

        string? message = ConnectorJson.Text(reply.Json?["message"]);
        return ConnectorJson.Text(reply.Json?["code"]) switch
        {
            "object_not_found" => "Notion cannot find this. Check the ID, and share the page with the connection: open it in Notion, then ••• and Add connections.",
            "unauthorized" => "Notion refused the token. Check that it is complete and has not been revoked.",
            "restricted_resource" => "This token may not do this. Check the integration's capabilities in Notion.",
            "rate_limited" => "Notion is limiting this connection. Try again later.",
            _ => message is null ? null : $"Notion: {message}",
        };
    }

    private static async Task<ConnectorOutcome> ListDatabaseAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        JsonObject body = [];
        if (call.Inputs.Json("filter") is { } filter)
        {
            body["filter"] = filter;
        }

        if (call.Inputs.Json("sorts") is { } sorts)
        {
            body["sorts"] = sorts;
        }

        int limit = call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1);
        string path = $"data_sources/{Uri.EscapeDataString(call.Inputs.Require("database"))}/query";
        return await call.Session.PaginateAsync(HttpMethod.Post, path, [], body, BodyPages, limit, retryAll: true, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ConnectorOutcome> CreateInDatabaseAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string dataSource = call.Inputs.Require("database");
        JsonObject properties = await PropertiesAsync(call, dataSource, cancellationToken).ConfigureAwait(false);
        JsonObject parent = new() { ["type"] = "data_source_id", ["data_source_id"] = dataSource };
        return await CreateAsync(call, parent, properties, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ConnectorOutcome> CreatePageAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        JsonObject parent = new() { ["type"] = "page_id", ["page_id"] = call.Inputs.Require("parent_page_id") };
        JsonObject properties = new() { ["title"] = new JsonObject { ["title"] = RichText(call.Inputs.Require("title")) } };
        return await CreateAsync(call, parent, properties, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, JsonObject parent, JsonObject properties, CancellationToken cancellationToken)
    {
        List<JsonNode> blocks = Paragraphs(call.Inputs.Text("content"));
        JsonObject body = new() { ["parent"] = parent, ["properties"] = properties };
        if (blocks.Count > 0)
        {
            body["children"] = new JsonArray(blocks.Take(MaxBlocksPerCall).ToArray());
        }

        JsonNode? page = await call.Session.SendAsync(HttpMethod.Post, "pages", null, body, retryAll: false, cancellationToken).ConfigureAwait(false);
        await AppendAsync(call, ConnectorJson.Text(page?["id"]) ?? string.Empty, blocks.Skip(MaxBlocksPerCall).ToList(), cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(page?.DeepClone(), 1);
    }

    /// <summary>A page's fields depend on its database, so the page is read first to find it.</summary>
    private static async Task<ConnectorOutcome> UpdateAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string pageId = Uri.EscapeDataString(call.Inputs.Require("page_id"));
        JsonObject properties = [];
        if (call.Inputs.Json("values") is not null)
        {
            JsonNode? page = await call.Session.SendAsync(HttpMethod.Get, $"pages/{pageId}", null, null, retryAll: true, cancellationToken).ConfigureAwait(false);
            string dataSource = ConnectorJson.Text(ConnectorJson.Read(page, "parent.data_source_id")) ?? throw new ConnectorException("This page is not in a database. Use 'properties' instead.");
            properties = await PropertiesAsync(call, dataSource, cancellationToken).ConfigureAwait(false);
        }
        else if (call.Inputs.Json("properties") is JsonObject raw)
        {
            properties = raw;
        }

        if (properties.Count == 0)
        {
            throw new ConnectorException("Give the fields to change, in 'values' or 'properties'.");
        }

        JsonNode? updated = await call.Session.SendAsync(HttpMethod.Patch, $"pages/{pageId}", null, new JsonObject { ["properties"] = properties }, retryAll: false, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(updated?.DeepClone(), 1);
    }

    private static async Task<ConnectorOutcome> AddContentAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        List<JsonNode> blocks = Paragraphs(call.Inputs.Text("content"));
        if (call.Inputs.Json("blocks") is JsonArray given)
        {
            blocks.AddRange(given.Where(b => b is not null).Select(b => b!.DeepClone()));
        }

        if (blocks.Count == 0)
        {
            throw new ConnectorException("Give the text or the blocks to add.");
        }

        await AppendAsync(call, call.Inputs.Require("page_id"), blocks, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(new JsonObject { ["added"] = blocks.Count }, blocks.Count);
    }

    private static async Task AppendAsync(ConnectorCall call, string pageId, IReadOnlyList<JsonNode> blocks, CancellationToken cancellationToken)
    {
        foreach (JsonNode[] part in blocks.Chunk(MaxBlocksPerCall))
        {
            JsonObject body = new() { ["children"] = new JsonArray(part) };
            _ = await call.Session.SendAsync(HttpMethod.Patch, $"blocks/{Uri.EscapeDataString(pageId)}/children", null, body, retryAll: false, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Fields in Notion's format: those given raw, and plain values dressed according to the type each field has in the database.</summary>
    private static async Task<JsonObject> PropertiesAsync(ConnectorCall call, string dataSource, CancellationToken cancellationToken)
    {
        JsonObject properties = call.Inputs.Json("properties") as JsonObject ?? [];
        if (call.Inputs.Json("values") is not JsonObject values)
        {
            return properties;
        }

        JsonNode? schema = await call.Session.SendAsync(HttpMethod.Get, $"data_sources/{Uri.EscapeDataString(dataSource)}", null, null, retryAll: true, cancellationToken).ConfigureAwait(false);
        foreach ((string name, JsonNode? value) in values.ToList())
        {
            string type = ConnectorJson.Text(schema?["properties"]?[name]?["type"]) ?? throw new ConnectorException($"This database has no field '{name}'.");
            properties[name] = Dress(name, type, value);
        }

        return properties;
    }

    public static JsonObject Dress(string name, string type, JsonNode? value)
    {
        string text = ConnectorJson.Text(value) ?? value?.ToJsonString() ?? string.Empty;
        return type switch
        {
            "title" or "rich_text" => new JsonObject { [type] = RichText(text) },
            "number" => new JsonObject { [type] = value?.DeepClone() },
            "checkbox" => new JsonObject { [type] = value?.DeepClone() },
            "select" or "status" => new JsonObject { [type] = new JsonObject { ["name"] = text } },
            "multi_select" => new JsonObject { [type] = new JsonArray((value as JsonArray ?? new JsonArray(text)).Select(v => (JsonNode?)new JsonObject { ["name"] = ConnectorJson.Text(v) }).ToArray()) },
            "date" => new JsonObject { [type] = new JsonObject { ["start"] = text } },
            "url" or "email" or "phone_number" => new JsonObject { [type] = text },
            _ => throw new ConnectorException($"The field '{name}' is of type {type}: use 'properties' for it."),
        };
    }

    private static JsonArray RichText(string text) =>
        new(text.Chunk(MaxTextLength).Select(part => (JsonNode?)new JsonObject { ["type"] = "text", ["text"] = new JsonObject { ["content"] = new string(part) } }).ToArray());

    private static List<JsonNode> Paragraphs(string? text) =>
        (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(line => (JsonNode)new JsonObject { ["object"] = "block", ["type"] = "paragraph", ["paragraph"] = new JsonObject { ["rich_text"] = RichText(line) } })
            .ToList();

    private static string? PlainText(JsonNode? richText) =>
        richText is JsonArray parts && parts.Count > 0 ? string.Concat(parts.Select(p => ConnectorJson.Text(p?["plain_text"]))) : null;
}

/// <summary>Notion's API, shared by its step and its agent tool.</summary>
public sealed class NotionService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(NotionOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
