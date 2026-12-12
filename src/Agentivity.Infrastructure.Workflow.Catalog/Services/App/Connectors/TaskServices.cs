using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Asana's API 1.0 (read 2026-11-12), with a personal access token: projects, their tasks, comments and people. Asana wraps each body
/// and each answer in data.
/// </summary>
public static class AsanaOperations
{
    public const string TemplateId = "asana";
    internal const string Workspaces = "workspaces";
    internal const string Projects = "projects";

    private const string TaskFields = "name,completed,completed_at,due_on,assignee.name,notes,permalink_url,created_at,modified_at,memberships.section.name";

    private static readonly ConnectorPagination Pages = new("data", "next_page.offset", "offset", "limit", 100);

    private static readonly ConnectorField Workspace = new("workspace", "The workspace: its ID (gid)", Place: ConnectorFieldPlace.None) { Required = true, List = Workspaces };
    private static readonly ConnectorField Project = new("project", "The project: its ID (gid), as in its address", Place: ConnectorFieldPlace.None) { Required = true, List = Projects };
    private static readonly ConnectorField TaskId = new("task_id", "The task: its ID (gid), as in its address", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Name = new("name", "The task's name", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Notes = new("notes", "Its description, in plain text", ConnectorFieldKind.LongText, ConnectorFieldPlace.None);
    private static readonly ConnectorField Assignee = new("assignee", "Who does it: an email address, a user's gid, or me", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField DueOn = new("due_on", "Its due day: 2026-11-20", Place: ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "asana",
        DisplayName = "Asana",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://app.asana.com/api/1.0",
        ConnectionTest = new ConnectorSessionTest("users/me", answer => $"Connected to Asana as {ConnectorJson.Text(answer?["data"]?["name"]) ?? "this account"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = Workspaces, Path = "workspaces", Pagination = Pages, ValuePath = "gid", Label = item => ConnectorJson.Text(item["name"]) },
            new ConnectorList { Id = Projects, Path = "workspaces/{workspace}/projects", Query = new Dictionary<string, string> { ["archived"] = "false" }, Pagination = Pages, ValuePath = "gid", Label = item => ConnectorJson.Text(item["name"]), DependsOn = "workspace" },
        ],
        Resources =
        [
            new ConnectorResource("project", "Project", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a workspace's projects that are not archived: their gid and name.", Fields = [Workspace], Pagination = Pages, ReadOnly = true, Run = (call, ct) => PageAsync(call, $"workspaces/{Gid(call, "workspace")}/projects", new() { ["archived"] = "false" }, ct) }]),
            new ConnectorResource(
                "task",
                "Task",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a project's tasks: their name, whether they are done, due day, assignee and address.",
                        Fields = [Workspace with { Required = false }, Project, new ConnectorField("open_only", "Only the tasks not done yet", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None) { DefaultValue = true }],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["opt_fields"] = TaskFields };
                            if (call.Inputs.Flag("open_only") != false)
                                query["completed_since"] = "now";
                            return PageAsync(call, $"projects/{Gid(call, "project")}/tasks", query, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a task: its name, description, assignee, due day, whether it is done, its projects and section.", Fields = [TaskId], ReadOnly = true, Run = (call, ct) => SendAsync(call, HttpMethod.Get, $"tasks/{Gid(call, "task_id")}", null, ct, new() { ["opt_fields"] = TaskFields + ",projects.name" }) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a task to a project.",
                        Fields = [Workspace with { Required = false }, Project, Name with { Required = true }, Notes, Assignee, DueOn],
                        Run = (call, ct) =>
                        {
                            JsonObject task = Task(call);
                            task["projects"] = new JsonArray(Gid(call, "project"));
                            return SendAsync(call, HttpMethod.Post, "tasks", task, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a task, or marks it done or not done. What is left empty stays as it is.",
                        Fields = [TaskId, Name, Notes, Assignee, DueOn, new ConnectorField("completed", "Done", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("true", "Done"), ("false", "Not done")] }],
                        Run = (call, ct) =>
                        {
                            JsonObject task = Task(call);
                            if (call.Inputs.Text("completed") is { } done)
                                task["completed"] = done == "true";
                            return task.Count > 0 ? SendAsync(call, HttpMethod.Put, $"tasks/{Gid(call, "task_id")}", task, ct) : throw new ConnectorException("Nothing to change: give a name, a description, an assignee, a due day or whether it is done.");
                        },
                    },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a task. Asana keeps it in its trash for 30 days.", Fields = [TaskId], Run = (call, ct) => SendAsync(call, HttpMethod.Delete, $"tasks/{Gid(call, "task_id")}", null, ct) },
                    new ConnectorOperation
                    {
                        Id = "comment",
                        Label = "Comment",
                        Description = "Adds a comment to a task, in the name of the token's person.",
                        Fields = [TaskId, new ConnectorField("text", "The comment, in plain text", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = (call, ct) => SendAsync(call, HttpMethod.Post, $"tasks/{Gid(call, "task_id")}/stories", new JsonObject { ["text"] = call.Inputs.Require("text") }, ct),
                    },
                ]
            ),
            new ConnectorResource("user", "Person", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a workspace's people: their gid, name and email address, to assign a task.", Fields = [Workspace], Pagination = Pages, ReadOnly = true, Run = (call, ct) => PageAsync(call, "users", new() { ["workspace"] = Gid(call, "workspace"), ["opt_fields"] = "name,email" }, ct) }]),
        ],
    };

    private static string Gid(ConnectorCall call, string name) => Uri.EscapeDataString(call.Inputs.Require(name));

    private static JsonObject Task(ConnectorCall call)
    {
        JsonObject task = [];
        foreach (string name in new[] { "name", "notes", "assignee", "due_on" })
        {
            if (call.Inputs.Text(name) is { } value)
                task[name] = value;
        }

        return task;
    }

    private static async Task<ConnectorOutcome> SendAsync(ConnectorCall call, HttpMethod method, string path, JsonObject? body, CancellationToken ct, Dictionary<string, string>? query = null) =>
        new((await call.Session.SendAsync(method, path, query, body is null ? null : new JsonObject { ["data"] = body }, retryAll: method == HttpMethod.Get, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1);

    private static Task<ConnectorOutcome> PageAsync(ConnectorCall call, string path, Dictionary<string, string> query, CancellationToken ct) =>
        call.Session.PaginateAsync(HttpMethod.Get, path, query, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["errors"]?[0]?["message"]);
        return reply.Status switch
        {
            401 => "Asana refused the token. Make a new one in Asana: My settings, Apps, Developer apps, Personal access tokens.",
            402 => "This needs a paid Asana plan.",
            403 => $"Asana does not allow this to this token{(said is null ? "" : $": {said}")}.",
            404 => "Asana cannot find this. Check the gid, and that the token's person can see it.",
            _ => said is null ? ConnectorJson.StatusMessage("Asana", reply) : $"Asana: {said}",
        };
    }
}

/// <summary>
/// ClickUp's API v2 (read 2026-11-12), with a personal token (pk_…, sent as it is): workspaces, spaces, folders and lists, their
/// tasks and comments. Dates are milliseconds since 1970; a list's tasks come 100 a page, from page 0.
/// </summary>
public static class ClickUpOperations
{
    public const string TemplateId = "clickup";
    internal const string Workspaces = "workspaces";
    internal const string Spaces = "spaces";
    internal const string Folders = "folders";
    internal const string ListsOfFolder = "lists";

    private static readonly ConnectorPagination TaskPages = new("tasks", string.Empty, "page", string.Empty, 100) { PageNumber = true, FromZero = true };

    // Only to choose a list from lists: workspace, then space, then folder. A list outside any folder is given by its ID.
    private static readonly ConnectorField[] Location =
    [
        new("workspace", "The workspace, to choose its list", Place: ConnectorFieldPlace.None) { List = Workspaces },
        new("space", "The space, to choose its list", Place: ConnectorFieldPlace.None) { List = Spaces },
        new("folder", "The folder, to choose its list", Place: ConnectorFieldPlace.None) { List = Folders },
    ];

    private static readonly ConnectorField ListId = new("list_id", "The list: its ID, as in its address", Place: ConnectorFieldPlace.None) { Required = true, List = ListsOfFolder };
    private static readonly ConnectorField TaskId = new("task_id", "The task: its ID, as in its address", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Name = new("name", "The task's name", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Description = new("description", "Its description, in Markdown", ConnectorFieldKind.LongText, ConnectorFieldPlace.None);
    private static readonly ConnectorField Status = new("status", "Its status, by name as in the list: to do, in progress, complete", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Priority = new("priority", "Its priority", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("1", "Urgent"), ("2", "High"), ("3", "Normal"), ("4", "Low")] };
    private static readonly ConnectorField Due = new("due_date", "When it is due: 2026-11-20, or ISO 8601 with a time", Place: ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "clickup",
        DisplayName = "ClickUp",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.clickup.com/api/v2",
        Auth = ConnectorAuth.InHeader("Authorization"),
        ConnectionTest = new ConnectorSessionTest("user", answer => $"Connected to ClickUp as {ConnectorJson.Text(answer?["user"]?["username"]) ?? ConnectorJson.Text(answer?["user"]?["email"]) ?? "this account"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = Workspaces, Path = "team", Pagination = Single("teams"), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
            new ConnectorList { Id = Spaces, Path = "team/{workspace}/space", Pagination = Single("spaces"), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]), DependsOn = "workspace" },
            new ConnectorList { Id = Folders, Path = "space/{space}/folder", Pagination = Single("folders"), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]), DependsOn = "space" },
            new ConnectorList { Id = ListsOfFolder, Path = "folder/{folder}/list", Pagination = Single("lists"), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]), DependsOn = "folder" },
        ],
        Resources =
        [
            new ConnectorResource(
                "task",
                "Task",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a list's tasks: their ID, name, status, priority, assignees, due date and address. The closed ones only when asked.",
                        Fields =
                        [
                            .. Location,
                            ListId,
                            new ConnectorField("include_closed", "With the closed tasks", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None),
                            new ConnectorField("statuses", "Only these statuses, by name, separated by commas", Place: ConnectorFieldPlace.None),
                        ],
                        Pagination = TaskPages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            string path = $"list/{Id(call, "list_id")}/task";
                            if (call.Inputs.Text("statuses") is { } statuses)
                                path += "?" + string.Join('&', EmailConnectors.List(statuses).Select(s => $"statuses%5B%5D={Uri.EscapeDataString(ConnectorJson.Text(s) ?? string.Empty)}"));
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Flag("include_closed") == true)
                                query["include_closed"] = "true";
                            return call.Session.PaginateAsync(HttpMethod.Get, path, query, null, TaskPages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a task: its name, description, status, priority, assignees, dates, list and address.", Fields = [TaskId], ReadOnly = true, Run = (call, ct) => SendAsync(call, HttpMethod.Get, $"task/{Id(call, "task_id")}", null, ct) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a task to a list.",
                        Fields =
                        [
                            .. Location,
                            ListId,
                            Name with { Required = true },
                            Description,
                            Status,
                            Priority,
                            Due,
                            new ConnectorField("assignees", "Who does it: ClickUp user IDs, separated by commas", Place: ConnectorFieldPlace.None),
                            new ConnectorField("tags", "Tags, separated by commas", Place: ConnectorFieldPlace.None),
                        ],
                        Run = (call, ct) =>
                        {
                            JsonObject task = Task(call);
                            if (call.Inputs.Text("assignees") is { } people)
                                task["assignees"] = new JsonArray([.. EmailConnectors.List(people).Select(p => (JsonNode?)(long.TryParse(ConnectorJson.Text(p), out long id) ? id : throw new ConnectorException($"'{ConnectorJson.Text(p)}' is not a ClickUp user ID: a number.")))]);
                            if (call.Inputs.Text("tags") is { } tags)
                                task["tags"] = EmailConnectors.List(tags);
                            return SendAsync(call, HttpMethod.Post, $"list/{Id(call, "list_id")}/task", task, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a task: its name, description, status (to close it: its closed status, such as complete), priority or due date. What is left empty stays as it is.",
                        Fields = [TaskId, Name, Description, Status, Priority, Due],
                        Run = (call, ct) =>
                        {
                            JsonObject task = Task(call);
                            return task.Count > 0 ? SendAsync(call, HttpMethod.Put, $"task/{Id(call, "task_id")}", task, ct) : throw new ConnectorException("Nothing to change: give a name, a description, a status, a priority or a due date.");
                        },
                    },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a task.", Fields = [TaskId], Run = (call, ct) => SendAsync(call, HttpMethod.Delete, $"task/{Id(call, "task_id")}", null, ct) },
                    new ConnectorOperation
                    {
                        Id = "comment",
                        Label = "Comment",
                        Description = "Adds a comment to a task, in the name of the token's person.",
                        Fields = [TaskId, new ConnectorField("comment_text", "The comment", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = (call, ct) => SendAsync(call, HttpMethod.Post, $"task/{Id(call, "task_id")}/comment", new JsonObject { ["comment_text"] = call.Inputs.Require("comment_text"), ["notify_all"] = false }, ct),
                    },
                ]
            ),
        ],
    };

    private static ConnectorPagination Single(string items) => new(items, string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems);

    private static string Id(ConnectorCall call, string name) => Uri.EscapeDataString(call.Inputs.Require(name));

    private static JsonObject Task(ConnectorCall call)
    {
        JsonObject task = [];
        foreach (string name in new[] { "name", "description", "status" })
        {
            if (call.Inputs.Text(name) is { } value)
                task[name == "description" ? "markdown_content" : name] = value;
        }

        if (call.Inputs.Text("priority") is { } priority)
            task["priority"] = int.Parse(priority, CultureInfo.InvariantCulture);
        if (call.Inputs.Text("due_date") is { } due)
        {
            DateTimeOffset when = DateTimeOffset.TryParse(due, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset parsed) ? parsed : throw new ConnectorException($"'{due}' is not a date: 2026-11-20, or ISO 8601.");
            task["due_date"] = when.ToUnixTimeMilliseconds();
            task["due_date_time"] = due.Contains('T', StringComparison.Ordinal);
        }

        return task;
    }

    private static async Task<ConnectorOutcome> SendAsync(ConnectorCall call, HttpMethod method, string path, JsonObject? body, CancellationToken ct) =>
        new((await call.Session.SendAsync(method, path, null, body, retryAll: method == HttpMethod.Get, ct).ConfigureAwait(false))?.DeepClone(), 1);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["err"]);
        return reply.Status switch
        {
            401 => "ClickUp refused the token. Copy it again from ClickUp: Settings, Apps, API Token (it starts with pk_).",
            404 => "ClickUp cannot find this. Check the ID, and that the token's person can see it.",
            _ => said is null ? ConnectorJson.StatusMessage("ClickUp", reply) : $"ClickUp: {said}",
        };
    }
}

/// <summary>
/// Todoist's API v1 (read 2026-11-12 from its official SDK), with a personal API token: projects, sections, tasks and comments. A
/// priority goes from 1 (normal) to 4 (urgent).
/// </summary>
public static class TodoistOperations
{
    public const string TemplateId = "todoist";
    internal const string Projects = "projects";
    internal const string Sections = "sections";

    private static readonly ConnectorPagination Pages = new("results", "next_cursor", "cursor", "limit", 200);

    private static readonly ConnectorField TaskId = new("task_id", "The task: its ID", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Content = new("content", "The task, as it reads in the list");
    private static readonly ConnectorField Description = new("description", "Its description", ConnectorFieldKind.LongText);
    private static readonly ConnectorField Labels = new("labels", "Labels, by name, separated by commas");
    private static readonly ConnectorField Priority = new("priority", "Its priority", ConnectorFieldKind.Choice) { Choices = [("4", "Urgent (p1)"), ("3", "High (p2)"), ("2", "Medium (p3)"), ("1", "Normal (p4)")] };
    private static readonly ConnectorField DueString = new("due_string", "When it is due, in words: tomorrow at 9, every monday");
    private static readonly ConnectorField DueDate = new("due_date", "When it is due, as a day: 2026-11-20");

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "todoist",
        DisplayName = "Todoist",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.todoist.com/api/v1",
        ConnectionTest = new ConnectorSessionTest("projects?limit=1", _ => "Connected to Todoist."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = Projects, Path = "projects", Pagination = Pages, ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
            new ConnectorList { Id = Sections, Path = "sections?project_id={project_id}", Pagination = Pages, ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]), DependsOn = "project_id" },
        ],
        Resources =
        [
            new ConnectorResource("project", "Project", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the projects: their ID and name.", Path = "projects", Pagination = Pages }]),
            new ConnectorResource(
                "task",
                "Task",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the tasks not done yet: of a project, a section or a label, or all of them.",
                        Path = "tasks",
                        Fields =
                        [
                            new ConnectorField("project_id", "Only this project's", Place: ConnectorFieldPlace.Query) { List = Projects },
                            new ConnectorField("section_id", "Only this section's", Place: ConnectorFieldPlace.Query) { List = Sections },
                            new ConnectorField("label", "Only those with this label", Place: ConnectorFieldPlace.Query),
                        ],
                        Pagination = Pages,
                    },
                    new ConnectorOperation
                    {
                        Id = "filter",
                        Label = "Search",
                        Description = "Finds the tasks not done yet with a Todoist filter: today, overdue, #Work & p1, search: invoice.",
                        Path = "tasks/filter",
                        Fields = [new ConnectorField("query", "The filter, as typed in Todoist", Place: ConnectorFieldPlace.Query) { Required = true, Placeholder = "today | overdue" }],
                        Pagination = Pages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a task: its content, description, project, labels, priority and due date.", Path = "tasks/{task_id}", Fields = [TaskId] },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a task: to the Inbox, or to a project and section.",
                        Method = HttpMethod.Post,
                        Path = "tasks",
                        Fields =
                        [
                            Content with { Required = true },
                            Description,
                            new ConnectorField("project_id", "Its project: the Inbox when empty") { List = Projects },
                            new ConnectorField("section_id", "Its section in the project") { List = Sections },
                            Labels,
                            Priority,
                            DueString,
                            DueDate,
                        ],
                        ShapeBody = (_, body) => WithLabels(body),
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a task. What is left empty stays as it is.",
                        Method = HttpMethod.Post,
                        Path = "tasks/{task_id}",
                        Fields = [TaskId, Content, Description, Labels, Priority, DueString, DueDate],
                        ShapeBody = (_, body) => WithLabels(body),
                    },
                    new ConnectorOperation { Id = "close", Label = "Complete", Description = "Marks a task done. A recurring task moves to its next date.", Method = HttpMethod.Post, Path = "tasks/{task_id}/close", Fields = [TaskId] },
                    new ConnectorOperation { Id = "reopen", Label = "Reopen", Description = "Marks a done task not done again.", Method = HttpMethod.Post, Path = "tasks/{task_id}/reopen", Fields = [TaskId] },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a task, for good.", Method = HttpMethod.Delete, Path = "tasks/{task_id}", Fields = [TaskId] },
                ]
            ),
            new ConnectorResource(
                "comment",
                "Comment",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Add",
                        Description = "Adds a comment to a task.",
                        Method = HttpMethod.Post,
                        Path = "comments",
                        Fields = [new ConnectorField("task_id", "The task: its ID") { Required = true }, new ConnectorField("comment", "The comment, in Markdown", ConnectorFieldKind.LongText) { Required = true, Target = "content" }],
                    },
                ]
            ),
        ],
    };

    private static JsonObject WithLabels(JsonObject body)
    {
        if (ConnectorJson.Text(body["labels"]) is { } labels)
            body["labels"] = EmailConnectors.List(labels);
        if (ConnectorJson.Text(body["priority"]) is { } priority)
            body["priority"] = int.Parse(priority, CultureInfo.InvariantCulture);
        return body;
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]) ?? (reply.Json is null && reply.Text.Length is > 0 and < 300 ? reply.Text : null);
        return reply.Status switch
        {
            401 or 403 => "Todoist refused the token. Copy it again from Todoist: Settings, Integrations, Developer.",
            404 => "Todoist cannot find this task or project. Check its ID.",
            _ => said is null ? ConnectorJson.StatusMessage("Todoist", reply) : $"Todoist: {said}",
        };
    }
}

/// <summary>Asana's API, shared by its step and its agent tool.</summary>
public sealed class AsanaService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(AsanaOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>ClickUp's API, shared by its step and its agent tool.</summary>
public sealed class ClickUpService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(ClickUpOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Todoist's API, shared by its step and its agent tool.</summary>
public sealed class TodoistService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(TodoistOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
