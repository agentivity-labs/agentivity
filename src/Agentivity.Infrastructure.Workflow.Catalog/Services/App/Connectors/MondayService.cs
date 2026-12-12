using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// monday.com's GraphQL API, version 2026-10 (read 2026-11-13), with a personal API token sent as it is: boards, their groups, items
/// and updates (comments). An item's columns are set by column ID with a JSON object, as monday writes them: {"status": {"label":
/// "Done"}, "date4": {"date": "2026-11-20"}, "text": "Hello"}. monday answers 200 even when it refuses: the failure is in errors.
/// </summary>
public static class MondayOperations
{
    public const string TemplateId = "monday";
    internal const string Boards = "boards";

    private const int ItemsPageSize = 500;
    private const string ItemFields = "id name state created_at updated_at url group { id title } board { id name } column_values { id text value column { title } }";

    private static readonly ConnectorField Board = new("board_id", "The board", Place: ConnectorFieldPlace.None) { Required = true, List = Boards };
    private static readonly ConnectorField ItemId = new("item_id", "The item: its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Columns = new("column_values", "Column values, by column ID: {\"status\": {\"label\": \"Done\"}, \"date4\": {\"date\": \"2026-11-20\"}}", ConnectorFieldKind.Json, ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "monday",
        DisplayName = "monday.com",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.monday.com",
        Auth = ConnectorAuth.InHeader("Authorization"),
        Headers = new Dictionary<string, string> { ["API-Version"] = "2026-10" },
        ConnectionTest = new ConnectorSessionTest("v2", answer => $"Connected to monday.com as {ConnectorJson.Text(answer?["data"]?["me"]?["name"]) ?? "this account"}{(ConnectorJson.Text(answer?["data"]?["me"]?["account"]?["name"]) is { } account ? $" ({account})" : "")}.")
        {
            Body = new JsonObject { ["query"] = "query { me { name account { name } } }" },
        },
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = Boards,
                Method = HttpMethod.Post,
                Path = "v2",
                Body = new JsonObject { ["query"] = "query { boards(limit: 500, state: active, order_by: used_at) { id name } }" },
                Pagination = new ConnectorPagination("data.boards", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems),
                ValuePath = "id",
                Label = item => ConnectorJson.Text(item["name"]),
            },
        ],
        Resources =
        [
            new ConnectorResource(
                "board",
                "Board",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the active boards, the most used first: their ID, name and the items' count.",
                        ReadOnly = true,
                        Run = async (call, ct) => Many(await QueryAsync(call.Session, "query { boards(limit: 500, state: active, order_by: used_at) { id name description items_count workspace { name } } }", null, ct).ConfigureAwait(false), "boards"),
                    },
                    new ConnectorOperation
                    {
                        Id = "columns",
                        Label = "List columns",
                        Description = "Lists a board's columns and groups: their ID, title and type, which an item's values and groups use.",
                        Fields = [Board],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            JsonNode? data = await QueryAsync(call.Session, "query ($board: [ID!]) { boards(ids: $board) { columns { id title type settings_str } groups { id title } } }", new JsonObject { ["board"] = new JsonArray(call.Inputs.Require("board_id")) }, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(data?["boards"]?[0]?.DeepClone() ?? throw new ConnectorException("monday.com cannot find this board."), 1);
                        },
                    },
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
                        Description = "Lists a board's items, with their group and every column's value as text.",
                        Fields = [Board],
                        Pagination = new ConnectorPagination("items", "cursor", "cursor", "limit", ItemsPageSize),
                        ReadOnly = true,
                        Run = ItemsAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads an item: its name, group, board, every column's value and its address.",
                        Fields = [ItemId],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            JsonNode? data = await QueryAsync(call.Session, $"query ($item: [ID!]) {{ items(ids: $item) {{ {ItemFields} }} }}", new JsonObject { ["item"] = new JsonArray(call.Inputs.Require("item_id")) }, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(data?["items"]?[0]?.DeepClone() ?? throw new ConnectorException("monday.com cannot find this item, or the token's person cannot see it."), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds an item to a board, in a group when one is given (the first group otherwise), with column values.",
                        Fields = [Board, new ConnectorField("item_name", "The item's name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("group_id", "The group: its ID, as List columns gives it", Place: ConnectorFieldPlace.None), Columns],
                        Run = async (call, ct) =>
                        {
                            JsonObject variables = new() { ["board"] = call.Inputs.Require("board_id"), ["name"] = call.Inputs.Require("item_name"), ["group"] = call.Inputs.Text("group_id"), ["columns"] = ColumnsOf(call) };
                            JsonNode? data = await QueryAsync(call.Session, $"mutation ($board: ID!, $name: String!, $group: String, $columns: JSON) {{ create_item(board_id: $board, item_name: $name, group_id: $group, column_values: $columns, create_labels_if_missing: true) {{ {ItemFields} }} }}", variables, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(data?["create_item"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes an item's column values, and its name when one is given. The columns not given stay as they are.",
                        Fields = [Board, ItemId, new ConnectorField("new_name", "Its new name", Place: ConnectorFieldPlace.None), Columns],
                        Run = async (call, ct) =>
                        {
                            JsonObject columns = call.Inputs.Json("column_values") as JsonObject ?? [];
                            if (call.Inputs.Text("new_name") is { } name)
                                columns["name"] = name;
                            if (columns.Count == 0)
                                throw new ConnectorException("Nothing to change: give column values or a new name.");
                            JsonObject variables = new() { ["board"] = call.Inputs.Require("board_id"), ["item"] = call.Inputs.Require("item_id"), ["columns"] = columns.ToJsonString() };
                            JsonNode? data = await QueryAsync(call.Session, $"mutation ($board: ID!, $item: ID!, $columns: JSON!) {{ change_multiple_column_values(board_id: $board, item_id: $item, column_values: $columns, create_labels_if_missing: true) {{ {ItemFields} }} }}", variables, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(data?["change_multiple_column_values"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "move",
                        Label = "Move to group",
                        Description = "Moves an item to another group of its board.",
                        Fields = [ItemId, new ConnectorField("group_id", "The group: its ID, as List columns gives it", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) => new ConnectorOutcome((await QueryAsync(call.Session, "mutation ($item: ID!, $group: String!) { move_item_to_group(item_id: $item, group_id: $group) { id name group { id title } } }", new JsonObject { ["item"] = call.Inputs.Require("item_id"), ["group"] = call.Inputs.Require("group_id") }, ct).ConfigureAwait(false))?["move_item_to_group"]?.DeepClone(), 1),
                    },
                    new ConnectorOperation
                    {
                        Id = "archive",
                        Label = "Archive",
                        Description = "Archives an item: monday.com keeps it 30 days among the archived, where it can be restored.",
                        Fields = [ItemId],
                        Run = async (call, ct) => new ConnectorOutcome((await QueryAsync(call.Session, "mutation ($item: ID!) { archive_item(item_id: $item) { id } }", new JsonObject { ["item"] = call.Inputs.Require("item_id") }, ct).ConfigureAwait(false))?["archive_item"]?.DeepClone(), 1),
                    },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete",
                        Description = "Deletes an item. monday.com keeps it 30 days in its trash.",
                        Fields = [ItemId],
                        Run = async (call, ct) => new ConnectorOutcome((await QueryAsync(call.Session, "mutation ($item: ID!) { delete_item(item_id: $item) { id } }", new JsonObject { ["item"] = call.Inputs.Require("item_id") }, ct).ConfigureAwait(false))?["delete_item"]?.DeepClone(), 1),
                    },
                ]
            ),
            new ConnectorResource(
                "update",
                "Update (comment)",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Add",
                        Description = "Writes an update on an item, as the token's person: a comment the item's subscribers see.",
                        Fields = [ItemId, new ConnectorField("text", "The update; HTML is allowed", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) => new ConnectorOutcome((await QueryAsync(call.Session, "mutation ($item: ID!, $body: String!) { create_update(item_id: $item, body: $body) { id body created_at } }", new JsonObject { ["item"] = call.Inputs.Require("item_id"), ["body"] = call.Inputs.Require("text") }, ct).ConfigureAwait(false))?["create_update"]?.DeepClone(), 1),
                    },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists an item's updates, the newest first, with who wrote them.",
                        Fields = [ItemId],
                        ReadOnly = true,
                        Run = async (call, ct) => Many((await QueryAsync(call.Session, "query ($item: [ID!]) { items(ids: $item) { updates(limit: 100) { id text_body created_at creator { name } } } }", new JsonObject { ["item"] = new JsonArray(call.Inputs.Require("item_id")) }, ct).ConfigureAwait(false))?["items"]?[0], "updates"),
                    },
                ]
            ),
        ],
    };

    /// <summary>Sends a query or a mutation and gives its data; a refusal said in errors is thrown, as a failure is.</summary>
    internal static async Task<JsonNode?> QueryAsync(ConnectorSession session, string query, JsonObject? variables, CancellationToken ct)
    {
        JsonObject body = new() { ["query"] = query };
        if (variables is not null)
            body["variables"] = variables;
        JsonNode? answer = await session.SendAsync(HttpMethod.Post, "v2", null, body, retryAll: query.StartsWith("query", StringComparison.Ordinal), ct).ConfigureAwait(false);
        return answer?["data"];
    }

    private static ConnectorOutcome Many(JsonNode? data, string name) =>
        data?[name] is JsonArray list ? new ConnectorOutcome(list.DeepClone(), list.Count) : new ConnectorOutcome(new JsonArray(), 0);

    private static string? ColumnsOf(ConnectorCall call) => call.Inputs.Json("column_values") is JsonObject columns ? columns.ToJsonString() : null;

    // The first page comes from the board, the next ones from their cursor, which lasts 60 minutes.
    private static async Task<ConnectorOutcome> ItemsAsync(ConnectorCall call, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        JsonArray items = [];
        string? cursor = null;
        do
        {
            int size = Math.Min(ItemsPageSize, wanted - items.Count);
            JsonNode? page = cursor is null
                ? (await QueryAsync(call.Session, $"query ($board: [ID!], $limit: Int!) {{ boards(ids: $board) {{ items_page(limit: $limit) {{ cursor items {{ {ItemFields} }} }} }} }}", new JsonObject { ["board"] = new JsonArray(call.Inputs.Require("board_id")), ["limit"] = size }, ct).ConfigureAwait(false))?["boards"]?[0]?["items_page"]
                : (await QueryAsync(call.Session, $"query ($cursor: String!, $limit: Int!) {{ next_items_page(cursor: $cursor, limit: $limit) {{ cursor items {{ {ItemFields} }} }} }}", new JsonObject { ["cursor"] = cursor, ["limit"] = size }, ct).ConfigureAwait(false))?["next_items_page"];
            if (page is null && cursor is null)
                throw new ConnectorException("monday.com cannot find this board, or the token's person cannot see it.");
            foreach (JsonNode? item in page?["items"] as JsonArray ?? [])
                items.Add(item?.DeepClone());
            cursor = ConnectorJson.Text(page?["cursor"]);
        }
        while (cursor is not null && items.Count < wanted);

        return new ConnectorOutcome(items, items.Count, HasMore: cursor is not null);
    }

    private static string? Failure(ConnectorReply reply)
    {
        string? said = ConnectorJson.Text(reply.Json?["errors"]?[0]?["message"]) ?? ConnectorJson.Text(reply.Json?["error_message"]);
        if (reply.Status is >= 200 and < 300 && said is null)
            return null;
        return reply.Status switch
        {
            401 => "monday.com refused the token. Copy it again from monday.com: your profile picture, Developers, My access tokens.",
            403 => $"monday.com does not allow this to this token{(said is null ? "" : $": {said}")}.",
            _ => said is null ? ConnectorJson.StatusMessage("monday.com", reply) : $"monday.com: {said}",
        };
    }
}

/// <summary>monday.com's API, shared by its step and its agent tool.</summary>
public sealed class MondayService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(MondayOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
