using System.Text;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>What the file services share: a file read as text when it is, the content type said by its name.</summary>
internal static class FileText
{
    public const long MaxTextBytes = 2 * 1024 * 1024;

    private static readonly string[] TextNames = [".txt", ".md", ".csv", ".tsv", ".json", ".xml", ".html", ".htm", ".vtt", ".srt", ".yaml", ".yml", ".log", ".ics"];

    public static bool IsText(string name) => TextNames.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    public static JsonObject Read(string name, byte[] bytes) =>
        IsText(name)
            ? new JsonObject { ["name"] = name, ["size"] = bytes.Length, ["text"] = Encoding.UTF8.GetString(bytes) }
            : throw new ConnectorException($"'{name}' is not a text file: only text files (.txt, .md, .csv, .json…) are read here. A PDF or an Office file is read by a Document step.");

    public static string TypeOf(string name) =>
        Path.GetExtension(name).ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".csv" => "text/csv",
            ".json" => "application/json",
            ".txt" or ".md" => "text/plain",
            ".html" => "text/html",
            _ => "application/octet-stream",
        };
}

/// <summary>
/// Dropbox's API v2 (read 2026-11-19), connected by signing in with Dropbox (an app of Agentivity's, or the person's own): files and
/// folders listed, searched, read (text), written, moved and deleted, and shared links. Every call is a POST; a file's content goes by
/// content.dropboxapi.com, with its arguments in the Dropbox-API-Arg header.
/// </summary>
public static class DropboxOperations
{
    public const string TemplateId = "dropbox";
    private const string Content = "https://content.dropboxapi.com/2/";

    private static readonly ConnectorField FilePath = new("path", "The file or folder, by its path from the Dropbox's root: /Clients/Acme/contract.pdf", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "dropbox",
        DisplayName = "Dropbox",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.dropboxapi.com/2",
        OtherBaseUrls = ["https://content.dropboxapi.com/2"],
        ConnectionTest = new ConnectorSessionTest("users/get_current_account", answer => $"Connected to Dropbox as {ConnectorJson.Text(answer?["name"]?["display_name"]) ?? ConnectorJson.Text(answer?["email"]) ?? "this account"}.") { Post = true },
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "file",
                "File or folder",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List folder",
                        Description = "Lists a folder's files and folders: their name, path, size and when they changed. Its subfolders' too when asked.",
                        Fields = [FilePath with { Required = false, Description = "The folder: /Clients (the root when empty)" }, new ConnectorField("recursive", "Its subfolders' too", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Pagination = new ConnectorPagination("entries", "cursor", "cursor", "limit", 2000) { HasMorePath = "has_more" },
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
                            JsonArray found = [];
                            JsonNode? page = await call.Session.SendAsync(HttpMethod.Post, "files/list_folder", null, new JsonObject { ["path"] = Root(call.Inputs.Text("path")), ["recursive"] = call.Inputs.Flag("recursive") == true, ["limit"] = Math.Min(2000, wanted) }, retryAll: true, ct).ConfigureAwait(false);
                            while (true)
                            {
                                foreach (JsonNode? entry in page?["entries"] as JsonArray ?? [])
                                    found.Add(entry?.DeepClone());
                                bool more = page?["has_more"] is JsonValue v && v.TryGetValue(out bool m) && m;
                                if (!more || found.Count >= wanted)
                                    return new ConnectorOutcome(found, found.Count, HasMore: more);
                                page = await call.Session.SendAsync(HttpMethod.Post, "files/list_folder/continue", null, new JsonObject { ["cursor"] = ConnectorJson.Text(page?["cursor"]) }, retryAll: true, ct).ConfigureAwait(false);
                            }
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds files and folders by name and, for documents, by their content.",
                        Fields = [new ConnectorField("query", "What to look for", Place: ConnectorFieldPlace.None) { Required = true }, FilePath with { Required = false, Description = "Only in this folder" }],
                        Pagination = new ConnectorPagination("matches", "cursor", "cursor", "max_results", 1000),
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            JsonObject options = new() { ["max_results"] = Math.Min(1000, call.Inputs.All ? 1000 : Math.Max(call.Inputs.Limit, 1)) };
                            if (call.Inputs.Text("path") is { } within)
                                options["path"] = within;
                            JsonNode? found = await call.Session.SendAsync(HttpMethod.Post, "files/search_v2", null, new JsonObject { ["query"] = call.Inputs.Require("query"), ["options"] = options }, retryAll: true, ct).ConfigureAwait(false);
                            JsonArray matches = [.. (found?["matches"] as JsonArray ?? []).Select(m => m?["metadata"]?["metadata"]?.DeepClone())];
                            return new ConnectorOutcome(matches, matches.Count, HasMore: found?["has_more"] is JsonValue v && v.TryGetValue(out bool more) && more);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read details", Description = "Reads a file's or folder's details: its name, path, size, when it changed and its ID.", Fields = [FilePath], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "files/get_metadata", null, new JsonObject { ["path"] = call.Inputs.Require("path") }, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "read_text",
                        Label = "Read text",
                        Description = "Reads a text file's content (.txt, .md, .csv, .json…), 2 MB at most.",
                        Fields = [FilePath],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            string path = call.Inputs.Require("path");
                            byte[] bytes = await call.Session.ReadContentAsync(HttpMethod.Post, Content + "files/download", null, () => Argument(new JsonObject { ["path"] = path }, null), FileText.MaxTextBytes, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(FileText.Read(Path.GetFileName(path), bytes), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "upload",
                        Label = "Upload",
                        Description = "Writes a file into Dropbox: a file of the workspace (a PDF a step made, a photo), a text given here, or a file fetched from a public address (150 MB at most). A file of the same name gets a new name, unless overwriting is asked.",
                        Fields =
                        [
                            FilePath with { Description = "Where it goes, with its name: /Reports/2026-11.md; a folder ending with / takes the file's own name" },
                            ConnectorFiles.Given,
                            new ConnectorField("text", "Its content, as text", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("file_url", "Or the public address of the file to put there", Place: ConnectorFieldPlace.None),
                            new ConnectorField("overwrite", "Replace a file of the same name", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            GivenFile? given = await ConnectorFiles.GivenAsync(call, ct).ConfigureAwait(false);
                            byte[] bytes = given is not null ? given.Bytes
                                : call.Inputs.Text("text") is { } text ? Encoding.UTF8.GetBytes(text)
                                : call.Inputs.Text("file_url") is { } address ? await call.Session.DownloadAsync(address, ct).ConfigureAwait(false)
                                : throw new ConnectorException("Give a file of the workspace, the file's text, or the public address of the file.");
                            string path = call.Inputs.Require("path");
                            if (path.EndsWith('/') && given is not null)
                                path += given.Name;
                            bool overwrite = call.Inputs.Flag("overwrite") == true;
                            JsonObject argument = new() { ["path"] = path, ["mode"] = overwrite ? "overwrite" : "add", ["autorename"] = !overwrite };
                            JsonNode? saved = await call.Session.SendContentAsync(HttpMethod.Post, Content + "files/upload", null, () => Argument(argument, bytes), retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(saved?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "download",
                        Label = "Download",
                        Description = "Takes a file from Dropbox (a PDF, a photo, any file, 25 MB at most) and keeps it as a file of the workspace, for a step after it: Extract text, an e-mail's attachments, an AI step.",
                        Fields = [FilePath],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            string path = call.Inputs.Require("path");
                            byte[] bytes = await call.Session.ReadContentAsync(HttpMethod.Post, Content + "files/download", null, () => Argument(new JsonObject { ["path"] = path }, null), ConnectorFiles.MaxBytes, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(await ConnectorFiles.KeepAsync(call, Path.GetFileName(path), FileText.TypeOf(path), bytes, ct).ConfigureAwait(false), 1);
                        },
                    },
                    new ConnectorOperation { Id = "create_folder", Label = "Create folder", Description = "Makes a folder (and the folders above it that are missing).", Fields = [FilePath], Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "files/create_folder_v2", null, new JsonObject { ["path"] = call.Inputs.Require("path"), ["autorename"] = false }, retryAll: false, ct).ConfigureAwait(false))?["metadata"]?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "move",
                        Label = "Move or rename",
                        Description = "Moves a file or folder, or renames it.",
                        Fields = [FilePath with { Description = "What to move: its path" }, new ConnectorField("to_path", "Where it goes, with its name", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "files/move_v2", null, new JsonObject { ["from_path"] = call.Inputs.Require("path"), ["to_path"] = call.Inputs.Require("to_path"), ["autorename"] = true }, retryAll: false, ct).ConfigureAwait(false))?["metadata"]?.DeepClone(), 1),
                    },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a file or a folder with all it holds. Dropbox keeps it among the deleted files for a while, where it can be restored.", Fields = [FilePath], Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "files/delete_v2", null, new JsonObject { ["path"] = call.Inputs.Require("path") }, retryAll: false, ct).ConfigureAwait(false))?["metadata"]?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "share",
                        Label = "Share link",
                        Description = "Gives a link to a file or folder that anyone with it can open, or the link it already has.",
                        Fields = [FilePath],
                        Run = async (call, ct) =>
                        {
                            string path = call.Inputs.Require("path");
                            try
                            {
                                JsonNode? link = await call.Session.SendAsync(HttpMethod.Post, "sharing/create_shared_link_with_settings", null, new JsonObject { ["path"] = path }, retryAll: false, ct).ConfigureAwait(false);
                                return new ConnectorOutcome(new JsonObject { ["url"] = ConnectorJson.Text(link?["url"]), ["path"] = path }, 1);
                            }
                            catch (ConnectorException exists) when (exists.Message.Contains("shared_link_already_exists", StringComparison.Ordinal))
                            {
                                JsonNode? links = await call.Session.SendAsync(HttpMethod.Post, "sharing/list_shared_links", null, new JsonObject { ["path"] = path, ["direct_only"] = true }, retryAll: true, ct).ConfigureAwait(false);
                                return new ConnectorOutcome(new JsonObject { ["url"] = ConnectorJson.Text(links?["links"]?[0]?["url"]), ["path"] = path }, 1);
                            }
                        },
                    },
                ]
            ),
        ],
    };

    // The root is the empty path for Dropbox; any other path begins with a slash.
    private static string Root(string? path) => path is null or "/" ? string.Empty : path.StartsWith('/') ? path : "/" + path;

    /// <summary>A content call: its arguments in Dropbox-API-Arg, written in ASCII as Dropbox asks, and the file (or nothing) as the body.</summary>
    private static HttpContent Argument(JsonObject argument, byte[]? bytes)
    {
        StringBuilder ascii = new();
        foreach (char c in argument.ToJsonString())
            ascii.Append(c > 127 ? $"\\u{(int)c:x4}" : c.ToString());
        ByteArrayContent content = new(bytes ?? []);
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        content.Headers.TryAddWithoutValidation("Dropbox-API-Arg", ascii.ToString());
        return content;
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? summary = ConnectorJson.Text(reply.Json?["error_summary"]);
        return reply.Status switch
        {
            401 => "Dropbox refused the connection: connect with Dropbox again.",
            409 when summary?.StartsWith("path/not_found", StringComparison.Ordinal) == true || summary?.StartsWith("path_lookup/not_found", StringComparison.Ordinal) == true => "Dropbox has no file or folder at this path.",
            409 when summary?.StartsWith("path/conflict", StringComparison.Ordinal) == true => "Dropbox already has something at this path.",
            409 => $"Dropbox: {summary ?? "the call conflicts with what is there"}",
            _ => summary is null ? ConnectorJson.StatusMessage("Dropbox", reply) : $"Dropbox: {summary}",
        };
    }
}

/// <summary>
/// Box's API 2.0 (read 2026-11-19), with a Custom App using Client Credentials Grant: Box gives a token for its client ID and secret,
/// as the enterprise's service account or as one user, that lasts an hour. Folders and files listed, searched, read (text), uploaded,
/// shared by a link, and commented. A folder is given by its ID: 0 is the root.
/// </summary>
public static class BoxOperations
{
    public const string TemplateId = "box";
    private const string Upload = "https://upload.box.com/api/2.0/";

    private static readonly ConnectorField FolderId = new("folder_id", "The folder: its ID, as in its address (0 is the root)", Place: ConnectorFieldPlace.None) { DefaultValue = "0", Placeholder = "0" };
    private static readonly ConnectorField FileId = new("file_id", "The file: its ID, as in its address", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "box",
        DisplayName = "Box",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.box.com/2.0",
        OtherBaseUrls = ["https://upload.box.com/api/2.0"],
        TokenIssuer = new ConnectorTokenIssuer(["client_id", "client_secret", "subject_type", "subject_id"], IssueAsync),
        SessionFields = ["primary_key", "secondary_key"],
        ConnectionTest = new ConnectorSessionTest("users/me", answer => $"Connected to Box as {ConnectorJson.Text(answer?["name"]) ?? ConnectorJson.Text(answer?["login"]) ?? "this account"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "folder",
                "Folder",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a folder's files and folders: their ID, name, kind, size and when they changed.",
                        Fields = [FolderId],
                        Pagination = new ConnectorPagination("entries", string.Empty, "offset", "limit", 1000) { Offset = true },
                        ReadOnly = true,
                        Run = (call, ct) => call.Session.PaginateAsync(HttpMethod.Get, $"folders/{Folder(call)}/items", new() { ["fields"] = "id,type,name,size,modified_at,path_collection" }, null, new ConnectorPagination("entries", string.Empty, "offset", "limit", 1000) { Offset = true }, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes a folder inside another.",
                        Fields = [FolderId with { Description = "The folder it goes in: its ID (0 is the root)" }, new ConnectorField("name", "Its name", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "folders", null, new JsonObject { ["name"] = call.Inputs.Require("name"), ["parent"] = new JsonObject { ["id"] = call.Inputs.Text("folder_id") ?? "0" } }, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1),
                    },
                ]
            ),
            new ConnectorResource(
                "file",
                "File",
                [
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds files and folders by name, description or content.",
                        Fields = [new ConnectorField("query", "What to look for", Place: ConnectorFieldPlace.None) { Required = true }, FolderId with { DefaultValue = null, Description = "Only in this folder: its ID" }],
                        Pagination = new ConnectorPagination("entries", string.Empty, "offset", "limit", 200) { Offset = true },
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["query"] = call.Inputs.Require("query") };
                            if (call.Inputs.Text("folder_id") is { } folder)
                                query["ancestor_folder_ids"] = folder;
                            return call.Session.PaginateAsync(HttpMethod.Get, "search", query, null, new ConnectorPagination("entries", string.Empty, "offset", "limit", 200) { Offset = true }, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read details", Description = "Reads a file's details: its name, size, folder, who made it and when it changed.", Fields = [FileId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"files/{File(call)}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "read_text",
                        Label = "Read text",
                        Description = "Reads a text file's content (.txt, .md, .csv, .json…), 2 MB at most.",
                        Fields = [FileId],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            JsonNode? file = await call.Session.SendAsync(HttpMethod.Get, $"files/{File(call)}", new Dictionary<string, string> { ["fields"] = "name" }, null, retryAll: true, ct).ConfigureAwait(false);
                            string name = ConnectorJson.Text(file?["name"]) ?? "file";
                            if (!FileText.IsText(name))
                                return new ConnectorOutcome(FileText.Read(name, []), 1);
                            byte[] bytes = await call.Session.ReadContentAsync(HttpMethod.Get, $"files/{File(call)}/content", null, () => null, FileText.MaxTextBytes, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(FileText.Read(name, bytes), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "upload",
                        Label = "Upload",
                        Description = "Puts a file in a folder: a file of the workspace (a PDF a step made, a photo), a text given here, or a file fetched from a public address (50 MB at most). Box refuses a name the folder has already.",
                        Fields =
                        [
                            FolderId with { Description = "The folder it goes in: its ID (0 is the root)" },
                            new ConnectorField("name", "Its name, with its extension: report.md; the file's own name for a file of the workspace", Place: ConnectorFieldPlace.None),
                            ConnectorFiles.Given,
                            new ConnectorField("text", "Its content, as text", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("file_url", "Or the public address of the file to put there", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            GivenFile? given = await ConnectorFiles.GivenAsync(call, ct).ConfigureAwait(false);
                            string name = call.Inputs.Text("name") ?? given?.Name ?? throw new ConnectorException("Upload needs name: the file's name, with its extension.");
                            byte[] bytes = given is not null ? given.Bytes
                                : call.Inputs.Text("text") is { } text ? Encoding.UTF8.GetBytes(text)
                                : call.Inputs.Text("file_url") is { } address ? await call.Session.DownloadAsync(address, ct).ConfigureAwait(false)
                                : throw new ConnectorException("Give a file of the workspace, the file's text, or the public address of the file.");
                            string attributes = new JsonObject { ["name"] = name, ["parent"] = new JsonObject { ["id"] = call.Inputs.Text("folder_id") ?? "0" } }.ToJsonString();
                            JsonNode? saved = await call.Session.SendContentAsync(HttpMethod.Post, Upload + "files/content", null, () =>
                            {
                                // Box reads the attributes before the file: they come first.
                                MultipartFormDataContent form = [];
                                form.Add(new StringContent(attributes, Encoding.UTF8), "attributes");
                                ByteArrayContent part = new(bytes);
                                part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(given?.MimeType ?? FileText.TypeOf(name));
                                form.Add(part, "file", name);
                                return form;
                            }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(saved?["entries"]?[0]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "download",
                        Label = "Download",
                        Description = "Takes a file from Box (a PDF, a photo, any file, 25 MB at most) and keeps it as a file of the workspace, for a step after it: Extract text, an e-mail's attachments, an AI step.",
                        Fields = [FileId],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            JsonNode? file = await call.Session.SendAsync(HttpMethod.Get, $"files/{File(call)}", new Dictionary<string, string> { ["fields"] = "name" }, null, retryAll: true, ct).ConfigureAwait(false);
                            string name = ConnectorJson.Text(file?["name"]) ?? "file";
                            byte[] bytes = await call.Session.ReadContentAsync(HttpMethod.Get, $"files/{File(call)}/content", null, () => null, ConnectorFiles.MaxBytes, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(await ConnectorFiles.KeepAsync(call, name, FileText.TypeOf(name), bytes, ct).ConfigureAwait(false), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "share",
                        Label = "Share link",
                        Description = "Gives a file a link: open to anyone with it, or to the company's people only.",
                        Fields = [FileId, new ConnectorField("access", "Who can open it", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("open", "Anyone with the link"), ("company", "The company's people"), ("collaborators", "Its collaborators")], DefaultValue = "open" }],
                        Run = async (call, ct) =>
                        {
                            JsonNode? file = await call.Session.SendAsync(HttpMethod.Put, $"files/{File(call)}", new Dictionary<string, string> { ["fields"] = "shared_link" }, new JsonObject { ["shared_link"] = new JsonObject { ["access"] = call.Inputs.Text("access") ?? "open" } }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(file?["shared_link"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "comment",
                        Label = "Comment",
                        Description = "Writes a comment on a file, seen by those who can see it.",
                        Fields = [FileId, new ConnectorField("message", "The comment", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "comments", null, new JsonObject { ["message"] = call.Inputs.Require("message"), ["item"] = new JsonObject { ["id"] = call.Inputs.Require("file_id"), ["type"] = "file" } }, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1),
                    },
                ]
            ),
        ],
    };

    private static string Folder(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Text("folder_id") ?? "0");

    private static string File(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("file_id"));

    // The client credentials grant: a token for an hour, as the enterprise's service account or as one user.
    private static async Task<ConnectorIssuedToken> IssueAsync(ConnectorTokenRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue("client_id", out string? clientId) || !request.Fields.TryGetValue("client_secret", out string? secret) || !request.Fields.TryGetValue("subject_id", out string? subject))
            throw new ConnectorException("The Box connection needs the app's client ID and secret, and the enterprise ID (or the user's ID).");
        string type = request.Fields.TryGetValue("subject_type", out string? given) && given.Equals("user", StringComparison.OrdinalIgnoreCase) ? "user" : "enterprise";
        using FormUrlEncodedContent form = new([new("grant_type", "client_credentials"), new("client_id", clientId), new("client_secret", secret), new("box_subject_type", type), new("box_subject_id", subject)]);
        using HttpResponseMessage response = await request.Http.PostAsync("https://api.box.com/oauth2/token", form, ct).ConfigureAwait(false);
        JsonNode? answer = ConnectorJson.TryParse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!response.IsSuccessStatusCode || ConnectorJson.Text(answer?["access_token"]) is not { } token)
            throw new ConnectorException($"Box did not give a token for this app{(ConnectorJson.Text(answer?["error_description"]) is { } said ? $": {said}" : "")}. Check the client ID and secret, the enterprise ID, and that the app is authorized in the Admin Console.", (int)response.StatusCode);
        int seconds = answer?["expires_in"] is JsonValue lasts && lasts.TryGetValue(out int s) ? s : 3_600;
        return new ConnectorIssuedToken(token, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        string? code = ConnectorJson.Text(reply.Json?["code"]);
        return reply.Status switch
        {
            401 => "Box refused the app's token. Check the client ID and secret, and that the app is authorized in the Admin Console.",
            403 => $"Box does not allow this to the app{(said is null ? "" : $": {said}")}. Its account must be a collaborator of the folder.",
            404 => "Box cannot find this file or folder, or the app's account cannot see it. Share the folder with the app's service account.",
            409 when code == "item_name_in_use" => "The folder has a file of this name already.",
            _ => said is null ? ConnectorJson.StatusMessage("Box", reply) : $"Box: {said}",
        };
    }
}

/// <summary>
/// Miro's REST API v2 (read 2026-11-19), with the token of an app installed on a team: boards listed, made and shared, their items
/// listed, and sticky notes, cards and frames added. Miro has offered no webhooks since 2025-12-05: no trigger.
/// </summary>
public static class MiroOperations
{
    public const string TemplateId = "miro";
    internal const string Boards = "boards";

    private static readonly ConnectorField Board = new("board_id", "The board", Place: ConnectorFieldPlace.None) { Required = true, List = Boards };
    private static readonly ConnectorField X = new("x", "Where it goes across the board, from its center", ConnectorFieldKind.Number, ConnectorFieldPlace.None);
    private static readonly ConnectorField Y = new("y", "Where it goes down the board, from its center", ConnectorFieldKind.Number, ConnectorFieldPlace.None);
    private static readonly ConnectorField Parent = new("frame_id", "The frame it goes in: its ID", Place: ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "miro",
        DisplayName = "Miro",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.miro.com",
        ConnectionTest = new ConnectorSessionTest("v1/oauth-token", answer => $"Connected to Miro: team {ConnectorJson.Text(answer?["team"]?["name"]) ?? "of this token"}, as {ConnectorJson.Text(answer?["user"]?["name"]) ?? "its user"}."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = Boards, Path = "v2/boards?limit=50&sort=last_modified", Pagination = new ConnectorPagination("data", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) }],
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
                        Description = "Lists the team's boards, the latest changed first, or those with these words: their ID, name, description and address.",
                        Path = "v2/boards?sort=last_modified",
                        Fields = [new ConnectorField("query", "Only those with these words", Place: ConnectorFieldPlace.Query)],
                        Pagination = new ConnectorPagination("data", string.Empty, "offset", "limit", 50) { Offset = true },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a board: its name, description, owner and address.", Fields = [Board], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"v2/boards/{Id(call)}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes a board in the team.",
                        Fields = [new ConnectorField("name", "Its name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("description", "Its description", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject board = new() { ["name"] = call.Inputs.Require("name") };
                            if (call.Inputs.Text("description") is { } description)
                                board["description"] = description;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "v2/boards", null, board, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "share",
                        Label = "Invite people",
                        Description = "Invites people to a board by email address, as viewers, commenters or editors.",
                        Fields =
                        [
                            Board,
                            new ConnectorField("emails", "Their email addresses, separated by commas (20 at most)", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("role", "What they may do", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("viewer", "View"), ("commenter", "Comment"), ("editor", "Edit")], DefaultValue = "commenter" },
                            new ConnectorField("message", "A message with the invitation", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject invitation = new() { ["emails"] = EmailConnectors.List(call.Inputs.Require("emails")), ["role"] = call.Inputs.Text("role") ?? "commenter" };
                            if (call.Inputs.Text("message") is { } message)
                                invitation["message"] = message;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"v2/boards/{Id(call)}/members", null, invitation, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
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
                        Description = "Lists a board's items: sticky notes, cards, text, shapes, frames… their kind, content and place.",
                        Fields = [Board, new ConnectorField("type", "Only this kind", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("sticky_note", "Sticky notes"), ("card", "Cards"), ("text", "Text"), ("shape", "Shapes"), ("frame", "Frames"), ("image", "Images"), ("document", "Documents")] }],
                        Pagination = new ConnectorPagination("data", "cursor", "cursor", "limit", 50),
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Text("type") is { } type)
                                query["type"] = type;
                            return call.Session.PaginateAsync(HttpMethod.Get, $"v2/boards/{Id(call)}/items", query, null, new ConnectorPagination("data", "cursor", "cursor", "limit", 50), call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "sticky_note",
                        Label = "Add sticky note",
                        Description = "Adds a sticky note to a board: an idea, a remark, a vote.",
                        Fields =
                        [
                            Board,
                            new ConnectorField("content", "What it says", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("color", "Its color", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("light_yellow", "Light yellow"), ("yellow", "Yellow"), ("orange", "Orange"), ("light_green", "Light green"), ("green", "Green"), ("light_blue", "Light blue"), ("blue", "Blue"), ("light_pink", "Light pink"), ("pink", "Pink"), ("violet", "Violet"), ("red", "Red"), ("gray", "Gray")] },
                            X,
                            Y,
                            Parent,
                        ],
                        Run = (call, ct) =>
                        {
                            JsonObject note = Placed(call, new JsonObject { ["data"] = new JsonObject { ["content"] = call.Inputs.Require("content"), ["shape"] = "square" } });
                            if (call.Inputs.Text("color") is { } color)
                                note["style"] = new JsonObject { ["fillColor"] = color };
                            return MakeAsync(call, "sticky_notes", note, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "card",
                        Label = "Add card",
                        Description = "Adds a card to a board: a task with its title, description and due date.",
                        Fields = [Board, new ConnectorField("title", "Its title", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("description", "Its description", Place: ConnectorFieldPlace.None), new ConnectorField("due_date", "When it is due: 2026-11-30T17:00:00Z", Place: ConnectorFieldPlace.None), X, Y, Parent],
                        Run = (call, ct) =>
                        {
                            JsonObject data = new() { ["title"] = call.Inputs.Require("title") };
                            if (call.Inputs.Text("description") is { } description)
                                data["description"] = description;
                            if (call.Inputs.Text("due_date") is { } due)
                                data["dueDate"] = due;
                            return MakeAsync(call, "cards", Placed(call, new JsonObject { ["data"] = data }), ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "frame",
                        Label = "Add frame",
                        Description = "Adds a frame to a board, to group items under a title.",
                        Fields = [Board, new ConnectorField("title", "Its title", Place: ConnectorFieldPlace.None) { Required = true }, X, Y, new ConnectorField("width", "Its width", ConnectorFieldKind.Number, ConnectorFieldPlace.None), new ConnectorField("height", "Its height", ConnectorFieldKind.Number, ConnectorFieldPlace.None)],
                        Run = (call, ct) =>
                        {
                            JsonObject frame = Placed(call, new JsonObject { ["data"] = new JsonObject { ["title"] = call.Inputs.Require("title"), ["format"] = "custom", ["type"] = "freeform" } });
                            frame["geometry"] = new JsonObject { ["width"] = call.Inputs.Number("width") ?? 1600, ["height"] = call.Inputs.Number("height") ?? 900 };
                            return MakeAsync(call, "frames", frame, ct);
                        },
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("board_id"));

    private static JsonObject Placed(ConnectorCall call, JsonObject item)
    {
        if (call.Inputs.Number("x") is not null || call.Inputs.Number("y") is not null)
            item["position"] = new JsonObject { ["x"] = call.Inputs.Number("x") ?? 0, ["y"] = call.Inputs.Number("y") ?? 0 };
        if (call.Inputs.Text("frame_id") is { } frame)
            item["parent"] = new JsonObject { ["id"] = frame };
        return item;
    }

    private static async Task<ConnectorOutcome> MakeAsync(ConnectorCall call, string kind, JsonObject item, CancellationToken ct) =>
        new((await call.Session.SendAsync(HttpMethod.Post, $"v2/boards/{Id(call)}/{kind}", null, item, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "Miro refused the token. Copy it again from the app's settings in Miro: Install app and get OAuth token.",
            403 => $"Miro does not allow this to this token{(said is null ? "" : $": {said}")}. Give the app the scope it needs (boards:write).",
            404 => "Miro cannot find this board or item, or the token's team cannot see it.",
            _ => said is null ? ConnectorJson.StatusMessage("Miro", reply) : $"Miro: {said}",
        };
    }
}

/// <summary>Dropbox's API, shared by its step and its agent tool.</summary>
public sealed class DropboxService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(DropboxOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Box's API, shared by its step and its agent tool.</summary>
public sealed class BoxService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(BoxOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Miro's API, shared by its step and its agent tool.</summary>
public sealed class MiroService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(MiroOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
