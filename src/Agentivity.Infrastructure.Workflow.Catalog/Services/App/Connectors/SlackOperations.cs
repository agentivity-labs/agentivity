using System.Text;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflows.Interactions;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>Slack's Web API. It says most failures in a 200, with <c>ok: false</c> and a code.</summary>
public static class SlackOperations
{
    public const string TemplateId = "slack";

    private const string ChannelList = "channels";
    private const string UserList = "users";

    private static readonly ConnectorField Channel = new("channel", "The channel, by name in the list or by ID", Place: ConnectorFieldPlace.Body) { Required = true, List = ChannelList };
    private static readonly ConnectorField ChannelQuery = Channel with { Place = ConnectorFieldPlace.Query };
    private static readonly ConnectorField Text = new("text", "The message, in Slack's own formatting", ConnectorFieldKind.LongText) { Required = true };
    private static readonly ConnectorField Thread = new("thread_ts", "Reply in this thread: the 'ts' of its first message", Place: ConnectorFieldPlace.Body) { Target = "thread_ts" };
    private static readonly ConnectorField Timestamp = new("ts", "The message: the 'ts' Slack gave it") { Required = true };

    private static readonly ConnectorPagination Pages = new(string.Empty, "response_metadata.next_cursor", "cursor", "limit", 200);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "slack",
        DisplayName = "Slack",
        CredentialsTemplateId = TemplateId,
        TokenField = "bot_token",
        BaseUrl = "https://slack.com/api",
        ConnectionTest = new ConnectorSessionTest("auth.test", answer => $"Connected to {ConnectorJson.Text(ConnectorJson.Read(answer, "team"))} as {ConnectorJson.Text(ConnectorJson.Read(answer, "user"))}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = ChannelList,
                Path = "conversations.list",
                Query = new Dictionary<string, string> { ["types"] = "public_channel,private_channel", ["exclude_archived"] = "true" },
                Pagination = Pages with { ItemsPath = "channels" },
                ValuePath = "id",
                Label = item => ConnectorJson.Text(item["name"]) is { } name ? $"#{name}" : null,
            },
            new ConnectorList
            {
                Id = UserList,
                Path = "users.list",
                Pagination = Pages with { ItemsPath = "members" },
                ValuePath = "id",
                Label = item => ConnectorJson.Text(ConnectorJson.Read(item, "profile.display_name")) is { Length: > 0 } name ? name : ConnectorJson.Text(item["real_name"]) ?? ConnectorJson.Text(item["name"]),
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
                        Description = "Posts a message to a channel or a thread.",
                        Method = HttpMethod.Post,
                        Path = "chat.postMessage",
                        Fields = [Channel, Text, Thread],
                    },
                    new ConnectorOperation
                    {
                        Id = "send_and_wait",
                        Label = "Send and wait for a reply",
                        Description = "Posts a message and pauses the run until someone replies in its thread. The Slack app must send its events to this instance.",
                        Fields = [Channel, Text, new ConnectorField("timeout_minutes", "How long to wait, in minutes (0 waits without limit)", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { DefaultValue = 60 }],
                        Run = SendAndWaitAsync,
                        ForAgents = false,
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Replaces the text of a message the bot posted.",
                        Method = HttpMethod.Post,
                        Path = "chat.update",
                        Fields = [Channel, Timestamp, Text],
                    },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete",
                        Description = "Deletes a message the bot posted.",
                        Method = HttpMethod.Post,
                        Path = "chat.delete",
                        Fields = [Channel, Timestamp],
                    },
                    new ConnectorOperation
                    {
                        Id = "react",
                        Label = "Add a reaction",
                        Description = "Adds an emoji reaction to a message.",
                        Method = HttpMethod.Post,
                        Path = "reactions.add",
                        Fields =
                        [
                            Channel,
                            Timestamp with { Target = "timestamp" },
                            new ConnectorField("emoji", "The emoji's name, without colons: thumbsup") { Required = true, Target = "name" },
                        ],
                    },
                ]
            ),
            new ConnectorResource(
                "channel",
                "Channel",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the channels the bot can see.",
                        Path = "conversations.list",
                        Fields =
                        [
                            new ConnectorField("channel_types", "Which kinds, separated by commas", Place: ConnectorFieldPlace.Query) { Target = "types", DefaultValue = "public_channel,private_channel" },
                        ],
                        Pagination = Pages with { ItemsPath = "channels" },
                    },
                    new ConnectorOperation
                    {
                        Id = "history",
                        Label = "Read history",
                        Description = "Reads the latest messages of a channel, newest first. The bot must be a member.",
                        Path = "conversations.history",
                        Fields =
                        [
                            ChannelQuery,
                            new ConnectorField("oldest", "Only messages after this 'ts'", Place: ConnectorFieldPlace.Query),
                        ],
                        Pagination = Pages with { ItemsPath = "messages" },
                    },
                ]
            ),
            new ConnectorResource(
                "file",
                "File",
                [
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send",
                        Description = "Shares a file in a channel, from text or from a public address.",
                        Fields =
                        [
                            Channel,
                            new ConnectorField("file_name", "The file's name, with its extension", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("file_content", "The file's content, as text. Leave empty to use the address", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                            new ConnectorField("file_url", "A public address to fetch the file from", Place: ConnectorFieldPlace.None),
                            new ConnectorField("comment", "A message posted with the file", ConnectorFieldKind.LongText, ConnectorFieldPlace.None),
                        ],
                        Run = SendFileAsync,
                    },
                ]
            ),
            new ConnectorResource(
                "user",
                "User",
                [
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads a person's profile.",
                        Path = "users.info",
                        Fields = [new ConnectorField("user", "The person", Place: ConnectorFieldPlace.Query) { Required = true, List = UserList }],
                        ResultPath = "user",
                    },
                ]
            ),
        ],
    };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Json is not JsonObject answer || answer["ok"]?.GetValue<bool>() != false)
        {
            return null;
        }

        string code = ConnectorJson.Text(answer["error"]) ?? "unknown_error";
        return code switch
        {
            "invalid_auth" or "not_authed" or "account_inactive" or "token_revoked" or "token_expired" => "Slack refused the token. Copy the Bot User OAuth Token again, starting with xoxb-.",
            "missing_scope" => $"The Slack app lacks a permission{(ConnectorJson.Text(answer["needed"]) is { } needed ? $": add {needed}" : string.Empty)}, then reinstall the app.",
            "channel_not_found" => "Slack cannot find this channel. Check the ID. For a private channel, invite the app first.",
            "not_in_channel" => "The app is not in this channel. In Slack, type /invite and the app's name in the channel.",
            "is_archived" => "This channel is archived.",
            "message_not_found" => "Slack cannot find this message. Check the channel and the 'ts'.",
            "cant_update_message" or "cant_delete_message" => "The app can only change its own messages.",
            "already_reacted" => "This reaction is already on the message.",
            "invalid_name" => "Slack does not know this emoji. Use its name, without colons.",
            "user_not_found" => "Slack cannot find this person.",
            "msg_too_long" => "This message is too long for Slack.",
            "no_text" => "This message is empty.",
            "ratelimited" => "Slack is limiting this app. Try again later.",
            _ => $"Slack refused the request: {code}.",
        };
    }

    /// <summary>Two steps at Slack: ask an address, send the bytes there, then say where the file goes. Without the last, Slack drops it.</summary>
    private static async Task<ConnectorOutcome> SendFileAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string name = call.Inputs.Require("file_name");
        byte[] bytes = call.Inputs.Text("file_content") is { } content
            ? Encoding.UTF8.GetBytes(content)
            : call.Inputs.Text("file_url") is { } url
                ? await call.Session.DownloadAsync(url, cancellationToken).ConfigureAwait(false)
                : throw new ConnectorException("Give the file's content or a public address.");

        Dictionary<string, string> query = new() { ["filename"] = name, ["length"] = bytes.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        JsonNode? slot = await call.Session.SendAsync(HttpMethod.Get, "files.getUploadURLExternal", query, null, retryAll: true, cancellationToken).ConfigureAwait(false);
        await call.Session.UploadAsync(ConnectorJson.Text(slot?["upload_url"]) ?? throw new ConnectorException("Slack gave no address for the file."), bytes, cancellationToken).ConfigureAwait(false);

        JsonObject complete = new()
        {
            ["files"] = new JsonArray(new JsonObject { ["id"] = ConnectorJson.Text(slot?["file_id"]), ["title"] = name }),
            ["channel_id"] = call.Inputs.Require("channel"),
        };
        if (call.Inputs.Text("comment") is { } comment)
        {
            complete["initial_comment"] = comment;
        }

        JsonNode? shared = await call.Session.SendAsync(HttpMethod.Post, "files.completeUploadExternal", null, complete, retryAll: false, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(shared?["files"]?.DeepClone(), 1);
    }

    /// <summary>
    /// Posts the message, then waits as the Slack Channel does: the request is kept and the run suspended, and the existing inbound
    /// path takes the reply in the thread. Called again on resume, with the reply.
    /// </summary>
    private static async Task<ConnectorOutcome> SendAndWaitAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        if (call.Run.TakeResponse() is { } reply)
        {
            return new ConnectorOutcome(new JsonObject { ["text"] = reply.ResponseText, ["responded_by"] = reply.RespondedBy, ["outcome"] = reply.Outcome.ToString() }, 1);
        }

        string text = call.Inputs.Require("text");
        JsonObject message = new() { ["channel"] = call.Inputs.Require("channel"), ["text"] = text };
        JsonNode? posted = await call.Session.SendAsync(HttpMethod.Post, "chat.postMessage", null, message, retryAll: false, cancellationToken).ConfigureAwait(false);

        int timeout = Math.Max(0, call.Inputs.Number("timeout_minutes") ?? 60);
        string? ts = ConnectorJson.Text(posted?["ts"]);
        await call.Run.SuspendAsync(
            new InteractionRequest
            {
                Id = Guid.NewGuid(),
                RunId = call.Services!.RunId,
                NodeId = call.Run.NodeId,
                Kind = InteractionKind.Message,
                Operation = HumanInteractionOperation.SendAndWait,
                ChannelType = "slack",
                Title = text,
                Message = text,
                MessageId = ts,
                ThreadId = ts,
                ExecutionId = call.Services!.ExecutionId,
                StreamId = call.Services!.StreamId,
                Timeout = timeout > 0 ? TimeSpan.FromMinutes(timeout) : null,
                Metadata = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
                {
                    ["channel_node_type"] = "ai.interactions.slack",
                    ["slack.credentials_id"] = call.Run.CredentialsId,
                    ["slack.channel_id"] = ConnectorJson.Text(posted?["channel"]),
                    ["slack.message_ts"] = ts,
                    ["slack.thread_ts"] = ts,
                },
            },
            cancellationToken
        ).ConfigureAwait(false);
        throw new InvalidOperationException("A suspended run does not continue here.");
    }
}
