using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Calendly's API v2 (read 2026-11-12), with a personal access token: event types, meetings booked and their invitees, a one-time
/// booking link, and a meeting booked or canceled as a trigger. Everything is the token's person's own; on every plan, the free one too.
/// </summary>
public static class CalendlyOperations
{
    public const string TemplateId = "calendly";

    private static readonly ConnectorPagination Pages = new("collection", "pagination.next_page_token", "page_token", "count", 100);

    private static readonly ConnectorField EventId = new("event_id", "The meeting: its ID, or its address (https://api.calendly.com/scheduled_events/…)", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "calendly",
        DisplayName = "Calendly",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.calendly.com",
        ConnectionTest = new ConnectorSessionTest("users/me", answer => $"Connected to Calendly as {ConnectorJson.Text(answer?["resource"]?["name"]) ?? "this account"}."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource(
                "event_type",
                "Event type",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists your event types (30-minute call, demo…): their name, length, booking page and address (uri), which Create a booking link takes.",
                        Fields = [new ConnectorField("active", "Only the active ones", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["user"] = await MeAsync(call.Session, ct).ConfigureAwait(false) };
                            if (call.Inputs.Flag("active") == true)
                                query["active"] = "true";
                            return await PageAsync(call, "event_types", query, ct).ConfigureAwait(false);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "event",
                "Meeting",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists your meetings, the soonest first: their name, start, end, place and status.",
                        Fields =
                        [
                            new ConnectorField("status", "Which ones", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("active", "Planned"), ("canceled", "Canceled")] },
                            new ConnectorField("min_start_time", "Only those starting from this moment: ISO 8601 in UTC, 2026-11-12T00:00:00Z", Place: ConnectorFieldPlace.None),
                            new ConnectorField("max_start_time", "Only those starting before this moment: ISO 8601 in UTC", Place: ConnectorFieldPlace.None),
                            new ConnectorField("invitee_email", "Only those with this invitee's email address", Place: ConnectorFieldPlace.None),
                        ],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["user"] = await MeAsync(call.Session, ct).ConfigureAwait(false), ["sort"] = "start_time:asc" };
                            foreach (string name in new[] { "status", "min_start_time", "max_start_time", "invitee_email" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    query[name] = value;
                            }

                            return await PageAsync(call, "scheduled_events", query, ct).ConfigureAwait(false);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a meeting: its name, start, end, place, status and hosts.", Fields = [EventId], ReadOnly = true, Run = (call, ct) => SendAsync(call, HttpMethod.Get, $"scheduled_events/{Uuid(call.Inputs.Require("event_id"))}", null, ct) },
                    new ConnectorOperation
                    {
                        Id = "invitees",
                        Label = "List its invitees",
                        Description = "Lists the people who booked a meeting: their name, email, answers to the booking questions, and their links to cancel or move it.",
                        Fields = [EventId],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) => PageAsync(call, $"scheduled_events/{Uuid(call.Inputs.Require("event_id"))}/invitees", [], ct),
                    },
                    new ConnectorOperation
                    {
                        Id = "cancel",
                        Label = "Cancel",
                        Description = "Cancels a meeting for everyone in it; Calendly tells the invitees, with the reason given.",
                        Fields = [EventId, new ConnectorField("reason", "Why, as the invitees will read it", ConnectorFieldKind.LongText, ConnectorFieldPlace.None)],
                        Run = (call, ct) => SendAsync(call, HttpMethod.Post, $"scheduled_events/{Uuid(call.Inputs.Require("event_id"))}/cancellation", new JsonObject { ["reason"] = call.Inputs.Text("reason") }, ct),
                    },
                ]
            ),
            new ConnectorResource(
                "scheduling_link",
                "Booking link",
                [
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Makes a booking link for one meeting of an event type, to send to one person: it works once, and ends unused after 90 days. Its address is in booking_url.",
                        Fields = [new ConnectorField("event_type", "The event type: its address (uri), from List event types", Place: ConnectorFieldPlace.None) { Required = true, Placeholder = "https://api.calendly.com/event_types/…" }],
                        Run = (call, ct) =>
                        {
                            string type = call.Inputs.Require("event_type");
                            string uri = type.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ? type : $"https://api.calendly.com/event_types/{type}";
                            return SendAsync(call, HttpMethod.Post, "scheduling_links", new JsonObject { ["max_event_count"] = 1, ["owner"] = uri, ["owner_type"] = "EventType" }, ct);
                        },
                    },
                ]
            ),
        ],
    };

    /// <summary>The token's person, by their address: what Calendly's lists and webhooks are asked for.</summary>
    internal static async Task<(string User, string Organization)> AccountAsync(ConnectorSession session, CancellationToken ct)
    {
        JsonNode? me = await session.SendAsync(HttpMethod.Get, "users/me", null, null, retryAll: true, ct).ConfigureAwait(false);
        return (ConnectorJson.Text(me?["resource"]?["uri"]) ?? throw new ConnectorException("Calendly did not say who this token is."), ConnectorJson.Text(me?["resource"]?["current_organization"]) ?? string.Empty);
    }

    private static async Task<string> MeAsync(ConnectorSession session, CancellationToken ct) => (await AccountAsync(session, ct).ConfigureAwait(false)).User;

    /// <summary>The last part of a Calendly address, or the ID as given.</summary>
    internal static string Uuid(string given) => Uri.EscapeDataString(given.Trim().TrimEnd('/').Split('/')[^1]);

    private static async Task<ConnectorOutcome> SendAsync(ConnectorCall call, HttpMethod method, string path, JsonObject? body, CancellationToken ct) =>
        new((await call.Session.SendAsync(method, path, null, body, retryAll: method == HttpMethod.Get, ct).ConfigureAwait(false))?["resource"]?.DeepClone(), 1);

    private static Task<ConnectorOutcome> PageAsync(ConnectorCall call, string path, Dictionary<string, string> query, CancellationToken ct) =>
        call.Session.PaginateAsync(HttpMethod.Get, path, query, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        string? why = ConnectorJson.Text(reply.Json?["details"]?[0]?["message"]);
        return reply.Status switch
        {
            401 => "Calendly refused the token. Make a new one in Calendly: Integrations, API and webhooks, Personal access tokens.",
            403 => $"Calendly does not allow this to this token{(said is null ? "" : $": {said}")}.",
            404 => "Calendly cannot find this meeting or event type. Check its ID, and that it is the token's person's.",
            _ => said is null ? ConnectorJson.StatusMessage("Calendly", reply) : why is null ? $"Calendly: {said}" : $"Calendly: {said} ({why})",
        };
    }
}

/// <summary>
/// Cal.com's API v2 (read 2026-11-12), with an API key: event types, free slots, bookings made, moved and canceled, and a booking as a
/// trigger. Cal.com asks each endpoint's own version in cal-api-version.
/// </summary>
public static class CalComOperations
{
    public const string TemplateId = "calcom";
    internal const string EventTypes = "event_types";

    private static readonly ConnectorPagination BookingPages = new("data", "pagination.nextCursor", "cursor", "limit", 100);
    private static readonly ConnectorField BookingUid = new("booking_uid", "The booking: its uid", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField EventType = new("event_type_id", "The event type: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true, List = EventTypes };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "calcom",
        DisplayName = "Cal.com",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.cal.com/v2",
        HeadersFor = Version,
        ConnectionTest = new ConnectorSessionTest("me", answer => $"Connected to Cal.com as {ConnectorJson.Text(answer?["data"]?["username"]) ?? ConnectorJson.Text(answer?["data"]?["email"]) ?? "this account"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = EventTypes, Path = "event-types", Pagination = new ConnectorPagination("data", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["title"]) },
        ],
        Resources =
        [
            new ConnectorResource("event_type", "Event type", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists your event types: their ID, title, length and slug.", Path = "event-types", ResultPath = "data" }]),
            new ConnectorResource(
                "slot",
                "Free slot",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the free times of an event type between two dates, by day: what can be booked.",
                        Path = "slots",
                        Fields =
                        [
                            EventType with { Place = ConnectorFieldPlace.Query, Name = "eventTypeId" },
                            new ConnectorField("start", "From this day or moment: 2026-11-16, or ISO 8601 in UTC", Place: ConnectorFieldPlace.Query) { Required = true },
                            new ConnectorField("end", "Until this day or moment", Place: ConnectorFieldPlace.Query) { Required = true },
                            new ConnectorField("timeZone", "The time zone the times are given in: Europe/Brussels. UTC when empty", Place: ConnectorFieldPlace.Query),
                        ],
                        ResultPath = "data",
                    },
                ]
            ),
            new ConnectorResource(
                "booking",
                "Booking",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the bookings, the soonest first: their uid, title, start, end, attendees and status.",
                        Path = "bookings",
                        Fields =
                        [
                            new ConnectorField("status", "Which ones", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Choices = [("upcoming", "Upcoming"), ("past", "Past"), ("cancelled", "Canceled"), ("unconfirmed", "To confirm"), ("recurring", "Recurring")] },
                            new ConnectorField("attendeeEmail", "Only those with this attendee's email address", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("afterStart", "Only those starting after this moment: ISO 8601", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("beforeEnd", "Only those ending before this moment: ISO 8601", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("sortStart", "Order", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { DefaultValue = "asc", Choices = [("asc", "Soonest first"), ("desc", "Latest first")] },
                        ],
                        Pagination = BookingPages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a booking: its title, start, end, attendees, place and status.", Path = "bookings/{booking_uid}", Fields = [BookingUid], ResultPath = "data" },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Books a time of an event type for someone. Cal.com sends them the invitation. Take a free time from List free slots.",
                        Fields =
                        [
                            EventType,
                            new ConnectorField("start", "When it starts: ISO 8601 in UTC, 2026-11-16T09:00:00Z", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("name", "The attendee's name", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("email", "The attendee's email address", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("time_zone", "The attendee's time zone: Europe/Brussels", Place: ConnectorFieldPlace.None) { Required = true, DefaultValue = "UTC" },
                            new ConnectorField("length_in_minutes", "Its length, for an event type that offers several", ConnectorFieldKind.Number, ConnectorFieldPlace.None),
                            new ConnectorField("guests", "Other people invited: their email addresses, separated by commas", Place: ConnectorFieldPlace.None),
                            new ConnectorField("booking_fields", "Answers to the event type's booking questions, by their slug: {\"notes\": \"About the offer\"}", ConnectorFieldKind.Json, ConnectorFieldPlace.None),
                        ],
                        Run = (call, ct) =>
                        {
                            JsonObject booking = new()
                            {
                                ["start"] = call.Inputs.Require("start"),
                                ["eventTypeId"] = call.Inputs.Number("event_type_id") ?? throw new ConnectorException("Create needs event_type_id, a number."),
                                ["attendee"] = new JsonObject { ["name"] = call.Inputs.Require("name"), ["email"] = call.Inputs.Require("email"), ["timeZone"] = call.Inputs.Text("time_zone") ?? "UTC" },
                            };
                            if (call.Inputs.Number("length_in_minutes") is { } length)
                                booking["lengthInMinutes"] = length;
                            if (call.Inputs.Text("guests") is { } guests)
                                booking["guests"] = EmailConnectors.List(guests);
                            if (call.Inputs.Json("booking_fields") is JsonObject answers)
                                booking["bookingFieldsResponses"] = answers;
                            return SendAsync(call, HttpMethod.Post, "bookings", booking, ct);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "reschedule",
                        Label = "Move",
                        Description = "Moves a booking to another time. Cal.com makes it a new booking, with a new uid, and tells the attendees.",
                        Method = HttpMethod.Post,
                        Path = "bookings/{booking_uid}/reschedule",
                        Fields = [BookingUid, new ConnectorField("start", "The new start: ISO 8601 in UTC", Place: ConnectorFieldPlace.Body) { Required = true }, new ConnectorField("reschedulingReason", "Why, as the attendees will read it", ConnectorFieldKind.LongText)],
                        ResultPath = "data",
                    },
                    new ConnectorOperation
                    {
                        Id = "cancel",
                        Label = "Cancel",
                        Description = "Cancels a booking; Cal.com tells the attendees, with the reason given.",
                        Method = HttpMethod.Post,
                        Path = "bookings/{booking_uid}/cancel",
                        Fields = [BookingUid, new ConnectorField("cancellationReason", "Why, as the attendees will read it", ConnectorFieldKind.LongText)],
                        ResultPath = "data",
                    },
                ]
            ),
        ],
    };

    // Each endpoint answers in the version it was read in.
    private static IReadOnlyDictionary<string, string> Version(HttpMethod method, string path)
    {
        string version = path.TrimStart('/') switch
        {
            var p when p.StartsWith("slots", StringComparison.Ordinal) => "2024-09-04",
            var p when p.StartsWith("event-types", StringComparison.Ordinal) => "2026-06-12",
            var p when p.StartsWith("bookings", StringComparison.Ordinal) => method == HttpMethod.Get && !p.Contains('/', StringComparison.Ordinal) ? "2026-05-01" : "2026-02-25",
            _ => string.Empty,
        };
        return version.Length == 0 ? new Dictionary<string, string>() : new Dictionary<string, string> { ["cal-api-version"] = version };
    }

    private static async Task<ConnectorOutcome> SendAsync(ConnectorCall call, HttpMethod method, string path, JsonObject? body, CancellationToken ct) =>
        new((await call.Session.SendAsync(method, path, null, body, retryAll: method == HttpMethod.Get, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1);

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["error"]?["message"]) ?? ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "Cal.com refused the API key. Make a new one in Cal.com: Settings, Developer, API keys.",
            404 => "Cal.com cannot find this booking or event type. Check its uid or ID.",
            _ => said is null ? ConnectorJson.StatusMessage("Cal.com", reply) : $"Cal.com: {said}",
        };
    }
}

/// <summary>Calendly's API, shared by its step and its agent tool.</summary>
public sealed class CalendlyService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(CalendlyOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Cal.com's API, shared by its step and its agent tool.</summary>
public sealed class CalComService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(CalComOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
