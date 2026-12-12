using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>What Docs, Drive, Slides, Forms, Contacts and Tasks share besides <see cref="GoogleConnectors"/>: reading an ID out of an address.</summary>
public static partial class GoogleAddresses
{
    /// <summary>The ID in an address such as https://docs.google.com/document/d/&lt;id&gt;/edit, or what was given when it is an ID.</summary>
    public static string IdOf(string given, string kind)
    {
        string trimmed = given.Trim();
        if (kind == "forms" && FormAnswerAddress().IsMatch(trimmed))
            throw new ConnectorException("This is the address people answer the form at. Give the address of the form's editor (https://docs.google.com/forms/d/…/edit), or its ID.");
        Match match = Regex.Match(trimmed, $@"/{kind}/d/([A-Za-z0-9_-]+)");
        if (match.Success)
            return match.Groups[1].Value;
        if (kind == "file" && DriveAddress().Match(trimmed) is { Success: true } drive)
            return drive.Groups[1].Value;
        return trimmed.Contains('/', StringComparison.Ordinal) ? throw new ConnectorException($"'{trimmed}' is not an address Google gives, nor an ID.") : trimmed;
    }

    // A Drive file or folder: /file/d/<id>, /folders/<id>, or ?id=<id>; Docs, Sheets and Slides addresses are read too.
    [GeneratedRegex(@"(?:/folders/|/d/|[?&]id=)([A-Za-z0-9_-]+)")]
    private static partial Regex DriveAddress();

    [GeneratedRegex(@"/forms/d/e/")]
    private static partial Regex FormAnswerAddress();

    /// <summary>The text of a list of Docs structural elements: paragraphs, and the cells of tables, in order.</summary>
    public static void TextOf(JsonArray? content, StringBuilder text)
    {
        foreach (JsonNode? element in content ?? [])
        {
            foreach (JsonNode? part in element?["paragraph"]?["elements"] as JsonArray ?? [])
                text.Append(ConnectorJson.Text(part?["textRun"]?["content"]));
            foreach (JsonNode? row in element?["table"]?["tableRows"] as JsonArray ?? [])
            foreach (JsonNode? cell in row?["tableCells"] as JsonArray ?? [])
                TextOf(cell?["content"] as JsonArray, text);
        }
    }
}

/// <summary>Google Docs: documents made, read as text, written at their end, their words replaced.</summary>
public static class GoogleDocsOperations
{
    private static readonly ConnectorField Document = new("document", "The document: its address (https://docs.google.com/document/d/…) or its ID", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "google_docs",
        DisplayName = "Google Docs",
        CredentialsTemplateId = GoogleConnectors.TemplateId,
        BaseUrl = "https://docs.googleapis.com/v1",
        ConnectionTest = GoogleCalendarOperations.Definition.ConnectionTest,
        Failure = GoogleConnectors.Failure("Google Docs"),
        Resources =
        [
            new ConnectorResource(
                "document",
                "Document",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Creates a document in the account's Drive, empty or with a first text.",
                        Fields = [new ConnectorField("title", "The document's title", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("text", "The document's text", ConnectorFieldKind.LongText, ConnectorFieldPlace.None)],
                        Run = CreateAsync,
                    },
                    new ConnectorOperation { Id = "read", Label = "Read", Description = "Reads a document's title and its text, tab by tab.", Fields = [Document], ReadOnly = true, Run = ReadAsync },
                    new ConnectorOperation
                    {
                        Id = "append",
                        Label = "Add text",
                        Description = "Adds text at the end of a document, as a new paragraph.",
                        Fields = [Document, new ConnectorField("text", "The document's text", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        Run = AppendAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "replace",
                        Label = "Replace text",
                        Description = "Replaces every occurrence of a text in a document, to fill in a template for example.",
                        Fields =
                        [
                            Document,
                            new ConnectorField("find", "The text to find, for example {{name}}", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("replace_with", "The new text; when empty, the text found is deleted", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("match_case", "Match upper and lower case", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None) { DefaultValue = true },
                        ],
                        Run = ReplaceAsync,
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call) => GoogleAddresses.IdOf(call.Inputs.Require("document"), "document");

    private static JsonObject Made(string id, string? title) => new() { ["document_id"] = id, ["title"] = title, ["address"] = $"https://docs.google.com/document/d/{id}/edit" };

    private static Task<JsonNode?> UpdateAsync(ConnectorCall call, string id, JsonObject request, CancellationToken cancellationToken) =>
        call.Session.SendAsync(HttpMethod.Post, $"documents/{Uri.EscapeDataString(id)}:batchUpdate", null, new JsonObject { ["requests"] = new JsonArray(request) }, retryAll: false, cancellationToken);

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "documents", null, new JsonObject { ["title"] = call.Inputs.Require("title") }, retryAll: false, cancellationToken).ConfigureAwait(false);
        string id = ConnectorJson.Text(made?["documentId"]) ?? throw new ConnectorException("Google Docs made no document.");
        if (call.Inputs.Text("text") is { } text)
            _ = await UpdateAsync(call, id, new JsonObject { ["insertText"] = new JsonObject { ["location"] = new JsonObject { ["index"] = 1 }, ["text"] = text } }, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(Made(id, ConnectorJson.Text(made?["title"])), 1);
    }

    private static async Task<ConnectorOutcome> ReadAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string id = Id(call);
        JsonNode? document = await call.Session.SendAsync(HttpMethod.Get, $"documents/{Uri.EscapeDataString(id)}", new Dictionary<string, string> { ["includeTabsContent"] = "true" }, null, retryAll: true, cancellationToken).ConfigureAwait(false);
        List<(string? Title, string Text)> tabs = [];
        Walk(document?["tabs"] as JsonArray, tabs);
        string text = tabs.Count == 1 ? tabs[0].Text : string.Join("\n", tabs.Select(t => $"# {t.Title}\n{t.Text}"));
        JsonObject result = Made(id, ConnectorJson.Text(document?["title"]));
        result["text"] = text;
        return new ConnectorOutcome(result, 1);
    }

    // Tabs hold tabs: each one's text in the order Google shows them.
    private static void Walk(JsonArray? tabs, List<(string? Title, string Text)> found)
    {
        foreach (JsonNode? tab in tabs ?? [])
        {
            StringBuilder text = new();
            GoogleAddresses.TextOf(tab?["documentTab"]?["body"]?["content"] as JsonArray, text);
            found.Add((ConnectorJson.Text(tab?["tabProperties"]?["title"]), text.ToString()));
            Walk(tab?["childTabs"] as JsonArray, found);
        }
    }

    private static async Task<ConnectorOutcome> AppendAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string id = Id(call);
        // The end of the body is before its last line break: a line break first makes the text a paragraph of its own.
        _ = await UpdateAsync(call, id, new JsonObject { ["insertText"] = new JsonObject { ["endOfSegmentLocation"] = new JsonObject(), ["text"] = "\n" + call.Inputs.Require("text") } }, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(Made(id, null), 1);
    }

    private static async Task<ConnectorOutcome> ReplaceAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string id = Id(call);
        JsonNode? answer = await UpdateAsync(
            call,
            id,
            new JsonObject
            {
                ["replaceAllText"] = new JsonObject
                {
                    ["containsText"] = new JsonObject { ["text"] = call.Inputs.Require("find"), ["matchCase"] = call.Inputs.Flag("match_case") != false },
                    ["replaceText"] = call.Inputs.Text("replace_with") ?? string.Empty,
                },
            },
            cancellationToken
        ).ConfigureAwait(false);
        JsonObject result = Made(id, null);
        result["occurrences_changed"] = answer?["replies"]?[0]?["replaceAllText"]?["occurrencesChanged"]?.DeepClone() ?? 0;
        return new ConnectorOutcome(result, 1);
    }
}

/// <summary>
/// Google Drive with the drive.file access: the connection sees only the files and folders it made, and those a person opened with
/// Agentivity. The whole Drive would need an access Google reviews at a cost every year.
/// </summary>
public static class GoogleDriveOperations
{
    private const string FolderType = "application/vnd.google-apps.folder";
    private const string FileFields = "id,name,mimeType,webViewLink,parents,modifiedTime,size";

    // Google takes a file and its description in one call up to this size.
    private const long MaxUploadBytes = 5L * 1024 * 1024;

    // Google exports a Docs, Sheets or Slides file up to this size.
    private const long MaxTextBytes = 10L * 1024 * 1024;

    private static readonly ConnectorPagination Files = new("files", "nextPageToken", "pageToken", "pageSize", 1000);

    private static readonly ConnectorField File = new("file", "The file: its address (https://drive.google.com/file/d/…) or its ID. Only a file this connection made, or one opened with Agentivity", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Folder = new("folder", "The folder: its address or its ID, a folder this connection made; the top of the Drive when empty", Place: ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "google_drive",
        DisplayName = "Google Drive",
        CredentialsTemplateId = GoogleConnectors.TemplateId,
        BaseUrl = "https://www.googleapis.com",
        ConnectionTest = GoogleCalendarOperations.Definition.ConnectionTest,
        Failure = GoogleConnectors.Failure("Google Drive"),
        Resources =
        [
            new ConnectorResource(
                "file",
                "File",
                [
                    new ConnectorOperation
                    {
                        Id = "upload",
                        Label = "Upload",
                        Description = "Uploads a file to the Drive, up to 5 MB: a file of the workspace (a PDF a step made, a photo), a file from a public address, or a text you give. It can become a Google Docs, Sheets or Slides file.",
                        Fields =
                        [
                            new ConnectorField("name", "The file's name, with its extension: report.pdf; the file's own name for a file of the workspace", Place: ConnectorFieldPlace.None),
                            ConnectorFiles.Given,
                            new ConnectorField("file_url", "The file's public address, to fetch it from", Place: ConnectorFieldPlace.None),
                            new ConnectorField("text", "Or the file's content as text (a CSV, an HTML page, notes)", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("mime_type", "Its type, such as application/pdf; taken from the name's extension when empty", Place: ConnectorFieldPlace.None),
                            new ConnectorField("convert", "Make it a Google file: Word, HTML and text become Docs, Excel and CSV become Sheets, PowerPoint becomes Slides", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None),
                            Folder,
                        ],
                        Run = UploadAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the files and folders this connection can see, in a folder or by name.",
                        Fields = [Folder, new ConnectorField("name_contains", "Only the files whose name contains these words", Place: ConnectorFieldPlace.None)],
                        Pagination = Files,
                        ReadOnly = true,
                        Run = ListAsync,
                    },
                    new ConnectorOperation { Id = "read_text", Label = "Read as text", Description = "Reads a file's content as text, up to 10 MB: Docs and Slides as plain text, Sheets as CSV, text files as they are.", Fields = [File], ReadOnly = true, Run = ReadTextAsync },
                    new ConnectorOperation
                    {
                        Id = "download",
                        Label = "Download",
                        Description = "Takes a file from the Drive (25 MB at most) and keeps it as a file of the workspace, for a step after it (Extract text, an e-mail's attachments, an AI step). A Google Docs, Sheets or Slides file is exported as a PDF.",
                        Fields = [File],
                        ReadOnly = true,
                        Run = DownloadAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "share",
                        Label = "Share",
                        Description = "Gives a person, or anyone with the link, access to a file or folder.",
                        Fields =
                        [
                            File,
                            new ConnectorField("email", "The person's email address; leave empty to share with anyone who has the link", Place: ConnectorFieldPlace.None),
                            new ConnectorField("role", "What they may do", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { DefaultValue = "reader", Choices = [("reader", "View"), ("commenter", "Comment"), ("writer", "Edit")] },
                            new ConnectorField("notify", "Google sends the person an email", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None) { DefaultValue = true },
                        ],
                        Run = ShareAsync,
                    },
                    new ConnectorOperation { Id = "trash", Label = "Move to the bin", Description = "Moves a file or folder to the Drive's bin, where Google keeps it for 30 days.", Fields = [File], Run = TrashAsync },
                ]
            ),
            new ConnectorResource(
                "folder",
                "Folder",
                [new ConnectorOperation { Id = "create", Label = "Create", Description = "Creates a folder in the Drive.", Fields = [new ConnectorField("folder_name", "The new folder's name", Place: ConnectorFieldPlace.None) { Required = true }, Folder], Run = CreateFolderAsync }]
            ),
        ],
    };

    private static readonly Dictionary<string, string> TypesByExtension = new(StringComparer.OrdinalIgnoreCase)
    {
        [".pdf"] = "application/pdf",
        [".txt"] = "text/plain",
        [".md"] = "text/markdown",
        [".csv"] = "text/csv",
        [".html"] = "text/html",
        [".htm"] = "text/html",
        [".json"] = "application/json",
        [".xml"] = "application/xml",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".gif"] = "image/gif",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
        [".mp3"] = "audio/mpeg",
        [".mp4"] = "video/mp4",
        [".zip"] = "application/zip",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
    };

    private static readonly Dictionary<string, string> GoogleTypeOf = new(StringComparer.OrdinalIgnoreCase)
    {
        ["text/plain"] = "application/vnd.google-apps.document",
        ["text/markdown"] = "application/vnd.google-apps.document",
        ["text/html"] = "application/vnd.google-apps.document",
        ["application/vnd.openxmlformats-officedocument.wordprocessingml.document"] = "application/vnd.google-apps.document",
        ["text/csv"] = "application/vnd.google-apps.spreadsheet",
        ["application/vnd.openxmlformats-officedocument.spreadsheetml.sheet"] = "application/vnd.google-apps.spreadsheet",
        ["application/vnd.openxmlformats-officedocument.presentationml.presentation"] = "application/vnd.google-apps.presentation",
    };

    // What a Google file is read as.
    private static readonly Dictionary<string, string> ExportAs = new(StringComparer.Ordinal)
    {
        ["application/vnd.google-apps.document"] = "text/plain",
        ["application/vnd.google-apps.presentation"] = "text/plain",
        ["application/vnd.google-apps.spreadsheet"] = "text/csv",
    };

    private static string FileId(ConnectorCall call) => GoogleAddresses.IdOf(call.Inputs.Require("file"), "file");

    private static string? FolderId(ConnectorCall call) => call.Inputs.Text("folder") is { } folder ? GoogleAddresses.IdOf(folder, "file") : null;

    private static async Task<ConnectorOutcome> UploadAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        GivenFile? given = await ConnectorFiles.GivenAsync(call, cancellationToken).ConfigureAwait(false);
        (string? url, string? text) = (call.Inputs.Text("file_url"), call.Inputs.Text("text"));
        if ((given is null ? 0 : 1) + (url is null ? 0 : 1) + (text is null ? 0 : 1) != 1)
            throw new ConnectorException("Give the file one way: a file of the workspace, its public address, or a text.");
        string name = call.Inputs.Text("name") ?? given?.Name ?? throw new ConnectorException("Upload needs name: the file's name, with its extension.");

        byte[] bytes = given is not null ? given.Bytes : url is not null ? await call.Session.DownloadAsync(url, cancellationToken).ConfigureAwait(false) : Encoding.UTF8.GetBytes(text!);
        if (bytes.Length > MaxUploadBytes)
            throw new ConnectorException("Google Drive takes files up to 5 MB from this step.");

        string type = call.Inputs.Text("mime_type") ?? given?.MimeType ?? (TypesByExtension.TryGetValue(Path.GetExtension(name), out string? known) ? known : text is not null ? "text/plain" : "application/octet-stream");
        JsonObject metadata = new() { ["name"] = name };
        if (FolderId(call) is { } folder)
            metadata["parents"] = new JsonArray(folder);
        if (call.Inputs.Flag("convert") == true)
            metadata["mimeType"] = GoogleTypeOf.TryGetValue(type, out string? google) ? google : throw new ConnectorException($"A {type} file cannot become a Google file: Word, HTML and text become Docs, Excel and CSV become Sheets, PowerPoint becomes Slides.");

        string description = metadata.ToJsonString();
        JsonNode? made = await call.Session.SendContentAsync(
            HttpMethod.Post,
            "upload/drive/v3/files",
            new Dictionary<string, string> { ["uploadType"] = "multipart", ["fields"] = FileFields },
            () =>
            {
                MultipartContent parts = new("related");
                parts.Add(new StringContent(description, Encoding.UTF8, "application/json"));
                ByteArrayContent media = new(bytes);
                media.Headers.ContentType = new MediaTypeHeaderValue(type);
                parts.Add(media);
                return parts;
            },
            retryAll: false,
            cancellationToken
        ).ConfigureAwait(false);
        return new ConnectorOutcome(made?.DeepClone(), 1);
    }

    private static async Task<ConnectorOutcome> CreateFolderAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        JsonObject folder = new() { ["name"] = call.Inputs.Require("folder_name"), ["mimeType"] = FolderType };
        if (FolderId(call) is { } parent)
            folder["parents"] = new JsonArray(parent);
        JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "drive/v3/files", new Dictionary<string, string> { ["fields"] = FileFields }, folder, retryAll: false, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(made?.DeepClone(), 1);
    }

    private static Task<ConnectorOutcome> ListAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        List<string> where = ["trashed = false"];
        if (FolderId(call) is { } folder)
            where.Add($"'{Quoted(folder)}' in parents");
        if (call.Inputs.Text("name_contains") is { } words)
            where.Add($"name contains '{Quoted(words)}'");
        Dictionary<string, string> query = new() { ["q"] = string.Join(" and ", where), ["fields"] = $"nextPageToken,files({FileFields})" };
        int limit = call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1);
        return call.Session.PaginateAsync(HttpMethod.Get, "drive/v3/files", query, null, Files, limit, retryAll: true, cancellationToken);
    }

    // Inside a Drive search, a quote and a backslash are escaped.
    private static string Quoted(string value) => value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("'", "\\'", StringComparison.Ordinal);

    private static async Task<ConnectorOutcome> ReadTextAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string id = FileId(call);
        string path = $"drive/v3/files/{Uri.EscapeDataString(id)}";
        JsonNode? file = await call.Session.SendAsync(HttpMethod.Get, path, new Dictionary<string, string> { ["fields"] = FileFields }, null, retryAll: true, cancellationToken).ConfigureAwait(false);
        string type = ConnectorJson.Text(file?["mimeType"]) ?? string.Empty;

        string text;
        if (ExportAs.TryGetValue(type, out string? export))
        {
            text = await call.Session.ReadTextAsync($"{path}/export", new Dictionary<string, string> { ["mimeType"] = export }, MaxTextBytes, cancellationToken).ConfigureAwait(false);
        }
        else if (type.StartsWith("application/vnd.google-apps.", StringComparison.Ordinal))
        {
            throw new ConnectorException($"A Google file of this kind ({type}) cannot be read as text.");
        }
        else if (type.StartsWith("text/", StringComparison.Ordinal) || type is "application/json" or "application/xml" or "application/javascript" or "application/x-yaml")
        {
            text = await call.Session.ReadTextAsync(path, new Dictionary<string, string> { ["alt"] = "media" }, MaxTextBytes, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            throw new ConnectorException($"'{ConnectorJson.Text(file?["name"])}' is a {type} file, not a text: it cannot be read as text.");
        }

        JsonObject result = (JsonObject)file!.DeepClone();
        result["text"] = text;
        return new ConnectorOutcome(result, 1);
    }

    // A file of the Drive kept as a file of the workspace: as it is, or a Google file exported as a PDF.
    private static async Task<ConnectorOutcome> DownloadAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string id = FileId(call);
        string path = $"drive/v3/files/{Uri.EscapeDataString(id)}";
        JsonNode? file = await call.Session.SendAsync(HttpMethod.Get, path, new Dictionary<string, string> { ["fields"] = FileFields }, null, retryAll: true, cancellationToken).ConfigureAwait(false);
        string type = ConnectorJson.Text(file?["mimeType"]) ?? "application/octet-stream";
        string name = ConnectorJson.Text(file?["name"]) ?? id;
        if (type == FolderType)
            throw new ConnectorException($"'{name}' is a folder: give a file.");

        byte[] bytes;
        if (type.StartsWith("application/vnd.google-apps.", StringComparison.Ordinal))
        {
            // Docs, Sheets, Slides: their PDF, as a person exports it.
            bytes = await call.Session.ReadContentAsync(HttpMethod.Get, $"{path}/export", new Dictionary<string, string> { ["mimeType"] = "application/pdf" }, () => null, ConnectorFiles.MaxBytes, cancellationToken).ConfigureAwait(false);
            (name, type) = (name.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? name : name + ".pdf", "application/pdf");
        }
        else
        {
            bytes = await call.Session.ReadContentAsync(HttpMethod.Get, path, new Dictionary<string, string> { ["alt"] = "media" }, () => null, ConnectorFiles.MaxBytes, cancellationToken).ConfigureAwait(false);
        }

        JsonObject result = await ConnectorFiles.KeepAsync(call, name, type, bytes, cancellationToken).ConfigureAwait(false);
        result["drive_file_id"] = id;
        return new ConnectorOutcome(result, 1);
    }

    private static async Task<ConnectorOutcome> ShareAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string id = FileId(call);
        JsonObject permission = new() { ["role"] = call.Inputs.Text("role") ?? "reader" };
        Dictionary<string, string> query = [];
        if (call.Inputs.Text("email") is { } email)
        {
            permission["type"] = "user";
            permission["emailAddress"] = email;
            query["sendNotificationEmail"] = call.Inputs.Flag("notify") == false ? "false" : "true";
        }
        else
        {
            permission["type"] = "anyone";
        }

        JsonNode? given = await call.Session.SendAsync(HttpMethod.Post, $"drive/v3/files/{Uri.EscapeDataString(id)}/permissions", query, permission, retryAll: false, cancellationToken).ConfigureAwait(false);
        JsonNode? file = await call.Session.SendAsync(HttpMethod.Get, $"drive/v3/files/{Uri.EscapeDataString(id)}", new Dictionary<string, string> { ["fields"] = FileFields }, null, retryAll: true, cancellationToken).ConfigureAwait(false);
        JsonObject result = (JsonObject)(file?.DeepClone() ?? new JsonObject());
        result["permission"] = given?.DeepClone();
        return new ConnectorOutcome(result, 1);
    }

    private static async Task<ConnectorOutcome> TrashAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        JsonNode? file = await call.Session.SendAsync(HttpMethod.Patch, $"drive/v3/files/{Uri.EscapeDataString(FileId(call))}", new Dictionary<string, string> { ["fields"] = "id,name,trashed" }, new JsonObject { ["trashed"] = true }, retryAll: false, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(file?.DeepClone(), 1);
    }
}

/// <summary>Google Slides: presentations made, slides added with a title and a text, read as text, their words replaced.</summary>
public static class GoogleSlidesOperations
{
    private static readonly ConnectorField Presentation = new("presentation", "The presentation: its address (https://docs.google.com/presentation/d/…) or its ID", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "google_slides",
        DisplayName = "Google Slides",
        CredentialsTemplateId = GoogleConnectors.TemplateId,
        BaseUrl = "https://slides.googleapis.com/v1",
        ConnectionTest = GoogleCalendarOperations.Definition.ConnectionTest,
        Failure = GoogleConnectors.Failure("Google Slides"),
        Resources =
        [
            new ConnectorResource(
                "presentation",
                "Presentation",
                [
                    new ConnectorOperation { Id = "create", Label = "Create", Description = "Creates a presentation in the account's Drive, with one title slide.", Fields = [new ConnectorField("title", "The presentation's title", Place: ConnectorFieldPlace.None) { Required = true }], Run = CreateAsync },
                    new ConnectorOperation { Id = "read", Label = "Read", Description = "Reads the text of each slide of a presentation.", Fields = [Presentation], ReadOnly = true, Run = ReadAsync },
                    new ConnectorOperation
                    {
                        Id = "replace",
                        Label = "Replace text",
                        Description = "Replaces every occurrence of a text on the slides, to fill in a template for example.",
                        Fields =
                        [
                            Presentation,
                            new ConnectorField("find", "The text to find, for example {{name}}", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("replace_with", "The new text; when empty, the text found is deleted", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("match_case", "Match upper and lower case", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None) { DefaultValue = true },
                        ],
                        Run = ReplaceAsync,
                    },
                ]
            ),
            new ConnectorResource(
                "slide",
                "Slide",
                [
                    new ConnectorOperation
                    {
                        Id = "add",
                        Label = "Add",
                        Description = "Adds a slide with a title and text, using the presentation's \"Title and body\" layout.",
                        Fields =
                        [
                            Presentation,
                            new ConnectorField("slide_title", "The slide's title", Place: ConnectorFieldPlace.None),
                            new ConnectorField("body", "The slide's text: one line per point", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("position", "Where it goes: 1 puts it first; at the end when empty", ConnectorFieldKind.Number, ConnectorFieldPlace.None),
                        ],
                        Run = AddSlideAsync,
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call) => GoogleAddresses.IdOf(call.Inputs.Require("presentation"), "presentation");

    private static JsonObject Made(string id) => new() { ["presentation_id"] = id, ["address"] = $"https://docs.google.com/presentation/d/{id}/edit" };

    private static Task<JsonNode?> UpdateAsync(ConnectorCall call, string id, JsonArray requests, CancellationToken cancellationToken) =>
        call.Session.SendAsync(HttpMethod.Post, $"presentations/{Uri.EscapeDataString(id)}:batchUpdate", null, new JsonObject { ["requests"] = requests }, retryAll: false, cancellationToken);

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "presentations", null, new JsonObject { ["title"] = call.Inputs.Require("title") }, retryAll: false, cancellationToken).ConfigureAwait(false);
        JsonObject result = Made(ConnectorJson.Text(made?["presentationId"]) ?? throw new ConnectorException("Google Slides made no presentation."));
        result["title"] = made?["title"]?.DeepClone();
        return new ConnectorOutcome(result, 1);
    }

    private static async Task<ConnectorOutcome> ReadAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string id = Id(call);
        JsonNode? presentation = await call.Session.SendAsync(HttpMethod.Get, $"presentations/{Uri.EscapeDataString(id)}", null, null, retryAll: true, cancellationToken).ConfigureAwait(false);
        JsonArray slides = [];
        int number = 0;
        foreach (JsonNode? slide in presentation?["slides"] as JsonArray ?? [])
        {
            StringBuilder text = new();
            TextOf(slide?["pageElements"] as JsonArray, text);
            slides.Add(new JsonObject { ["number"] = ++number, ["slide_id"] = slide?["objectId"]?.DeepClone(), ["text"] = text.ToString() });
        }

        JsonObject result = Made(id);
        result["title"] = presentation?["title"]?.DeepClone();
        result["slides"] = slides;
        return new ConnectorOutcome(result, slides.Count);
    }

    // The text of shapes, of groups of shapes and of tables' cells.
    private static void TextOf(JsonArray? elements, StringBuilder text)
    {
        foreach (JsonNode? element in elements ?? [])
        {
            Runs(element?["shape"]?["text"], text);
            foreach (JsonNode? row in element?["table"]?["tableRows"] as JsonArray ?? [])
            foreach (JsonNode? cell in row?["tableCells"] as JsonArray ?? [])
                Runs(cell?["text"], text);
            TextOf(element?["elementGroup"]?["children"] as JsonArray, text);
        }
    }

    private static void Runs(JsonNode? text, StringBuilder into)
    {
        foreach (JsonNode? part in text?["textElements"] as JsonArray ?? [])
            into.Append(ConnectorJson.Text(part?["textRun"]?["content"]));
    }

    private static async Task<ConnectorOutcome> AddSlideAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string id = Id(call);
        (string? title, string? body) = (call.Inputs.Text("slide_title"), call.Inputs.Text("body"));
        if (title is null && body is null)
            throw new ConnectorException("The slide needs a title, a text, or both.");

        // IDs chosen here, so that the same call fills the slide's title and text.
        string slide = NewId("slide");
        (string titleBox, string bodyBox) = (NewId("title"), NewId("body"));
        JsonObject create = new()
        {
            ["objectId"] = slide,
            ["slideLayoutReference"] = new JsonObject { ["predefinedLayout"] = "TITLE_AND_BODY" },
            ["placeholderIdMappings"] = new JsonArray(
                new JsonObject { ["layoutPlaceholder"] = new JsonObject { ["type"] = "TITLE", ["index"] = 0 }, ["objectId"] = titleBox },
                new JsonObject { ["layoutPlaceholder"] = new JsonObject { ["type"] = "BODY", ["index"] = 0 }, ["objectId"] = bodyBox }
            ),
        };
        if (call.Inputs.Number("position") is { } position)
            create["insertionIndex"] = Math.Max(position - 1, 0);

        JsonArray requests = [new JsonObject { ["createSlide"] = create }];
        if (title is not null)
            requests.Add(new JsonObject { ["insertText"] = new JsonObject { ["objectId"] = titleBox, ["text"] = title } });
        if (body is not null)
            requests.Add(new JsonObject { ["insertText"] = new JsonObject { ["objectId"] = bodyBox, ["text"] = body } });

        _ = await UpdateAsync(call, id, requests, cancellationToken).ConfigureAwait(false);
        JsonObject result = Made(id);
        result["slide_id"] = slide;
        return new ConnectorOutcome(result, 1);
    }

    private static string NewId(string kind) => $"agv_{kind}_{Guid.NewGuid():N}";

    private static async Task<ConnectorOutcome> ReplaceAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string id = Id(call);
        JsonNode? answer = await UpdateAsync(
            call,
            id,
            [
                new JsonObject
                {
                    ["replaceAllText"] = new JsonObject
                    {
                        ["containsText"] = new JsonObject { ["text"] = call.Inputs.Require("find"), ["matchCase"] = call.Inputs.Flag("match_case") != false },
                        ["replaceText"] = call.Inputs.Text("replace_with") ?? string.Empty,
                    },
                },
            ],
            cancellationToken
        ).ConfigureAwait(false);
        JsonObject result = Made(id);
        result["occurrences_changed"] = answer?["replies"]?[0]?["replaceAllText"]?["occurrencesChanged"]?.DeepClone() ?? 0;
        return new ConnectorOutcome(result, 1);
    }
}

/// <summary>Google Forms: forms made with their questions, read, and their answers read by question.</summary>
public static class GoogleFormsOperations
{
    private static readonly ConnectorField Form = new("form", "The form: the address of its editor (https://docs.google.com/forms/d/…/edit) or its ID", Place: ConnectorFieldPlace.None) { Required = true };

    private static readonly ConnectorPagination Responses = new("responses", "nextPageToken", "pageToken", "pageSize", 500);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "google_forms",
        DisplayName = "Google Forms",
        CredentialsTemplateId = GoogleConnectors.TemplateId,
        BaseUrl = "https://forms.googleapis.com/v1",
        ConnectionTest = GoogleCalendarOperations.Definition.ConnectionTest,
        Failure = GoogleConnectors.Failure("Google Forms"),
        Resources =
        [
            new ConnectorResource(
                "form",
                "Form",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Creates a form with its questions, open to answers, and returns the address to send to people.",
                        Fields =
                        [
                            new ConnectorField("title", "The form's title", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("description", "The text under the title", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField(
                                "questions",
                                "The questions, as JSON: [{\"title\": \"Your name\", \"kind\": \"text\", \"required\": true}, {\"title\": \"Size\", \"kind\": \"choice\", \"options\": [\"S\", \"M\", \"L\"]}]. Kinds: text, paragraph, choice, checkboxes, dropdown",
                                ConnectorFieldKind.Json,
                                ConnectorFieldPlace.None
                            ),
                        ],
                        Run = CreateAsync,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a form: its title, its questions and the address where people answer it.", Fields = [Form], ReadOnly = true, Run = GetAsync },
                ]
            ),
            new ConnectorResource(
                "response",
                "Answer",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the answers sent to a form, each one grouped by question title.",
                        Fields = [Form, new ConnectorField("since", "Only the answers sent after this moment: 2026-11-12T08:00:00Z", Place: ConnectorFieldPlace.None)],
                        Pagination = Responses,
                        ReadOnly = true,
                        Run = ListResponsesAsync,
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call) => GoogleAddresses.IdOf(call.Inputs.Require("form"), "forms");

    private static JsonObject Described(string id, JsonNode? form) =>
        new()
        {
            ["form_id"] = id,
            ["title"] = form?["info"]?["title"]?.DeepClone(),
            ["answer_address"] = form?["responderUri"]?.DeepClone(),
            ["edit_address"] = $"https://docs.google.com/forms/d/{id}/edit",
        };

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string title = call.Inputs.Require("title");
        JsonArray requests = [];
        if (call.Inputs.Text("description") is { } description)
            requests.Add(new JsonObject { ["updateFormInfo"] = new JsonObject { ["info"] = new JsonObject { ["description"] = description }, ["updateMask"] = "description" } });

        JsonNode? questions = call.Inputs.Json("questions");
        if (questions is not null and not JsonArray)
            throw new ConnectorException("'questions' must be a JSON list of questions.");
        int index = 0;
        foreach (JsonNode? question in questions as JsonArray ?? [])
            requests.Add(new JsonObject { ["createItem"] = new JsonObject { ["item"] = Item(question, index + 1), ["location"] = new JsonObject { ["index"] = index++ } } });

        // Google takes only the title at creation; the rest comes after.
        JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "forms", null, new JsonObject { ["info"] = new JsonObject { ["title"] = title, ["documentTitle"] = title } }, retryAll: false, cancellationToken).ConfigureAwait(false);
        string id = ConnectorJson.Text(made?["formId"]) ?? throw new ConnectorException("Google Forms made no form.");
        if (requests.Count > 0)
        {
            try
            {
                _ = await call.Session.SendAsync(HttpMethod.Post, $"forms/{Uri.EscapeDataString(id)}:batchUpdate", null, new JsonObject { ["requests"] = requests }, retryAll: false, cancellationToken).ConfigureAwait(false);
            }
            catch (ConnectorException failure)
            {
                throw new ConnectorException($"The form was made (https://docs.google.com/forms/d/{id}/edit), but its questions were refused: {failure.Message}", failure.Status);
            }
        }

        return new ConnectorOutcome(Described(id, made), 1);
    }

    private static JsonObject Item(JsonNode? given, int number)
    {
        if (given is not JsonObject question || ConnectorJson.Text(question["title"]) is not { Length: > 0 } title)
            throw new ConnectorException($"Question {number} needs a title: {{\"title\": \"Your name\", \"kind\": \"text\"}}.");

        string kind = ConnectorJson.Text(question["kind"]) ?? "text";
        JsonObject asked = new() { ["required"] = question["required"] is JsonValue required && required.TryGetValue(out bool must) && must };
        switch (kind)
        {
            case "text" or "paragraph":
                asked["textQuestion"] = new JsonObject { ["paragraph"] = kind == "paragraph" };
                break;
            case "choice" or "checkboxes" or "dropdown":
                string[] options = (question["options"] as JsonArray ?? []).Select(o => ConnectorJson.Text(o)).OfType<string>().Where(o => o.Length > 0).ToArray();
                if (options.Length == 0)
                    throw new ConnectorException($"Question {number}, \"{title}\", needs its options: \"options\": [\"S\", \"M\"].");
                asked["choiceQuestion"] = new JsonObject
                {
                    ["type"] = kind switch { "choice" => "RADIO", "checkboxes" => "CHECKBOX", _ => "DROP_DOWN" },
                    ["options"] = new JsonArray([.. options.Select(o => (JsonNode)new JsonObject { ["value"] = o })]),
                };
                break;
            default:
                throw new ConnectorException($"Question {number}, \"{title}\": '{kind}' is not a kind of question. Kinds: text, paragraph, choice, checkboxes, dropdown.");
        }

        return new JsonObject { ["title"] = title, ["questionItem"] = new JsonObject { ["question"] = asked } };
    }

    private static Task<JsonNode?> FormAsync(ConnectorCall call, string id, CancellationToken cancellationToken) =>
        call.Session.SendAsync(HttpMethod.Get, $"forms/{Uri.EscapeDataString(id)}", null, null, retryAll: true, cancellationToken);

    private static async Task<ConnectorOutcome> GetAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string id = Id(call);
        JsonNode? form = await FormAsync(call, id, cancellationToken).ConfigureAwait(false);
        JsonObject result = Described(id, form);
        result["description"] = form?["info"]?["description"]?.DeepClone();
        result["items"] = form?["items"]?.DeepClone();
        return new ConnectorOutcome(result, 1);
    }

    private static async Task<ConnectorOutcome> ListResponsesAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string id = Id(call);
        Dictionary<string, string> titles = Questions(await FormAsync(call, id, cancellationToken).ConfigureAwait(false));
        Dictionary<string, string> query = [];
        if (call.Inputs.Text("since") is { } since)
            query["filter"] = $"timestamp >= {since}";
        int limit = call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1);
        ConnectorOutcome page = await call.Session.PaginateAsync(HttpMethod.Get, $"forms/{Uri.EscapeDataString(id)}/responses", query, null, Responses, limit, retryAll: true, cancellationToken).ConfigureAwait(false);

        JsonArray answers = [];
        foreach (JsonNode? response in page.Result as JsonArray ?? [])
        {
            JsonObject byTitle = [];
            foreach ((string questionId, JsonNode? answer) in response?["answers"] as JsonObject ?? [])
            {
                string[] values = (answer?["textAnswers"]?["answers"] as JsonArray ?? []).Select(a => ConnectorJson.Text(a?["value"])).OfType<string>().ToArray();
                if (values.Length == 0 && answer?["fileUploadAnswers"]?["answers"] is JsonArray files)
                    values = files.Select(f => ConnectorJson.Text(f?["fileName"])).OfType<string>().ToArray();
                byTitle[titles.GetValueOrDefault(questionId, questionId)] = values.Length == 1 ? values[0] : new JsonArray([.. values.Select(v => (JsonNode)v)]);
            }

            answers.Add(new JsonObject
            {
                ["response_id"] = response?["responseId"]?.DeepClone(),
                ["sent_at"] = response?["lastSubmittedTime"]?.DeepClone(),
                ["email"] = response?["respondentEmail"]?.DeepClone(),
                ["answers"] = byTitle,
            });
        }

        return new ConnectorOutcome(answers, answers.Count, page.HasMore);
    }

    // Each question's title by its ID, the rows of a grid named "grid: row".
    private static Dictionary<string, string> Questions(JsonNode? form)
    {
        Dictionary<string, string> titles = new(StringComparer.Ordinal);
        foreach (JsonNode? item in form?["items"] as JsonArray ?? [])
        {
            string title = ConnectorJson.Text(item?["title"]) ?? string.Empty;
            if (ConnectorJson.Text(item?["questionItem"]?["question"]?["questionId"]) is { } id)
                titles[id] = title;
            foreach (JsonNode? row in item?["questionGroupItem"]?["questions"] as JsonArray ?? [])
                if (ConnectorJson.Text(row?["questionId"]) is { } rowId)
                    titles[rowId] = $"{title}: {ConnectorJson.Text(row?["rowQuestion"]?["title"])}";
        }

        return titles;
    }
}

/// <summary>Google Contacts, through the People API: the account's contacts listed, found, made, changed and deleted.</summary>
public static partial class GoogleContactsOperations
{
    private const string Fields = "names,emailAddresses,phoneNumbers,organizations";

    private static readonly ConnectorPagination Connections = new("connections", "nextPageToken", "pageToken", "pageSize", 1000);

    private static readonly ConnectorField Contact = new("contact", "The contact's ID, people/c…, as Google gives it", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField FirstName = new("first_name", "The first name", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField LastName = new("last_name", "The last name", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Email = new("email", "The email address", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Phone = new("phone", "The phone number", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Company = new("company", "The company", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField JobTitle = new("job_title", "The job title", Place: ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "google_contacts",
        DisplayName = "Google Contacts",
        CredentialsTemplateId = GoogleConnectors.TemplateId,
        BaseUrl = "https://people.googleapis.com/v1",
        ConnectionTest = GoogleCalendarOperations.Definition.ConnectionTest,
        Failure = GoogleConnectors.Failure("Google Contacts"),
        Resources =
        [
            new ConnectorResource(
                "contact",
                "Contact",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the account's contacts.", Pagination = Connections, ReadOnly = true, Run = ListAsync },
                    new ConnectorOperation
                    {
                        Id = "search",
                        Label = "Search",
                        Description = "Finds contacts by the start of a name, an email address, a phone number or a company. Google returns 30 at most.",
                        Fields = [new ConnectorField("search_text", "What to look for", Place: ConnectorFieldPlace.None) { Required = true }],
                        ReadOnly = true,
                        Run = SearchAsync,
                    },
                    new ConnectorOperation { Id = "create", Label = "Create", Description = "Adds a contact.", Fields = [FirstName, LastName, Email, Phone, Company, JobTitle], Run = CreateAsync },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a contact. What is left empty stays as it is; a new email address or phone number replaces the old one.",
                        Fields = [Contact, FirstName, LastName, Email, Phone, Company, JobTitle],
                        Run = UpdateAsync,
                    },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a contact.", Fields = [Contact], Run = DeleteAsync },
                ]
            ),
        ],
    };

    /// <summary>people/c123, given as such or as its last part.</summary>
    private static string ResourceName(ConnectorCall call)
    {
        string given = call.Inputs.Require("contact").Trim();
        string name = given.StartsWith("people/", StringComparison.Ordinal) ? given : $"people/{given}";
        return ContactName().IsMatch(name) ? name : throw new ConnectorException($"'{given}' is not a contact's ID: Google gives them as people/c….");
    }

    [GeneratedRegex(@"^people/[A-Za-z0-9_-]+$")]
    private static partial Regex ContactName();

    // A contact in plain fields, its ID first; what Google keeps more stays under "person".
    private static JsonObject Plain(JsonNode? person) =>
        new()
        {
            ["contact"] = person?["resourceName"]?.DeepClone(),
            ["name"] = person?["names"]?[0]?["displayName"]?.DeepClone(),
            ["first_name"] = person?["names"]?[0]?["givenName"]?.DeepClone(),
            ["last_name"] = person?["names"]?[0]?["familyName"]?.DeepClone(),
            ["emails"] = new JsonArray([.. (person?["emailAddresses"] as JsonArray ?? []).Select(e => e?["value"]?.DeepClone())]),
            ["phones"] = new JsonArray([.. (person?["phoneNumbers"] as JsonArray ?? []).Select(p => p?["value"]?.DeepClone())]),
            ["company"] = person?["organizations"]?[0]?["name"]?.DeepClone(),
            ["job_title"] = person?["organizations"]?[0]?["title"]?.DeepClone(),
        };

    private static async Task<ConnectorOutcome> ListAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        int limit = call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1);
        ConnectorOutcome page = await call.Session.PaginateAsync(HttpMethod.Get, "people/me/connections", new Dictionary<string, string> { ["personFields"] = Fields, ["sortOrder"] = "FIRST_NAME_ASCENDING" }, null, Connections, limit, retryAll: true, cancellationToken).ConfigureAwait(false);
        JsonArray contacts = [.. (page.Result as JsonArray ?? []).Select(p => (JsonNode)Plain(p))];
        return new ConnectorOutcome(contacts, contacts.Count, page.HasMore);
    }

    private static async Task<ConnectorOutcome> SearchAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        // Google asks for an empty search first, which brings its index up to date.
        _ = await call.Session.SendAsync(HttpMethod.Get, "people:searchContacts", new Dictionary<string, string> { ["query"] = string.Empty, ["readMask"] = Fields }, null, retryAll: true, cancellationToken).ConfigureAwait(false);
        JsonNode? found = await call.Session.SendAsync(HttpMethod.Get, "people:searchContacts", new Dictionary<string, string> { ["query"] = call.Inputs.Require("search_text"), ["readMask"] = Fields, ["pageSize"] = "30" }, null, retryAll: true, cancellationToken).ConfigureAwait(false);
        JsonArray contacts = [.. (found?["results"] as JsonArray ?? []).Select(r => (JsonNode)Plain(r?["person"]))];
        return new ConnectorOutcome(contacts, contacts.Count);
    }

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        JsonObject person = Person(call, existing: null, out _);
        if (person.Count == 0)
            throw new ConnectorException("The contact needs at least a name, an email address, a phone number or a company.");
        JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "people:createContact", new Dictionary<string, string> { ["personFields"] = Fields }, person, retryAll: false, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(Plain(made), 1);
    }

    private static async Task<ConnectorOutcome> UpdateAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string name = ResourceName(call);
        JsonNode? existing = await call.Session.SendAsync(HttpMethod.Get, name, new Dictionary<string, string> { ["personFields"] = $"{Fields},metadata" }, null, retryAll: true, cancellationToken).ConfigureAwait(false);
        JsonObject person = Person(call, existing, out List<string> changed);
        if (changed.Count == 0)
            throw new ConnectorException("Nothing to change: give at least one field.");

        // Google takes a change only with the version of the contact it was read at.
        person["etag"] = existing?["etag"]?.DeepClone();
        person["metadata"] = existing?["metadata"]?.DeepClone();
        JsonNode? updated = await call.Session.SendAsync(HttpMethod.Patch, $"{name}:updateContact", new Dictionary<string, string> { ["updatePersonFields"] = string.Join(',', changed), ["personFields"] = Fields }, person, retryAll: false, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(Plain(updated), 1);
    }

    private static async Task<ConnectorOutcome> DeleteAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string name = ResourceName(call);
        _ = await call.Session.SendAsync(HttpMethod.Delete, $"{name}:deleteContact", null, null, retryAll: false, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(new JsonObject { ["deleted"] = name }, 1);
    }

    // The fields given, over what the contact has: a first name alone keeps the last name, a company alone keeps the job title.
    private static JsonObject Person(ConnectorCall call, JsonNode? existing, out List<string> changed)
    {
        changed = [];
        JsonObject person = [];
        (string? first, string? last) = (call.Inputs.Text("first_name"), call.Inputs.Text("last_name"));
        if (first is not null || last is not null)
        {
            JsonObject name = new() { ["givenName"] = first ?? ConnectorJson.Text(existing?["names"]?[0]?["givenName"]), ["familyName"] = last ?? ConnectorJson.Text(existing?["names"]?[0]?["familyName"]) };
            person["names"] = new JsonArray(name);
            changed.Add("names");
        }

        if (call.Inputs.Text("email") is { } email)
        {
            person["emailAddresses"] = new JsonArray(new JsonObject { ["value"] = email });
            changed.Add("emailAddresses");
        }

        if (call.Inputs.Text("phone") is { } phone)
        {
            person["phoneNumbers"] = new JsonArray(new JsonObject { ["value"] = phone });
            changed.Add("phoneNumbers");
        }

        (string? company, string? job) = (call.Inputs.Text("company"), call.Inputs.Text("job_title"));
        if (company is not null || job is not null)
        {
            JsonObject organization = new() { ["name"] = company ?? ConnectorJson.Text(existing?["organizations"]?[0]?["name"]), ["title"] = job ?? ConnectorJson.Text(existing?["organizations"]?[0]?["title"]) };
            person["organizations"] = new JsonArray(organization);
            changed.Add("organizations");
        }

        return person;
    }
}

/// <summary>Google Tasks: the tasks of a list (the account's default list unless another is named), listed, made, changed, done, deleted.</summary>
public static class GoogleTasksOperations
{
    private const string DefaultList = "@default";
    private const string ListsList = "lists";

    private static readonly ConnectorPagination Tasks = new("items", "nextPageToken", "pageToken", "maxResults", 100);

    private static readonly ConnectorField TaskList = new("list", "The task list; the account's default list when empty", Place: ConnectorFieldPlace.None) { List = ListsList };
    private static readonly ConnectorField TaskId = new("task_id", "The task's ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Title = new("title", "What to do", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Notes = new("notes", "Notes on the task", ConnectorFieldKind.LongText, ConnectorFieldPlace.None);
    private static readonly ConnectorField Due = new("due", "The day it is due: 2026-11-12. Google keeps only the day, not the time", Place: ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "google_tasks",
        DisplayName = "Google Tasks",
        CredentialsTemplateId = GoogleConnectors.TemplateId,
        BaseUrl = "https://tasks.googleapis.com/tasks/v1",
        ConnectionTest = GoogleCalendarOperations.Definition.ConnectionTest,
        Failure = GoogleConnectors.Failure("Google Tasks"),
        Lists =
        [
            new ConnectorList
            {
                Id = ListsList,
                Path = "users/@me/lists",
                Pagination = Tasks,
                ValuePath = "id",
                Label = item => ConnectorJson.Text(item["title"]),
            },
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
                        Description = "Lists the tasks of a list: only those to do, or all of them.",
                        Fields = [TaskList, new ConnectorField("include_done", "Include the tasks already done", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Pagination = Tasks,
                        ReadOnly = true,
                        Run = ListAsync,
                    },
                    new ConnectorOperation { Id = "create", Label = "Create", Description = "Adds a task to a list.", Fields = [TaskList, Title with { Required = true }, Notes, Due], Run = CreateAsync },
                    new ConnectorOperation { Id = "update", Label = "Update", Description = "Changes a task. What is left empty stays as it is.", Fields = [TaskList, TaskId, Title, Notes, Due], Run = UpdateAsync },
                    new ConnectorOperation { Id = "complete", Label = "Mark done", Description = "Marks a task as done.", Fields = [TaskList, TaskId], Run = CompleteAsync },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes a task.", Fields = [TaskList, TaskId], Run = DeleteAsync },
                ]
            ),
        ],
    };

    // The default list is named @default, as is, in the address.
    private static string ListPath(ConnectorCall call) => $"lists/{(call.Inputs.Text("list") is { } list ? Uri.EscapeDataString(list) : DefaultList)}/tasks";

    private static string TaskPath(ConnectorCall call) => $"{ListPath(call)}/{Uri.EscapeDataString(call.Inputs.Require("task_id"))}";

    private static Task<ConnectorOutcome> ListAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        bool all = call.Inputs.Flag("include_done") == true;
        // A task done in Google's own apps is hidden: it is shown only when asked.
        Dictionary<string, string> query = new() { ["showCompleted"] = all ? "true" : "false", ["showHidden"] = all ? "true" : "false" };
        int limit = call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1);
        return call.Session.PaginateAsync(HttpMethod.Get, ListPath(call), query, null, Tasks, limit, retryAll: true, cancellationToken);
    }

    private static JsonObject Body(ConnectorCall call)
    {
        JsonObject task = [];
        if (call.Inputs.Text("title") is { } title)
            task["title"] = title;
        if (call.Inputs.Text("notes") is { } notes)
            task["notes"] = notes;
        if (call.Inputs.Text("due") is { } due)
            task["due"] = DateOnly.TryParseExact(due, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateOnly day)
                ? $"{day:yyyy-MM-dd}T00:00:00.000Z"
                : throw new ConnectorException($"'{due}' is not a day: write 2026-11-12.");
        return task;
    }

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, CancellationToken cancellationToken) =>
        new((await call.Session.SendAsync(HttpMethod.Post, ListPath(call), null, Body(call), retryAll: false, cancellationToken).ConfigureAwait(false))?.DeepClone(), 1);

    private static async Task<ConnectorOutcome> UpdateAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        JsonObject task = Body(call);
        if (task.Count == 0)
            throw new ConnectorException("Nothing to change: give a title, notes or a day.");
        return new((await call.Session.SendAsync(HttpMethod.Patch, TaskPath(call), null, task, retryAll: false, cancellationToken).ConfigureAwait(false))?.DeepClone(), 1);
    }

    private static async Task<ConnectorOutcome> CompleteAsync(ConnectorCall call, CancellationToken cancellationToken) =>
        new((await call.Session.SendAsync(HttpMethod.Patch, TaskPath(call), null, new JsonObject { ["status"] = "completed" }, retryAll: false, cancellationToken).ConfigureAwait(false))?.DeepClone(), 1);

    private static async Task<ConnectorOutcome> DeleteAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        _ = await call.Session.SendAsync(HttpMethod.Delete, TaskPath(call), null, null, retryAll: false, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(new JsonObject { ["deleted"] = call.Inputs.Require("task_id") }, 1);
    }
}

public sealed class GoogleDocsService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GoogleDocsOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

public sealed class GoogleDriveService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GoogleDriveOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

public sealed class GoogleSlidesService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GoogleSlidesOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

public sealed class GoogleFormsService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GoogleFormsOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

public sealed class GoogleContactsService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GoogleContactsOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

public sealed class GoogleTasksService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GoogleTasksOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
