using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>GitHub's REST API (version 2026-03-10, read 2026-11-11): issues, their comments, pull requests, searches.</summary>
public static partial class GitHubOperations
{
    public const string TemplateId = "github";

    internal const string Repositories = "repositories";

    private static readonly ConnectorPagination Pages = new(string.Empty, string.Empty, "page", "per_page", 100) { PageNumber = true };

    private static readonly ConnectorField Repository = new("repository", "The repository, as owner/name", Place: ConnectorFieldPlace.None) { Required = true, List = Repositories, Placeholder = "acme/website" };
    private static readonly ConnectorField Number = new("issue_number", "The issue's number", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Title = new("title", "The title", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Body = new("body", "The text, in Markdown", ConnectorFieldKind.LongText, ConnectorFieldPlace.None);
    private static readonly ConnectorField Labels = new("labels", "Labels, separated by commas", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Assignees = new("assignees", "The people it is assigned to: their GitHub logins, separated by commas", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField State = new("state", "Which ones", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { DefaultValue = "open", Choices = [("open", "Open"), ("closed", "Closed"), ("all", "All")] };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "github",
        DisplayName = "GitHub",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.github.com",
        Headers = new Dictionary<string, string> { ["Accept"] = "application/vnd.github+json", ["X-GitHub-Api-Version"] = "2026-03-10", ["User-Agent"] = "Agentivity" },
        ConnectionTest = new ConnectorSessionTest("user", answer => $"Connected to GitHub as {ConnectorJson.Text(answer?["login"]) ?? "this account"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = Repositories,
                Path = "user/repos",
                Query = new Dictionary<string, string> { ["sort"] = "pushed" },
                Pagination = Pages,
                ValuePath = "full_name",
                Label = item => ConnectorJson.Text(item["full_name"]),
            },
        ],
        Resources =
        [
            new ConnectorResource(
                "issue",
                "Issue",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Opens an issue in a repository.",
                        Fields = [Repository, Title with { Required = true }, Body, Labels, Assignees],
                        Run = (call, ct) => SendAsync(call, HttpMethod.Post, "issues", Issue(call), ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes an issue, or closes or reopens it. What is left empty stays as it is.",
                        Fields = [Repository, Number, Title, Body, Labels, Assignees, new ConnectorField("new_state", "Open or close it", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("open", "Open"), ("closed", "Closed")] }],
                        Run = (call, ct) =>
                        {
                            JsonObject issue = Issue(call);
                            if (call.Inputs.Text("new_state") is { } state)
                                issue["state"] = state;
                            return issue.Count > 0 ? SendAsync(call, HttpMethod.Patch, $"issues/{IssueNumber(call)}", issue, ct) : throw new ConnectorException("Nothing to change: give a title, a text, labels, people or a state.");
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an issue.", Fields = [Repository, Number], ReadOnly = true, Run = (call, ct) => SendAsync(call, HttpMethod.Get, $"issues/{IssueNumber(call)}", null, ct) },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a repository's issues, the newest first. GitHub counts pull requests among them.",
                        Fields = [Repository, State, Labels],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["state"] = call.Inputs.Text("state") ?? "open" };
                            if (call.Inputs.Text("labels") is { } labels)
                                query["labels"] = labels;
                            return PageAsync(call, RepoPath(call, "issues"), query, Pages, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "comment",
                        Label = "Comment",
                        Description = "Adds a comment to an issue or a pull request.",
                        Fields = [Repository, Number, new ConnectorField("comment", "The comment, in Markdown", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = (call, ct) => SendAsync(call, HttpMethod.Post, $"issues/{IssueNumber(call)}/comments", new JsonObject { ["body"] = call.Inputs.Require("comment") }, ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds issues and pull requests with GitHub's search words. GitHub gives at most 1,000.",
                        Fields = [new ConnectorField("search_query", "GitHub's search words: repo:acme/website is:issue is:open label:bug", Place: ConnectorFieldPlace.None) { Required = true }],
                        Pagination = Pages with { ItemsPath = "items", MaxItems = 1000 },
                        ReadOnly = true,
                        Run = (call, ct) => PageAsync(call, "search/issues", new Dictionary<string, string> { ["q"] = call.Inputs.Require("search_query") }, Pages with { ItemsPath = "items", MaxItems = 1000 }, ct),
                    },
                ]
            ),
            new ConnectorResource(
                "pull_request",
                "Pull request",
                [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a repository's pull requests, the newest first.", Fields = [Repository, State], Pagination = Pages, ReadOnly = true, Run = (call, ct) => PageAsync(call, RepoPath(call, "pulls"), new Dictionary<string, string> { ["state"] = call.Inputs.Text("state") ?? "open" }, Pages, ct) }]
            ),
        ],
    };

    // owner/name, each part placed in the address as it is.
    private static string RepoPath(ConnectorCall call, string rest)
    {
        string given = call.Inputs.Require("repository").Trim().Trim('/');
        Match match = RepositoryName().Match(given.Replace("https://github.com/", string.Empty, StringComparison.OrdinalIgnoreCase));
        return match.Success ? $"repos/{match.Groups[1].Value}/{match.Groups[2].Value}/{rest}" : throw new ConnectorException($"'{given}' is not a repository: write it as owner/name.");
    }

    [GeneratedRegex(@"^([A-Za-z0-9-]+)/([A-Za-z0-9._-]+)$")]
    private static partial Regex RepositoryName();

    private static int IssueNumber(ConnectorCall call) => call.Inputs.Number("issue_number") is int number and > 0 ? number : throw new ConnectorException("An issue's number is a whole number above 0.");

    private static JsonObject Issue(ConnectorCall call)
    {
        JsonObject issue = [];
        if (call.Inputs.Text("title") is { } title)
            issue["title"] = title;
        if (call.Inputs.Text("body") is { } body)
            issue["body"] = body;
        if (call.Inputs.Text("labels") is { } labels)
            issue["labels"] = EmailConnectors.List(labels);
        if (call.Inputs.Text("assignees") is { } assignees)
            issue["assignees"] = EmailConnectors.List(assignees);
        return issue;
    }

    private static async Task<ConnectorOutcome> SendAsync(ConnectorCall call, HttpMethod method, string rest, JsonObject? body, CancellationToken ct) =>
        new((await call.Session.SendAsync(method, RepoPath(call, rest), null, body, retryAll: method == HttpMethod.Get, ct).ConfigureAwait(false))?.DeepClone(), 1);

    private static Task<ConnectorOutcome> PageAsync(ConnectorCall call, string path, Dictionary<string, string> query, ConnectorPagination pages, CancellationToken ct) =>
        call.Session.PaginateAsync(HttpMethod.Get, path, query, null, pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300 || reply.Json is not JsonObject answer)
            return null;
        string? said = ConnectorJson.Text(answer["message"]);
        string? why = ConnectorJson.Text(answer["errors"]?[0]?["message"]) ?? ConnectorJson.Text(answer["errors"]?[0]?["code"]);
        return reply.Status switch
        {
            401 => "GitHub refused the token. Check that it is complete and has not expired.",
            404 => "GitHub cannot find this, or the token cannot reach it: a fine-grained token sees only the repositories it was given.",
            403 when said?.Contains("rate limit", StringComparison.OrdinalIgnoreCase) == true => "GitHub's limit of calls for this token is reached. Try again later.",
            _ => said is null ? null : why is null ? $"GitHub: {said}" : $"GitHub: {said} ({why})",
        };
    }
}

/// <summary>Linear's GraphQL API (read 2026-11-11), with a personal API key: issues by team, their state, their comments.</summary>
public static class LinearOperations
{
    public const string TemplateId = "linear";

    internal const string Teams = "teams";

    private const string IssueFields = "id identifier title description url priority createdAt updatedAt state { name type } assignee { name email } team { key name }";

    private static readonly ConnectorField Issue = new("issue", "The issue: its identifier, such as ENG-123", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Priority = new("priority", "Its priority", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("1", "Urgent"), ("2", "High"), ("3", "Medium"), ("4", "Low"), ("0", "No priority")] };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "linear",
        DisplayName = "Linear",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.linear.app",

        // A personal API key goes as it is, without "Bearer".
        Auth = ConnectorAuth.InHeader("Authorization"),
        ConnectionTest = new ConnectorSessionTest("graphql", answer => $"Connected to Linear as {ConnectorJson.Text(answer?["data"]?["viewer"]?["name"]) ?? "this account"}.") { Body = new JsonObject { ["query"] = "query { viewer { name } }" } },
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = Teams,
                Method = HttpMethod.Post,
                Path = "graphql",
                Body = new JsonObject { ["query"] = "query { teams(first: 250) { nodes { id name key } } }" },
                Pagination = new ConnectorPagination("data.teams.nodes", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems),
                ValuePath = "id",
                Label = item => $"{ConnectorJson.Text(item["name"])} ({ConnectorJson.Text(item["key"])})",
            },
        ],
        Resources =
        [
            new ConnectorResource(
                "issue",
                "Issue",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Creates an issue in a team, in its first backlog state.",
                        Fields =
                        [
                            new ConnectorField("team", "The team", Place: ConnectorFieldPlace.None) { Required = true, List = Teams },
                            new ConnectorField("title", "The title", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("description", "The description, in Markdown", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            Priority,
                        ],
                        Run = CreateAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes an issue's title, description, priority or state. What is left empty stays as it is.",
                        Fields =
                        [
                            Issue,
                            new ConnectorField("title", "The title", Place: ConnectorFieldPlace.None),
                            new ConnectorField("description", "The description, in Markdown", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            Priority,
                            new ConnectorField("state", "The state to move it to, by its name in the team: In Progress, Done", Place: ConnectorFieldPlace.None),
                        ],
                        Run = UpdateAsync,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an issue.", Fields = [Issue], ReadOnly = true, Run = GetAsync },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists issues, the most recently changed first, of a team or all of them.",
                        Fields = [new ConnectorField("team", "The team", Place: ConnectorFieldPlace.None) { List = Teams }],
                        Pagination = new ConnectorPagination("data.issues.nodes", "data.issues.pageInfo.endCursor", "after", "first", 100),
                        ReadOnly = true,
                        Run = ListAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "comment",
                        Label = "Comment",
                        Description = "Adds a comment to an issue.",
                        Fields = [Issue, new ConnectorField("comment", "The comment, in Markdown", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = CommentAsync,
                    },
                ]
            ),
        ],
    };

    private static async Task<JsonNode?> QueryAsync(ConnectorCall call, string query, JsonObject variables, bool reads, CancellationToken ct) =>
        (await call.Session.SendAsync(HttpMethod.Post, "graphql", null, new JsonObject { ["query"] = query, ["variables"] = variables }, retryAll: reads, ct).ConfigureAwait(false))?["data"];

    private static int? PriorityOf(ConnectorCall call) => call.Inputs.Text("priority") is { } p && int.TryParse(p, out int priority) ? priority : null;

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, CancellationToken ct)
    {
        JsonObject input = new() { ["teamId"] = call.Inputs.Require("team"), ["title"] = call.Inputs.Require("title") };
        if (call.Inputs.Text("description") is { } description)
            input["description"] = description;
        if (PriorityOf(call) is { } priority)
            input["priority"] = priority;
        JsonNode? data = await QueryAsync(call, $"mutation($input: IssueCreateInput!) {{ issueCreate(input: $input) {{ success issue {{ {IssueFields} }} }} }}", new JsonObject { ["input"] = input }, reads: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome(data?["issueCreate"]?["issue"]?.DeepClone(), 1);
    }

    private static async Task<JsonNode?> IssueAsync(ConnectorCall call, CancellationToken ct)
    {
        JsonNode? data = await QueryAsync(call, $"query($id: String!) {{ issue(id: $id) {{ {IssueFields} }} }}", new JsonObject { ["id"] = call.Inputs.Require("issue") }, reads: true, ct).ConfigureAwait(false);
        return data?["issue"] ?? throw new ConnectorException($"Linear cannot find the issue '{call.Inputs.Require("issue")}'.");
    }

    private static async Task<ConnectorOutcome> GetAsync(ConnectorCall call, CancellationToken ct) => new((await IssueAsync(call, ct).ConfigureAwait(false)).DeepClone(), 1);

    private static async Task<ConnectorOutcome> UpdateAsync(ConnectorCall call, CancellationToken ct)
    {
        JsonObject input = [];
        if (call.Inputs.Text("title") is { } title)
            input["title"] = title;
        if (call.Inputs.Text("description") is { } description)
            input["description"] = description;
        if (PriorityOf(call) is { } priority)
            input["priority"] = priority;
        if (call.Inputs.Text("state") is { } state)
        {
            // A state is named in the issue's team: its ID is found there.
            JsonNode issue = await IssueAsync(call, ct).ConfigureAwait(false);
            JsonNode? data = await QueryAsync(call, "query($key: String!) { teams(filter: { key: { eq: $key } }) { nodes { states { nodes { id name } } } } }", new JsonObject { ["key"] = ConnectorJson.Text(issue["team"]?["key"]) }, reads: true, ct).ConfigureAwait(false);
            JsonArray states = data?["teams"]?["nodes"]?[0]?["states"]?["nodes"] as JsonArray ?? [];
            input["stateId"] = states.FirstOrDefault(s => string.Equals(ConnectorJson.Text(s?["name"]), state, StringComparison.OrdinalIgnoreCase))?["id"]?.DeepClone()
                ?? throw new ConnectorException($"The team has no state '{state}'. Its states: {string.Join(", ", states.Select(s => ConnectorJson.Text(s?["name"])))}.");
        }

        if (input.Count == 0)
            throw new ConnectorException("Nothing to change: give a title, a description, a priority or a state.");
        JsonNode? updated = await QueryAsync(call, $"mutation($id: String!, $input: IssueUpdateInput!) {{ issueUpdate(id: $id, input: $input) {{ success issue {{ {IssueFields} }} }} }}", new JsonObject { ["id"] = call.Inputs.Require("issue"), ["input"] = input }, reads: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome(updated?["issueUpdate"]?["issue"]?.DeepClone(), 1);
    }

    private static async Task<ConnectorOutcome> ListAsync(ConnectorCall call, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        JsonObject filter = call.Inputs.Text("team") is { } team ? new JsonObject { ["team"] = new JsonObject { ["id"] = new JsonObject { ["eq"] = team } } } : [];
        JsonArray issues = [];
        string? after = null;
        while (true)
        {
            JsonObject variables = new() { ["first"] = Math.Min(100, wanted - issues.Count), ["filter"] = filter.DeepClone() };
            if (after is not null)
                variables["after"] = after;
            JsonNode? data = await QueryAsync(call, $"query($first: Int!, $after: String, $filter: IssueFilter) {{ issues(first: $first, after: $after, filter: $filter, orderBy: updatedAt) {{ nodes {{ {IssueFields} }} pageInfo {{ hasNextPage endCursor }} }} }}", variables, reads: true, ct).ConfigureAwait(false);
            foreach (JsonNode? issue in data?["issues"]?["nodes"] as JsonArray ?? [])
                issues.Add(issue?.DeepClone());
            bool more = data?["issues"]?["pageInfo"]?["hasNextPage"] is JsonValue next && next.TryGetValue(out bool yes) && yes;
            after = ConnectorJson.Text(data?["issues"]?["pageInfo"]?["endCursor"]);
            if (!more || after is null || issues.Count >= wanted)
                return new ConnectorOutcome(issues, issues.Count, more);
        }
    }

    private static async Task<ConnectorOutcome> CommentAsync(ConnectorCall call, CancellationToken ct)
    {
        string id = ConnectorJson.Text((await IssueAsync(call, ct).ConfigureAwait(false))["id"]) ?? throw new ConnectorException("Linear gave the issue no ID.");
        JsonNode? data = await QueryAsync(call, "mutation($input: CommentCreateInput!) { commentCreate(input: $input) { success comment { id body url } } }", new JsonObject { ["input"] = new JsonObject { ["issueId"] = id, ["body"] = call.Inputs.Require("comment") } }, reads: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome(data?["commentCreate"]?["comment"]?.DeepClone(), 1);
    }

    // GraphQL says a refusal in errors[], even in a 200.
    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Json?["errors"] is not JsonArray { Count: > 0 } errors)
            return reply.Status is 401 or 400 && reply.Json is null ? "Linear refused the API key. Copy it again from Settings, Account, Security & access." : null;
        string? said = ConnectorJson.Text(errors[0]?["message"]);
        return ConnectorJson.Text(errors[0]?["extensions"]?["code"]) switch
        {
            "RATELIMITED" => "Linear's limit of calls for this key is reached. Try again later.",
            "AUTHENTICATION_ERROR" => "Linear refused the API key. Copy it again from Settings, Account, Security & access.",
            _ => $"Linear: {said}",
        };
    }
}

/// <summary>Trello's REST API (read 2026-11-11), with an API key and a token sent in the address (never logged): cards on boards.</summary>
public static class TrelloOperations
{
    public const string TemplateId = "trello";

    private const string Boards = "boards";
    private const string BoardLists = "lists";

    private static readonly ConnectorPagination Whole = new(string.Empty, string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems);

    private static readonly ConnectorField Board = new("board", "The board, to choose its list from a list", Place: ConnectorFieldPlace.None) { List = Boards };
    private static readonly ConnectorField Card = new("card_id", "The card's ID, or the short ID in its address", Place: ConnectorFieldPlace.Path) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "trello",
        DisplayName = "Trello",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.trello.com/1",
        Auth = ConnectorAuth.InQuery(new Dictionary<string, string> { ["key"] = "api_key", ["token"] = "token" }),
        ConnectionTest = new ConnectorSessionTest("members/me?fields=fullName,username", answer => $"Connected to Trello as {ConnectorJson.Text(answer?["fullName"]) ?? ConnectorJson.Text(answer?["username"]) ?? "this account"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = Boards, Path = "members/me/boards", Query = new Dictionary<string, string> { ["fields"] = "name", ["filter"] = "open" }, Pagination = Whole, ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
            new ConnectorList { Id = BoardLists, Path = "boards/{board}/lists", DependsOn = "board", Query = new Dictionary<string, string> { ["fields"] = "name" }, Pagination = Whole, ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
        ],
        Resources =
        [
            new ConnectorResource(
                "card",
                "Card",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a card to a list.",
                        Method = HttpMethod.Post,
                        Path = "cards",
                        Fields =
                        [
                            Board,
                            new ConnectorField("list", "The list") { Required = true, List = BoardLists, Target = "idList" },
                            new ConnectorField("name", "The card's title") { Required = true },
                            new ConnectorField("description", "Its description", ConnectorFieldKind.LongText) { Target = "desc" },
                            new ConnectorField("due", "When it is due: 2026-11-14T17:00:00Z"),
                            new ConnectorField("position", "Where it goes in the list", ConnectorFieldKind.Choice) { Target = "pos", Choices = [("top", "On top"), ("bottom", "At the bottom")] },
                        ],
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a card, moves it to another list, marks it done or archives it. What is left empty stays as it is.",
                        Method = HttpMethod.Put,
                        Path = "cards/{card_id}",
                        Fields =
                        [
                            Card,
                            Board,
                            new ConnectorField("list", "The list") { List = BoardLists, Target = "idList" },
                            new ConnectorField("name", "The card's title"),
                            new ConnectorField("description", "Its description", ConnectorFieldKind.LongText) { Target = "desc" },
                            new ConnectorField("due", "When it is due: 2026-11-14T17:00:00Z"),
                            new ConnectorField("done", "Its due date is done", ConnectorFieldKind.Boolean) { Target = "dueComplete" },
                            new ConnectorField("archived", "Archive it", ConnectorFieldKind.Boolean) { Target = "closed" },
                        ],
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a card.", Path = "cards/{card_id}", Fields = [Card] },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the cards of a list, up to 1,000.",
                        Path = "lists/{list}/cards",
                        Fields = [Board, new ConnectorField("list", "The list", Place: ConnectorFieldPlace.Path) { Required = true, List = BoardLists, Target = "list" }],
                    },
                    new ConnectorOperation
                    {
                        Id = "comment",
                        Label = "Comment",
                        Description = "Adds a comment to a card.",
                        Method = HttpMethod.Post,
                        Path = "cards/{card_id}/actions/comments",
                        Fields = [Card, new ConnectorField("comment", "The comment", ConnectorFieldKind.LongText, ConnectorFieldPlace.Query) { Required = true, Target = "text" }],
                    },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a card for good. To keep it out of sight, archive it instead.", Method = HttpMethod.Delete, Path = "cards/{card_id}", Fields = [Card] },
                ]
            ),
        ],
    };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string said = ConnectorJson.Text(reply.Json?["message"]) ?? reply.Text.Trim();
        return reply.Status switch
        {
            401 => "Trello refused the key or the token. Make the token again from the key's page, and copy both.",
            404 => "Trello cannot find this card, list or board, or the token cannot reach it.",
            _ => said.Length == 0 ? null : $"Trello: {said}",
        };
    }
}

/// <summary>
/// Jira Cloud's REST API v3 (its OpenAPI read 2026-11-11), on the customer's own site, with an email address and an API token.
/// Texts go in Atlassian Document Format: each line a paragraph.
/// </summary>
public static class JiraOperations
{
    public const string TemplateId = "jira";

    private const string Projects = "projects";
    private const string IssueTypes = "issue_types";

    private const string Shown = "summary,status,assignee,priority,issuetype,labels,created,updated";

    private static readonly ConnectorField Issue = new("issue", "The issue's key, such as ENG-42", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Summary = new("summary", "The summary", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Description = new("description", "The description: each line a paragraph", ConnectorFieldKind.LongText, ConnectorFieldPlace.None);
    private static readonly ConnectorField Labels = new("labels", "Labels, separated by commas (no spaces in a label)", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField MoreFields = new("fields", "Any other fields, by Jira ID: {\"priority\": {\"name\": \"High\"}, \"customfield_10010\": 5}", ConnectorFieldKind.Json, ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "jira",
        DisplayName = "Jira",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://atlassian.net",
        Site = new ConnectorSite("site", ".atlassian.net", "/rest/api/3"),
        Auth = ConnectorAuth.Basic("email"),
        ConnectionTest = new ConnectorSessionTest("myself", answer => $"Connected to Jira as {ConnectorJson.Text(answer?["displayName"]) ?? ConnectorJson.Text(answer?["emailAddress"]) ?? "this account"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = Projects, Path = "project/search", Pagination = new ConnectorPagination("values", string.Empty, "startAt", "maxResults", 100) { Offset = true }, ValuePath = "id", Label = item => $"{ConnectorJson.Text(item["name"])} ({ConnectorJson.Text(item["key"])})" },
            new ConnectorList { Id = IssueTypes, Path = "issuetype/project?projectId={project}", DependsOn = "project", Pagination = new ConnectorPagination(string.Empty, string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
        ],
        Resources =
        [
            new ConnectorResource(
                "issue",
                "Issue",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Creates an issue in a project.",
                        Fields =
                        [
                            new ConnectorField("project", "The project", Place: ConnectorFieldPlace.None) { Required = true, List = Projects },
                            new ConnectorField("issue_type", "The issue's type: Task, Bug, Story…", Place: ConnectorFieldPlace.None) { Required = true, List = IssueTypes },
                            Summary with { Required = true },
                            Description,
                            Labels,
                            MoreFields,
                        ],
                        Run = CreateAsync,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an issue.", Fields = [Issue], ReadOnly = true, Run = GetAsync },
                    new ConnectorOperation { Id = "update", Label = "Update", Description = "Changes an issue's summary, description, labels or other fields. What is left empty stays as it is.", Fields = [Issue, Summary, Description, Labels, MoreFields], Run = UpdateAsync },
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds issues with JQL, Jira's query language.",
                        Fields = [new ConnectorField("jql", "The JQL: project = ENG AND status != Done ORDER BY updated DESC", Place: ConnectorFieldPlace.None) { Required = true }],
                        Pagination = new ConnectorPagination("issues", "nextPageToken", "nextPageToken", "maxResults", 100),
                        ReadOnly = true,
                        Run = (call, ct) => call.Session.PaginateAsync(HttpMethod.Get, "search/jql", new Dictionary<string, string> { ["jql"] = call.Inputs.Require("jql"), ["fields"] = Shown }, null, new ConnectorPagination("issues", "nextPageToken", "nextPageToken", "maxResults", 100), call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "transition",
                        Label = "Move",
                        Description = "Moves an issue along its workflow, by the transition's name: Start progress, Done.",
                        Fields = [Issue, new ConnectorField("transition", "The transition's name, as Jira shows it on the issue, or its ID", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = TransitionAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "comment",
                        Label = "Comment",
                        Description = "Adds a comment to an issue.",
                        Fields = [Issue, new ConnectorField("comment", "The comment: each line a paragraph", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) => new((await call.Session.SendAsync(HttpMethod.Post, $"{IssuePath(call)}/comment", null, new JsonObject { ["body"] = Document(call.Inputs.Require("comment")) }, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1),
                    },
                ]
            ),
        ],
    };

    /// <summary>Plain text as Atlassian Document Format: each line a paragraph, an empty line an empty paragraph.</summary>
    public static JsonObject Document(string text) =>
        new()
        {
            ["version"] = 1,
            ["type"] = "doc",
            ["content"] = new JsonArray([.. text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').Select(line => (JsonNode)new JsonObject
            {
                ["type"] = "paragraph",
                ["content"] = line.Length == 0 ? new JsonArray() : new JsonArray(new JsonObject { ["type"] = "text", ["text"] = line }),
            })]),
        };

    private static string IssuePath(ConnectorCall call) => $"issue/{Uri.EscapeDataString(call.Inputs.Require("issue"))}";

    private static JsonObject Fields(ConnectorCall call)
    {
        JsonObject fields = call.Inputs.Json("fields") is JsonObject more ? (JsonObject)more.DeepClone() : [];
        if (call.Inputs.Text("summary") is { } summary)
            fields["summary"] = summary;
        if (call.Inputs.Text("description") is { } description)
            fields["description"] = Document(description);
        if (call.Inputs.Text("labels") is { } labels)
            fields["labels"] = EmailConnectors.List(labels);
        return fields;
    }

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, CancellationToken ct)
    {
        JsonObject fields = Fields(call);
        fields["project"] = new JsonObject { ["id"] = call.Inputs.Require("project") };
        fields["issuetype"] = new JsonObject { ["id"] = call.Inputs.Require("issue_type") };
        JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "issue", null, new JsonObject { ["fields"] = fields }, retryAll: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome(made?.DeepClone(), 1);
    }

    private static async Task<ConnectorOutcome> GetAsync(ConnectorCall call, CancellationToken ct) =>
        new((await call.Session.SendAsync(HttpMethod.Get, IssuePath(call), new Dictionary<string, string> { ["fields"] = $"{Shown},description" }, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1);

    private static async Task<ConnectorOutcome> UpdateAsync(ConnectorCall call, CancellationToken ct)
    {
        JsonObject fields = Fields(call);
        if (fields.Count == 0)
            throw new ConnectorException("Nothing to change: give a summary, a description, labels or fields.");
        _ = await call.Session.SendAsync(HttpMethod.Put, IssuePath(call), null, new JsonObject { ["fields"] = fields }, retryAll: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome(new JsonObject { ["updated"] = call.Inputs.Require("issue") }, 1);
    }

    private static async Task<ConnectorOutcome> TransitionAsync(ConnectorCall call, CancellationToken ct)
    {
        string wanted = call.Inputs.Require("transition");
        JsonNode? offered = await call.Session.SendAsync(HttpMethod.Get, $"{IssuePath(call)}/transitions", null, null, retryAll: true, ct).ConfigureAwait(false);
        JsonArray transitions = offered?["transitions"] as JsonArray ?? [];
        JsonNode? chosen = transitions.FirstOrDefault(t => string.Equals(ConnectorJson.Text(t?["name"]), wanted, StringComparison.OrdinalIgnoreCase) || ConnectorJson.Text(t?["id"]) == wanted)
            ?? throw new ConnectorException($"The issue cannot take '{wanted}' now. Its transitions: {string.Join(", ", transitions.Select(t => ConnectorJson.Text(t?["name"])))}.");
        _ = await call.Session.SendAsync(HttpMethod.Post, $"{IssuePath(call)}/transitions", null, new JsonObject { ["transition"] = new JsonObject { ["id"] = chosen["id"]?.DeepClone() } }, retryAll: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome(new JsonObject { ["issue"] = call.Inputs.Require("issue"), ["transition"] = chosen["name"]?.DeepClone(), ["to"] = chosen["to"]?["name"]?.DeepClone() }, 1);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        if (reply.Status == 401)
            return "Jira refused the email address or the API token. Check both, and that the token has not expired: Atlassian tokens last a year at most.";
        if (reply.Json is not JsonObject answer)
            return null;
        IEnumerable<string> messages = (answer["errorMessages"] as JsonArray ?? []).Select(m => ConnectorJson.Text(m)).OfType<string>()
            .Concat((answer["errors"] as JsonObject ?? []).Select(e => $"{e.Key}: {ConnectorJson.Text(e.Value)}"));
        string said = string.Join(" ", messages);
        return said.Length == 0 ? null : $"Jira: {said}";
    }
}

public sealed class GitHubService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GitHubOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

public sealed class LinearService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(LinearOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

public sealed class TrelloService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(TrelloOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

public sealed class JiraService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(JiraOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
