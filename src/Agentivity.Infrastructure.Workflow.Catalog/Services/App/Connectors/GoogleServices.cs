using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>What the Google connectors share: their connection (made by signing in) and how Google says what went wrong.</summary>
public static partial class GoogleConnectors
{
    public const string TemplateId = "google";

    /// <summary>Google's error, in plain words, for <paramref name="service"/> ("Google Sheets"…).</summary>
    public static Func<ConnectorReply, string?> Failure(string service) =>
        reply =>
        {
            if (reply.Status is >= 200 and < 300)
                return null;

            JsonNode? error = reply.Json?["error"];
            string? status = ConnectorJson.Text(error?["status"]);
            string? message = ConnectorJson.Text(error?["message"]);
            string? reason = ConnectorJson.Text(error?["errors"]?[0]?["reason"]) ?? ConnectorJson.Text(error?["details"]?[0]?["reason"]);
            bool scopeMissing = reason is "insufficientPermissions" or "ACCESS_TOKEN_SCOPE_INSUFFICIENT" || message?.Contains("insufficient authentication scopes", StringComparison.OrdinalIgnoreCase) == true;
            return (reply.Status, status) switch
            {
                (401, _) or (_, "UNAUTHENTICATED") => "Google refused this connection. Open it in the Studio and sign in again.",
                _ when scopeMissing => $"This Google connection was not allowed to use {service}. Open it in the Studio, sign in again and allow {service}.",
                (403, _) or (_, "PERMISSION_DENIED") => $"The Google account of this connection has no access to it. In {service}, share it with that account.",
                (404, _) or (_, "NOT_FOUND") => $"{service} cannot find this. Check the ID or the address.",
                (429, _) or (_, "RESOURCE_EXHAUSTED") => $"{service} is receiving too many requests from this connection. Try again in a few minutes.",
                _ => message is null ? null : $"{service}: {message}",
            };
        };

    /// <summary>The ID of a spreadsheet, given as its ID or as its address (<c>https://docs.google.com/spreadsheets/d/&lt;id&gt;/edit</c>).</summary>
    public static string SpreadsheetId(string given) => SpreadsheetAddress().Match(given) is { Success: true } match ? match.Groups[1].Value : given.Trim();

    [GeneratedRegex(@"/spreadsheets/d/([A-Za-z0-9_-]+)")]
    private static partial Regex SpreadsheetAddress();
}

/// <summary>Google Sheets: the rows of a sheet, read as records under its first row, added, changed and cleared.</summary>
public static class GoogleSheetsOperations
{
    // Values as a person types them: a date stays a date, a formula is computed.
    private const string AsTyped = "USER_ENTERED";

    private static readonly ConnectorField Spreadsheet = new("spreadsheet", "The spreadsheet: its address (https://docs.google.com/spreadsheets/d/…) or its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Range = new("range", "The sheet, or a range of it in A1 notation: Sheet1, or Sheet1!A1:D20", Place: ConnectorFieldPlace.None) { Required = true, Placeholder = "Sheet1" };
    private static readonly ConnectorField Values = new("values", "The cells, as JSON rows: [[\"Anna\", 42], [\"Ben\", 17]]", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "google_sheets",
        DisplayName = "Google Sheets",
        CredentialsTemplateId = GoogleConnectors.TemplateId,
        BaseUrl = "https://sheets.googleapis.com/v4",
        ConnectionTest = GoogleCalendarOperations.Definition.ConnectionTest,
        Failure = GoogleConnectors.Failure("Google Sheets"),
        Resources =
        [
            new ConnectorResource(
                "rows",
                "Rows",
                [
                    new ConnectorOperation
                    {
                        Id = "read",
                        Label = "Read",
                        Description = "Reads the rows of a sheet. With a header row, each row becomes a record whose fields are named by the first row.",
                        Fields = [Spreadsheet, Range, new ConnectorField("header", "The first row names the columns", ConnectorFieldKind.Boolean, ConnectorFieldPlace.None) { DefaultValue = true }],
                        ReadOnly = true,
                        Run = ReadRowsAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "append",
                        Label = "Add",
                        Description = "Adds rows after the last row of a sheet. Records go under the columns named in the first row.",
                        Fields =
                        [
                            Spreadsheet,
                            Range,
                            new ConnectorField("rows", "The rows: records by column name ([{\"Name\": \"Anna\", \"Score\": 42}]) or JSON rows ([[\"Anna\", 42]])", ConnectorFieldKind.Json, ConnectorFieldPlace.None) { Required = true },
                        ],
                        Run = AppendRowsAsync,
                    },
                ]
            ),
            new ConnectorResource(
                "cells",
                "Cells",
                [
                    new ConnectorOperation { Id = "update", Label = "Update", Description = "Writes values into a range of cells, starting at its top-left cell.", Fields = [Spreadsheet, Range, Values], Run = UpdateCellsAsync },
                    new ConnectorOperation { Id = "clear", Label = "Clear", Description = "Empties a range of cells and keeps their formatting.", Fields = [Spreadsheet, Range], Run = ClearCellsAsync },
                ]
            ),
            new ConnectorResource(
                "spreadsheet",
                "Spreadsheet",
                [new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads the title of a spreadsheet and the names of its sheets.", Fields = [Spreadsheet], ReadOnly = true, Run = GetSpreadsheetAsync }]
            ),
        ],
    };

    private static string Id(ConnectorCall call) => GoogleConnectors.SpreadsheetId(call.Inputs.Require("spreadsheet"));

    private static string RangePath(ConnectorCall call, string range) => $"spreadsheets/{Uri.EscapeDataString(Id(call))}/values/{Uri.EscapeDataString(range)}";

    private static async Task<ConnectorOutcome> GetSpreadsheetAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, $"spreadsheets/{Uri.EscapeDataString(Id(call))}", new Dictionary<string, string> { ["fields"] = "spreadsheetId,properties.title,sheets.properties(sheetId,title,index)" }, null, retryAll: true, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(answer?.DeepClone(), 1);
    }

    private static async Task<ConnectorOutcome> ReadRowsAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        JsonNode? answer = await call.Session.SendAsync(HttpMethod.Get, RangePath(call, call.Inputs.Require("range")), null, null, retryAll: true, cancellationToken).ConfigureAwait(false);
        List<JsonArray> rows = [.. (answer?["values"]?.AsArray() ?? []).OfType<JsonArray>()];
        if (call.Inputs.Flag("header") == false || rows.Count == 0)
            return new ConnectorOutcome(new JsonArray([.. rows.Select(r => r.DeepClone())]), rows.Count);

        // Under the first row: each row a record by column name. Google leaves out the empty cells at the end of a row.
        List<string> header = [.. rows[0].Select((cell, i) => ConnectorJson.Text(cell) is { Length: > 0 } name ? name : $"Column {i + 1}")];
        JsonArray records = [];
        foreach (JsonArray row in rows.Skip(1))
        {
            JsonObject record = [];
            for (int i = 0; i < header.Count; i++)
                record[header[i]] = i < row.Count ? row[i]?.DeepClone() : string.Empty;
            records.Add(record);
        }

        return new ConnectorOutcome(records, records.Count);
    }

    private static async Task<ConnectorOutcome> AppendRowsAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string range = call.Inputs.Require("range");
        JsonArray given = call.Inputs.Json("rows") as JsonArray ?? throw new ConnectorException("'rows' must be a JSON list of rows.");

        JsonArray values;
        if (given.All(r => r is JsonArray))
        {
            values = (JsonArray)given.DeepClone();
        }
        else if (given.All(r => r is JsonObject))
        {
            // Records go under the columns of the first row; a name that is not a column there is an error, never a lost value.
            string sheet = range.Split('!')[0];
            JsonNode? first = await call.Session.SendAsync(HttpMethod.Get, RangePath(call, $"{sheet}!1:1"), null, null, retryAll: true, cancellationToken).ConfigureAwait(false);
            List<string> header = [.. (first?["values"]?[0]?.AsArray() ?? []).Select(c => ConnectorJson.Text(c) ?? string.Empty)];
            if (header.All(string.IsNullOrEmpty))
                throw new ConnectorException($"The first row of '{sheet}' does not name any column: give the rows as JSON rows, or write the column names in the first row.");

            values = [];
            foreach (JsonObject record in given.Cast<JsonObject>())
            {
                if (record.Select(p => p.Key).FirstOrDefault(name => !header.Contains(name, StringComparer.Ordinal)) is { } unknown)
                    throw new ConnectorException($"'{unknown}' is not a column of '{sheet}'. Its columns are: {string.Join(", ", header.Where(h => h.Length > 0))}.");
                values.Add(new JsonArray([.. header.Select(name => record[name]?.DeepClone() ?? JsonValue.Create(string.Empty))]));
            }
        }
        else
        {
            throw new ConnectorException("'rows' must be all records ({\"Name\": …}) or all JSON rows ([…]), not both.");
        }

        JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, RangePath(call, range) + ":append", new Dictionary<string, string> { ["valueInputOption"] = AsTyped, ["insertDataOption"] = "INSERT_ROWS" }, new JsonObject { ["values"] = values }, retryAll: false, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(answer?["updates"]?.DeepClone(), values.Count);
    }

    private static async Task<ConnectorOutcome> UpdateCellsAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        JsonArray values = call.Inputs.Json("values") as JsonArray ?? throw new ConnectorException("'values' must be JSON rows: [[\"Anna\", 42]].");
        JsonNode? answer = await call.Session.SendAsync(HttpMethod.Put, RangePath(call, call.Inputs.Require("range")), new Dictionary<string, string> { ["valueInputOption"] = AsTyped }, new JsonObject { ["values"] = values.DeepClone() }, retryAll: false, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(answer?.DeepClone(), 1);
    }

    private static async Task<ConnectorOutcome> ClearCellsAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        JsonNode? answer = await call.Session.SendAsync(HttpMethod.Post, RangePath(call, call.Inputs.Require("range")) + ":clear", null, [], retryAll: false, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(answer?.DeepClone(), 1);
    }
}

/// <summary>Google Calendar: the events of a calendar (the account's own unless another is named), listed, read, made, changed and removed.</summary>
public static class GoogleCalendarOperations
{
    private const string OwnCalendar = "primary";

    private static readonly ConnectorPagination Events = new("items", "nextPageToken", "pageToken", "maxResults", 250);

    private static readonly ConnectorField Calendar = new("calendar", "The calendar's ID; the account's own calendar when empty", Place: ConnectorFieldPlace.None) { Placeholder = OwnCalendar };
    private static readonly ConnectorField EventId = new("event_id", "The event's ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Title = new("title", "The event's title", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Start = new("start", "When it starts: 2026-11-12T10:00 (a time), or 2026-11-12 (all day)", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField End = new("end", "When it ends, in the same format. For an all-day event, give the day after the last day", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField TimeZone = new("time_zone", "The time zone for times given without an offset, such as Europe/Brussels; UTC when empty", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Description = new("description", "What it is about", ConnectorFieldKind.LongText, ConnectorFieldPlace.None);
    private static readonly ConnectorField Location = new("location", "Where it is", Place: ConnectorFieldPlace.None);
    private static readonly ConnectorField Attendees = new("attendees", "The guests' email addresses, separated by commas. Google sends them an invitation", Place: ConnectorFieldPlace.None);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "google_calendar",
        DisplayName = "Google Calendar",
        CredentialsTemplateId = GoogleConnectors.TemplateId,
        BaseUrl = "https://www.googleapis.com/calendar/v3",
        ConnectionTest = new ConnectorSessionTest("calendars/primary/events?maxResults=1", answer => $"Connected to Google as {ConnectorJson.Text(ConnectorJson.Read(answer, "summary")) ?? "this account"}."),
        Failure = GoogleConnectors.Failure("Google Calendar"),
        Resources =
        [
            new ConnectorResource(
                "event",
                "Event",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the events of a calendar between two moments, in time order. Each occurrence of a repeating event is listed on its own.",
                        Fields =
                        [
                            Calendar,
                            new ConnectorField("from", "From when: 2026-11-12T00:00:00Z; now when empty", Place: ConnectorFieldPlace.None),
                            new ConnectorField("until", "Until when, in the same format", Place: ConnectorFieldPlace.None),
                            new ConnectorField("search", "Words the events must contain", Place: ConnectorFieldPlace.None),
                        ],
                        Pagination = Events,
                        ReadOnly = true,
                        Run = ListAsync,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an event.", Fields = [Calendar, EventId], ReadOnly = true, Run = GetAsync },
                    new ConnectorOperation { Id = "create", Label = "Create", Description = "Adds an event to a calendar.", Fields = [Calendar, Title with { Required = true }, Start with { Required = true }, End with { Required = true }, TimeZone, Description, Location, Attendees], Run = CreateAsync },
                    new ConnectorOperation { Id = "update", Label = "Update", Description = "Changes an event. What is left empty stays as it is.", Fields = [Calendar, EventId, Title, Start, End, TimeZone, Description, Location, Attendees], Run = UpdateAsync },
                    new ConnectorOperation { Id = "delete", Label = "Delete", Description = "Deletes an event. Its guests are not notified.", Fields = [Calendar, EventId], Run = DeleteAsync },
                ]
            ),
        ],
    };

    private static string EventsPath(ConnectorCall call) => $"calendars/{Uri.EscapeDataString(call.Inputs.Text("calendar") ?? OwnCalendar)}/events";

    private static string EventPath(ConnectorCall call) => $"{EventsPath(call)}/{Uri.EscapeDataString(call.Inputs.Require("event_id"))}";

    private static Task<ConnectorOutcome> ListAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        Dictionary<string, string> query = new() { ["singleEvents"] = "true", ["orderBy"] = "startTime", ["timeMin"] = call.Inputs.Text("from") ?? DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture) };
        if (call.Inputs.Text("until") is { } until)
            query["timeMax"] = until;
        if (call.Inputs.Text("search") is { } search)
            query["q"] = search;
        int limit = call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1);
        return call.Session.PaginateAsync(HttpMethod.Get, EventsPath(call), query, null, Events, limit, retryAll: true, cancellationToken);
    }

    private static async Task<ConnectorOutcome> GetAsync(ConnectorCall call, CancellationToken cancellationToken) =>
        new((await call.Session.SendAsync(HttpMethod.Get, EventPath(call), null, null, retryAll: true, cancellationToken).ConfigureAwait(false))?.DeepClone(), 1);

    private static async Task<ConnectorOutcome> CreateAsync(ConnectorCall call, CancellationToken cancellationToken) =>
        new((await call.Session.SendAsync(HttpMethod.Post, EventsPath(call), Invitations(call), Event(call), retryAll: false, cancellationToken).ConfigureAwait(false))?.DeepClone(), 1);

    private static async Task<ConnectorOutcome> UpdateAsync(ConnectorCall call, CancellationToken cancellationToken) =>
        new((await call.Session.SendAsync(HttpMethod.Patch, EventPath(call), Invitations(call), Event(call), retryAll: false, cancellationToken).ConfigureAwait(false))?.DeepClone(), 1);

    private static async Task<ConnectorOutcome> DeleteAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        _ = await call.Session.SendAsync(HttpMethod.Delete, EventPath(call), null, null, retryAll: false, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(new JsonObject { ["deleted"] = call.Inputs.Require("event_id") }, 1);
    }

    // Guests named here get Google's invitation, as they would from Google Calendar itself.
    private static Dictionary<string, string>? Invitations(ConnectorCall call) => call.Inputs.Text("attendees") is null ? null : new() { ["sendUpdates"] = "all" };

    private static JsonObject Event(ConnectorCall call)
    {
        JsonObject body = [];
        if (call.Inputs.Text("title") is { } title)
            body["summary"] = title;
        if (call.Inputs.Text("description") is { } description)
            body["description"] = description;
        if (call.Inputs.Text("location") is { } location)
            body["location"] = location;
        if (call.Inputs.Text("start") is { } start)
            body["start"] = Moment(start, call.Inputs.Text("time_zone"));
        if (call.Inputs.Text("end") is { } end)
            body["end"] = Moment(end, call.Inputs.Text("time_zone"));
        if (call.Inputs.Text("attendees") is { } attendees)
            body["attendees"] = new JsonArray([.. attendees.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(email => (JsonNode)new JsonObject { ["email"] = email })]);
        return body;
    }

    // A day alone is an all-day event; a time without an offset is read in the time zone given, UTC otherwise.
    private static JsonObject Moment(string value, string? timeZone)
    {
        if (DateOnly.TryParseExact(value, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            return new JsonObject { ["date"] = value };
        if (!DateTime.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            throw new ConnectorException($"'{value}' is not a date or a time: write 2026-11-12T10:00 or 2026-11-12.");

        bool hasOffset = value.EndsWith('Z') || Regex.IsMatch(value, @"[+-]\d\d:?\d\d$");
        return hasOffset ? new JsonObject { ["dateTime"] = value } : new JsonObject { ["dateTime"] = value.Length == 16 ? value + ":00" : value, ["timeZone"] = timeZone ?? "UTC" };
    }
}

public sealed class GoogleSheetsService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GoogleSheetsOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

public sealed class GoogleCalendarService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(GoogleCalendarOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
