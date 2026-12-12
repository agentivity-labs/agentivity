using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>Discord's API, version 10, with a bot's token (read 2026-11-10). Its IDs are snowflakes, given as text.</summary>
public static class DiscordOperations
{
    public const string TemplateId = "discord";

    private const string ServerList = "servers";
    private const string ChannelList = "channels";

    private static readonly ConnectorField Server = new("server", "The server, so you can pick its channel from a list", Place: ConnectorFieldPlace.None) { List = ServerList };
    private static readonly ConnectorField Channel = new("channel", "The channel's ID", Place: ConnectorFieldPlace.Path) { Required = true, List = ChannelList };
    private static readonly ConnectorField MessageId = new("message_id", "The message's ID", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Content = new("content", "The message, up to 2,000 characters", ConnectorFieldKind.LongText);
    private static readonly ConnectorField Embeds = new("embeds", "Rich blocks, as Discord's embeds in JSON: [{\"title\": \"Report\", \"description\": \"…\", \"color\": 5814783}]", ConnectorFieldKind.Json);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "discord",
        DisplayName = "Discord",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://discord.com/api/v10",
        Auth = new ConnectorAuth("Bot"),

        // Discord refuses a call without a User-Agent of this form.
        Headers = new Dictionary<string, string> { ["User-Agent"] = "DiscordBot (https://agentivity.io, 1.0)" },
        ConnectionTest = new ConnectorSessionTest("users/@me", answer => ConnectorJson.Text(answer?["username"]) is { } name ? $"Connected as {name}." : "Connected to Discord."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = ServerList,
                Path = "users/@me/guilds",
                Pagination = new ConnectorPagination(string.Empty, string.Empty, "after", "limit", 200) { CursorFromLastItem = "id" },
                ValuePath = "id",
                Label = item => ConnectorJson.Text(item["name"]),
            },
            new ConnectorList
            {
                Id = ChannelList,
                Path = "guilds/{server}/channels",
                DependsOn = "server",
                Pagination = new ConnectorPagination(string.Empty, string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems),
                ValuePath = "id",
                Label = item => ConnectorJson.Text(item["name"]) is { } name ? $"#{name}" : null,
            },
        ],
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
                        Description = "Posts a message in a channel: text, rich blocks, or both.",
                        Method = HttpMethod.Post,
                        Path = "channels/{channel}/messages",
                        Fields = [Server, Channel, Content, Embeds],
                        ShapeBody = (_, body) => SomethingToSay(body),
                    },
                    new ConnectorOperation
                    {
                        Id = "edit",
                        Label = "Edit",
                        Description = "Changes a message the bot posted.",
                        Method = HttpMethod.Patch,
                        Path = "channels/{channel}/messages/{message_id}",
                        Fields = [Server, Channel, MessageId, Content, Embeds],
                        ShapeBody = (_, body) => SomethingToSay(body),
                    },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete",
                        Description = "Deletes a message. Deleting someone else's message needs the Manage Messages permission.",
                        Method = HttpMethod.Delete,
                        Path = "channels/{channel}/messages/{message_id}",
                        Fields = [Server, Channel, MessageId],
                    },
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "Read",
                        Description = "Reads a channel's messages, the newest first.",
                        Path = "channels/{channel}/messages",
                        Fields = [Server, Channel],
                        Pagination = new ConnectorPagination(string.Empty, string.Empty, "before", "limit", 100) { CursorFromLastItem = "id" },
                    },
                    new ConnectorOperation
                    {
                        Id = "react",
                        Label = "React",
                        Description = "Adds the bot's reaction to a message.",
                        Method = HttpMethod.Put,
                        Path = "channels/{channel}/messages/{message_id}/reactions/{emoji}/@me",
                        Fields = [Server, Channel, MessageId, new ConnectorField("emoji", "The emoji itself (👍), or name:id for one of the server's own emoji", Place: ConnectorFieldPlace.Path) { Required = true }],
                    },
                ]
            ),
        ],
    };

    private static JsonObject SomethingToSay(JsonObject body) =>
        body["content"] is not null || body["embeds"] is not null ? body : throw new ConnectorException("The message needs a text or rich blocks.");

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300 || reply.Status == 401 || reply.Json is not JsonObject answer)
        {
            return null;
        }

        string? said = ConnectorJson.Text(answer["message"]);
        return ConnectorJson.Text(answer["code"]) switch
        {
            "50001" => "The bot cannot see this channel. Invite it to the server and give it access to the channel.",
            "50013" => "The bot lacks a permission in this channel (Send Messages, Add Reactions or Manage Messages, as the operation needs).",
            "10003" => "Discord cannot find this channel. Check the ID.",
            "10008" => "Discord cannot find this message. Check the ID, and that it is in this channel.",
            "10014" => "Discord does not know this emoji. Give the emoji itself, or name:id for a server's own.",
            "50035" => $"Discord refused what was sent: {Details(answer["errors"]) ?? said}",
            _ => said is null ? null : $"Discord: {said}",
        };
    }

    /// <summary>The first field error, by its place: "content: Must be 2000 or fewer in length."</summary>
    private static string? Details(JsonNode? errors, string at = "")
    {
        if (errors is not JsonObject found)
        {
            return null;
        }

        if (found["_errors"] is JsonArray { Count: > 0 } list)
        {
            return $"{at.TrimStart('.')}: {ConnectorJson.Text(list[0]?["message"])}";
        }

        return found.Select(entry => Details(entry.Value, $"{at}.{entry.Key}")).FirstOrDefault(d => d is not null);
    }
}

/// <summary>Discord's API, shared by its step and its agent tool.</summary>
public sealed class DiscordService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(DiscordOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
