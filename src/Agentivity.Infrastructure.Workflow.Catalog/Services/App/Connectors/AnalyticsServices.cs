using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>The days a stats query covers: the ones given, or the last thirty.</summary>
internal static class AnalyticsDays
{
    public static (string From, string To) Of(ConnectorCall call, string format = "yyyy-MM-dd", int days = 30)
    {
        DateTime today = DateTime.UtcNow.Date;
        string from = call.Inputs.Text("from_date") is { } given ? Reformat(given, format) : today.AddDays(-days).ToString(format, CultureInfo.InvariantCulture);
        string to = call.Inputs.Text("to_date") is { } end ? Reformat(end, format) : today.ToString(format, CultureInfo.InvariantCulture);
        return (from, to);
    }

    private static string Reformat(string day, string format) =>
        DateTime.TryParseExact(day, ["yyyy-MM-dd", "yyyyMMdd"], CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsed) ? parsed.ToString(format, CultureInfo.InvariantCulture) : throw new ConnectorException($"'{day}' is not a day: write 2026-11-01.");

    public static readonly ConnectorField From = new("from_date", "From: 2026-11-01 (30 days ago when empty)", Place: ConnectorFieldPlace.None);
    public static readonly ConnectorField To = new("to_date", "To: 2026-11-20 (today when empty)", Place: ConnectorFieldPlace.None);
}

/// <summary>
/// Mixpanel's Query and Ingestion APIs (read 2026-11-20), with a service account (HTTP Basic) of a project, in the project's data
/// residency (US, EU or India): events' counts and names, segmentation, saved Insights reports and funnels, people's profiles and
/// activity; events imported and profiles set. Sixty queries an hour per project. Its webhooks (cohort syncs) are made in its UI only:
/// no trigger.
/// </summary>
public static class MixpanelOperations
{
    public const string TemplateId = "mixpanel";

    private static readonly IReadOnlyDictionary<string, string> Ingestion = new Dictionary<string, string> { ["us"] = "https://api.mixpanel.com", ["eu"] = "https://api-eu.mixpanel.com", ["in"] = "https://api-in.mixpanel.com" };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "mixpanel",
        DisplayName = "Mixpanel",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://mixpanel.com/api",
        Region = new ConnectorRegion("region", [("us", "https://mixpanel.com/api"), ("eu", "https://eu.mixpanel.com/api"), ("in", "https://in.mixpanel.com/api")]),
        OtherBaseUrls = [.. Ingestion.Values],
        Auth = ConnectorAuth.Basic("username"),
        FieldQueries = new Dictionary<string, string> { ["project_id"] = "project_id" },
        SessionFields = ["project_id", "region", "project_token"],
        ConnectionTest = new ConnectorSessionTest("query/events/names?type=general&limit=1", _ => "Connected to Mixpanel's project."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "event",
                "Event",
                [
                    new ConnectorOperation { Id = "names", Label = "List names", Description = "Lists the names of this month's most common events.", ReadOnly = true, Path = "query/events/names?type=general", Fields = [new ConnectorField("limit", "At most this many", ConnectorFieldKind.Number, ConnectorFieldPlace.Query)] },
                    new ConnectorOperation { Id = "top", Label = "Today's top events", Description = "Lists today's most common events, with their count and change since yesterday.", ReadOnly = true, Path = "query/events/top", Fields = [new ConnectorField("type", "Counted as", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Choices = [("general", "All events"), ("unique", "Unique users")], DefaultValue = "general" }] },
                    new ConnectorOperation
                    {
                        Id = "counts",
                        Label = "Count",
                        Description = "Counts events by day, week or month between two days, or segments one event by a property.",
                        Fields = [new ConnectorField("event", "The event, or several separated by commas", Place: ConnectorFieldPlace.None) { Required = true }, AnalyticsDays.From, AnalyticsDays.To, new ConnectorField("unit", "By", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("day", "Day"), ("week", "Week"), ("month", "Month")], DefaultValue = "day" }, new ConnectorField("type", "Counted as", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("general", "All events"), ("unique", "Unique users")], DefaultValue = "general" }, new ConnectorField("on", "Segmented by this property (one event only): properties[\"$browser\"]", Place: ConnectorFieldPlace.None), new ConnectorField("where", "Only the events this expression keeps: properties[\"plan\"] == \"pro\"", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            (string from, string to) = AnalyticsDays.Of(call);
                            JsonArray events = EmailConnectors.List(call.Inputs.Require("event"));
                            Dictionary<string, string> query = new() { ["from_date"] = from, ["to_date"] = to, ["unit"] = call.Inputs.Text("unit") ?? "day", ["type"] = call.Inputs.Text("type") ?? "general" };
                            bool segmented = call.Inputs.Text("on") is not null || call.Inputs.Text("where") is not null;
                            if (segmented)
                            {
                                if (events.Count != 1)
                                    throw new ConnectorException("Mixpanel segments one event at a time: give one.");
                                query["event"] = ConnectorJson.Text(events[0])!;
                                if (call.Inputs.Text("on") is { } on)
                                    query["on"] = on;
                                if (call.Inputs.Text("where") is { } where)
                                    query["where"] = where;
                            }
                            else
                            {
                                query["event"] = events.ToJsonString();
                            }

                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, segmented ? "query/segmentation" : "query/events", query, null, retryAll: true, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?["data"]?.DeepClone() ?? answer?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "import",
                        Label = "Send",
                        Description = "Sends an event of a person to Mixpanel, now or at the time given, once even when sent twice with the same ID.",
                        Fields = [new ConnectorField("event", "The event's name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("distinct_id", "The person's ID in Mixpanel", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("properties", "Its properties: {\"plan\": \"pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None), new ConnectorField("time", "When it happened: 2026-11-20T10:00:00Z (now when empty)", Place: ConnectorFieldPlace.None), new ConnectorField("insert_id", "Its ID, so that it counts once", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject properties = call.Inputs.Json("properties") as JsonObject is { } given ? given.DeepClone().AsObject() : [];
                            properties["distinct_id"] = call.Inputs.Require("distinct_id");
                            properties["time"] = call.Inputs.Text("time") is { } at ? DateTimeOffset.Parse(at, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds() : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                            properties["$insert_id"] = call.Inputs.Text("insert_id") ?? Guid.NewGuid().ToString("N");
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, $"{IngestionOf(call.Session)}/import", Project(call.Session, strict: true), new JsonArray(new JsonObject { ["event"] = call.Inputs.Require("event"), ["properties"] = properties }), NoHeaders, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("insight", "Insights report", [new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a saved Insights report's numbers, by its ID (in its address: bookmark…).", ReadOnly = true, Path = "query/insights", Fields = [new ConnectorField("bookmark_id", "The report's ID", ConnectorFieldKind.Number, ConnectorFieldPlace.Query) { Required = true }] }]),
            new ConnectorResource(
                "funnel",
                "Funnel",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the saved funnels: their ID and name.", ReadOnly = true, Path = "query/funnels/list" },
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads a saved funnel between two days: each step's count and conversion.",
                        Fields = [new ConnectorField("funnel_id", "The funnel's ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true }, AnalyticsDays.From, AnalyticsDays.To],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            (string from, string to) = AnalyticsDays.Of(call);
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, "query/funnels", new Dictionary<string, string> { ["funnel_id"] = call.Inputs.Require("funnel_id"), ["from_date"] = from, ["to_date"] = to, ["unit"] = "day", ["interval"] = "1000" }, null, retryAll: true, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "profile",
                "Profile",
                [
                    new ConnectorOperation
                    {
                        Id = "query",
                        Label = "Find",
                        Description = "Finds people's profiles: one by its ID, or those an expression keeps, with their properties.",
                        Fields = [new ConnectorField("distinct_id", "The person's ID", Place: ConnectorFieldPlace.None), new ConnectorField("where", "Only the profiles this expression keeps: properties[\"$email\"] == \"anna@acme.co\"", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            List<KeyValuePair<string, string>> form = [];
                            if (call.Inputs.Text("distinct_id") is { } id)
                                form.Add(new("distinct_id", id));
                            if (call.Inputs.Text("where") is { } where)
                                form.Add(new("where", where));
                            JsonNode? answer = await call.Session.SendContentAsync(HttpMethod.Post, "query/engage", null, () => new FormUrlEncodedContent(form), retryAll: true, ct).ConfigureAwait(false);
                            JsonArray results = answer?["results"] as JsonArray ?? [];
                            return new ConnectorOutcome(results.DeepClone(), results.Count, HasMore: answer?["total"] is JsonValue total && total.TryGetValue(out int all) && all > results.Count);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "activity",
                        Label = "Read activity",
                        Description = "Reads a person's events between two days.",
                        Fields = [new ConnectorField("distinct_id", "The person's ID", Place: ConnectorFieldPlace.None) { Required = true }, AnalyticsDays.From, AnalyticsDays.To],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            (string from, string to) = AnalyticsDays.Of(call);
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, "query/stream/query", new Dictionary<string, string> { ["distinct_ids"] = new JsonArray(call.Inputs.Require("distinct_id")).ToJsonString(), ["from_date"] = from, ["to_date"] = to }, null, retryAll: true, ct).ConfigureAwait(false);
                            JsonArray events = answer?["results"]?["events"] as JsonArray ?? [];
                            return new ConnectorOutcome(events.DeepClone(), events.Count);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "set",
                        Label = "Set properties",
                        Description = "Sets properties on a person's profile (made when there is none): their plan, their company.",
                        Fields = [new ConnectorField("distinct_id", "The person's ID", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("properties", "The properties: {\"$email\": \"anna@acme.co\", \"plan\": \"pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            string token = call.Session.FieldOrNull("project_token") ?? throw new ConnectorException("Setting a profile needs the project's token: give it on the Mixpanel connection (Project settings, Access Keys).");
                            JsonObject set = call.Inputs.Json("properties") as JsonObject is { Count: > 0 } given ? given.DeepClone().AsObject() : throw new ConnectorException("Give the properties: {\"plan\": \"pro\"}.");
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, $"{IngestionOf(call.Session)}/engage", new Dictionary<string, string> { ["ip"] = "0", ["strict"] = "1", ["verbose"] = "1" }, new JsonArray(new JsonObject { ["$token"] = token, ["$distinct_id"] = call.Inputs.Require("distinct_id"), ["$set"] = set }), NoHeaders, retryAll: false, ct).ConfigureAwait(false);
                            return ConnectorJson.Text(answer?["status"]) is "0" ? throw new ConnectorException($"Mixpanel did not set the profile: {ConnectorJson.Text(answer?["error"]) ?? "it said no"}.") : new ConnectorOutcome(new JsonObject { ["set"] = true, ["distinct_id"] = call.Inputs.Require("distinct_id") }, 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static readonly IReadOnlyDictionary<string, string> NoHeaders = new Dictionary<string, string>();

    private static string IngestionOf(ConnectorSession session) => Ingestion.TryGetValue((session.FieldOrNull("region") ?? "us").Trim().ToLowerInvariant(), out string? host) ? host : throw new ConnectorException("The Mixpanel region is us, eu or in.");

    // Whole addresses carry no field of the connection by themselves: the project goes with them.
    private static Dictionary<string, string> Project(ConnectorSession session, bool strict) => new() { ["project_id"] = session.FieldOrNull("project_id") ?? throw new ConnectorException("Give the Mixpanel project's ID on the connection."), ["strict"] = strict ? "1" : "0" };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]) is { } error ? reply.Json?["failed_records"] is JsonArray failed && failed.Count > 0 ? $"{error}: {string.Join("; ", failed.Select(f => $"{ConnectorJson.Text(f?["field"])} {ConnectorJson.Text(f?["message"])}"))}" : error : null;
        return reply.Status switch
        {
            401 => "Mixpanel refused the service account. Check its username and secret (Organization settings, Service Accounts), and that it reaches this project.",
            403 => $"Mixpanel does not allow this to this service account{(said is null ? "" : $": {said}")}. Its role or its projects may not.",
            429 => "Mixpanel takes 60 queries an hour per project, five at a time. Try again later.",
            _ => said is null ? ConnectorJson.StatusMessage("Mixpanel", reply) : $"Mixpanel: {said}",
        };
    }
}

/// <summary>
/// Amplitude's Dashboard REST API and HTTP V2 API (read 2026-11-20), with a project's API key and secret key (HTTP Basic), in its data
/// center (US or EU): events and their segmentation, active users, a saved chart, people found and their activity; events sent and
/// user properties set. Its webhooks are made in its UI only: no trigger.
/// </summary>
public static class AmplitudeOperations
{
    public const string TemplateId = "amplitude";

    private static readonly IReadOnlyDictionary<string, string> Ingestion = new Dictionary<string, string> { ["us"] = "https://api2.amplitude.com", ["eu"] = "https://api.eu.amplitude.com" };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "amplitude",
        DisplayName = "Amplitude",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://amplitude.com/api",
        Region = new ConnectorRegion("region", [("us", "https://amplitude.com/api"), ("eu", "https://analytics.eu.amplitude.com/api")]),
        OtherBaseUrls = [.. Ingestion.Values],
        TokenField = "secret_key",
        Auth = ConnectorAuth.Basic("api_key"),
        SessionFields = ["api_key", "region"],
        ConnectionTest = new ConnectorSessionTest("2/events/list", answer => $"Connected to Amplitude: {(answer?["data"] as JsonArray)?.Count ?? 0} event(s)."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "event",
                "Event",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the project's events, with this week's count of each.", ReadOnly = true, Path = "2/events/list", ResultPath = "data" },
                    new ConnectorOperation
                    {
                        Id = "segmentation",
                        Label = "Count",
                        Description = "Counts an event by day, week or month between two days: its users or its times, grouped by a property when said.",
                        Fields = [new ConnectorField("event_type", "The event (_active for any active user)", Place: ConnectorFieldPlace.None) { Required = true }, AnalyticsDays.From, AnalyticsDays.To, new ConnectorField("metric", "Counted as", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("uniques", "Unique users"), ("totals", "All times"), ("average", "Average per user"), ("pct_dau", "Share of daily active users")], DefaultValue = "uniques" }, new ConnectorField("interval", "By", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("1", "Day"), ("7", "Week"), ("30", "Month")], DefaultValue = "1" }, new ConnectorField("group_by", "Grouped by this user property: country, platform", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            (string from, string to) = AnalyticsDays.Of(call, "yyyyMMdd");
                            JsonObject e = new() { ["event_type"] = call.Inputs.Require("event_type") };
                            if (call.Inputs.Text("group_by") is { } group)
                                e["group_by"] = new JsonArray(new JsonObject { ["type"] = "user", ["value"] = group });
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, "2/events/segmentation", new Dictionary<string, string> { ["e"] = e.ToJsonString(), ["start"] = from, ["end"] = to, ["m"] = call.Inputs.Text("metric") ?? "uniques", ["i"] = call.Inputs.Text("interval") ?? "1" }, null, retryAll: true, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?["data"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send",
                        Description = "Sends an event of a user to Amplitude, now or at the time given, once even when sent twice with the same ID.",
                        Fields = [new ConnectorField("event_type", "The event's name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("user_id", "The user's ID, five characters at least", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("event_properties", "Its properties: {\"plan\": \"pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None), new ConnectorField("time", "When it happened: 2026-11-20T10:00:00Z (now when empty)", Place: ConnectorFieldPlace.None), new ConnectorField("insert_id", "Its ID, so that it counts once", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject item = new() { ["user_id"] = call.Inputs.Require("user_id"), ["event_type"] = call.Inputs.Require("event_type"), ["time"] = call.Inputs.Text("time") is { } at ? DateTimeOffset.Parse(at, CultureInfo.InvariantCulture).ToUnixTimeMilliseconds() : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(), ["insert_id"] = call.Inputs.Text("insert_id") ?? Guid.NewGuid().ToString("N") };
                            if (call.Inputs.Json("event_properties") is JsonObject properties)
                                item["event_properties"] = properties.DeepClone();
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, $"{IngestionOf(call.Session)}/2/httpapi", null, new JsonObject { ["api_key"] = ApiKey(call.Session), ["events"] = new JsonArray(item) }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "user",
                "User",
                [
                    new ConnectorOperation
                    {
                        Id = "active",
                        Label = "Count active",
                        Description = "Counts the active or new users by day, week or month between two days.",
                        Fields = [AnalyticsDays.From, AnalyticsDays.To, new ConnectorField("kind", "Which users", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("active", "Active"), ("new", "New")], DefaultValue = "active" }, new ConnectorField("interval", "By", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("1", "Day"), ("7", "Week"), ("30", "Month")], DefaultValue = "1" }],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            (string from, string to) = AnalyticsDays.Of(call, "yyyyMMdd");
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, "2/users", new Dictionary<string, string> { ["start"] = from, ["end"] = to, ["m"] = call.Inputs.Text("kind") ?? "active", ["i"] = call.Inputs.Text("interval") ?? "1" }, null, retryAll: true, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?["data"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation { Id = "search", Label = "Find", Description = "Finds a user by their user ID, device ID or Amplitude ID: their Amplitude ID, for their activity.", ReadOnly = true, Path = "2/usersearch", Fields = [new ConnectorField("user", "Their user ID, device ID or Amplitude ID", Place: ConnectorFieldPlace.Query) { Required = true }], ResultPath = "matches" },
                    new ConnectorOperation { Id = "activity", Label = "Read activity", Description = "Reads a user's latest events, with their properties, by their Amplitude ID.", ReadOnly = true, Path = "2/useractivity?direction=latest", Fields = [new ConnectorField("user", "Their Amplitude ID", Place: ConnectorFieldPlace.Query) { Required = true }, new ConnectorField("limit", "At most this many events (1000)", ConnectorFieldKind.Number, ConnectorFieldPlace.Query)] },
                    new ConnectorOperation
                    {
                        Id = "identify",
                        Label = "Set properties",
                        Description = "Sets properties on a user: their plan, their company.",
                        Fields = [new ConnectorField("user_id", "The user's ID", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("properties", "The properties: {\"plan\": \"pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            JsonObject set = call.Inputs.Json("properties") as JsonObject is { Count: > 0 } given ? given.DeepClone().AsObject() : throw new ConnectorException("Give the properties: {\"plan\": \"pro\"}.");
                            string identification = new JsonArray(new JsonObject { ["user_id"] = call.Inputs.Require("user_id"), ["user_properties"] = new JsonObject { ["$set"] = set } }).ToJsonString();
                            await call.Session.SendContentAsync(HttpMethod.Post, $"{IngestionOf(call.Session)}/identify", null, () => new FormUrlEncodedContent([new("api_key", ApiKey(call.Session)), new("identification", identification)]), retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["set"] = true, ["user_id"] = call.Inputs.Require("user_id") }, 1);
                        },
                    },
                ]
            ),
            new ConnectorResource("chart", "Chart", [new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a saved chart's numbers, by its ID (in its address).", ReadOnly = true, Path = "3/chart/{chart_id}/query", Fields = [new ConnectorField("chart_id", "The chart's ID", Place: ConnectorFieldPlace.Path) { Required = true }] }]),
        ],
    };

    private static string ApiKey(ConnectorSession session) => session.FieldOrNull("api_key") ?? throw new ConnectorException("Give the Amplitude project's API key on the connection.");

    private static string IngestionOf(ConnectorSession session) => Ingestion.TryGetValue((session.FieldOrNull("region") ?? "us").Trim().ToLowerInvariant(), out string? host) ? host : throw new ConnectorException("The Amplitude region is us or eu.");

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]) is { } error ? ConnectorJson.Text(reply.Json?["missing_field"]) is { } missing ? $"{error}: {missing}" : error : null;
        return reply.Status switch
        {
            401 or 403 => "Amplitude refused the API key and secret key. Check them (Settings, Projects, the project, General), and the region: an EU project answers in the EU only.",
            404 => "Amplitude cannot find this chart. Check its ID and the project.",
            429 => "Amplitude takes five queries at a time and a cost an hour per project. Try again in a moment.",
            _ => said is null ? ConnectorJson.StatusMessage("Amplitude", reply) : $"Amplitude: {said}",
        };
    }
}

/// <summary>
/// PostHog's API (read 2026-11-20), on PostHog's US or EU cloud or a PostHog of one's own reachable on the public web, with a personal
/// API key and the project's ID: HogQL queries, saved insights, persons, feature flags (listed, and evaluated for a person with the
/// project's token), and events captured. Its triggers are webhook destinations made by API, signed by the engine's secret.
/// </summary>
public static class PostHogOperations
{
    public const string TemplateId = "posthog";
    public const string ProjectField = "project_id";

    private static readonly IReadOnlyDictionary<string, string> Ingestion = new Dictionary<string, string> { ["us.posthog.com"] = "https://us.i.posthog.com", ["eu.posthog.com"] = "https://eu.i.posthog.com" };
    private static readonly ConnectorPagination Pages = new("results", "next", "offset", "limit", 100) { Offset = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "posthog",
        DisplayName = "PostHog",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://us.posthog.com/api",
        Site = ConnectorSite.OwnHost("host", "/api", defaultHost: "us.posthog.com"),
        OtherBaseUrls = [.. Ingestion.Values],
        SessionFields = [ProjectField, "project_token", "host"],
        ConnectionTest = new ConnectorSessionTest("users/@me/", answer => $"Connected to PostHog as {ConnectorJson.Text(answer?["email"]) ?? "this user"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "query",
                "Query",
                [
                    new ConnectorOperation
                    {
                        Id = "hogql",
                        Label = "Run HogQL",
                        Description = "Runs a HogQL query (PostHog's SQL) on the events, persons and sessions, and gives its rows by column name: 100 unless a LIMIT says.",
                        Fields = [new ConnectorField("query", "The query: SELECT event, count() FROM events WHERE timestamp > now() - INTERVAL 7 DAY GROUP BY event", ConnectorFieldKind.LongText, ConnectorFieldPlace.None) { Required = true }],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, $"{Project(call.Session)}/query/", null, new JsonObject { ["query"] = new JsonObject { ["kind"] = "HogQLQuery", ["query"] = call.Inputs.Require("query") }, ["name"] = "agentivity" }, retryAll: true, ct).ConfigureAwait(false);
                            string[] columns = [.. (answer?["columns"] as JsonArray ?? []).Select(c => ConnectorJson.Text(c) ?? string.Empty)];
                            JsonArray rows = [.. (answer?["results"] as JsonArray ?? []).Select(r => (JsonNode?)Row(columns, r as JsonArray ?? []))];
                            return new ConnectorOutcome(rows, rows.Count, HasMore: answer?["hasMore"] is JsonValue more && more.TryGetValue(out bool any) && any);
                        },
                    },
                ]
            ),
            new ConnectorResource("insight", "Insight", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the saved insights: their ID, name, description and last result.", ReadOnly = true, Fields = [new ConnectorField("search", "Only those with these words", Place: ConnectorFieldPlace.None)], Pagination = Pages, Run = (call, ct) => Paged(call, "insights/", ("search", "search"), ct) }]),
            new ConnectorResource("person", "Person", [new ConnectorOperation { Id = "list", Label = "Find", Description = "Finds persons by email, name or distinct ID (in part), or by their exact email: their ID, distinct IDs and properties.", ReadOnly = true, Fields = [new ConnectorField("search", "Their email, name or distinct ID, or part of it", Place: ConnectorFieldPlace.None), new ConnectorField("email", "Their exact email", Place: ConnectorFieldPlace.None)], Pagination = Pages, Run = (call, ct) => Paged(call, "persons/", ("search", "search"), ct, ("email", "email")) }]),
            new ConnectorResource(
                "feature_flag",
                "Feature flag",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the feature flags: their key, name, whether active, and rollout.", ReadOnly = true, Pagination = Pages, Run = (call, ct) => Paged(call, "feature_flags/", null, ct) },
                    new ConnectorOperation
                    {
                        Id = "evaluate",
                        Label = "Evaluate for a person",
                        Description = "Says which feature flags are on for a person, and their variant: what they see.",
                        Fields = [new ConnectorField("distinct_id", "The person's distinct ID", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("person_properties", "Their properties, when the flags use them: {\"plan\": \"pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            JsonObject body = new() { ["api_key"] = ProjectToken(call.Session), ["distinct_id"] = call.Inputs.Require("distinct_id") };
                            if (call.Inputs.Json("person_properties") is JsonObject properties)
                                body["person_properties"] = properties.DeepClone();
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, $"{IngestionOf(call.Session)}flags", new Dictionary<string, string> { ["v"] = "2" }, body, retryAll: true, ct).ConfigureAwait(false);
                            JsonObject flags = [];
                            foreach ((string key, JsonNode? flag) in answer?["flags"] as JsonObject ?? [])
                                flags[key] = new JsonObject { ["enabled"] = flag?["enabled"]?.DeepClone(), ["variant"] = flag?["variant"]?.DeepClone() };
                            return new ConnectorOutcome(flags, flags.Count);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "event",
                "Event",
                [
                    new ConnectorOperation
                    {
                        Id = "capture",
                        Label = "Capture",
                        Description = "Sends an event of a person to PostHog, now or at the time given; $identify sets their properties ($set).",
                        Fields = [new ConnectorField("event", "The event's name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("distinct_id", "The person's distinct ID", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("properties", "Its properties: {\"plan\": \"pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None), new ConnectorField("timestamp", "When it happened: 2026-11-20T10:00:00Z (now when empty)", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject body = new() { ["api_key"] = ProjectToken(call.Session), ["event"] = call.Inputs.Require("event"), ["distinct_id"] = call.Inputs.Require("distinct_id"), ["properties"] = call.Inputs.Json("properties") as JsonObject is { } p ? p.DeepClone() : new JsonObject() };
                            if (call.Inputs.Text("timestamp") is { } at)
                                body["timestamp"] = at;
                            await call.Session.SendAsync(HttpMethod.Post, $"{IngestionOf(call.Session)}i/v0/e/", null, body, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["captured"] = true, ["event"] = call.Inputs.Require("event") }, 1);
                        },
                    },
                ]
            ),
        ],
    };

    internal static string Project(ConnectorSession session) => $"projects/{Uri.EscapeDataString(session.FieldOrNull(ProjectField) ?? throw new ConnectorException("Give the PostHog project's ID on the connection (Settings, Project)."))}";

    private static string ProjectToken(ConnectorSession session) => session.FieldOrNull("project_token") ?? throw new ConnectorException("This needs the project's token (phc_…): give it on the PostHog connection (Settings, Project).");

    // PostHog's clouds take events on a host of their own; a PostHog of one's own on its own host, past /api.
    private static string IngestionOf(ConnectorSession session)
    {
        string host = (session.FieldOrNull("host") ?? "us.posthog.com").Trim().ToLowerInvariant().Replace("https://", string.Empty, StringComparison.Ordinal).TrimEnd('/');
        return Ingestion.TryGetValue(host, out string? cloud) ? $"{cloud}/" : "../";
    }

    private static JsonObject Row(string[] columns, JsonArray values)
    {
        JsonObject row = [];
        for (int i = 0; i < values.Count; i++)
            row[i < columns.Length && columns[i].Length > 0 && !row.ContainsKey(columns[i]) ? columns[i] : $"column_{i}"] = values[i]?.DeepClone();
        return row;
    }

    private static Task<ConnectorOutcome> Paged(ConnectorCall call, string path, (string Field, string Parameter)? search, CancellationToken ct, (string Field, string Parameter)? other = null)
    {
        Dictionary<string, string> query = [];
        foreach ((string field, string parameter) in new[] { search, other }.OfType<(string, string)>())
        {
            if (call.Inputs.Text(field) is { } value)
                query[parameter] = value;
        }

        return call.Session.PaginateAsync(HttpMethod.Get, $"{Project(call.Session)}/{path}", query, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? code = ConnectorJson.Text(reply.Json?["code"]);
        string? said = ConnectorJson.Text(reply.Json?["detail"]);
        return (reply.Status, code) switch
        {
            (401, _) => "PostHog refused the personal API key. Make one in PostHog: Settings, Personal API keys.",
            (403, _) => $"PostHog does not allow this to this key{(said is null ? "" : $": {said}")}. Give it the scope it needs (query, insight, person, feature flag, destinations) and this project.",
            (429, _) => "PostHog's hourly budget of queries is spent for this key. Try again later.",
            (_, "invalid_project") => "PostHog does not know this project. Check its ID (Settings, Project).",
            _ => said is null ? ConnectorJson.StatusMessage("PostHog", reply) : $"PostHog: {said}",
        };
    }
}

/// <summary>
/// Plausible's Stats API v2 (read 2026-11-20), on plausible.io or a Plausible of one's own reachable on the public web, with a Stats API
/// key: a site's stats (metrics, broken down and filtered), its visitors now, and its sites; an event sent. 600 calls an hour. Its
/// alerts are emails: no trigger.
/// </summary>
public static class PlausibleOperations
{
    public const string TemplateId = "plausible";

    private static readonly ConnectorField Site = new("site_id", "The site: its domain, as in Plausible", Place: ConnectorFieldPlace.None) { Required = true, List = "sites" };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "plausible",
        DisplayName = "Plausible",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://plausible.io/api",
        Site = ConnectorSite.OwnHost("host", "/api", defaultHost: "plausible.io"),
        Headers = new Dictionary<string, string> { ["User-Agent"] = "Agentivity" },
        ConnectionTest = new ConnectorSessionTest("v1/sites", answer => $"Connected to Plausible: {(answer?["sites"] as JsonArray)?.Count ?? 0} site(s)."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = "sites", Path = "v1/sites", Pagination = new ConnectorPagination("sites", "meta.after", "after", "limit", 100), ValuePath = "domain", Label = item => ConnectorJson.Text(item["domain"]) }],
        Resources =
        [
            new ConnectorResource("site", "Site", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the sites: their domain and time zone.", ReadOnly = true, Path = "v1/sites", Pagination = new ConnectorPagination("sites", "meta.after", "after", "limit", 100) }]),
            new ConnectorResource(
                "stats",
                "Stats",
                [
                    new ConnectorOperation
                    {
                        Id = "query",
                        Label = "Query",
                        Description = "Reads a site's stats over a period: visitors, pageviews, bounce rate… in all, by day, or broken down by page, source, country.",
                        Fields =
                        [
                            Site,
                            new ConnectorField("metrics", "The metrics, separated by commas: visitors,pageviews,bounce_rate,visit_duration", Place: ConnectorFieldPlace.None) { DefaultValue = "visitors,pageviews,bounce_rate,visit_duration" },
                            new ConnectorField("date_range", "The period: day, 7d, 30d, month, year, or two days: 2026-11-01,2026-11-20", Place: ConnectorFieldPlace.None) { DefaultValue = "30d" },
                            new ConnectorField("dimensions", "Broken down by, separated by commas: time:day, event:page, visit:source, visit:country_name", Place: ConnectorFieldPlace.None),
                            new ConnectorField("filters", "Plausible's filters: [[\"is\", \"visit:country_name\", [\"France\"]]]", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                        ],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            string[] metrics = (call.Inputs.Text("metrics") ?? "visitors,pageviews,bounce_rate,visit_duration").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                            string[] dimensions = (call.Inputs.Text("dimensions") ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                            string range = call.Inputs.Text("date_range") ?? "30d";
                            string[] days = range.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                            JsonObject body = new() { ["site_id"] = call.Inputs.Require("site_id"), ["metrics"] = new JsonArray([.. metrics.Select(m => (JsonNode)m)]), ["date_range"] = days.Length == 2 ? new JsonArray(days[0], days[1]) : range };
                            if (dimensions.Length > 0)
                                body["dimensions"] = new JsonArray([.. dimensions.Select(d => (JsonNode)d)]);
                            if (call.Inputs.Json("filters") is JsonArray filters)
                                body["filters"] = filters.DeepClone();
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, "v2/query", null, body, retryAll: true, ct).ConfigureAwait(false);
                            JsonArray rows = [];
                            foreach (JsonNode? result in answer?["results"] as JsonArray ?? [])
                            {
                                JsonObject row = [];
                                for (int i = 0; i < dimensions.Length; i++)
                                    row[dimensions[i]] = result?["dimensions"]?[i]?.DeepClone();
                                for (int i = 0; i < metrics.Length; i++)
                                    row[metrics[i]] = result?["metrics"]?[i]?.DeepClone();
                                rows.Add(row);
                            }

                            return new ConnectorOutcome(rows, rows.Count);
                        },
                    },
                    new ConnectorOperation { Id = "realtime", Label = "Visitors now", Description = "Counts a site's visitors of the last five minutes.", ReadOnly = true, Fields = [Site], Run = async (call, ct) => new ConnectorOutcome(new JsonObject { ["visitors"] = (await call.Session.SendAsync(HttpMethod.Get, "v1/stats/realtime/visitors", new Dictionary<string, string> { ["site_id"] = call.Inputs.Require("site_id") }, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone() }, 1) },
                ]
            ),
            new ConnectorResource(
                "event",
                "Event",
                [
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send",
                        Description = "Sends an event (a goal: signup, purchase) of a site to Plausible, from the server: it counts as one visitor's.",
                        Fields = [Site, new ConnectorField("name", "The event: signup, or pageview", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("url", "The page it happened on: https://acme.co/register", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("props", "Its properties, 30 at most: {\"plan\": \"pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None), new ConnectorField("revenue", "Its revenue: 29.90 EUR", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject body = new() { ["name"] = call.Inputs.Require("name"), ["url"] = call.Inputs.Require("url"), ["domain"] = call.Inputs.Require("site_id") };
                            if (call.Inputs.Json("props") is JsonObject props)
                                body["props"] = props.DeepClone();
                            if (call.Inputs.Text("revenue")?.Split(' ', StringSplitOptions.RemoveEmptyEntries) is [{ } amount, { } currency])
                                body["revenue"] = new JsonObject { ["amount"] = amount, ["currency"] = currency.ToUpperInvariant() };
                            await call.Session.SendAsync(HttpMethod.Post, "event", null, body, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["sent"] = true, ["name"] = call.Inputs.Require("name") }, 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]);
        return reply.Status switch
        {
            401 => "Plausible refused the API key. Make one of the Stats API kind in Plausible: Account settings, API Keys.",
            402 => "Plausible's plan of this account has no Stats API (a Business plan feature).",
            429 => "Plausible takes 600 calls an hour. Try again later.",
            _ => said is null ? ConnectorJson.StatusMessage("Plausible", reply) : $"Plausible: {said}",
        };
    }
}

/// <summary>
/// Umami's API (read 2026-11-20), on Umami Cloud (api.umami.is/v1) or an Umami of one's own reachable on the public web (its /api), with
/// an API key: websites, their stats over a period (with the period before), their pageviews by day, their top pages, sources or
/// countries, their visitors now; an event sent. Umami has no webhooks: no trigger.
/// </summary>
public static class UmamiOperations
{
    public const string TemplateId = "umami";

    private static readonly ConnectorField Website = new("website_id", "The website: its ID", Place: ConnectorFieldPlace.None) { Required = true, List = "websites" };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "umami",
        DisplayName = "Umami",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.umami.is/v1",
        Site = ConnectorSite.OwnHost("host", "/api", defaultHost: "api.umami.is", defaultHostPath: "/v1"),
        OtherBaseUrls = ["https://gateway.umami.is/api"],
        Headers = new Dictionary<string, string> { ["User-Agent"] = "Mozilla/5.0 (compatible; Agentivity)" },
        SessionFields = ["host"],
        ConnectionTest = new ConnectorSessionTest("websites?pageSize=1", answer => $"Connected to Umami: {ConnectorJson.Text(answer?["count"]) ?? "its"} website(s)."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = "websites", Path = "websites", Pagination = new ConnectorPagination("data", string.Empty, "page", "pageSize", 100) { PageNumber = true }, ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) ?? ConnectorJson.Text(item["domain"]) }],
        Resources =
        [
            new ConnectorResource("website", "Website", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the websites: their ID, name and domain.", ReadOnly = true, Path = "websites", Pagination = new ConnectorPagination("data", string.Empty, "page", "pageSize", 100) { PageNumber = true } }]),
            new ConnectorResource(
                "stats",
                "Stats",
                [
                    new ConnectorOperation { Id = "summary", Label = "Summary", Description = "Reads a website's pageviews, visitors, visits, bounces and time over a period, with the period before.", ReadOnly = true, Fields = [Website, AnalyticsDays.From, AnalyticsDays.To], Run = (call, ct) => Stats(call, "stats", null, ct) },
                    new ConnectorOperation { Id = "pageviews", Label = "Pageviews by day", Description = "Reads a website's pageviews and sessions by day (or hour, month) over a period.", ReadOnly = true, Fields = [Website, AnalyticsDays.From, AnalyticsDays.To, new ConnectorField("unit", "By", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("hour", "Hour"), ("day", "Day"), ("month", "Month")], DefaultValue = "day" }], Run = (call, ct) => Stats(call, "pageviews", new() { ["unit"] = call.Inputs.Text("unit") ?? "day", ["timezone"] = "UTC" }, ct) },
                    new ConnectorOperation
                    {
                        Id = "metrics",
                        Label = "Top",
                        Description = "Lists a website's top pages, sources, countries, browsers or events over a period, with their count.",
                        Fields = [Website, AnalyticsDays.From, AnalyticsDays.To, new ConnectorField("type", "What", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Required = true, Choices = [("path", "Pages"), ("referrer", "Sources"), ("channel", "Channels"), ("country", "Countries"), ("browser", "Browsers"), ("device", "Devices"), ("event", "Events"), ("utmCampaign", "Campaigns")], DefaultValue = "path" }],
                        ReadOnly = true,
                        Run = (call, ct) => Stats(call, "metrics", new() { ["type"] = call.Inputs.Text("type") ?? "path", ["limit"] = Math.Min(500, Math.Max(call.Inputs.Limit, 1)).ToString(CultureInfo.InvariantCulture) }, ct),
                    },
                    new ConnectorOperation { Id = "active", Label = "Visitors now", Description = "Counts a website's visitors of the last five minutes.", ReadOnly = true, Fields = [Website], Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"websites/{Id(call)}/active", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                ]
            ),
            new ConnectorResource(
                "event",
                "Event",
                [
                    new ConnectorOperation
                    {
                        Id = "send",
                        Label = "Send",
                        Description = "Sends an event of a website to Umami, from the server, with its data.",
                        Fields = [Website, new ConnectorField("name", "The event's name: signup", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("hostname", "The website's host: acme.co", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("url", "The page it happened on: /register", Place: ConnectorFieldPlace.None) { DefaultValue = "/" }, new ConnectorField("data", "Its data: {\"plan\": \"pro\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject payload = new() { ["website"] = call.Inputs.Require("website_id"), ["hostname"] = call.Inputs.Require("hostname"), ["url"] = call.Inputs.Text("url") ?? "/", ["name"] = call.Inputs.Require("name"), ["language"] = "en-US" };
                            if (call.Inputs.Json("data") is JsonObject data)
                                payload["data"] = data.DeepClone();
                            // Umami Cloud takes events on its gateway; an Umami of one's own at its /api/send.
                            bool cloud = string.IsNullOrWhiteSpace(call.Session.FieldOrNull("host")) || call.Session.FieldOrNull("host")!.Contains("api.umami.is", StringComparison.OrdinalIgnoreCase);
                            await call.Session.SendAsync(HttpMethod.Post, cloud ? "https://gateway.umami.is/api/send" : "send", null, new JsonObject { ["type"] = "event", ["payload"] = payload }, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(new JsonObject { ["sent"] = true, ["name"] = call.Inputs.Require("name") }, 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call) => Uri.EscapeDataString(call.Inputs.Require("website_id"));

    private static async Task<ConnectorOutcome> Stats(ConnectorCall call, string what, Dictionary<string, string>? more, CancellationToken ct)
    {
        (string from, string to) = AnalyticsDays.Of(call);
        DateTimeOffset start = DateTimeOffset.ParseExact(from, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
        DateTimeOffset end = DateTimeOffset.ParseExact(to, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal).AddDays(1).AddMilliseconds(-1);
        Dictionary<string, string> query = new(more ?? []) { ["startAt"] = start.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), ["endAt"] = end.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture) };
        JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, $"websites/{Id(call)}/{what}", query, null, retryAll: true, ct).ConfigureAwait(false);
        return new ConnectorOutcome(answer?.DeepClone(), answer is JsonArray rows ? rows.Count : 1);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]?["message"]) ?? ConnectorJson.Text(reply.Json?["error"]);
        return reply.Status switch
        {
            401 => "Umami refused the API key. Make one in Umami: Settings, API keys.",
            403 => $"Umami does not allow this to this key{(said is null ? "" : $": {said}")}.",
            404 => "Umami cannot find this website. Check its ID.",
            429 => "Umami Cloud takes 50 calls each 15 seconds. Try again in a moment.",
            _ => said is null ? ConnectorJson.StatusMessage("Umami", reply) : $"Umami: {said}",
        };
    }
}

/// <summary>PostHog's API, shared by its step and its agent tool.</summary>
public sealed class PostHogService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(PostHogOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Plausible's API, shared by its step and its agent tool.</summary>
public sealed class PlausibleService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(PlausibleOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Umami's API, shared by its step and its agent tool.</summary>
public sealed class UmamiService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(UmamiOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Mixpanel's API, shared by its step and its agent tool.</summary>
public sealed class MixpanelService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(MixpanelOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Amplitude's API, shared by its step and its agent tool.</summary>
public sealed class AmplitudeService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(AmplitudeOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
