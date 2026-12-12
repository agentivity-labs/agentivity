using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>Telegram's Bot API (10.4, read 2026-11-10): one method per address, the token in the address, every answer in {ok, result}.</summary>
public static class TelegramOperations
{
    public const string TemplateId = "telegram";

    private static readonly ConnectorField Chat = new("chat_id", "The chat: its numeric ID, or @username for a public channel") { Required = true, Placeholder = "-1001234567890" };
    private static readonly ConnectorField MessageId = new("message_id", "The message's ID, as Telegram gave it when the message was sent", ConnectorFieldKind.Number) { Required = true };
    private static readonly ConnectorField Format = new("parse_mode", "How the text is formatted: plain when empty", ConnectorFieldKind.Choice) { Choices = [("HTML", "HTML"), ("MarkdownV2", "MarkdownV2")] };
    private static readonly ConnectorField Caption = new("caption", "The text under the photo or file, up to 1,024 characters", ConnectorFieldKind.LongText);
    private static readonly ConnectorField Silent = new("disable_notification", "Send silently: no sound for the people who receive it", ConnectorFieldKind.Boolean);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "telegram",
        DisplayName = "Telegram",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.telegram.org",
        Auth = ConnectorAuth.InPath("bot"),
        ConnectionTest = new ConnectorSessionTest("getMe", answer => ConnectorJson.Text(answer?["result"]?["username"]) is { } name ? $"Connected as @{name}." : "Connected to Telegram."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "message",
                "Message",
                [
                    Method("send", "Send", "Sends a text message to a chat, a group or a channel.", "sendMessage", [Chat, new ConnectorField("text", "The message, up to 4,096 characters", ConnectorFieldKind.LongText) { Required = true }, Format, Silent]),
                    Method("edit", "Edit", "Changes the text of a message the bot sent.", "editMessageText", [Chat, MessageId, new ConnectorField("text", "The message, up to 4,096 characters", ConnectorFieldKind.LongText) { Required = true }, Format]),
                    Method("delete", "Delete", "Deletes a message. Telegram allows it only within 48 hours of sending.", "deleteMessage", [Chat, MessageId]),
                ]
            ),
            new ConnectorResource(
                "file",
                "Photo or file",
                [
                    Method("send_photo", "Send a photo", "Sends an image from its public address, up to 5 MB, with an optional caption.", "sendPhoto", [Chat, new ConnectorField("photo", "The image's public address") { Required = true, Placeholder = "https://…/chart.png" }, Caption, Format, Silent]),
                    Method("send_document", "Send a file", "Sends a file from its public address. By address, Telegram takes only PDF and ZIP files, up to 20 MB.", "sendDocument", [Chat, new ConnectorField("document", "The file's public address, a PDF or a ZIP") { Required = true, Placeholder = "https://…/report.pdf" }, Caption, Format, Silent]),
                ]
            ),
            new ConnectorResource("chat", "Chat", [Method("get", "Read", "Reads a chat: its title, its type and its description.", "getChat", [Chat]) with { ReadOnly = true }]),
        ],
    };

    private static ConnectorOperation Method(string id, string label, string description, string method, IReadOnlyList<ConnectorField> fields) =>
        new()
        {
            Id = id,
            Label = label,
            Description = description,
            Method = HttpMethod.Post,
            Path = method,
            Fields = fields,
            ResultPath = "result",
        };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Json is not JsonObject answer || answer["ok"] is not JsonValue ok || !ok.TryGetValue(out bool fine) || fine)
        {
            return null;
        }

        string said = ConnectorJson.Text(answer["description"]) ?? "an unknown error";
        return reply.Status switch
        {
            401 or 404 => "Telegram refused the bot token. Copy it again from @BotFather.",
            403 => $"The bot cannot write in this chat ({said}). A person must start the bot first; a group or a channel must add it, as an administrator for a channel.",
            400 when said.Contains("chat not found", StringComparison.OrdinalIgnoreCase) => "Telegram cannot find this chat. Check the ID, and that the bot is in it.",
            _ => $"Telegram: {said}",
        };
    }
}

/// <summary>Telegram's Bot API, shared by its step and its agent tool.</summary>
public sealed class TelegramService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(TelegramOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
