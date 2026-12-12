using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// The people a document goes to, written one per line (or separated by semicolons) as a person types them: "Anna Lee
/// &lt;anna@acme.co&gt;", with "as Client" after it for the role a template gives them.
/// </summary>
public static partial class SignatureParties
{
    public sealed record Party(string Email, string? FirstName, string? LastName, string? Role);

    [GeneratedRegex(@"^\s*(?<name>[^<]*?)\s*<\s*(?<email>[^<>\s]+@[^<>\s]+)\s*>\s*(?:as\s+(?<role>.+?))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Named();

    [GeneratedRegex(@"^\s*(?<email>[^<>\s]+@[^<>\s]+)\s*(?:as\s+(?<role>.+?))?\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Bare();

    public static IReadOnlyList<Party> Read(string? text)
    {
        List<Party> parties = [];
        foreach (string line in (text ?? string.Empty).Split(['\n', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            Match match = Named().Match(line);
            if (!match.Success)
                match = Bare().Match(line);
            if (!match.Success)
                throw new ConnectorException($"'{line}' is not a person: write Anna Lee <anna@acme.co>, one per line.");
            string name = match.Groups["name"].Success ? match.Groups["name"].Value.Trim().Trim('"') : string.Empty;
            int space = name.IndexOf(' ', StringComparison.Ordinal);
            string? first = name.Length == 0 ? null : space < 0 ? name : name[..space];
            string? last = space < 0 ? null : name[(space + 1)..].Trim();
            string? role = match.Groups["role"].Success && match.Groups["role"].Value.Trim() is { Length: > 0 } r ? r : null;
            parties.Add(new Party(match.Groups["email"].Value.Trim(), first, last, role));
        }

        return parties.Count > 0 ? parties : throw new ConnectorException("Give at least one person: Anna Lee <anna@acme.co>, one per line.");
    }
}

/// <summary>
/// Yousign's API v3 (read 2026-11-20; Yousign now calls itself Youtrust, its API is the same), with an API key of the production or the
/// sandbox (each reaches its own): signature requests (listed, read, sent, reminded, canceled). Sending one makes it as Yousign asks:
/// the request, the document fetched from its address, the signers with a signature field each, then its activation.
/// </summary>
public static class YousignOperations
{
    public const string TemplateId = "yousign";
    public const string EnvironmentField = "environment";

    private static readonly ConnectorField RequestId = new("signature_request_id", "The signature request: its ID", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "yousign",
        DisplayName = "Yousign",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.yousign.app/v3",
        Region = new ConnectorRegion(EnvironmentField, [("production", "https://api.yousign.app/v3"), ("sandbox", "https://api-sandbox.yousign.app/v3")]),
        SessionFields = [EnvironmentField],
        ConnectionTest = new ConnectorSessionTest("workspaces?limit=1", answer => $"Connected to Yousign: {ConnectorJson.Text(answer?["data"]?[0]?["name"]) ?? "its workspace"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "signature_request",
                "Signature request",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the signature requests made through the API, the latest first: their ID, name, status and signers. Filters by status or name.",
                        Fields = [new ConnectorField("status", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("ongoing", "Waiting for signatures"), ("done", "Signed"), ("declined", "Declined"), ("expired", "Expired"), ("canceled", "Canceled"), ("draft", "Draft")] }, new ConnectorField("q", "Only those whose name has these words", Place: ConnectorFieldPlace.None)],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Text("status") is { } status)
                                query["status[eq]"] = status;
                            if (call.Inputs.Text("q") is { } words)
                                query["q"] = words;
                            return call.Session.PaginateAsync(HttpMethod.Get, "signature_requests", query, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a signature request: its status, documents, and each signer's status.", Fields = [RequestId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"signature_requests/{Id(call)}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send for signature",
                        Description = "Sends a document to be signed: a PDF or Word file fetched from its address, to one or more signers, who get it by email. Each signer gets a signature field on the last page, or where the document's Yousign anchors say.",
                        Fields =
                        [
                            new ConnectorField("name", "The request's name, which the signers see", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("file_url", "The document's address: a PDF or Word file the server can fetch", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("signers", "The signers, one per line: Anna Lee <anna@acme.co>", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("anchors", "The document has Yousign anchors ({{s1|signature|180|60}}) for the signature fields", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None),
                            new ConnectorField("level", "The signature's level", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("electronic_signature", "Simple"), ("advanced_electronic_signature", "Advanced"), ("qualified_electronic_signature", "Qualified")], DefaultValue = "electronic_signature" },
                            new ConnectorField("locale", "The signers' language", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("fr", "French"), ("en", "English"), ("de", "German"), ("es", "Spanish"), ("it", "Italian"), ("nl", "Dutch"), ("pt", "Portuguese")], DefaultValue = "fr" },
                            new ConnectorField("expiration_date", "It ends on: 2026-12-31", Place: ConnectorFieldPlace.None),
                            new ConnectorField("external_id", "An ID of yours to find it again: a deal's, a candidate's", Place: ConnectorFieldPlace.None),
                        ],
                        Run = SendAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "remind",
                        Label = "Remind",
                        Description = "Reminds by email each signer who has not signed yet.",
                        Fields = [RequestId],
                        Run = async (call, ct) =>
                        {
                            JsonNode? request = await call.Session.SendAsync(HttpMethod.Get, $"signature_requests/{Id(call)}", null, null, retryAll: true, ct).ConfigureAwait(false);
                            int reminded = 0;
                            foreach (JsonNode? signer in request?["signers"] as JsonArray ?? [])
                            {
                                if (ConnectorJson.Text(signer?["status"]) == "notified" && ConnectorJson.Text(signer?["id"]) is { } signerId)
                                {
                                    await call.Session.SendAsync(HttpMethod.Post, $"signature_requests/{Id(call)}/signers/{Uri.EscapeDataString(signerId)}/send_reminder", null, null, retryAll: false, ct).ConfigureAwait(false);
                                    reminded++;
                                }
                            }

                            return new ConnectorOutcome(new JsonObject { ["reminded"] = reminded, ["signature_request_id"] = call.Inputs.Require("signature_request_id") }, reminded);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "cancel",
                        Label = "Cancel",
                        Description = "Cancels a signature request waiting for signatures: it cannot be signed any more, nor started again.",
                        Fields = [RequestId, new ConnectorField("reason", "Why", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("contractualization_aborted", "The agreement is off"), ("errors_in_document", "The document has errors"), ("other", "Other")], DefaultValue = "other" }, new ConnectorField("note", "A note, 500 characters at most", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject body = new() { ["reason"] = call.Inputs.Text("reason") ?? "other" };
                            if (call.Inputs.Text("note") is { } note)
                                body["custom_note"] = note.Length <= 500 ? note : note[..500];
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"signature_requests/{Id(call)}/cancel", null, body, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static readonly ConnectorPagination Pages = new("data", "meta.next_cursor", "after", "limit", 100);

    private static string Id(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("signature_request_id"));

    private static async Task<ConnectorOutcome> SendAsync(ConnectorCall call, CancellationToken ct)
    {
        IReadOnlyList<SignatureParties.Party> signers = SignatureParties.Read(call.Inputs.Require("signers"));
        string address = call.Inputs.Require("file_url");
        byte[] file = await call.Session.DownloadAsync(address, ct).ConfigureAwait(false);
        string fileName = Path.GetFileName(new Uri(address).AbsolutePath) is { Length: > 0 } given && given.Contains('.', StringComparison.Ordinal) ? given : "document.pdf";
        bool anchors = call.Inputs.Flag("anchors") == true;

        JsonObject made = new() { ["name"] = call.Inputs.Require("name"), ["delivery_mode"] = "email", ["timezone"] = "Europe/Paris" };
        if (call.Inputs.Text("expiration_date") is { } ends)
            made["expiration_date"] = ends;
        if (call.Inputs.Text("external_id") is { } external)
            made["external_id"] = external;
        JsonNode? request = await call.Session.SendAsync(HttpMethod.Post, "signature_requests", null, made, retryAll: false, ct).ConfigureAwait(false);
        string id = ConnectorJson.Text(request?["id"]) ?? throw new ConnectorException("Yousign made the signature request without giving its ID.");
        string at = $"signature_requests/{Uri.EscapeDataString(id)}";

        JsonNode? document = await call.Session.SendContentAsync(HttpMethod.Post, $"{at}/documents", null, () =>
        {
            MultipartFormDataContent form = [];
            ByteArrayContent part = new(file);
            part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(FileText.TypeOf(fileName));
            form.Add(part, "file", fileName);
            form.Add(new StringContent("signable_document"), "nature");
            if (anchors)
                form.Add(new StringContent("true"), "parse_anchors");
            return form;
        }, retryAll: false, ct).ConfigureAwait(false);
        string documentId = ConnectorJson.Text(document?["id"]) ?? throw new ConnectorException("Yousign took the document without giving its ID.");
        int pages = document?["total_pages"] is JsonValue count && count.TryGetValue(out int p) && p > 0 ? p : 1;

        for (int i = 0; i < signers.Count; i++)
        {
            SignatureParties.Party party = signers[i];
            JsonObject signer = new()
            {
                ["info"] = new JsonObject { ["email"] = party.Email, ["first_name"] = party.FirstName ?? party.Email.Split('@')[0], ["last_name"] = party.LastName ?? "-", ["locale"] = call.Inputs.Text("locale") ?? "fr" },
                ["signature_level"] = call.Inputs.Text("level") ?? "electronic_signature",
                ["signature_authentication_mode"] = "otp_email",
            };
            // Without anchors, each signer signs at the foot of the last page, three to a row.
            if (!anchors)
                signer["fields"] = new JsonArray(new JsonObject { ["type"] = "signature", ["document_id"] = documentId, ["page"] = pages, ["x"] = 40 + (i % 3 * 180), ["y"] = 690 - (i / 3 * 80), ["width"] = 160, ["height"] = 60 });
            await call.Session.SendAsync(HttpMethod.Post, $"{at}/signers", null, signer, retryAll: false, ct).ConfigureAwait(false);
        }

        JsonNode? activated = await call.Session.SendAsync(HttpMethod.Post, $"{at}/activate", null, [], retryAll: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome(new JsonObject { ["signature_request_id"] = id, ["status"] = ConnectorJson.Text(activated?["status"]) ?? "ongoing", ["signers"] = signers.Count }, 1);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["detail"]) ?? ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "Yousign refused the API key. Make one in Yousign (API, API keys), for the environment the connection names: a sandbox key reaches the sandbox only.",
            403 => $"Yousign does not allow this to this key{(said is null ? "" : $": {said}")}. Its plan (Plus, Pro or Scale) or its scope may not.",
            404 => "Yousign cannot find this signature request. Check its ID and the environment.",
            _ => said is null ? ConnectorJson.StatusMessage("Yousign", reply) : $"Yousign: {said}",
        };
    }
}

/// <summary>
/// PandaDoc's API v1 (read 2026-11-20), with an API key (Authorization: API-Key …): templates, and documents made from them (listed,
/// read, made and sent). A document made is first "uploaded", then a draft a few seconds later: it is sent once it is one.
/// </summary>
public static class PandaDocOperations
{
    public const string TemplateId = "pandadoc";

    private static readonly ConnectorField DocumentId = new("document_id", "The document: its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorPagination Pages = new("results", string.Empty, "page", "count", 100) { PageNumber = true };

    // PandaDoc filters documents by its status codes.
    private static readonly IReadOnlyDictionary<string, string> StatusCodes = new Dictionary<string, string> { ["draft"] = "0", ["sent"] = "1", ["completed"] = "2", ["viewed"] = "5", ["waiting_approval"] = "6", ["paid"] = "10", ["voided"] = "11", ["declined"] = "12" };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "pandadoc",
        DisplayName = "PandaDoc",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.pandadoc.com/public/v1",
        Auth = ConnectorAuth.InHeader("Authorization", "API-Key "),
        ConnectionTest = new ConnectorSessionTest("members/current", answer => $"Connected to PandaDoc as {ConnectorJson.Text(answer?["email"]) ?? "this member"}{(ConnectorJson.Text(answer?["workspace_name"]) is { } workspace ? $" ({workspace})" : "")}."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = "templates", Path = "templates", Pagination = Pages, ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) }],
        Resources =
        [
            new ConnectorResource("template", "Template", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the templates: their ID and name. Filters by words in the name.", Path = "templates", Fields = [new ConnectorField("q", "Only those with these words", Place: ConnectorFieldPlace.Query)], Pagination = Pages }]),
            new ConnectorResource(
                "document",
                "Document",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the documents, the latest changed first: their ID, name, status and dates. Filters by status, words or template.",
                        Fields = [new ConnectorField("status", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("draft", "Draft"), ("sent", "Sent"), ("viewed", "Viewed"), ("completed", "Completed"), ("declined", "Declined"), ("waiting_approval", "Waiting for approval"), ("paid", "Paid"), ("voided", "Voided")] }, new ConnectorField("q", "Only those with these words", Place: ConnectorFieldPlace.None), new ConnectorField("template_id", "Only those made from this template", Place: ConnectorFieldPlace.None) { List = "templates" }],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["order_by"] = "-date_modified" };
                            if (call.Inputs.Text("status") is { } status)
                                query["status"] = StatusCodes.TryGetValue(status, out string? code) ? code : throw new ConnectorException($"'{status}' is not a PandaDoc status.");
                            if (call.Inputs.Text("q") is { } words)
                                query["q"] = words;
                            if (call.Inputs.Text("template_id") is { } template)
                                query["template_id"] = template;
                            return call.Session.PaginateAsync(HttpMethod.Get, "documents", query, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a document: its status, recipients (and who has completed it), fields, tokens and total.", Fields = [DocumentId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"documents/{Id(call)}/details", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create from template",
                        Description = "Makes a document from a template, for its recipients, with its variables filled in; sends it to them when said.",
                        Fields =
                        [
                            new ConnectorField("template_id", "The template", Place: ConnectorFieldPlace.None) { Required = true, List = "templates" },
                            new ConnectorField("name", "The document's name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("recipients", "The recipients, one per line, with the template's role: Anna Lee <anna@acme.co> as Client", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("tokens", "The template's variables, one per line: Client.Company=Acme", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("send", "Send it to the recipients once made", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None),
                            new ConnectorField("subject", "The email's subject, when sent", Place: ConnectorFieldPlace.None),
                            new ConnectorField("message", "The email's message, when sent", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                        ],
                        Run = CreateAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send",
                        Description = "Sends a draft document to its recipients by email.",
                        Fields = [DocumentId, new ConnectorField("subject", "The email's subject", Place: ConnectorFieldPlace.None), new ConnectorField("message", "The email's message", ConnectorFieldKind.LongText, ConnectorFieldPlace.None)],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"documents/{Id(call)}/send", null, Sending(call), retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1),
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("document_id"));

    private static JsonObject Sending(ConnectorCall call)
    {
        JsonObject body = [];
        if (call.Inputs.Text("subject") is { } subject)
            body["subject"] = subject;
        if (call.Inputs.Text("message") is { } message)
            body["message"] = message;
        return body;
    }

    /// <summary>Waits between two looks at a new document's status: a test makes it nothing.</summary>
    public static TimeSpan DraftWait { get; set; } = TimeSpan.FromSeconds(2);

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, CancellationToken ct)
    {
        JsonArray recipients = [];
        foreach (SignatureParties.Party party in SignatureParties.Read(call.Inputs.Require("recipients")))
        {
            JsonObject recipient = new() { ["email"] = party.Email };
            if (party.FirstName is { } first)
                recipient["first_name"] = first;
            if (party.LastName is { } last)
                recipient["last_name"] = last;
            if (party.Role is { } role)
                recipient["role"] = role;
            recipients.Add(recipient);
        }

        JsonObject document = new() { ["template_uuid"] = call.Inputs.Require("template_id"), ["recipients"] = recipients };
        if (call.Inputs.Text("name") is { } name)
            document["name"] = name;
        if (call.Inputs.Text("tokens") is { } tokens)
        {
            JsonArray filled = [];
            foreach (string line in tokens.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int equals = line.IndexOf('=', StringComparison.Ordinal);
                if (equals <= 0)
                    throw new ConnectorException($"'{line}' is not a variable: write Client.Company=Acme, one per line.");
                filled.Add(new JsonObject { ["name"] = line[..equals].Trim(), ["value"] = line[(equals + 1)..].Trim() });
            }

            document["tokens"] = filled;
        }

        JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "documents", null, document, retryAll: false, ct).ConfigureAwait(false);
        string id = ConnectorJson.Text(made?["id"]) ?? throw new ConnectorException("PandaDoc made the document without giving its ID.");
        if (call.Inputs.Flag("send") != true)
            return new ConnectorOutcome(made?.DeepClone(), 1);

        string status = ConnectorJson.Text(made?["status"]) ?? "document.uploaded";
        for (int look = 0; status == "document.uploaded" && look < 15; look++)
        {
            await Task.Delay(DraftWait, ct).ConfigureAwait(false);
            status = ConnectorJson.Text((await call.Session.SendAsync(HttpMethod.Get, $"documents/{Uri.EscapeDataString(id)}", null, null, retryAll: true, ct).ConfigureAwait(false))?["status"]) ?? status;
        }

        if (status != "document.draft")
            throw new ConnectorException($"PandaDoc made the document ({id}) but it is not ready to send ({status}): send it with Document, Send in a moment.");
        JsonNode? sent = await call.Session.SendAsync(HttpMethod.Post, $"documents/{Uri.EscapeDataString(id)}/send", null, Sending(call), retryAll: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome(sent?.DeepClone(), 1);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = reply.Json?["detail"] switch
        {
            JsonObject fields => string.Join("; ", fields.Select(f => $"{f.Key}: {(f.Value is JsonArray list ? string.Join(", ", list.Select(ConnectorJson.Text)) : ConnectorJson.Text(f.Value))}")),
            JsonNode detail => ConnectorJson.Text(detail),
            null => null,
        };
        return reply.Status switch
        {
            401 => "PandaDoc refused the API key. Make one in PandaDoc: Settings, Integrations, API (Developer Dashboard).",
            403 => $"PandaDoc does not allow this to this key{(said is null ? "" : $": {said}")}.",
            404 => "PandaDoc cannot find this document or template. Check its ID.",
            _ => said is null ? ConnectorJson.StatusMessage("PandaDoc", reply) : $"PandaDoc: {said}",
        };
    }
}

/// <summary>
/// DocuSign's eSignature API v2.1 (read 2026-11-20), connected by signing in with DocuSign: each account has an address of its own,
/// found with the token (its base URI, on docusign.net), the default account unless one is named. Envelopes (listed, read, sent from a
/// template or a document, resent, voided) and templates. Its triggers need an admin and a Connect key made in DocuSign.
/// </summary>
public static class DocuSignOperations
{
    public const string TemplateId = "docusign";
    public const string AccountField = "account_id";
    public const string ConnectKeyField = "connect_key";
    public const string UserInfoUrl = "https://account.docusign.com/oauth/userinfo";

    private static readonly ConnectorField EnvelopeId = new("envelope_id", "The envelope: its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Subject = new("subject", "The email's subject, 100 characters at most", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Message = new("message", "The email's message", ConnectorFieldKind.LongText, ConnectorFieldPlace.None);
    private static readonly ConnectorPagination Templates = new("envelopeTemplates", string.Empty, "start_position", "count", 100) { Offset = true };
    private static readonly ConnectorPagination Envelopes = new("envelopes", string.Empty, "start_position", "count", 100) { Offset = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "docusign",
        DisplayName = "DocuSign",
        CredentialsTemplateId = TemplateId,
        // Never called: each connection's own address is found with its token.
        BaseUrl = "https://www.docusign.net/restapi/v2.1",
        FindBaseUrl = new ConnectorBaseUrlFinder([AccountField], [".docusign.net"], FindAsync),
        SessionFields = [ConnectKeyField],
        ConnectionTest = new ConnectorSessionTest("templates?count=1", answer => $"Connected to DocuSign: {ConnectorJson.Text(answer?["totalSetSize"]) ?? "its"} template(s)."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = "templates", Path = "templates", Pagination = Templates, ValuePath = "templateId", Label = item => ConnectorJson.Text(item["name"]) }],
        Resources =
        [
            new ConnectorResource("template", "Template", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the templates: their ID, name and roles' description. Filters by words.", Path = "templates", Fields = [new ConnectorField("search_text", "Only those with these words", Place: ConnectorFieldPlace.Query)], Pagination = Templates }]),
            new ConnectorResource(
                "envelope",
                "Envelope",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the envelopes changed in the last 30 days (or since a day): their ID, subject, status and dates. Filters by status or words.",
                        Fields = [new ConnectorField("status", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("sent", "Sent"), ("delivered", "Opened"), ("completed", "Completed"), ("declined", "Declined"), ("voided", "Voided"), ("created", "Draft")] }, new ConnectorField("from_date", "Changed since: 2026-11-01", Place: ConnectorFieldPlace.None), new ConnectorField("search_text", "Only those with these words", Place: ConnectorFieldPlace.None)],
                        Pagination = Envelopes,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["from_date"] = call.Inputs.Text("from_date") ?? DateTimeOffset.UtcNow.AddDays(-30).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), ["order"] = "desc" };
                            if (call.Inputs.Text("status") is { } status)
                                query["status"] = status;
                            if (call.Inputs.Text("search_text") is { } words)
                                query["search_text"] = words;
                            return call.Session.PaginateAsync(HttpMethod.Get, "envelopes", query, null, Envelopes, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an envelope: its status, subject, sender, and each recipient's status.", Fields = [EnvelopeId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"envelopes/{Id(call)}", new Dictionary<string, string> { ["include"] = "recipients" }, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "send_template",
                        Label = "Send from template",
                        Description = "Sends an envelope made from a template to its signers, each in one of the template's roles.",
                        Fields = [new ConnectorField("template_id", "The template", Place: ConnectorFieldPlace.None) { Required = true, List = "templates" }, new ConnectorField("signers", "The signers, one per line, with the template's role: Anna Lee <anna@acme.co> as Signer", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }, Subject, Message],
                        Run = async (call, ct) =>
                        {
                            JsonArray roles = [];
                            foreach (SignatureParties.Party party in SignatureParties.Read(call.Inputs.Require("signers")))
                                roles.Add(new JsonObject { ["roleName"] = party.Role ?? throw new ConnectorException($"Give {party.Email}'s role in the template: {party.Email} as Signer."), ["name"] = Name(party), ["email"] = party.Email });
                            JsonObject envelope = Envelope(call);
                            envelope["templateId"] = call.Inputs.Require("template_id");
                            envelope["templateRoles"] = roles;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "envelopes", null, envelope, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "send_document",
                        Label = "Send a document",
                        Description = "Sends a document to be signed, fetched from its address, to its signers in turn. Each signs where the document has the anchor text, or where they choose.",
                        Fields = [new ConnectorField("file_url", "The document's address: a PDF or Word file the server can fetch", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("signers", "The signers, one per line, in the order they sign: Anna Lee <anna@acme.co>", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }, Subject, Message, new ConnectorField("anchor", "The text in the document where each signs: /sign/", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            string address = call.Inputs.Require("file_url");
                            byte[] file = await call.Session.DownloadAsync(address, ct).ConfigureAwait(false);
                            string name = Path.GetFileName(new Uri(address).AbsolutePath) is { Length: > 0 } given && given.Contains('.', StringComparison.Ordinal) ? given : "document.pdf";
                            JsonArray signers = [];
                            IReadOnlyList<SignatureParties.Party> parties = SignatureParties.Read(call.Inputs.Require("signers"));
                            for (int i = 0; i < parties.Count; i++)
                            {
                                JsonObject signer = new() { ["email"] = parties[i].Email, ["name"] = Name(parties[i]), ["recipientId"] = (i + 1).ToString(CultureInfo.InvariantCulture), ["routingOrder"] = (i + 1).ToString(CultureInfo.InvariantCulture) };
                                if (call.Inputs.Text("anchor") is { } anchor)
                                    signer["tabs"] = new JsonObject { ["signHereTabs"] = new JsonArray(new JsonObject { ["anchorString"] = anchor, ["anchorUnits"] = "pixels", ["anchorYOffset"] = "-10" }) };
                                signers.Add(signer);
                            }

                            JsonObject envelope = Envelope(call);
                            envelope["documents"] = new JsonArray(new JsonObject { ["documentBase64"] = Convert.ToBase64String(file), ["name"] = name, ["fileExtension"] = Path.GetExtension(name).TrimStart('.'), ["documentId"] = "1" });
                            envelope["recipients"] = new JsonObject { ["signers"] = signers };
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "envelopes", null, envelope, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "resend",
                        Label = "Resend",
                        Description = "Sends an envelope's email again to the recipients who have not acted yet.",
                        Fields = [EnvelopeId],
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Put, $"envelopes/{Id(call)}", new Dictionary<string, string> { ["resend_envelope"] = "true" }, [], retryAll: false, ct).ConfigureAwait(false))?.DeepClone() ?? new JsonObject { ["resent"] = true }, 1),
                    },
                    new ConnectorOperation
                    {
                        Id = "void",
                        Label = "Void",
                        Description = "Voids an envelope not completed yet: it cannot be signed any more, and its recipients are told why.",
                        Fields = [EnvelopeId, new ConnectorField("reason", "Why, which the recipients see", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            string reason = call.Inputs.Require("reason");
                            await call.Session.SendAsync(HttpMethod.Put, $"envelopes/{Id(call)}", null, new JsonObject { ["status"] = "voided", ["voidedReason"] = reason.Length <= 200 ? reason : reason[..200] }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["voided"] = true, ["envelope_id"] = call.Inputs.Require("envelope_id") }, 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("envelope_id"));

    private static string Name(SignatureParties.Party party) => string.Join(' ', new[] { party.FirstName, party.LastName }.Where(n => !string.IsNullOrWhiteSpace(n))) is { Length: > 0 } name ? name : party.Email;

    private static JsonObject Envelope(ConnectorCall call)
    {
        string subject = call.Inputs.Require("subject");
        JsonObject envelope = new() { ["emailSubject"] = subject.Length <= 100 ? subject : subject[..100], ["status"] = "sent" };
        if (call.Inputs.Text("message") is { } message)
            envelope["emailBlurb"] = message;
        return envelope;
    }

    /// <summary>The account's own address: the one named on the connection, or the person's default account.</summary>
    public static async Task<string> FindAsync(ConnectorBaseUrlRequest request, CancellationToken ct)
    {
        using HttpRequestMessage ask = new(HttpMethod.Get, UserInfoUrl);
        ask.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", request.Token);
        using HttpResponseMessage response = await request.Http.SendAsync(ask, ct).ConfigureAwait(false);
        JsonNode? answer = ConnectorJson.TryParse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!response.IsSuccessStatusCode)
            throw new ConnectorException("DocuSign did not say which accounts this sign-in reaches: connect again.", (int)response.StatusCode);
        JsonArray accounts = answer?["accounts"] as JsonArray ?? [];
        string? named = request.Fields.TryGetValue(AccountField, out string? given) ? given : null;
        JsonNode? account = named is null
            ? accounts.FirstOrDefault(a => a?["is_default"] is JsonValue d && (d.TryGetValue(out bool b) ? b : ConnectorJson.Text(d) == "true")) ?? accounts.FirstOrDefault()
            : accounts.FirstOrDefault(a => string.Equals(ConnectorJson.Text(a?["account_id"]), named, StringComparison.OrdinalIgnoreCase)) ?? throw new ConnectorException($"This DocuSign sign-in does not reach the account {named}.");
        string id = ConnectorJson.Text(account?["account_id"]) ?? throw new ConnectorException("This DocuSign sign-in reaches no account.");
        string baseUri = ConnectorJson.Text(account?["base_uri"]) ?? throw new ConnectorException("DocuSign gave the account without its address.");
        return $"{baseUri.TrimEnd('/')}/restapi/v2.1/accounts/{Uri.EscapeDataString(id)}";
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? code = ConnectorJson.Text(reply.Json?["errorCode"]);
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        return (reply.Status, code) switch
        {
            (401, _) or (_, "USER_AUTHENTICATION_FAILED") => "DocuSign refused the access: connect again with DocuSign.",
            (_, "USER_LACKS_PERMISSIONS" or "USER_LACKS_MEMBERSHIP") => $"DocuSign does not allow this to this user{(said is null ? "" : $": {said}")}. An admin of the account may.",
            (404, _) or (_, "ENVELOPE_DOES_NOT_EXIST" or "TEMPLATE_ID_INVALID") => "DocuSign cannot find this envelope or template. Check its ID and the account.",
            _ => said is null ? ConnectorJson.StatusMessage("DocuSign", reply) : $"DocuSign: {said}",
        };
    }
}

/// <summary>DocuSign's API, shared by its step and its agent tool.</summary>
public sealed class DocuSignService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(DocuSignOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Yousign's API, shared by its step and its agent tool.</summary>
public sealed class YousignService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(YousignOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>PandaDoc's API, shared by its step and its agent tool.</summary>
public sealed class PandaDocService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(PandaDocOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
