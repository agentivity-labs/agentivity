using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Acuity Scheduling's API v1 (read 2026-12-02), with the account's user ID and API key (HTTP Basic, a Premium plan): appointment
/// types, calendars (staff), free days and times, appointments (listed, read, booked, rescheduled, canceled) and clients. Ten calls a
/// second. Its triggers are webhooks made by API, signed with the API key.
/// </summary>
public static class AcuityOperations
{
    public const string TemplateId = "acuity";

    private static readonly ConnectorField AppointmentId = new("appointment_id", "The appointment: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField AppointmentType = new("appointment_type_id", "The appointment type", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true, List = "types" };
    private static readonly ConnectorField Calendar = new("calendar_id", "The calendar (staff): any free one when empty", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { List = "calendars" };
    private static readonly ConnectorField NoEmail = new("no_email", "Do not email the client about it", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "acuity",
        DisplayName = "Acuity Scheduling",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://acuityscheduling.com/api/v1",
        Auth = ConnectorAuth.Basic("user_id"),
        ConnectionTest = new ConnectorSessionTest("me", answer => $"Connected to Acuity Scheduling: {ConnectorJson.Text(answer?["name"]) ?? ConnectorJson.Text(answer?["email"]) ?? "this account"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = "types", Path = "appointment-types", Pagination = new ConnectorPagination(string.Empty, string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
            new ConnectorList { Id = "calendars", Path = "calendars", Pagination = new ConnectorPagination(string.Empty, string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
        ],
        Resources =
        [
            new ConnectorResource("appointment_type", "Appointment type", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the appointment types (services): their ID, name, duration, price and calendars.", Path = "appointment-types" }]),
            new ConnectorResource("calendar", "Calendar", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the calendars (staff): their ID, name, email and time zone.", Path = "calendars" }]),
            new ConnectorResource(
                "availability",
                "Availability",
                [
                    new ConnectorOperation
                    {
                        Id = "times",
                        Label = "Free times",
                        Description = "Lists the free times of an appointment type on a day, or the free days of a month when no day is given.",
                        Fields = [AppointmentType, Calendar, new ConnectorField("date", "The day: 2026-12-10", Place: ConnectorFieldPlace.None), new ConnectorField("month", "Or the month: 2026-12", Place: ConnectorFieldPlace.None), new ConnectorField("timezone", "In this time zone: Europe/Paris", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["appointmentTypeID"] = Number(call, "appointment_type_id") };
                            if (call.Inputs.Number("calendar_id") is { } calendar)
                                query["calendarID"] = calendar.ToString(CultureInfo.InvariantCulture);
                            if (call.Inputs.Text("timezone") is { } zone)
                                query["timezone"] = zone;
                            string path;
                            if (call.Inputs.Text("date") is { } date)
                            {
                                query["date"] = date;
                                path = "availability/times";
                            }
                            else
                            {
                                query["month"] = call.Inputs.Text("month") ?? DateTime.UtcNow.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                                path = "availability/dates";
                            }

                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, path, query, null, retryAll: true, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?.DeepClone(), answer is JsonArray all ? all.Count : 0);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "appointment",
                "Appointment",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the appointments between two days (the coming ones when empty), or a client's: their ID, time, type, calendar, client and forms.",
                        Fields = [new ConnectorField("min_date", "From: 2026-12-01", Place: ConnectorFieldPlace.None), new ConnectorField("max_date", "To: 2026-12-31", Place: ConnectorFieldPlace.None), new ConnectorField("email", "Only this client's: their email address", Place: ConnectorFieldPlace.None), Calendar, new ConnectorField("canceled", "The canceled ones instead", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["max"] = Math.Min(1000, Math.Max(call.Inputs.All ? 1000 : call.Inputs.Limit, 1)).ToString(CultureInfo.InvariantCulture), ["direction"] = "ASC" };
                            query["minDate"] = call.Inputs.Text("min_date") ?? DateTime.UtcNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                            foreach ((string field, string parameter) in new[] { ("max_date", "maxDate"), ("email", "email") })
                            {
                                if (call.Inputs.Text(field) is { } value)
                                    query[parameter] = value;
                            }

                            if (call.Inputs.Number("calendar_id") is { } calendar)
                                query["calendarID"] = calendar.ToString(CultureInfo.InvariantCulture);
                            if (call.Inputs.Flag("canceled") == true)
                                query["canceled"] = "true";
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, "appointments", query, null, retryAll: true, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?.DeepClone(), answer is JsonArray all ? all.Count : 0);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an appointment: its time, type, calendar, client, price, forms and notes.", Fields = [AppointmentId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"appointments/{Number(call, "appointment_id")}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Book",
                        Description = "Books an appointment for a client at a free time, as the client would (Acuity checks the time is free).",
                        Fields =
                        [
                            AppointmentType,
                            new ConnectorField("datetime", "When: 2026-12-10T14:00:00+01:00", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("first_name", "The client's first name", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("last_name", "The client's last name", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("email", "The client's email address", Place: ConnectorFieldPlace.None) { Required = true },
                            new ConnectorField("phone", "The client's phone", Place: ConnectorFieldPlace.None),
                            Calendar,
                            new ConnectorField("timezone", "The client's time zone: Europe/Paris", Place: ConnectorFieldPlace.None),
                            NoEmail,
                        ],
                        Run = async (call, ct) =>
                        {
                            JsonObject appointment = new() { ["appointmentTypeID"] = call.Inputs.Number("appointment_type_id"), ["datetime"] = call.Inputs.Require("datetime"), ["firstName"] = call.Inputs.Require("first_name"), ["lastName"] = call.Inputs.Require("last_name"), ["email"] = call.Inputs.Require("email") };
                            if (call.Inputs.Number("calendar_id") is { } calendar)
                                appointment["calendarID"] = calendar;
                            foreach (string name in new[] { "phone", "timezone" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    appointment[name] = value;
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "appointments", Quiet(call), appointment, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "reschedule",
                        Label = "Reschedule",
                        Description = "Moves an appointment to another free time, on its calendar or another.",
                        Fields = [AppointmentId, new ConnectorField("datetime", "The new time: 2026-12-11T10:00:00+01:00", Place: ConnectorFieldPlace.None) { Required = true }, Calendar, NoEmail],
                        Run = async (call, ct) =>
                        {
                            JsonObject body = new() { ["datetime"] = call.Inputs.Require("datetime") };
                            if (call.Inputs.Number("calendar_id") is { } calendar)
                                body["calendarID"] = calendar;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Put, $"appointments/{Number(call, "appointment_id")}/reschedule", Quiet(call), body, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "cancel",
                        Label = "Cancel",
                        Description = "Cancels an appointment, with a note the client sees.",
                        Fields = [AppointmentId, new ConnectorField("note", "Why", Place: ConnectorFieldPlace.None), NoEmail],
                        Run = async (call, ct) =>
                        {
                            JsonObject body = [];
                            if (call.Inputs.Text("note") is { } note)
                                body["cancelNote"] = note;
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Put, $"appointments/{Number(call, "appointment_id")}/cancel", Quiet(call), body, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "client",
                "Client",
                [
                    new ConnectorOperation { Id = "list", Label = "Find", Description = "Finds clients by first name, last name or phone.", ReadOnly = true, Path = "clients", Fields = [new ConnectorField("search", "Their name or phone", Place: ConnectorFieldPlace.Query)] },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a client.",
                        Fields = [new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None), new ConnectorField("phone", "Their phone", Place: ConnectorFieldPlace.None), new ConnectorField("notes", "Notes on them", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject client = new() { ["firstName"] = call.Inputs.Require("first_name"), ["lastName"] = call.Inputs.Require("last_name") };
                            foreach (string name in new[] { "email", "phone", "notes" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    client[name] = value;
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "clients", null, client, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static string Number(ConnectorCall call, string field) => (call.Inputs.Number(field) ?? throw new ConnectorException($"Give the {field.Replace("_id", string.Empty, StringComparison.Ordinal).Replace('_', ' ')}'s ID: a number.")).ToString(CultureInfo.InvariantCulture);

    // Told to the client unless said.
    private static Dictionary<string, string> Quiet(ConnectorCall call)
    {
        Dictionary<string, string> query = [];
        if (call.Inputs.Flag("no_email") == true)
            query["noEmail"] = "true";
        return query;
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        string? code = ConnectorJson.Text(reply.Json?["error"]);
        return (reply.Status, code) switch
        {
            (401, _) => "Acuity refused the user ID and API key. Copy them again from Acuity: Integrations, API.",
            (403, _) => "Acuity's API needs its Premium plan.",
            (_, "not_available") => "Acuity says this time is not free. List the free times first.",
            (429, _) => "Acuity takes ten calls a second. Try again in a moment.",
            _ => said is null ? ConnectorJson.StatusMessage("Acuity", reply) : $"Acuity: {said}",
        };
    }
}

/// <summary>
/// SimplyBook.me's REST admin API (read 2026-12-02), on the company's server (simplybook.me, .it, .asia, .us), with an API user key:
/// SimplyBook gives a token for an hour. Services, providers (staff), free slots, bookings (listed, read, made for a client found or
/// added by email, moved, canceled) and clients. Its triggers are webhooks made by API, signed with the company's secret key.
/// </summary>
public static class SimplyBookOperations
{
    public const string TemplateId = "simplybook";
    public const string SecretField = "secret_key";

    private static readonly ConnectorField BookingId = new("booking_id", "The booking: its ID", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Service = new("service_id", "The service", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { Required = true, List = "services" };
    private static readonly ConnectorField Provider = new("provider_id", "The provider (staff)", ConnectorFieldKind.Number, ConnectorFieldPlace.None) { List = "providers" };
    private static readonly ConnectorPagination Pages = new("data", string.Empty, "page", "on_page", 100) { PageNumber = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "simplybook",
        DisplayName = "SimplyBook.me",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://user-api-v2.simplybook.me",
        Region = new ConnectorRegion("server", [("com", "https://user-api-v2.simplybook.me"), ("it", "https://user-api-v2.simplybook.it"), ("asia", "https://user-api-v2.simplybook.asia"), ("us", "https://user-api-v2.simplybook.us")]),
        TokenField = "access_token",
        TokenIssuer = new ConnectorTokenIssuer(["company", "login", "api_key"], IssueAsync),
        Auth = ConnectorAuth.InHeader("X-Token"),
        FieldHeaders = new Dictionary<string, string> { ["X-Company-Login"] = "company" },
        SessionFields = ["company", SecretField],
        ConnectionTest = new ConnectorSessionTest("admin/company/info", answer => $"Connected to SimplyBook.me: {ConnectorJson.Text(answer?["name"]) ?? ConnectorJson.Text(answer?["login"]) ?? "this company"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = "services", Path = "admin/services", Pagination = Pages, ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
            new ConnectorList { Id = "providers", Path = "admin/providers", Pagination = Pages, ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) },
        ],
        Resources =
        [
            new ConnectorResource("service", "Service", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the services: their ID, name, duration, price and providers.", Path = "admin/services", Pagination = Pages }]),
            new ConnectorResource("provider", "Provider", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the providers (staff, rooms): their ID, name, email and services.", Path = "admin/providers", Pagination = Pages }]),
            new ConnectorResource(
                "availability",
                "Availability",
                [
                    new ConnectorOperation
                    {
                        Id = "slots",
                        Label = "Free slots",
                        Description = "Lists a service's free slots between two days (45 at most), by day, for a provider or any.",
                        Fields = [Service, Provider, new ConnectorField("date_from", "From: 2026-12-10", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("date_to", "To: 2026-12-12 (the same day when empty)", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["service_id"] = Id(call, "service_id"), ["date_from"] = call.Inputs.Require("date_from"), ["date_to"] = call.Inputs.Text("date_to") ?? call.Inputs.Require("date_from"), ["with_available_slots"] = "1" };
                            if (call.Inputs.Number("provider_id") is { } provider)
                                query["provider_id"] = provider.ToString(CultureInfo.InvariantCulture);
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, "admin/timeline/slots", query, null, retryAll: true, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?.DeepClone(), answer is JsonArray days ? days.Count : 0);
                        },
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
                        Description = "Lists the bookings between two days, the coming ones, or those with words (a client's name or email): their ID, code, status, times, service, provider and client.",
                        Fields = [new ConnectorField("date_from", "From: 2026-12-01", Place: ConnectorFieldPlace.None), new ConnectorField("date_to", "To: 2026-12-31", Place: ConnectorFieldPlace.None), new ConnectorField("search", "Only those with these words: a client's name or email", Place: ConnectorFieldPlace.None), new ConnectorField("status", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("confirmed", "Confirmed"), ("pending", "Pending"), ("canceled", "Canceled")] }],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = [];
                            foreach (string name in new[] { "date_from", "date_to", "search", "status" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    query[$"filter[{name}]"] = value;
                            }

                            if (call.Inputs.Text("date_from") is null && call.Inputs.Text("date_to") is null)
                                query["filter[upcoming_only]"] = "1";
                            return call.Session.PaginateAsync(HttpMethod.Get, "admin/bookings", query, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a booking: its status, times, service, provider, client and fields.", Fields = [BookingId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"admin/bookings/{Id(call, "booking_id")}", null, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Book",
                        Description = "Books a service with a provider at a time of the company's time zone, for a client found by email (or added). The booking is confirmed at once.",
                        Fields = [Service, Provider with { Required = true }, new ConnectorField("start", "When, in the company's time zone: 2026-12-10 14:00", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("client_email", "The client's email address", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("client_name", "The client's name, when they are new", Place: ConnectorFieldPlace.None), new ConnectorField("client_phone", "The client's phone, when they are new", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            long client = await ClientAsync(call, ct).ConfigureAwait(false);
                            JsonObject booking = new() { ["service_id"] = call.Inputs.Number("service_id"), ["provider_id"] = call.Inputs.Number("provider_id"), ["client_id"] = client, ["start_datetime"] = Moment(call.Inputs.Require("start")), ["count"] = 1 };
                            JsonNode? made = await call.Session.SendAsync(HttpMethod.Post, "admin/bookings", null, booking, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome((made?["bookings"] as JsonArray)?.FirstOrDefault()?.DeepClone() ?? made?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "reschedule",
                        Label = "Reschedule",
                        Description = "Moves a booking to another time, with its provider or another.",
                        Fields = [BookingId, new ConnectorField("start", "The new time, in the company's time zone: 2026-12-11 10:00", Place: ConnectorFieldPlace.None) { Required = true }, Provider],
                        Run = async (call, ct) =>
                        {
                            JsonNode? current = await call.Session.SendAsync(HttpMethod.Get, $"admin/bookings/{Id(call, "booking_id")}", null, null, retryAll: true, ct).ConfigureAwait(false);
                            JsonObject booking = new()
                            {
                                ["service_id"] = current?["service_id"]?.DeepClone() ?? current?["service"]?["id"]?.DeepClone(),
                                ["provider_id"] = call.Inputs.Number("provider_id") is { } provider ? provider : current?["provider_id"]?.DeepClone() ?? current?["provider"]?["id"]?.DeepClone(),
                                ["client_id"] = current?["client_id"]?.DeepClone() ?? current?["client"]?["id"]?.DeepClone(),
                                ["start_datetime"] = Moment(call.Inputs.Require("start")),
                                ["count"] = 1,
                            };
                            JsonNode? moved = await call.Session.SendAsync(HttpMethod.Put, $"admin/bookings/{Id(call, "booking_id")}", null, booking, retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome((moved?["bookings"] as JsonArray)?.FirstOrDefault()?.DeepClone() ?? moved?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation { Id = "cancel", Label = "Cancel", Description = "Cancels a booking.", Fields = [BookingId], Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Delete, $"admin/bookings/{Id(call, "booking_id")}", null, null, retryAll: false, ct).ConfigureAwait(false))?.DeepClone() ?? new JsonObject { ["canceled"] = true }, 1) },
                ]
            ),
            new ConnectorResource(
                "client",
                "Client",
                [
                    new ConnectorOperation { Id = "list", Label = "Find", Description = "Finds clients by name, email or phone: their ID, name, email and phone.", ReadOnly = true, Path = "admin/clients", Fields = [new ConnectorField("search", "Their name, email or phone", Place: ConnectorFieldPlace.Query) { Target = "filter[search]" }], Pagination = Pages },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a client.",
                        Fields = [new ConnectorField("name", "Their name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None), new ConnectorField("phone", "Their phone", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject client = new() { ["name"] = call.Inputs.Require("name") };
                            foreach (string name in new[] { "email", "phone" })
                            {
                                if (call.Inputs.Text(name) is { } value)
                                    client[name] = value;
                            }

                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "admin/clients", null, client, retryAll: false, ct).ConfigureAwait(false))?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call, string field) => (call.Inputs.Number(field) ?? throw new ConnectorException($"Give the {field.Replace("_id", string.Empty, StringComparison.Ordinal)}'s ID: a number.")).ToString(CultureInfo.InvariantCulture);

    // SimplyBook takes a time of the company's own time zone, without an offset.
    internal static string Moment(string given) =>
        DateTime.TryParse(given, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime at) ? at.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) : throw new ConnectorException($"'{given}' is not a time: write 2026-12-10 14:00.");

    // A booking is made for a client of the company: found by email, or added.
    private static async Task<long> ClientAsync(ConnectorCall call, CancellationToken ct)
    {
        string email = call.Inputs.Require("client_email");
        JsonNode? found = await call.Session.SendAsync(HttpMethod.Get, "admin/clients", new Dictionary<string, string> { ["filter[search]"] = email, ["on_page"] = "100" }, null, retryAll: true, ct).ConfigureAwait(false);
        JsonNode? client = (found?["data"] as JsonArray)?.FirstOrDefault(c => string.Equals(ConnectorJson.Text(c?["email"]), email, StringComparison.OrdinalIgnoreCase));
        if (client is null)
        {
            JsonObject made = new() { ["name"] = call.Inputs.Text("client_name") ?? email, ["email"] = email };
            if (call.Inputs.Text("client_phone") is { } phone)
                made["phone"] = phone;
            client = await call.Session.SendAsync(HttpMethod.Post, "admin/clients", null, made, retryAll: false, ct).ConfigureAwait(false);
        }

        return client?["id"] is JsonValue id && (id.TryGetValue(out long number) || long.TryParse(ConnectorJson.Text(id), out number)) ? number : throw new ConnectorException("SimplyBook.me gave the client without its ID.");
    }

    private static async Task<ConnectorIssuedToken> IssueAsync(ConnectorTokenRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue("company", out string? company) || !request.Fields.TryGetValue("login", out string? login) || !request.Fields.TryGetValue("api_key", out string? key))
            throw new ConnectorException("The SimplyBook.me connection needs the company's login, the user's login and an API user key.");
        using StringContent body = new(new JsonObject { ["company"] = company, ["login"] = login, ["password"] = key }.ToJsonString(), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await request.Http.PostAsync($"{request.BaseUrl.TrimEnd('/')}/admin/auth", body, ct).ConfigureAwait(false);
        JsonNode? answer = ConnectorJson.TryParse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!response.IsSuccessStatusCode || ConnectorJson.Text(answer?["token"]) is not { } token)
            throw new ConnectorException("SimplyBook.me did not give a token. Check the company's login, the user's login and the API user key (Custom Features, API, API User Keys), and the server.", (int)response.StatusCode);
        // A token lasts an hour, unsaid: it is asked again before.
        return new ConnectorIssuedToken(token, DateTimeOffset.UtcNow.AddMinutes(50));
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]) is { Length: > 0 } message ? message
            : reply.Json?["data"] is JsonObject fields && fields.Count > 0 ? string.Join("; ", fields.Select(f => $"{f.Key}: {(f.Value is JsonArray list ? string.Join(", ", list.Select(ConnectorJson.Text)) : ConnectorJson.Text(f.Value))}"))
            : null;
        return reply.Status switch
        {
            401 or 403 => "SimplyBook.me refused the token. Check the API user key and that the API custom feature is on.",
            404 => "SimplyBook.me cannot find this booking, service or client. Check its ID.",
            429 => "SimplyBook.me's calls for today or this second are spent. Try again later.",
            _ => said is null ? ConnectorJson.StatusMessage("SimplyBook.me", reply) : $"SimplyBook.me: {said}",
        };
    }
}

/// <summary>
/// Setmore's API v2 (read 2026-12-02), with the refresh token Setmore emails on request (a Pro plan): it gives an access token for a
/// week. Services, staff, free slots, bookings (by staff or customer, read, booked, moved, canceled) and customers. Setmore has no
/// webhooks: no trigger.
/// </summary>
public static class SetmoreOperations
{
    public const string TemplateId = "setmore";

    private static readonly ConnectorField BookingId = new("booking_id", "The booking: its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Staff = new("staff_id", "The staff member", Place: ConnectorFieldPlace.None) { Required = true, List = "staff" };
    private static readonly ConnectorField Service = new("service_id", "The service", Place: ConnectorFieldPlace.None) { Required = true, List = "services" };
    private static readonly ConnectorPagination Pages = new("data", "cursor", "cursor", "limit", 100);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "setmore",
        DisplayName = "Setmore",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://developer.setmore.com/api/v2",
        TokenField = "access_token",
        TokenIssuer = new ConnectorTokenIssuer(["refresh_token"], IssueAsync),
        SessionFields = ["account_id"],
        ConnectionTest = new ConnectorSessionTest("services", answer => $"Connected to Setmore: {(answer?["data"] as JsonArray)?.Count ?? 0} service(s)."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = "services", Path = "services", Pagination = new ConnectorPagination("data", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["title"]) },
            new ConnectorList { Id = "staff", Path = "staff", Pagination = new ConnectorPagination("data", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => string.Join(' ', new[] { ConnectorJson.Text(item["first_name"]), ConnectorJson.Text(item["last_name"]) }.Where(n => !string.IsNullOrWhiteSpace(n))) },
        ],
        Resources =
        [
            new ConnectorResource("service", "Service", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the services: their ID, title, duration, cost and staff.", Path = "services", ResultPath = "data" }]),
            new ConnectorResource("staff", "Staff", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the staff: their ID, name, email and phone.", Path = "staff", ResultPath = "data" }]),
            new ConnectorResource(
                "availability",
                "Availability",
                [
                    new ConnectorOperation
                    {
                        Id = "slots",
                        Label = "Free slots",
                        Description = "Lists a staff member's free slots for a service between two days (seven at most), by day.",
                        Fields = [Staff, Service, new ConnectorField("from", "From: 2026-12-10T08:00:00+01:00", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("to", "To: 2026-12-12T20:00:00+01:00", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("timezone", "The time zone: Europe/Paris", Place: ConnectorFieldPlace.None) { Required = true }],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            int duration = await DurationAsync(call, ct).ConfigureAwait(false);
                            Dictionary<string, string> query = new() { ["account_id"] = await AccountAsync(call.Session, ct).ConfigureAwait(false), ["provider_id"] = call.Inputs.Require("staff_id"), ["duration"] = duration.ToString(CultureInfo.InvariantCulture), ["start_at"] = call.Inputs.Require("from"), ["end_at"] = call.Inputs.Require("to"), ["timezone"] = call.Inputs.Require("timezone"), ["slot_limit"] = "100" };
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, "slots", query, null, retryAll: true, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(answer?["data"]?["days"]?.DeepClone(), 1);
                        },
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
                        Description = "Lists a staff member's bookings (or a customer's) between two days: their ID, service, times, status and customers.",
                        Fields = [Staff with { Required = false, Description = "The staff member (or a customer below)" }, new ConnectorField("customer_id", "Or the customer", Place: ConnectorFieldPlace.None), new ConnectorField("from", "From: 2026-12-01T00:00:00+01:00", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("to", "To: 2026-12-31T23:59:59+01:00", Place: ConnectorFieldPlace.None) { Required = true }],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            string path = call.Inputs.Text("staff_id") is { } staff ? $"bookings/staffs/{Uri.EscapeDataString(staff)}"
                                : call.Inputs.Text("customer_id") is { } customer ? $"bookings/customers/{Uri.EscapeDataString(customer)}"
                                : throw new ConnectorException("Give a staff member or a customer.");
                            return call.Session.PaginateAsync(HttpMethod.Get, path, new Dictionary<string, string> { ["start_at"] = call.Inputs.Require("from"), ["end_at"] = call.Inputs.Require("to") }, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a booking: its service, staff, customers, times, status and notes.", Fields = [BookingId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"bookings/{Uri.EscapeDataString(call.Inputs.Require("booking_id"))}", null, null, retryAll: true, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Book",
                        Description = "Books a service with a staff member for a customer, at a time with its offset; it ends after the service's duration.",
                        Fields = [Staff, Service, new ConnectorField("customer_id", "The customer: their ID (Customer, List or Create)", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("start", "When: 2026-12-10T14:00:00+01:00", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("notes", "Notes, 1500 characters at most", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject booking = await BookingAsync(call, call.Inputs.Require("customer_id"), ct).ConfigureAwait(false);
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "bookings", null, booking, retryAll: false, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "reschedule",
                        Label = "Reschedule",
                        Description = "Moves a booking to another time, keeping its service, staff, customer and length.",
                        Fields = [BookingId, new ConnectorField("start", "The new time: 2026-12-11T10:00:00+01:00", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            string id = Uri.EscapeDataString(call.Inputs.Require("booking_id"));
                            JsonObject booking = (await call.Session.SendAsync(HttpMethod.Get, $"bookings/{id}", null, null, retryAll: true, ct).ConfigureAwait(false))?["data"] as JsonObject ?? throw new ConnectorException("Setmore gave no such booking.");
                            DateTimeOffset start = Moment(call.Inputs.Require("start"));
                            TimeSpan length = DateTimeOffset.Parse(ConnectorJson.Text(booking["end_at"])!, CultureInfo.InvariantCulture) - DateTimeOffset.Parse(ConnectorJson.Text(booking["start_at"])!, CultureInfo.InvariantCulture);
                            JsonObject moved = booking.DeepClone().AsObject();
                            moved["start_at"] = start.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
                            moved["end_at"] = start.Add(length).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture);
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Put, $"bookings/{id}", null, moved, retryAll: false, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation { Id = "cancel", Label = "Cancel", Description = "Cancels a booking.", Fields = [BookingId], Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Delete, $"bookings/{Uri.EscapeDataString(call.Inputs.Require("booking_id"))}", null, null, retryAll: false, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1) },
                ]
            ),
            new ConnectorResource(
                "customer",
                "Customer",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the customers: their ID, name, emails and phones.", ReadOnly = true, Path = "customers", Pagination = Pages },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a customer.",
                        Fields = [new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None), new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None), new ConnectorField("phone", "Their phone", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            JsonObject customer = new() { ["first_name"] = call.Inputs.Require("first_name") };
                            if (call.Inputs.Text("last_name") is { } last)
                                customer["last_name"] = last;
                            if (call.Inputs.Text("email") is { } email)
                                customer["email_addresses"] = new JsonArray(new JsonObject { ["value"] = email, ["primary"] = true });
                            if (call.Inputs.Text("phone") is { } phone)
                                customer["phone_numbers"] = new JsonArray(new JsonObject { ["value"] = phone });
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Post, "customers", null, customer, retryAll: false, ct).ConfigureAwait(false))?["data"]?.DeepClone(), 1);
                        },
                    },
                ]
            ),
        ],
    };

    private static DateTimeOffset Moment(string given) =>
        given.Length > 19 && DateTimeOffset.TryParse(given, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset at) ? at : throw new ConnectorException($"'{given}' is not a time with its offset: write 2026-12-10T14:00:00+01:00.");

    private static async Task<int> DurationAsync(ConnectorCall call, CancellationToken ct)
    {
        JsonNode? service = await call.Session.SendAsync(HttpMethod.Get, $"services/{Uri.EscapeDataString(call.Inputs.Require("service_id"))}", null, null, retryAll: true, ct).ConfigureAwait(false);
        return service?["data"]?["duration"] is JsonValue minutes && minutes.TryGetValue(out int duration) && duration > 0 ? duration : throw new ConnectorException("Setmore gave the service without its duration.");
    }

    private static async Task<JsonObject> BookingAsync(ConnectorCall call, string customer, CancellationToken ct)
    {
        DateTimeOffset start = Moment(call.Inputs.Require("start"));
        int duration = await DurationAsync(call, ct).ConfigureAwait(false);
        JsonObject booking = new()
        {
            ["type"] = "APPOINTMENT",
            ["account_id"] = await AccountAsync(call.Session, ct).ConfigureAwait(false),
            ["provider_id"] = call.Inputs.Require("staff_id"),
            ["consumer_ids"] = new JsonArray(customer),
            ["service_id"] = call.Inputs.Require("service_id"),
            ["start_at"] = start.ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
            ["end_at"] = start.AddMinutes(duration).ToString("yyyy-MM-ddTHH:mm:sszzz", CultureInfo.InvariantCulture),
        };
        if (call.Inputs.Text("notes") is { } notes)
            booking["notes"] = notes.Length <= 1500 ? notes : notes[..1500];
        return booking;
    }

    // The account is the one the token belongs to, unless the connection names another.
    private static async Task<string> AccountAsync(ConnectorSession session, CancellationToken ct)
    {
        if (session.FieldOrNull("account_id") is { } account)
            return account;
        string refresh = session.FieldOrNull("refresh_token") ?? throw new ConnectorException("Give the Setmore account's ID on the connection.");
        JsonNode? answer = await session.SendAsync(HttpMethod.Get, "o/oauth2/token", new Dictionary<string, string> { ["refreshToken"] = refresh }, null, retryAll: true, ct).ConfigureAwait(false);
        return ConnectorJson.Text(answer?["data"]?["token"]?["user_id"]) ?? throw new ConnectorException("Setmore did not say which account the token belongs to: give its ID on the connection.");
    }

    private static async Task<ConnectorIssuedToken> IssueAsync(ConnectorTokenRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue("refresh_token", out string? refresh))
            throw new ConnectorException("The Setmore connection needs the refresh token Setmore gave.");
        using HttpResponseMessage response = await request.Http.GetAsync($"{request.BaseUrl.TrimEnd('/')}/o/oauth2/token?refreshToken={Uri.EscapeDataString(refresh)}", ct).ConfigureAwait(false);
        JsonNode? answer = ConnectorJson.TryParse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!response.IsSuccessStatusCode || ConnectorJson.Text(answer?["data"]?["token"]?["access_token"]) is not { } token)
            throw new ConnectorException("Setmore did not give a token for the refresh token. Check it (api@setmore.com gives it, for a Pro plan).", (int)response.StatusCode);
        int seconds = answer?["data"]?["token"]?["expires_in"] is JsonValue lasts && lasts.TryGetValue(out int s) ? s : 86_400;
        return new ConnectorIssuedToken(token, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        JsonNode? error = (reply.Json?["errors"] as JsonArray)?.FirstOrDefault();
        string? code = ConnectorJson.Text(error?["code"]);
        string? said = ConnectorJson.Text(error?["message"]);
        return code switch
        {
            "token_expired" or "missing_authorization" => "Setmore refused the token. Check the refresh token on the connection.",
            "resource_not_found" => "Setmore cannot find this booking, service or customer. Check its ID.",
            "action_forbidden" => $"Setmore does not allow this{(said is null ? "" : $": {said}")}.",
            _ => said is null ? ConnectorJson.StatusMessage("Setmore", reply) : $"Setmore: {said}",
        };
    }
}

/// <summary>
/// YouCanBookMe's API v1 (read 2026-12-02), with the account's ID and API key (HTTP Basic; a Team plan for the API): booking pages
/// (with their team members and appointment types), free slots and bookings made through a page's booking flow, bookings found, read,
/// moved and canceled. Its triggers are webhook actions written into a booking page, with a header of ours.
/// </summary>
public static class YouCanBookMeOperations
{
    public const string TemplateId = "youcanbookme";

    private static readonly ConnectorField Profile = new("profile_id", "The booking page", Place: ConnectorFieldPlace.None) { Required = true, List = "profiles" };
    private static readonly ConnectorField BookingId = new("booking_id", "The booking: its ID", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "youcanbookme",
        DisplayName = "YouCanBookMe",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.youcanbook.me/v1",
        Auth = ConnectorAuth.Basic("account_id"),
        SessionFields = ["account_id"],
        ConnectionTest = new ConnectorSessionTest("profiles", answer => $"Connected to YouCanBookMe: {(answer as JsonArray)?.Count ?? 0} booking page(s)."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = "profiles", Path = "profiles", Pagination = new ConnectorPagination(string.Empty, string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems), ValuePath = "id", Label = item => ConnectorJson.Text(item["title"]) ?? ConnectorJson.Text(item["subdomain"]) }],
        Resources =
        [
            new ConnectorResource(
                "profile",
                "Booking page",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the booking pages: their ID, title, address (subdomain) and whether online.", Path = "profiles" },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a booking page with its team members and appointment types.", ReadOnly = true, Fields = [Profile], Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, $"profiles/{Id(call, "profile_id")}", new Dictionary<string, string> { ["fields"] = "id,title,subdomain,status,teamMembers,teamMembers.items,appointmentTypes,appointmentTypes.items" }, null, retryAll: true, ct).ConfigureAwait(false))?.DeepClone(), 1) },
                ]
            ),
            new ConnectorResource(
                "booking",
                "Booking",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "Find",
                        Description = "Finds the bookings from a day (today when empty), of a booking page, with a status or with words (a booker's name or email): 500 at most.",
                        Fields = [new ConnectorField("from", "From: 2026-12-01", Place: ConnectorFieldPlace.None), new ConnectorField("to", "To: 2026-12-31", Place: ConnectorFieldPlace.None), Profile with { Required = false }, new ConnectorField("status", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("upcoming", "Upcoming"), ("tentative", "Tentative"), ("cancelled", "Cancelled"), ("finished", "Finished"), ("noShow", "No-show")] }, new ConnectorField("search", "Only those with these words (three letters at least)", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["from"] = Day(call.Inputs.Text("from")) ?? DateTime.UtcNow.Date.ToString("yyyy-MM-ddT00:00:00Z", CultureInfo.InvariantCulture), ["sortBy"] = "startsAt", ["pageSize"] = Math.Clamp(call.Inputs.All ? 500 : call.Inputs.Limit, 10, 500).ToString(CultureInfo.InvariantCulture) };
                            if (Day(call.Inputs.Text("to")) is { } to)
                                query["to"] = to;
                            if (call.Inputs.Text("profile_id") is { } page)
                                query["bookingPageIds"] = page;
                            if (call.Inputs.Text("status") is { } status)
                                query["statuses"] = status;
                            if (call.Inputs.Text("search") is { } words)
                                query["searchText"] = words;
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, $"accounts/{Account(call.Session)}/bookings/query", query, null, retryAll: true, ct).ConfigureAwait(false);
                            JsonArray found = answer as JsonArray ?? answer?["data"] as JsonArray ?? [];
                            return new ConnectorOutcome(found.DeepClone(), found.Count);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a booking: its times, page, team member, the booker's answers (name, email) and whether cancelled.", Fields = [BookingId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await Booking(call.Session, call.Inputs.Require("booking_id"), ct).ConfigureAwait(false))?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "slots",
                        Label = "Free slots",
                        Description = "Lists a booking page's free slots, in a time zone, as its booking flow offers them.",
                        Fields = [new ConnectorField("subdomain", "The booking page's address: acme for acme.youcanbook.me", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("timezone", "The time zone: Europe/Paris", Place: ConnectorFieldPlace.None) { Required = true }],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            string intent = await IntentAsync(call, ct).ConfigureAwait(false);
                            JsonArray slots = await SlotsAsync(call.Session, intent, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(slots, slots.Count);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Book",
                        Description = "Books a free slot of a booking page for a person, through the page's booking flow, as they would: they get its emails.",
                        Fields = [new ConnectorField("subdomain", "The booking page's address: acme for acme.youcanbook.me", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("timezone", "The time zone: Europe/Paris", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("start", "When: 2026-12-10T14:00:00+01:00", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("first_name", "Their first name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("last_name", "Their last name", Place: ConnectorFieldPlace.None), new ConnectorField("email", "Their email address", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            string intent = await IntentAsync(call, ct).ConfigureAwait(false);
                            long start = DateTimeOffset.TryParse(call.Inputs.Require("start"), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset at) ? at.ToUnixTimeMilliseconds() : throw new ConnectorException("Give the time as 2026-12-10T14:00:00+01:00.");
                            JsonArray form = [new JsonObject { ["id"] = "FNAME", ["value"] = call.Inputs.Require("first_name") }, new JsonObject { ["id"] = "EMAIL", ["value"] = call.Inputs.Require("email") }];
                            if (call.Inputs.Text("last_name") is { } last)
                                form.Add(new JsonObject { ["id"] = "LNAME", ["value"] = last });
                            await call.Session.SendAsync(HttpMethod.Patch, $"intents/{intent}/selections", null, new JsonObject { ["startsAt"] = start, ["timeZone"] = call.Inputs.Require("timezone"), ["units"] = 1, ["form"] = form }, retryAll: false, ct).ConfigureAwait(false);
                            JsonNode? confirmed = await call.Session.SendAsync(HttpMethod.Patch, $"intents/{intent}/confirm", null, [], retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(confirmed?.DeepClone() ?? new JsonObject { ["booked"] = true }, 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "reschedule",
                        Label = "Reschedule",
                        Description = "Moves a booking to another time, keeping its length.",
                        Fields = [BookingId, new ConnectorField("start", "The new time: 2026-12-11T10:00:00+01:00", Place: ConnectorFieldPlace.None) { Required = true }],
                        Run = async (call, ct) =>
                        {
                            JsonNode? booking = await Booking(call.Session, call.Inputs.Require("booking_id"), ct).ConfigureAwait(false);
                            DateTimeOffset start = DateTimeOffset.TryParse(call.Inputs.Require("start"), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset at) ? at : throw new ConnectorException("Give the time as 2026-12-11T10:00:00+01:00.");
                            TimeSpan length = DateTimeOffset.TryParse(ConnectorJson.Text(booking?["endsAt"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset ends) && DateTimeOffset.TryParse(ConnectorJson.Text(booking?["startsAt"]), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset starts) ? ends - starts : TimeSpan.FromMinutes(30);
                            JsonObject change = new() { ["startsAt"] = start.ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture), ["endsAt"] = start.Add(length).ToString("yyyy-MM-ddTHH:mm:ssK", CultureInfo.InvariantCulture) };
                            return new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Patch, $"bookings/{Id(call, "booking_id")}", null, change, retryAll: false, ct).ConfigureAwait(false))?.DeepClone() ?? change, 1);
                        },
                    },
                    new ConnectorOperation { Id = "cancel", Label = "Cancel", Description = "Cancels a booking.", Fields = [BookingId], Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Patch, $"bookings/{Id(call, "booking_id")}", null, new JsonObject { ["cancelled"] = true }, retryAll: false, ct).ConfigureAwait(false))?.DeepClone() ?? new JsonObject { ["cancelled"] = true }, 1) },
                ]
            ),
        ],
    };

    private static string Id(ConnectorCall call, string field) => Uri.EscapeDataString(call.Inputs.Require(field));

    internal static string Account(ConnectorSession session) => Uri.EscapeDataString(session.FieldOrNull("account_id") ?? throw new ConnectorException("Give the YouCanBookMe account's ID on the connection."));

    private static string? Day(string? given) => given is null ? null : DateTime.TryParse(given, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out DateTime at) ? at.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture) : throw new ConnectorException($"'{given}' is not a day: write 2026-12-01.");

    internal static Task<JsonNode?> Booking(ConnectorSession session, string id, CancellationToken ct) =>
        session.SendAsync(HttpMethod.Get, $"bookings/{Uri.EscapeDataString(id)}", new Dictionary<string, string> { ["fields"] = "id,title,profileId,startsAt,endsAt,timeZone,cancelled,tentative,ref,teamMember,teamMember.name,teamMember.email,answers,answers.code,answers.string" }, null, retryAll: true, ct);

    // A booking page's booking flow: an intent is opened for the page, in a time zone.
    private static async Task<string> IntentAsync(ConnectorCall call, CancellationToken ct)
    {
        JsonNode? intent = await call.Session.SendAsync(HttpMethod.Post, "intents", null, new JsonObject { ["subdomain"] = call.Inputs.Require("subdomain"), ["selections"] = new JsonObject { ["timeZone"] = call.Inputs.Require("timezone") } }, retryAll: false, ct).ConfigureAwait(false);
        return Uri.EscapeDataString(ConnectorJson.Text(intent?["id"]) ?? throw new ConnectorException("YouCanBookMe opened no booking for this page."));
    }

    private static async Task<JsonArray> SlotsAsync(ConnectorSession session, string intent, CancellationToken ct)
    {
        string key = ConnectorJson.Text((await session.SendAsync(HttpMethod.Get, $"intents/{intent}/availabilitykey", null, null, retryAll: true, ct).ConfigureAwait(false))?["key"]) ?? throw new ConnectorException("YouCanBookMe gave no availability for this page.");
        JsonNode? found = await session.SendAsync(HttpMethod.Get, $"availabilities/{Uri.EscapeDataString(key)}", null, null, retryAll: true, ct).ConfigureAwait(false);
        return [.. (found?["slots"] as JsonArray ?? []).Select(s => (JsonNode?)new JsonObject { ["starts_at"] = long.TryParse(ConnectorJson.Text(s?["startsAt"]), out long ms) ? DateTimeOffset.FromUnixTimeMilliseconds(ms).ToString("O", CultureInfo.InvariantCulture) : ConnectorJson.Text(s?["startsAt"]), ["free"] = s?["freeUnits"]?.DeepClone() })];
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]) ?? ConnectorJson.Text(reply.Json?["error"]);
        return reply.Status switch
        {
            401 => "YouCanBookMe refused the account ID and API key. Copy them again from YouCanBookMe: Account, Security.",
            403 => $"YouCanBookMe does not allow this{(said is null ? "" : $": {said}")}. Its API needs a Team plan, and a team's owner's key.",
            404 => "YouCanBookMe cannot find this booking or booking page. Check its ID.",
            429 => "YouCanBookMe takes fewer calls for now. Try again in a moment.",
            _ => said is null ? ConnectorJson.StatusMessage("YouCanBookMe", reply) : $"YouCanBookMe: {said}",
        };
    }
}

/// <summary>
/// Zoho Bookings' API v1 (read 2026-12-02), in the account's data center, with a Self Client of one's own (its client ID and secret, and
/// a refresh token made in Zoho's API console): Zoho gives a token for an hour. Workspaces, services, staff, free slots, appointments
/// (found, read, booked, rescheduled, canceled or marked completed or no-show). Its push events are made in its UI only: no trigger.
/// </summary>
public static class ZohoBookingsOperations
{
    public const string TemplateId = "zohobookings";

    private static readonly IReadOnlyDictionary<string, (string Api, string Accounts)> Centers = new Dictionary<string, (string, string)>
    {
        ["us"] = ("https://www.zohoapis.com/bookings/v1/json", "https://accounts.zoho.com"),
        ["eu"] = ("https://www.zohoapis.eu/bookings/v1/json", "https://accounts.zoho.eu"),
        ["in"] = ("https://www.zohoapis.in/bookings/v1/json", "https://accounts.zoho.in"),
        ["au"] = ("https://www.zohoapis.com.au/bookings/v1/json", "https://accounts.zoho.com.au"),
        ["jp"] = ("https://www.zohoapis.jp/bookings/v1/json", "https://accounts.zoho.jp"),
        ["ca"] = ("https://www.zohoapis.ca/bookings/v1/json", "https://accounts.zohocloud.ca"),
        ["sa"] = ("https://www.zohoapis.sa/bookings/v1/json", "https://accounts.zoho.sa"),
    };

    private static readonly ConnectorField BookingId = new("booking_id", "The appointment: its ID (#AN-00014)", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Service = new("service_id", "The service", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Staff = new("staff_id", "The staff member", Place: ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "zohobookings",
        DisplayName = "Zoho Bookings",
        CredentialsTemplateId = TemplateId,
        BaseUrl = Centers["eu"].Api,
        Region = new ConnectorRegion("data_center", [.. Centers.Select(c => (c.Key, c.Value.Api))]),
        TokenField = "access_token",
        TokenIssuer = new ConnectorTokenIssuer(["client_id", "client_secret", "refresh_token"], IssueAsync),
        Auth = ConnectorAuth.InHeader("Authorization", "Zoho-oauthtoken "),
        ConnectionTest = new ConnectorSessionTest("workspaces", answer => $"Connected to Zoho Bookings: {(answer?["response"]?["returnvalue"]?["data"] as JsonArray)?.Count ?? 0} workspace(s)."),
        Failure = Failure,
        Resources =
        [
            new ConnectorResource("workspace", "Workspace", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the workspaces: their ID and name.", Path = "workspaces", ResultPath = "response.returnvalue.data" }]),
            new ConnectorResource("service", "Service", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a workspace's services: their ID, name, duration, price and staff.", Path = "services", Fields = [new ConnectorField("workspace_id", "The workspace: its ID", Place: ConnectorFieldPlace.Query) { Required = true }], ResultPath = "response.returnvalue.data" }]),
            new ConnectorResource("staff", "Staff", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the staff, of a service or all: their ID, name, email and services.", Path = "staffs", Fields = [new ConnectorField("service_id", "Only this service's", Place: ConnectorFieldPlace.Query)], ResultPath = "response.returnvalue.data" }]),
            new ConnectorResource(
                "availability",
                "Availability",
                [
                    new ConnectorOperation
                    {
                        Id = "slots",
                        Label = "Free slots",
                        Description = "Lists a staff member's free times for a service on a day.",
                        Fields = [Service, Staff, new ConnectorField("date", "The day: 2026-12-10", Place: ConnectorFieldPlace.None) { Required = true }],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, "availableslots", new Dictionary<string, string> { ["service_id"] = call.Inputs.Require("service_id"), ["staff_id"] = call.Inputs.Require("staff_id"), ["selected_date"] = ZohoDay(call.Inputs.Require("date")) }, null, retryAll: true, ct).ConfigureAwait(false);
                            JsonNode? slots = answer?["response"]?["returnvalue"];
                            return new ConnectorOutcome(slots?.DeepClone(), (slots?["data"] as JsonArray)?.Count ?? 0);
                        },
                    },
                ]
            ),
            new ConnectorResource(
                "appointment",
                "Appointment",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "Find",
                        Description = "Finds the appointments between two times (today when empty), of a service, a staff member, a status or a customer: 100 a page.",
                        Fields = [new ConnectorField("from", "From: 2026-12-01 00:00", Place: ConnectorFieldPlace.None), new ConnectorField("to", "To: 2026-12-31 23:59", Place: ConnectorFieldPlace.None), Service with { Required = false }, Staff with { Required = false }, new ConnectorField("status", "Only these", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Choices = [("UPCOMING", "Upcoming"), ("COMPLETED", "Completed"), ("CANCEL", "Canceled"), ("NO_SHOW", "No-show"), ("PENDING", "Pending")] }, new ConnectorField("customer_email", "Only this customer's: their email address", Place: ConnectorFieldPlace.None)],
                        ReadOnly = true,
                        Run = async (call, ct) =>
                        {
                            List<KeyValuePair<string, string>> form = [new("per_page", "100")];
                            foreach ((string field, string name) in new[] { ("service_id", "service_id"), ("staff_id", "staff_id"), ("status", "status"), ("customer_email", "customer_email") })
                            {
                                if (call.Inputs.Text(field) is { } value)
                                    form.Add(new(name, value));
                            }

                            if (call.Inputs.Text("from") is { } from)
                                form.Add(new("from_time", ZohoMoment(from)));
                            if (call.Inputs.Text("to") is { } to)
                                form.Add(new("to_time", ZohoMoment(to)));
                            JsonNode? answer = await Form(call.Session, "fetchappointment", form, true, ct).ConfigureAwait(false);
                            JsonArray found = answer?["response"]?["returnvalue"]?["response"] as JsonArray ?? [];
                            return new ConnectorOutcome(found.DeepClone(), found.Count, HasMore: answer?["response"]?["returnvalue"]?["next_page_available"] is JsonValue more && more.TryGetValue(out bool any) && any);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an appointment: its service, staff, times, status, customer and their answers.", Fields = [BookingId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await call.Session.SendAsync(HttpMethod.Get, "getappointment", new Dictionary<string, string> { ["booking_id"] = call.Inputs.Require("booking_id") }, null, retryAll: true, ct).ConfigureAwait(false))?["response"]?["returnvalue"]?.DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Book",
                        Description = "Books a service with a staff member for a customer at a free time of the business's time zone.",
                        Fields = [Service, Staff, new ConnectorField("start", "When: 2026-12-10 14:00", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("name", "The customer's name", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("email", "The customer's email address", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("phone", "The customer's phone", Place: ConnectorFieldPlace.None) { Required = true }, new ConnectorField("notes", "Notes", Place: ConnectorFieldPlace.None)],
                        Run = async (call, ct) =>
                        {
                            List<KeyValuePair<string, string>> form = [new("service_id", call.Inputs.Require("service_id")), new("staff_id", call.Inputs.Require("staff_id")), new("from_time", ZohoMoment(call.Inputs.Require("start"))), new("customer_details", new JsonObject { ["name"] = call.Inputs.Require("name"), ["email"] = call.Inputs.Require("email"), ["phone_number"] = call.Inputs.Require("phone") }.ToJsonString())];
                            if (call.Inputs.Text("notes") is { } notes)
                                form.Add(new("notes", notes));
                            return new ConnectorOutcome((await Form(call.Session, "appointment", form, false, ct).ConfigureAwait(false))?["response"]?["returnvalue"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "reschedule",
                        Label = "Reschedule",
                        Description = "Moves an appointment to another time, with its staff member or another.",
                        Fields = [BookingId, new ConnectorField("start", "The new time: 2026-12-11 10:00", Place: ConnectorFieldPlace.None) { Required = true }, Staff with { Required = false }],
                        Run = async (call, ct) =>
                        {
                            List<KeyValuePair<string, string>> form = [new("booking_id", call.Inputs.Require("booking_id")), new("start_time", ZohoMoment(call.Inputs.Require("start")))];
                            if (call.Inputs.Text("staff_id") is { } staff)
                                form.Add(new("staff_id", staff));
                            return new ConnectorOutcome((await Form(call.Session, "rescheduleappointment", form, false, ct).ConfigureAwait(false))?["response"]?["returnvalue"]?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Change status",
                        Description = "Cancels an appointment, or marks it completed or a no-show.",
                        Fields = [BookingId, new ConnectorField("action", "What", ConnectorFieldKind.Choice, ConnectorFieldPlace.None) { Required = true, Choices = [("cancel", "Cancel"), ("completed", "Completed"), ("noshow", "No-show")] }],
                        Run = async (call, ct) => new ConnectorOutcome((await Form(call.Session, "updateappointment", [new("booking_id", call.Inputs.Require("booking_id")), new("action", call.Inputs.Require("action"))], false, ct).ConfigureAwait(false))?["response"]?["returnvalue"]?.DeepClone(), 1),
                    },
                ]
            ),
        ],
    };

    // Zoho Bookings writes its days as 10-Dec-2026 and its times as 10-Dec-2026 14:00:00.
    internal static string ZohoDay(string given) =>
        DateTime.TryParse(given, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime at) ? at.ToString("dd-MMM-yyyy", CultureInfo.InvariantCulture) : throw new ConnectorException($"'{given}' is not a day: write 2026-12-10.");

    internal static string ZohoMoment(string given) =>
        DateTime.TryParse(given, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime at) ? at.ToString("dd-MMM-yyyy HH:mm:ss", CultureInfo.InvariantCulture) : throw new ConnectorException($"'{given}' is not a time: write 2026-12-10 14:00.");

    private static Task<JsonNode?> Form(ConnectorSession session, string path, List<KeyValuePair<string, string>> fields, bool reads, CancellationToken ct) =>
        session.SendContentAsync(HttpMethod.Post, path, null, () =>
        {
            MultipartFormDataContent form = [];
            foreach ((string name, string value) in fields)
                form.Add(new StringContent(value, Encoding.UTF8), name);
            return form;
        }, reads, ct);

    private static async Task<ConnectorIssuedToken> IssueAsync(ConnectorTokenRequest request, CancellationToken ct)
    {
        if (!request.Fields.TryGetValue("client_id", out string? clientId) || !request.Fields.TryGetValue("client_secret", out string? secret) || !request.Fields.TryGetValue("refresh_token", out string? refresh))
            throw new ConnectorException("The Zoho Bookings connection needs the Self Client's ID and secret, and a refresh token.");
        string accounts = Centers.Values.FirstOrDefault(c => request.BaseUrl.StartsWith(c.Api, StringComparison.OrdinalIgnoreCase)).Accounts ?? Centers["us"].Accounts;
        using FormUrlEncodedContent form = new([new("grant_type", "refresh_token"), new("client_id", clientId), new("client_secret", secret), new("refresh_token", refresh)]);
        using HttpResponseMessage response = await request.Http.PostAsync($"{accounts}/oauth/v2/token", form, ct).ConfigureAwait(false);
        JsonNode? answer = ConnectorJson.TryParse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        if (!response.IsSuccessStatusCode || ConnectorJson.Text(answer?["access_token"]) is not { } token)
            throw new ConnectorException($"Zoho did not give a token ({ConnectorJson.Text(answer?["error"]) ?? "refused"}). Check the Self Client's ID and secret, the refresh token, and the data center.", (int)response.StatusCode);
        int seconds = answer?["expires_in"] is JsonValue lasts && lasts.TryGetValue(out int s) ? s : 3600;
        return new ConnectorIssuedToken(token, DateTimeOffset.UtcNow.AddSeconds(seconds));
    }

    // Zoho Bookings may answer 200 with a failure inside.
    private static string? Failure(ConnectorReply reply)
    {
        JsonNode? response = reply.Json?["response"];
        string? inner = ConnectorJson.Text(response?["returnvalue"]?["status"]) == "failure" ? ConnectorJson.Text(response?["returnvalue"]?["message"]) ?? "it failed" : null;
        string? outer = ConnectorJson.Text(response?["status"]) == "failure" ? ConnectorJson.Text(response?["errormessage"]) ?? "it failed" : null;
        if (reply.Status is >= 200 and < 300 && inner is null && outer is null)
            return null;
        return reply.Status switch
        {
            401 => "Zoho refused the token. Check the Self Client and its refresh token, made with the zohobookings.data.CREATE scope.",
            _ => (inner ?? outer) is { } said ? $"Zoho Bookings: {said}" : ConnectorJson.StatusMessage("Zoho Bookings", reply),
        };
    }
}

/// <summary>YouCanBookMe's API, shared by its step and its agent tool.</summary>
public sealed class YouCanBookMeService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(YouCanBookMeOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Zoho Bookings' API, shared by its step and its agent tool.</summary>
public sealed class ZohoBookingsService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(ZohoBookingsOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Acuity's API, shared by its step and its agent tool.</summary>
public sealed class AcuityService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(AcuityOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>SimplyBook.me's API, shared by its step and its agent tool.</summary>
public sealed class SimplyBookService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(SimplyBookOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Setmore's API, shared by its step and its agent tool.</summary>
public sealed class SetmoreService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(SetmoreOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
