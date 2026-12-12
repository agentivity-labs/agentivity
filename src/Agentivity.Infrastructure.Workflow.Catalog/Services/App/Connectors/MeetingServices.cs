using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Zoom's API v2 (read 2026-11-19), with a Server-to-Server OAuth app made by the account's admin: Zoom gives a token for its account
/// ID, client ID and secret that lasts an hour, asked again when it ends. Meetings of a user (named by email address: such an app has
/// no "me"), who took part, their recordings, and a meeting's transcript read as text.
/// </summary>
public static class ZoomOperations
{
    public const string TemplateId = "zoom";
    internal const string UserField = "user_email";
    internal const string SecretTokenField = "secret_token";

    private static readonly ConnectorField User = new("user", "Whose meetings: their email address in Zoom (the connection's user when empty)", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField MeetingId = new("meeting_id", "The meeting: its ID (the number in its join address)", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Topic = new("topic", "Its title", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Start = new("start_time", "When it starts: 2026-11-20T14:00:00", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Duration = new("duration", "How long, in minutes", ConnectorFieldKind.Number, ConnectorFieldPlace.None);
    private static readonly ConnectorField TimeZone = new("timezone", "Its time zone: Europe/Paris", Place: ConnectorFieldPlace.None) { Placeholder = "Europe/Paris" };
    private static readonly ConnectorField Agenda = new("agenda", "Its agenda", ConnectorFieldKind.LongText, ConnectorFieldPlace.None);

    private static ConnectorPagination Pages(string items, int size) => new(items, "next_page_token", "next_page_token", "page_size", size);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "zoom",
        DisplayName = "Zoom",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.zoom.us/v2",
        TokenIssuer = new ConnectorTokenIssuer(["account_id", "client_id", "client_secret"], IssueAsync),
        SessionFields = [UserField, SecretTokenField],
        ConnectionTest = new ConnectorSessionTest("users?page_size=1", answer => $"Connected to Zoom: {ConnectorJson.Text(answer?["total_records"]) ?? "its"} user(s) on the account."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "meeting",
                "Meeting",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a user's meetings: those to come, or those past. Their ID, title, start, length and join address.",
                        Fields = [User, new ConnectorField("type", "Which ones", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("upcoming", "To come"), ("scheduled", "Scheduled"), ("previous_meetings", "Past"), ("live", "Live now")], DefaultValue = "upcoming" }],
                        Pagination = Pages("meetings", 300),
                        ReadOnly = true,
                        Run = (call, ct) => call.Session.PaginateAsync(HttpMethod.Get, $"users/{UserOf(call)}/meetings", new() { ["type"] = call.Inputs.Text("type") ?? "upcoming" }, null, Pages("meetings", 300), call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct),
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a meeting: its title, start, length, agenda, join address and whether it started.", Fields = [MeetingId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"meetings/{Meeting(call)}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Schedules a meeting for a user, and gives its join address to send to the guests.",
                        Fields = [User, Topic with { Required = true }, Start with { Required = true }, Duration with { DefaultValue = 30 }, TimeZone, Agenda, new ConnectorField("waiting_room", "Guests wait until let in", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject meeting = Meeting(call, creating: true);
                            if (call.Inputs.Flag("waiting_room") is { } waiting)
                                meeting["settings"] = new JsonObject { ["waiting_room"] = waiting };
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, $"users/{UserOf(call)}/meetings", null, meeting, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes a meeting: its title, start, length or agenda. What is left empty stays as it is.",
                        Fields = [MeetingId, Topic, Start, Duration, TimeZone, Agenda],
                        Run = async (call, ct) =>
                        {
                            JsonObject meeting = Meeting(call, creating: false);
                            if (meeting.Count == 0)
                                throw new ConnectorException("Nothing to change: give a title, a start, a length or an agenda.");
                            await call.Session.SendAsync(HttpMethod.Patch, $"meetings/{Meeting(call)}", null, meeting, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["updated"] = true, ["meeting_id"] = call.Inputs.Require("meeting_id") }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete",
                        Description = "Cancels a meeting, telling its guests by email when Zoom sent them the invitation.",
                        Fields = [MeetingId],
                        Run = async (call, ct) =>
                        {
                            await call.Session.SendAsync(HttpMethod.Delete, $"meetings/{Meeting(call)}", new Dictionary<string, string> { ["cancel_meeting_reminder"] = "true" }, null, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["deleted"] = true, ["meeting_id"] = call.Inputs.Require("meeting_id") }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "participants",
                        Label = "List participants",
                        Description = "Lists who took part in a past meeting: their name, email address, when they joined and left.",
                        Fields = [MeetingId],
                        Pagination = Pages("participants", 300),
                        ReadOnly = true,
                        Run = (call, ct) => call.Session.PaginateAsync(HttpMethod.Get, $"past_meetings/{Meeting(call)}/participants", [], null, Pages("participants", 300), call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "transcript",
                        Label = "Read transcript",
                        Description = "Reads a recorded meeting's transcript as text, who said what: to summarize it or draw its actions. Zoom makes it once the cloud recording is done.",
                        Fields = [MeetingId],
                        ReadOnly = true,
                        Run = async (call, ct) => new ConnectorOutcome(await TranscriptAsync(call.Session, call.Inputs.Require("meeting_id"), ct).ConfigureAwait(false), 1),
                    },
                ]
            ),
            new ConnectorResource(
                "recording",
                "Recording",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a user's cloud recordings between two days (a month at most): each meeting with its files (video, audio, transcript, chat).",
                        Fields = [User, new ConnectorField("from", "From: 2026-11-01 (today when empty)", Place: ConnectorFieldPlace.None), new ConnectorField("to", "To: 2026-11-19", Place: ConnectorFieldPlace.None)],
                        Pagination = Pages("meetings", 300),
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            foreach (string name in new[] { "from", "to" })
                            {
                                if (call.Inputs.Text(name) is { } day)
                                    query[name] = day;
                            }

                            return call.Session.PaginateAsync(HttpMethod.Get, $"users/{UserOf(call)}/recordings", query, null, Pages("meetings", 300), call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a meeting's recordings: each file's kind, size, status and download address.", Fields = [MeetingId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"meetings/{Meeting(call)}/recordings", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                ]
            ),
        ],
    };

    private static string Meeting(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("meeting_id").Replace(" ", "", StringComparison.Ordinal));

    // A Server-to-Server app names a user by email or ID: the step's, or the connection's.
    private static string UserOf(ConnectorCall call) =>
        Uri.EscapeDataString(call.Inputs.Text("user") ?? call.Session.FieldOrNull(UserField) ?? throw new ConnectorException("Give the user whose meetings these are (their email address in Zoom), or a user on the Zoom connection."));

    private static JsonObject Meeting(ConnectorCall call, bool creating)
    {
        JsonObject meeting = creating ? new JsonObject { ["type"] = 2 } : [];
        foreach (string name in new[] { "topic", "start_time", "timezone", "agenda" })
        {
            if (call.Inputs.Text(name) is { } value)
                meeting[name] = value;
        }

        if (call.Inputs.Number("duration") is { } minutes)
            meeting["duration"] = minutes;
        else if (creating)
            meeting["duration"] = 30;
        return meeting;
    }

    /// <summary>
    /// A meeting's transcript, read from its cloud recording: the WebVTT file Zoom makes, said as one line per turn ("Anna: …").
    /// It is fetched by the address Zoom gives with a download token of its own, so no other token leaves for it.
    /// </summary>
    internal static async Task<JsonObject> TranscriptAsync(ConnectorSession session, string meetingId, CancellationToken ct)
    {
        JsonNode? recordings = await session.SendAsync(HttpMethod.Get, $"meetings/{Uri.EscapeDataString(meetingId.Replace(" ", "", StringComparison.Ordinal))}/recordings", new Dictionary<string, string> { ["include_fields"] = "download_access_token", ["ttl"] = "600" }, null, retryAll: true, ct).ConfigureAwait(false);
        JsonNode? file = (recordings?["recording_files"] as JsonArray)?.FirstOrDefault(f => ConnectorJson.Text(f?["file_type"]) == "TRANSCRIPT" || ConnectorJson.Text(f?["recording_type"]) == "audio_transcript");
        if (file is null || ConnectorJson.Text(file["download_url"]) is not { } address)
            throw new ConnectorException("This meeting has no transcript: it needs a cloud recording with audio transcripts on, and Zoom makes it some minutes after the meeting.", 404);
        string token = ConnectorJson.Text(recordings?["download_access_token"]) ?? throw new ConnectorException("Zoom gave no token to download the transcript: give the app the scope to read recordings.");
        byte[] vtt = await session.DownloadAsync($"{address}{(address.Contains('?', StringComparison.Ordinal) ? '&' : '?')}access_token={Uri.EscapeDataString(token)}", ct).ConfigureAwait(false);
        string text = Plain(Encoding.UTF8.GetString(vtt));
        return new JsonObject { ["meeting_id"] = meetingId, ["topic"] = ConnectorJson.Text(recordings?["topic"]), ["start_time"] = ConnectorJson.Text(recordings?["start_time"]), ["transcript"] = text };
    }

    /// <summary>WebVTT said plainly: its cues' text, one turn a line, without numbers and times; a speaker's turns run together.</summary>
    internal static string Plain(string vtt)
    {
        StringBuilder text = new();
        string? last = null;
        foreach (string raw in vtt.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            string line = raw.Trim();
            if (line.Length == 0 || line == "WEBVTT" || line.Contains("-->", StringComparison.Ordinal) || line.All(char.IsDigit))
                continue;
            int colon = line.IndexOf(": ", StringComparison.Ordinal);
            string? speaker = colon is > 0 and < 60 ? line[..colon] : null;
            string said = speaker is null ? line : line[(colon + 2)..];
            if (speaker is not null && speaker == last)
            {
                text.Append(' ').Append(said);
                continue;
            }

            if (text.Length > 0)
                text.Append('\n');
            text.Append(speaker is null ? said : $"{speaker}: {said}");
            last = speaker;
        }

        return text.ToString();
    }

    // The account credentials grant: a token for an hour, asked of Zoom with the account ID, the app's client ID and secret.
    private static async Task<ConnectorIssuedToken> IssueAsync(ConnectorTokenRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue("account_id", out string? account) || !request.Fields.TryGetValue("client_id", out string? clientId) || !request.Fields.TryGetValue("client_secret", out string? secret))
            throw new ConnectorException("The Zoom connection needs the app's account ID, client ID and client secret.");
        using HttpRequestMessage ask = new(HttpMethod.Post, "https://zoom.us/oauth/token") { Content = new FormUrlEncodedContent([new("grant_type", "account_credentials"), new("account_id", account)]) };
        ask.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{secret}")));
        using HttpResponseMessage response = await request.Http.SendAsync(ask, ct).ConfigureAwait(false);
        JsonNode? answer = ConnectorJson.TryParse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!response.IsSuccessStatusCode || ConnectorJson.Text(answer?["access_token"]) is not { } token)
        {
            string? said = ConnectorJson.Text(answer?["reason"]) ?? ConnectorJson.Text(answer?["error_description"]);
            throw new ConnectorException($"Zoom did not give a token for this app{(said is null ? "" : $": {said}")}. Check the account ID, client ID and secret, and that the app is activated.", (int)response.StatusCode);
        }
        int seconds = answer?["expires_in"] is JsonValue lasts && lasts.TryGetValue(out int s) ? s : 3_600;
        return new ConnectorIssuedToken(token, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        string? code = ConnectorJson.Text(reply.Json?["code"]);
        return (reply.Status, code) switch
        {
            (401, _) => "Zoom refused the app's token. Check the account ID, client ID and secret, and that the app is activated.",
            (_, "3301") => "This meeting has no cloud recording.",
            (_, "1001") => "Zoom has no such user on the account: give their email address as in Zoom.",
            (_, "3001") => "Zoom cannot find this meeting. Check its ID.",
            (400 or 403, _) when said?.Contains("scope", StringComparison.OrdinalIgnoreCase) == true => $"Zoom: {said}. Add the scope to the app in the Zoom App Marketplace.",
            _ => said is null ? ConnectorJson.StatusMessage("Zoom", reply) : $"Zoom: {said}",
        };
    }
}

/// <summary>Zoom's API, shared by its step and its agent tool.</summary>
public sealed class ZoomService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(ZoomOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
