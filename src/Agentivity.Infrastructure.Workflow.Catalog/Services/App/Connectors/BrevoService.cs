using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>Brevo's API v3 (read 2026-11-10): emails sent one by one and the contacts of the account, with an API key.</summary>
public static class BrevoOperations
{
    public const string TemplateId = "brevo";

    private const string ContactLists = "lists";
    private const string Senders = "senders";

    private static readonly ConnectorField Email = new("email", "The contact's email address", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Attributes = new("attributes", "The contact's attributes, by their Brevo name in capitals: {\"FIRSTNAME\": \"Anna\", \"LASTNAME\": \"Martin\"}", ConnectorFieldKind.Json);
    private static readonly ConnectorField AddToLists = new("list_ids", "The lists to add the contact to: their IDs, separated by commas", Place: ConnectorFieldPlace.None) { List = ContactLists };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "brevo",
        DisplayName = "Brevo",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.brevo.com/v3",
        Auth = ConnectorAuth.InHeader("api-key"),
        ConnectionTest = new ConnectorSessionTest("account", answer => ConnectorJson.Text(answer?["email"]) is { } email ? $"Connected to Brevo as {email}." : "Connected to Brevo."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = ContactLists,
                Path = "contacts/lists",
                Pagination = new ConnectorPagination("lists", string.Empty, "offset", "limit", 50) { Offset = true },
                ValuePath = "id",
                Label = item => ConnectorJson.Text(item["name"]),
            },
            new ConnectorList
            {
                Id = Senders,
                Path = "senders",
                Pagination = new ConnectorPagination("senders", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems),
                ValuePath = "email",
                Label = item => ConnectorJson.Text(item["name"]) is { Length: > 0 } name ? $"{name} <{ConnectorJson.Text(item["email"])}>" : ConnectorJson.Text(item["email"]),
            },
        ],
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
                        Description = "Sends an email to one or more people, written here or from a Brevo template.",
                        Method = HttpMethod.Post,
                        Path = "smtp/email",
                        Fields =
                        [
                            new ConnectorField("to", "The recipients' email addresses, separated by commas", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("sender_email", "The sender, an address verified in Brevo; not needed with a template that has one") { Target = "sender.email", List = Senders },
                            new ConnectorField("sender_name", "The sender's name, as recipients see it") { Target = "sender.name" },
                            new ConnectorField("subject", "The subject; not needed with a template"),
                            new ConnectorField("html", "The email in HTML", ConnectorFieldKind.LongText) { Target = "htmlContent" },
                            new ConnectorField("text", "The email as plain text", ConnectorFieldKind.LongText) { Target = "textContent" },
                            new ConnectorField("template_id", "The number of a Brevo template, used instead of a subject and a text", ConnectorFieldKind.Number) { Target = "templateId" },
                            new ConnectorField("params", "The values to put into the template, by name: {\"ORDER\": \"A-1024\"}", ConnectorFieldKind.Json),
                            new ConnectorField("reply_to", "The address replies go to") { Target = "replyTo.email" },
                            new ConnectorField("attachments", "Files sent with the email: a PDF a step made, photos", ConnectorFieldKind.Files, ConnectorFieldPlace.None),
                        ],
                        Attachments = new ConnectorAttachments(
                            "attachments",
                            Agentivity.Infrastructure.Workflow.Catalog.Services.Communication.EmailAttachments.Brevo,
                            (body, files) => body["attachment"] = new JsonArray([.. files.Select(f => (JsonNode)new JsonObject { ["name"] = f.Name, ["content"] = Convert.ToBase64String(f.Bytes) })])
                        ),
                        ShapeBody = (call, body) =>
                        {
                            body["to"] = new JsonArray(Split(call.Inputs.Require("to")).Select(address => (JsonNode)new JsonObject { ["email"] = address }).ToArray());
                            return body["templateId"] is not null || body["htmlContent"] is not null || body["textContent"] is not null
                                ? body
                                : throw new ConnectorException("The email needs a text, an HTML version or a template.");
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
                        Description = "Updates the contact with this email address, or creates it, and adds it to lists.",
                        Method = HttpMethod.Post,
                        Path = "contacts",
                        Fields = [Email with { Place = ConnectorFieldPlace.Body }, Attributes, AddToLists],
                        ShapeBody = (call, body) =>
                        {
                            body["updateEnabled"] = true;
                            return WithLists(call, body, "list_ids", "listIds");
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads a contact by email address: its attributes and its lists.",
                        Path = "contacts/{email}",
                        Fields = [Email],
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a contact's attributes and the lists it belongs to.",
                        Method = HttpMethod.Put,
                        Path = "contacts/{email}",
                        Fields = [Email, Attributes, AddToLists, new ConnectorField("remove_from_list_ids", "The lists to remove the contact from: their IDs, separated by commas", Place: ConnectorFieldPlace.None) { List = ContactLists }],
                        ShapeBody = (call, body) => WithLists(call, WithLists(call, body, "list_ids", "listIds"), "remove_from_list_ids", "unlinkListIds"),
                    },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the contacts of the account, or of one list.",
                        Path = "contacts",
                        Fields = [new ConnectorField("list", "Only the contacts of this list", Place: ConnectorFieldPlace.Query) { Target = "listIds", List = ContactLists }],
                        Pagination = new ConnectorPagination("contacts", string.Empty, "offset", "limit", 500) { Offset = true },
                    },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete",
                        Description = "Deletes a contact permanently.",
                        Method = HttpMethod.Delete,
                        Path = "contacts/{email}",
                        Fields = [Email],
                    },
                ]
            ),
        ],
    };

    private static IEnumerable<string> Split(string values) => values.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static JsonObject WithLists(ConnectorCall call, JsonObject body, string input, string target)
    {
        if (call.Inputs.Text(input) is { } ids)
        {
            body[target] = new JsonArray(Split(ids).Select(id => long.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out long number) ? (JsonNode)number : throw new ConnectorException($"'{id}' is not a Brevo list ID: a list's ID is a number.")).ToArray());
        }

        return body;
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300 || reply.Status == 401 || reply.Json is not JsonObject answer)
        {
            return null;
        }

        string? said = ConnectorJson.Text(answer["message"]);
        return ConnectorJson.Text(answer["code"]) switch
        {
            "document_not_found" when reply.Status == 404 => "Brevo cannot find this. Check the email address or the ID.",
            "permission_denied" or "unauthorized" => $"Brevo refused this key: {said}",
            _ => said is null ? null : $"Brevo: {said}",
        };
    }
}

/// <summary>Brevo's API, shared by its step and its agent tool.</summary>
public sealed class BrevoService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(BrevoOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
