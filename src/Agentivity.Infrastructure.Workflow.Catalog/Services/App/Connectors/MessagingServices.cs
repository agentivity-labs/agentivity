using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Twilio's Programmable Messaging, API 2010-04-01 (read 2026-11-19), with the account's SID and Auth Token (HTTP Basic): text
/// messages sent and received, by SMS or by WhatsApp (whatsapp:+33… on both ends), and the account's numbers. Twilio reads forms.
/// </summary>
public static class TwilioOperations
{
    public const string TemplateId = "twilio";
    internal const string AccountField = "account_sid";
    private const string Root = "/2010-04-01/";

    private static readonly ConnectorPagination Pages = new("messages", string.Empty, string.Empty, string.Empty, 1000);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "twilio",
        DisplayName = "Twilio",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.twilio.com/2010-04-01",
        Auth = ConnectorAuth.Basic(AccountField),
        BodyFormat = ConnectorBodyFormat.Form,
        // The account is read by its own call; its address needs its SID, which a fixed test path cannot hold.
        ConnectionTest = new ConnectorSessionTest("Accounts.json?PageSize=1", answer => $"Connected to Twilio: {ConnectorJson.Text(answer?["accounts"]?[0]?["friendly_name"]) ?? "this account"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "message",
                "Message",
                [
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send",
                        Description = "Sends a text message by SMS, or by WhatsApp with whatsapp:+33… as both numbers. On WhatsApp, a free text reaches only someone who wrote in the last 24 hours.",
                        Fields =
                        [
                            new ConnectorField("to", "Who it goes to, international: +33612345678, or whatsapp:+33612345678", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("from", "The number it comes from, one of the account's: +33…, or whatsapp:+33…", Place: ConnectorFieldPlace.None),
                            new ConnectorField("messaging_service_sid", "Or a Messaging Service that chooses the number: MG…", Place: ConnectorFieldPlace.None),
                            new ConnectorField("body", "The text (1,600 characters at most)", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("media_url", "A picture or file to send with it, by its public address (MMS, WhatsApp)", Place: ConnectorFieldPlace.None),
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject form = new() { ["To"] = call.Inputs.Require("to"), ["Body"] = call.Inputs.Require("body") };
                            if (call.Inputs.Text("messaging_service_sid") is { } service)
                                form["MessagingServiceSid"] = service;
                            else
                                form["From"] = call.Inputs.Text("from") ?? throw new ConnectorException("Give the number it comes from, or a Messaging Service.");
                            if (call.Inputs.Text("media_url") is { } media)
                                form["MediaUrl"] = media;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"{Account(call.Session)}/Messages.json", null, form, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the messages sent and received, newest first: who to, from whom, the text, status and price.",
                        Fields = [new ConnectorField("to_filter", "Only those to this number", Place: ConnectorFieldPlace.None), new ConnectorField("from_filter", "Only those from this number", Place: ConnectorFieldPlace.None)],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            if (call.Inputs.Text("to_filter") is { } to)
                                query["To"] = to;
                            if (call.Inputs.Text("from_filter") is { } from)
                                query["From"] = from;
                            return PagesAsync(call, $"{Account(call.Session)}/Messages.json", "messages", query, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads a message: its status (queued, sent, delivered, failed…), its error and its price.",
                        Fields = [new ConnectorField("message_sid", "The message: its SID (SM…)", Place: ConnectorFieldPlace.None) { Required = true }],
                        ReadOnly = true,
                        Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"{Account(call.Session)}/Messages/{Uri.EscapeDataString(call.Inputs.Require("message_sid"))}.json", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1),
                    },
                ]
            ),
            new ConnectorResource(
                "number",
                "Phone number",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the account's phone numbers: the number, its name and what it can do (SMS, MMS, voice).",
                        Pagination = new ConnectorPagination("incoming_phone_numbers", string.Empty, string.Empty, string.Empty, 1000),
                        ReadOnly = true,
                        Run = (call, ct) => PagesAsync(call, $"{Account(call.Session)}/IncomingPhoneNumbers.json", "incoming_phone_numbers", [], ct),
                    },
                ]
            ),
        ],
    };

    internal static string Account(ConnectorSession session) => $"Accounts/{Uri.EscapeDataString(session.FieldOrNull(AccountField) ?? throw new ConnectorException("The Twilio connection has no account SID."))}";

    // Each page names the next by its address from the API's root (/2010-04-01/Accounts/…?PageToken=…).
    private static async Task<ConnectorOutcome> PagesAsync(ConnectorCall call, string path, string items, Dictionary<string, string> query, CancellationToken ct)
    {
        int wanted = call.Inputs.All ? 10_000 : Math.Max(call.Inputs.Limit, 1);
        query["PageSize"] = Math.Min(1000, wanted).ToString(System.Globalization.CultureInfo.InvariantCulture);
        JsonArray found = [];
        string? next = path;
        IReadOnlyDictionary<string, string>? parameters = query;
        while (next is not null && found.Count < wanted)
        {
            JsonNode? page = await call.Session.SendAsync(HttpMethod.Get, next, parameters, null, retryAll: true, ct).ConfigureAwait(false);
            foreach (JsonNode? item in page?[items] as JsonArray ?? [])
                found.Add(item?.DeepClone());
            next = ConnectorJson.Text(page?["next_page_uri"]) is { } uri && uri.StartsWith(Root, StringComparison.Ordinal) ? uri[Root.Length..] : null;
            parameters = null;
        }

        while (found.Count > wanted)
            found.RemoveAt(found.Count - 1);
        return new ConnectorOutcome(found, found.Count, HasMore: next is not null);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        string? code = ConnectorJson.Text(reply.Json?["code"]);
        return reply.Status switch
        {
            401 => "Twilio refused the account SID and Auth Token. Copy them again from the Twilio Console, Account Info.",
            404 => "Twilio cannot find this message or number. Check its SID.",
            _ => said is null ? ConnectorJson.StatusMessage("Twilio", reply) : $"Twilio: {said}{(code is null ? "" : $" (error {code})")}",
        };
    }
}

/// <summary>
/// The WhatsApp Business Platform's Cloud API, Graph API v27.0 (read 2026-11-19), with a system user's access token, for one
/// business phone number: text and template messages, read receipts, and the account's templates. A free text reaches only someone
/// who wrote in the last 24 hours; outside that window, only a template approved by Meta does.
/// </summary>
public static class WhatsAppOperations
{
    public const string TemplateId = "whatsapp";
    internal const string PhoneField = "phone_number_id";
    internal const string AccountField = "waba_id";
    internal const string AppSecretField = "app_secret";

    private static readonly ConnectorField To = new("to", "Who it goes to: their WhatsApp number, international (+33612345678)", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "whatsapp",
        DisplayName = "WhatsApp Business",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://graph.facebook.com/v27.0",
        SessionFields = [PhoneField, AccountField, AppSecretField],
        ConnectionTest = new ConnectorSessionTest("me", answer => $"Connected to WhatsApp Business as {ConnectorJson.Text(answer?["name"]) ?? "this system user"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "message",
                "Message",
                [
                    new ConnectorOperation
                    {
                        Id = "send_text",
                        Label = "Send text",
                        Description = "Sends a text to someone who wrote to the business in the last 24 hours. Outside that window, send a template.",
                        Fields = [To, new ConnectorField("text", "The text (4,096 characters at most)", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }, new ConnectorField("preview_url", "Show a preview of the first link", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Run = (call, ct) => SendAsync(call, new JsonObject { ["type"] = "text", ["text"] = new JsonObject { ["body"] = call.Inputs.Require("text"), ["preview_url"] = call.Inputs.Flag("preview_url") == true } }, ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "send_template",
                        Label = "Send template",
                        Description = "Sends a template approved by Meta: the only message that reaches someone who has not written in the last 24 hours. They must have agreed to get messages.",
                        Fields =
                        [
                            To,
                            new ConnectorField("template", "The template's name", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("language", "Its language code, as approved: fr, en_US", Place: ConnectorFieldPlace.None) { Required = true, Placeholder = "fr" },
                            new ConnectorField("parameters", "Its body's values: a list for {{1}}, {{2}} ([\"Anna\", \"12/11\"]), or by name ({\"first_name\": \"Anna\"})", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                        ],
                        Run = (call, ct) =>
                        {
                            JsonObject template = new() { ["name"] = call.Inputs.Require("template"), ["language"] = new JsonObject { ["code"] = call.Inputs.Require("language") } };
                            JsonArray? parameters = call.Inputs.Json("parameters") switch
                            {
                                JsonArray list => [.. list.Select(v => (JsonNode?)new JsonObject { ["type"] = "text", ["text"] = ConnectorJson.Text(v) ?? v?.ToJsonString() })],
                                JsonObject named => [.. named.Select(v => (JsonNode?)new JsonObject { ["type"] = "text", ["parameter_name"] = v.Key, ["text"] = ConnectorJson.Text(v.Value) ?? v.Value?.ToJsonString() })],
                                null => null,
                                _ => throw new ConnectorException("Give the template's values as a list, or by name."),
                            };
                            if (parameters is { Count: > 0 })
                                template["components"] = new JsonArray(new JsonObject { ["type"] = "body", ["parameters"] = parameters });
                            return SendAsync(call, new JsonObject { ["type"] = "template", ["template"] = template }, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "mark_read",
                        Label = "Mark as read",
                        Description = "Marks a message received as read: its sender sees the two blue ticks.",
                        Fields = [new ConnectorField("message_id", "The message received: its ID (wamid…)", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            JsonObject body = new() { ["messaging_product"] = "whatsapp", ["status"] = "read", ["message_id"] = call.Inputs.Require("message_id") };
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"{Phone(call.Session)}/messages", null, body, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "template",
                "Template",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the account's message templates: their name, language, category, status (approved or not) and text.",
                        Pagination = new ConnectorPagination("data", "paging.cursors.after", "after", "limit", 100),
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            string account = call.Session.FieldOrNull(AccountField) ?? throw new ConnectorException("Give the WhatsApp Business account's ID on the connection: templates belong to it.");
                            ConnectorPagination pages = new("data", "paging.cursors.after", "after", "limit", 100);
                            ConnectorOutcome all = await call.Session.PaginateAsync(HttpMethod.Get, $"{Uri.EscapeDataString(account)}/message_templates", new() { ["fields"] = "name,language,category,status,components" }, null, pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct).ConfigureAwait(false);
                            return all;
                        },
                    },
                ]
            ),
        ],
    };

    internal static string Phone(ConnectorSession session) => Uri.EscapeDataString(session.FieldOrNull(PhoneField) ?? throw new ConnectorException("The WhatsApp connection has no phone number ID."));

    private static async Task<ConnectorOutcome> SendAsync(ConnectorCall call, JsonObject message, CancellationToken ct)
    {
        message["messaging_product"] = "whatsapp";
        message["recipient_type"] = "individual";
        message["to"] = call.Inputs.Require("to");
        JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, $"{Phone(call.Session)}/messages", null, message, retryAll: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome(new JsonObject { ["message_id"] = ConnectorJson.Text(answer?["messages"]?[0]?["id"]), ["wa_id"] = ConnectorJson.Text(answer?["contacts"]?[0]?["wa_id"]), ["status"] = ConnectorJson.Text(answer?["messages"]?[0]?["message_status"]) ?? "accepted" }, 1);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        JsonNode? error = reply.Json?["error"];
        string? said = ConnectorJson.Text(error?["error_user_msg"]) ?? ConnectorJson.Text(error?["message"]);
        string? code = ConnectorJson.Text(error?["code"]);
        return code switch
        {
            "190" => "Meta refused the token: it expired or was taken back. Make a new system user token in Meta Business Settings.",
            "131047" => "More than 24 hours passed since this person last wrote: only a template reaches them now.",
            "131026" => "This number cannot get the message: it may not be on WhatsApp, or has not accepted the latest terms.",
            "132001" => "Meta has no such template in this language, or it is not approved yet.",
            _ => said is null ? ConnectorJson.StatusMessage("WhatsApp", reply) : $"WhatsApp: {said}{(code is null ? "" : $" (error {code})")}",
        };
    }
}

/// <summary>Twilio's API, shared by its step and its agent tool.</summary>
public sealed class TwilioService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(TwilioOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>WhatsApp's Cloud API, shared by its step and its agent tool.</summary>
public sealed class WhatsAppService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(WhatsAppOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
