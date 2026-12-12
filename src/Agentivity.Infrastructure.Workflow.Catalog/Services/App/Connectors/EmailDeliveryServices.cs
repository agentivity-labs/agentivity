using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Twilio SendGrid's API v3 (read 2026-11-19), with an API key, in the US or in the EU: email sent from a verified sender (written,
/// or from a dynamic template), and the marketing contacts and lists. A send is taken in and sent soon after; what became of it comes
/// by the triggers.
/// </summary>
public static class SendGridOperations
{
    public const string TemplateId = "sendgrid";
    internal const string Lists = "lists";

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "sendgrid",
        DisplayName = "SendGrid",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.sendgrid.com/v3",
        Region = new ConnectorRegion("region", [("us", "https://api.sendgrid.com/v3"), ("eu", "https://api.eu.sendgrid.com/v3")]),
        ConnectionTest = new ConnectorSessionTest("user/profile", answer => $"Connected to SendGrid{(ConnectorJson.Text(answer?["company"]) is { Length: > 0 } company ? $": {company}" : "")}."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = Lists, Path = "marketing/lists?page_size=1000", Pagination = new ConnectorPagination("result", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) }],
        Resources =
        [
            new ConnectorResource(
                "email",
                "Email",
                [
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send",
                        Description = "Sends an email from a sender verified in SendGrid: written here, or from a dynamic template with its values.",
                        Fields =
                        [
                            new ConnectorField("to", "Who it goes to: email addresses, separated by commas", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("from", "The sender's address, verified in SendGrid", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("from_name", "The sender's name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("reply_to", "Where replies go", Place: ConnectorFieldPlace.None),
                            new ConnectorField("subject", "The subject (a template may set its own)", Place: ConnectorFieldPlace.None),
                            new ConnectorField("text", "The text", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("html", "The text in HTML", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("template_id", "Or a dynamic template: its ID (d-…)", Place: ConnectorFieldPlace.None),
                            new ConnectorField("template_data", "The template's values, by name: {\"first_name\": \"Anna\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                            new ConnectorField("attachments", "Files sent with the email: a PDF a step made, photos", ConnectorFieldKind.Files, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject personalization = new() { ["to"] = new JsonArray([.. EmailConnectors.List(call.Inputs.Require("to")).Select(a => (JsonNode?)new JsonObject { ["email"] = ConnectorJson.Text(a) })]) };
                            if (call.Inputs.Json("template_data") is JsonObject data)
                                personalization["dynamic_template_data"] = data;
                            JsonObject from = new() { ["email"] = call.Inputs.Require("from") };
                            if (call.Inputs.Text("from_name") is { } name)
                                from["name"] = name;
                            JsonObject mail = new() { ["personalizations"] = new JsonArray(personalization), ["from"] = from };
                            if (call.Inputs.Text("reply_to") is { } replyTo)
                                mail["reply_to"] = new JsonObject { ["email"] = replyTo };
                            if (call.Inputs.Text("subject") is { } subject)
                                mail["subject"] = subject;
                            if (call.Inputs.Text("template_id") is { } template)
                            {
                                mail["template_id"] = template;
                            }
                            else
                            {
                                JsonArray content = [];
                                if (call.Inputs.Text("text") is { } text)
                                    content.Add(new JsonObject { ["type"] = "text/plain", ["value"] = text });
                                if (call.Inputs.Text("html") is { } html)
                                    content.Add(new JsonObject { ["type"] = "text/html", ["value"] = html });
                                if (content.Count == 0 || !mail.ContainsKey("subject"))
                                    throw new ConnectorException("Give a subject and a text (or HTML), or a template.");
                                mail["content"] = content;
                            }

                            var files = await call.Inputs.AttachmentsAsync("attachments", Agentivity.Infrastructure.Workflow.Catalog.Services.Communication.EmailAttachments.SendGrid, "SendGrid", ct).ConfigureAwait(false);
                            if (files.Count > 0)
                                mail["attachments"] = new JsonArray([.. files.Select(f => (JsonNode)new JsonObject { ["content"] = Convert.ToBase64String(f.Bytes), ["filename"] = f.Name, ["type"] = f.MimeType, ["disposition"] = "attachment" })]);

                            await call.Session.SendAsync(HttpMethod.Post, "mail/send", null, mail, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["accepted"] = true, ["to"] = call.Inputs.Require("to") }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "contact",
                "Contact",
                [
                    new ConnectorOperation
                    {
                        Id = "upsert",
                        Label = "Create or update",
                        Description = "Adds a marketing contact, or updates the one with this email address, and adds it to lists. SendGrid takes it in and saves it within minutes.",
                        Fields =
                        [
                            new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("list_id", "A list to add them to", Place: ConnectorFieldPlace.None) { List = Lists },
                            new ConnectorField("custom_fields", "Custom fields, by field ID: {\"e1_T\": \"Pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject contact = new() { ["email"] = call.Inputs.Require("email") };
                            foreach (string name in new[] { "first_name", "last_name" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    contact[name] = value;
                            }

                            if (call.Inputs.Json("custom_fields") is JsonObject custom)
                                contact["custom_fields"] = custom;
                            JsonObject body = new() { ["contacts"] = new JsonArray(contact) };
                            if (call.Inputs.Text("list_id") is { } list)
                                body["list_ids"] = new JsonArray(list);
                            JsonNode? job = await call.Session.SendAsync(HttpMethod.Put, "marketing/contacts", null, body, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["job_id"] = ConnectorJson.Text(job?["job_id"]), ["email"] = call.Inputs.Require("email") }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "find",
                        Label = "Find by email",
                        Description = "Finds a marketing contact by email address: their name, lists and custom fields.",
                        Fields = [new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None) { Required = true }],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            string email = call.Inputs.Require("email");
                            try
                            {
                                JsonNode? found = await call.Session.SendAsync(HttpMethod.Post, "marketing/contacts/search/emails", null, new JsonObject { ["emails"] = new JsonArray(email) }, retryAll: true, ct).ConfigureAwait(false);
                                JsonNode? contact = (found?["result"] as JsonObject)?.FirstOrDefault().Value?["contact"];
                                return new ConnectorOutcome(contact?.DeepClone(), contact is null ? 0 : 1);
                            }
                            catch (ConnectorException none) when (none.Status == 404)
                            {
                                return new ConnectorOutcome(null, 0);
                            }
                        },
                    },
                ]
            ),
            new ConnectorResource("list", "List", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the marketing lists: their ID, name and how many contacts each has.", Path = "marketing/lists?page_size=1000", ResultPath = "result" }]),
            new ConnectorResource("template", "Template", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the dynamic templates: their ID (d-…), name and versions.", Path = "templates?generations=dynamic&page_size=200", ResultPath = "result" }]),
        ],
    };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = reply.Json?["errors"] is JsonArray errors && errors.Count > 0 ? string.Join("; ", errors.Select(e => ConnectorJson.Text(e?["message"])).Where(m => m is not null)) : null;
        return reply.Status switch
        {
            401 => "SendGrid refused the API key. Make one in SendGrid: Settings, API Keys.",
            403 => $"SendGrid does not allow this to this key{(said is null ? "" : $": {said}")}. Give the key the access it needs (Mail Send, Marketing, Mail Settings for the triggers).",
            _ => string.IsNullOrEmpty(said) ? ConnectorJson.StatusMessage("SendGrid", reply) : $"SendGrid: {said}",
        };
    }
}

/// <summary>
/// Postmark's API (read 2026-11-19), with a server's API token: email sent (written, or from a template) on a message stream, and
/// what was sent, bounced, and the server's templates.
/// </summary>
public static class PostmarkOperations
{
    public const string TemplateId = "postmark";

    private static ConnectorPagination Pages(string items) => new(items, string.Empty, "offset", "count", 500) { Offset = true, MaxItems = 10_000 };

    private static readonly ConnectorField To = new("to", "Who it goes to: email addresses, separated by commas", Place: ConnectorFieldPlace.Body) { Required = true, Target = "To" };
    private static readonly ConnectorField From = new("from", "The sender, from a confirmed domain or signature: Anna <anna@acme.co>", Place: ConnectorFieldPlace.Body) { Required = true, Target = "From" };
    private static readonly ConnectorField Tag = new("tag", "A tag, to sort what was sent", Place: ConnectorFieldPlace.Body) { Target = "Tag" };
    private static readonly ConnectorField Stream = new("message_stream", "The message stream: outbound (transactional) unless said", Place: ConnectorFieldPlace.Body) { Target = "MessageStream", Placeholder = "outbound" };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "postmark",
        DisplayName = "Postmark",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.postmarkapp.com",
        Auth = ConnectorAuth.InHeader("X-Postmark-Server-Token"),
        Headers = new Dictionary<string, string> { ["Accept"] = "application/json" },
        ConnectionTest = new ConnectorSessionTest("server", answer => $"Connected to the Postmark server {ConnectorJson.Text(answer?["Name"]) ?? "of this token"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "email",
                "Email",
                [
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send",
                        Description = "Sends an email, written here.",
                        Method = HttpMethod.Post,
                        Path = "email",
                        Fields =
                        [
                            To,
                            From,
                            new ConnectorField("subject", "The subject") { Required = true, Target = "Subject" },
                            new ConnectorField("text", "The text", ConnectorFieldKind.LongText) { Target = "TextBody" },
                            new ConnectorField("html", "The text in HTML", ConnectorFieldKind.LongText) { Target = "HtmlBody" },
                            new ConnectorField("reply_to", "Where replies go") { Target = "ReplyTo" },
                            Tag,
                            Stream,
                            new ConnectorField("attachments", "Files sent with the email: a PDF a step made, photos", ConnectorFieldKind.Files, ConnectorFieldPlace.None),
                        ],
                        Attachments = new ConnectorAttachments(
                            "attachments",
                            Agentivity.Infrastructure.Workflow.Catalog.Services.Communication.EmailAttachments.Postmark,
                            (body, files) => body["Attachments"] = new JsonArray([.. files.Select(f => (JsonNode)new JsonObject { ["Name"] = f.Name, ["Content"] = Convert.ToBase64String(f.Bytes), ["ContentType"] = f.MimeType })])
                        ),
                    },
                    new ConnectorOperation
                    {
                        Id = "send_template",
                        Label = "Send from template",
                        Description = "Sends an email from one of the server's templates, by its alias, with its values.",
                        Method = HttpMethod.Post,
                        Path = "email/withTemplate",
                        Fields =
                        [
                            To,
                            From,
                            new ConnectorField("template_alias", "The template: its alias") { Required = true, Target = "TemplateAlias" },
                            new ConnectorField("template_model", "Its values, by name: {\"name\": \"Anna\", \"product_url\": \"…\"}", ConnectorFieldKind.Json) { Target = "TemplateModel" },
                            Tag,
                            Stream,
                            new ConnectorField("attachments", "Files sent with the email: a PDF a step made, photos", ConnectorFieldKind.Files, ConnectorFieldPlace.None),
                        ],
                        Attachments = new ConnectorAttachments(
                            "attachments",
                            Agentivity.Infrastructure.Workflow.Catalog.Services.Communication.EmailAttachments.Postmark,
                            (body, files) => body["Attachments"] = new JsonArray([.. files.Select(f => (JsonNode)new JsonObject { ["Name"] = f.Name, ["Content"] = Convert.ToBase64String(f.Bytes), ["ContentType"] = f.MimeType })])
                        ),
                        ShapeBody = (_, body) =>
                        {
                            body["TemplateModel"] ??= new JsonObject();
                            return body;
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "message",
                "Sent message",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the messages sent, newest first: to whom, subject, status and tag.",
                        Path = "messages/outbound",
                        Fields = [new ConnectorField("recipient", "Only those to this address", Place: ConnectorFieldPlace.Query), new ConnectorField("tag_filter", "Only those with this tag", Place: ConnectorFieldPlace.Query) { Target = "tag" }],
                        Pagination = Pages("Messages"),
                    },
                ]
            ),
            new ConnectorResource("bounce", "Bounce", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the bounces: the address, its kind (hard bounce, spam complaint…), when, and whether the address is now inactive.", Path = "bounces", Fields = [new ConnectorField("email_filter", "Only this address", Place: ConnectorFieldPlace.Query) { Target = "emailFilter" }], Pagination = Pages("Bounces") }]),
            new ConnectorResource("template", "Template", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the server's templates: their ID, name and alias.", Path = "templates?TemplateType=Standard", Pagination = Pages("Templates") with { CursorParam = "Offset", PageSizeParam = "Count" } }]),
        ],
    };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300 && (reply.Json?["ErrorCode"] is not JsonValue code || code.ToJsonString() == "0"))
            return null;
        string? said = ConnectorJson.Text(reply.Json?["Message"]);
        return reply.Status switch
        {
            401 => "Postmark refused the token. Copy the server's API token again from Postmark: the server, API Tokens.",
            _ => said is null ? ConnectorJson.StatusMessage("Postmark", reply) : $"Postmark: {said}",
        };
    }
}

/// <summary>
/// Mailgun's API (read 2026-11-19), with a private API key (HTTP Basic, api as the user), in the US or in the EU, for one sending
/// domain: email sent (written, or from a template), the account's domains, and mailing list members. Mailgun reads forms.
/// </summary>
public static class MailgunOperations
{
    public const string TemplateId = "mailgun";
    internal const string DomainField = "domain";

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "mailgun",
        DisplayName = "Mailgun",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.mailgun.net",
        Region = new ConnectorRegion("region", [("us", "https://api.mailgun.net"), ("eu", "https://api.eu.mailgun.net")]),
        Auth = ConnectorAuth.BasicAs("api"),
        BodyFormat = ConnectorBodyFormat.Form,
        SessionFields = [DomainField],
        ConnectionTest = new ConnectorSessionTest("v4/domains?limit=1", answer => $"Connected to Mailgun: {ConnectorJson.Text(answer?["total_count"]) ?? "its"} domain(s)."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "email",
                "Email",
                [
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send",
                        Description = "Sends an email from the connection's domain: written here, or from a Mailgun template with its values.",
                        Fields =
                        [
                            new ConnectorField("to", "Who it goes to: email addresses, separated by commas", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("from", "The sender, on the domain: Anna <anna@mg.acme.co>", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("subject", "The subject", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("text", "The text", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("html", "The text in HTML", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("template", "Or a template: its name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("template_variables", "The template's values, by name: {\"name\": \"Anna\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                            new ConnectorField("tag", "A tag, to sort what was sent", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject form = new() { ["from"] = call.Inputs.Require("from"), ["to"] = call.Inputs.Require("to"), ["subject"] = call.Inputs.Require("subject") };
                            foreach ((string field, string name) in new[] { ("text", "text"), ("html", "html"), ("template", "template"), ("tag", "o:tag") })
                            {
                                if (call.Inputs.Text(field) is { } value)
                                    form[name] = value;
                            }

                            if (call.Inputs.Json("template_variables") is JsonObject variables)
                                form["t:variables"] = variables.ToJsonString();
                            if (!form.ContainsKey("text") && !form.ContainsKey("html") && !form.ContainsKey("template"))
                                throw new ConnectorException("Give a text (or HTML), or a template.");
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"v3/{Domain(call.Session)}/messages", null, form, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("domain", "Domain", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the account's sending domains: their name, state (active or unverified) and kind.", Path = "v4/domains", Pagination = new ConnectorPagination("items", string.Empty, "skip", "limit", 1000) { Offset = true } }]),
            new ConnectorResource(
                "list_member",
                "Mailing list member",
                [
                    new ConnectorOperation
                    {
                        Id = "add",
                        Label = "Add or update",
                        Description = "Adds someone to a Mailgun mailing list, or updates them when they are on it.",
                        Fields =
                        [
                            new ConnectorField("list_address", "The list, by its address: news@mg.acme.co", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("address", "Their email address", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("name", "Their name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("vars", "Values of your own, by name: {\"plan\": \"pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject form = new() { ["address"] = call.Inputs.Require("address"), ["subscribed"] = "yes", ["upsert"] = "yes" };
                            if (call.Inputs.Text("name") is { } name)
                                form["name"] = name;
                            if (call.Inputs.Json("vars") is JsonObject vars)
                                form["vars"] = vars.ToJsonString();
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"v3/lists/{Uri.EscapeDataString(call.Inputs.Require("list_address"))}/members", null, form, retryAll: false, ct).ConfigureAwait(false))?["member"]?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    internal static string Domain(ConnectorSession session) => Uri.EscapeDataString(session.FieldOrNull(DomainField) ?? throw new ConnectorException("Give the Mailgun domain on the connection: mg.acme.co."));

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]) ?? (reply.Json is null && reply.Text.Length is > 0 and < 300 ? reply.Text : null);
        return reply.Status switch
        {
            401 => "Mailgun refused the API key. Make one in Mailgun: your name, API Security; and check the region (US or EU) of the account.",
            404 => $"Mailgun cannot find this{(said is null ? "" : $": {said}")}. Check the domain, and that the region (US or EU) is the account's.",
            _ => said is null ? ConnectorJson.StatusMessage("Mailgun", reply) : $"Mailgun: {said}",
        };
    }
}

/// <summary>SendGrid's API, shared by its step and its agent tool.</summary>
public sealed class SendGridService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(SendGridOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Postmark's API, shared by its step and its agent tool.</summary>
public sealed class PostmarkService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(PostmarkOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Mailgun's API, shared by its step and its agent tool.</summary>
public sealed class MailgunService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(MailgunOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
