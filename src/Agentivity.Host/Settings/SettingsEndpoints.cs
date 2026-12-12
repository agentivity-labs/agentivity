using System.Globalization;
using Agentivity.Infrastructure.Agentic.Library;
using Agentivity.Infrastructure.Time;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Models;
using Agentivity.Infrastructure.Workflow.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Agentivity.Host.Settings;

/// <summary>
/// Application settings endpoints.
/// Routes: /api/v1/settings
/// </summary>
public static class SettingsEndpoints
{
    public static IEndpointRouteBuilder MapSettingsApi(this IEndpointRouteBuilder routes)
    {
        var v1 = routes.MapV1();

        v1.MapGet("/settings", async (AppSettingsService settingsService, CancellationToken ct) => Results.Ok(WithoutSecrets(await settingsService.GetAsync(ct))))
            .WithSummary("Read the application settings");

        v1.MapPut(
            "/settings",
            async (AppSettings settings, AppSettingsService settingsService, CancellationToken ct) =>
            {
                // The files of the workspace change only through /settings/files: their storage is moved there, its key kept there; what
                // the workspace tells of how it is used, only through /settings/measures.
                var before = await settingsService.GetAsync(ct);
                settings.Files = before.Files;
                settings.Measures = before.Measures;
                await settingsService.SaveAsync(settings, ct);
                return Results.Ok(new { status = "saved" });
            }
        )
            .WithSummary("Save the application settings");


        // The model connection the assistant talks to: the one chosen, or by default the first model connection that holds a key.
        v1.MapGet("/settings/assistant", async (AppSettingsService settingsService, LlmConnectionReplacer connections, CancellationToken ct) =>
                Results.Ok(await AssistantChoiceAsync((await settingsService.GetAsync(ct).ConfigureAwait(false)).Assistant, connections, ct).ConfigureAwait(false)))
            .WithSummary("Read the model connection of the assistant");

        v1.MapPut(
            "/settings/assistant",
            async (AssistantSettingsRequest request, AppSettingsService settingsService, LlmConnectionReplacer connections, CancellationToken ct) =>
            {
                var chosen = string.IsNullOrWhiteSpace(request.CredentialsId) ? "" : request.CredentialsId.Trim();
                // Only a model connection that holds a key can be chosen: the assistant must be able to talk to it.
                if (chosen.Length > 0 && !(await connections.ListUsableAsync(ct).ConfigureAwait(false)).Any(c => string.Equals(c.Id, chosen, StringComparison.OrdinalIgnoreCase)))
                    return ApiEndpointHelpers.ApiError(StatusCodes.Status400BadRequest, "assistant_connection_unusable", "This connection cannot be used by the assistant: choose a model connection that holds a key.", $"Credentials '{chosen}' are not a model connection with a key.");

                var settings = await settingsService.GetAsync(ct).ConfigureAwait(false);
                settings.Assistant.CredentialsId = chosen;
                if (request.Enabled is { } enabled)
                    settings.Assistant.Enabled = enabled;
                await settingsService.SaveAsync(settings, ct).ConfigureAwait(false);
                return Results.Ok(await AssistantChoiceAsync(settings.Assistant, connections, ct).ConfigureAwait(false));
            }
        )
            .WithSummary("Choose the model connection of the assistant");

        // Where the platform is: what a day, a week and "today" mean for the people who use it. Every place this machine knows
        // is given with it, each with the time it is there now, so that one is chosen by reading rather than by typing an id.
        v1.MapGet("/settings/place", async (HttpContext http, AppSettingsService settingsService, TimeProvider time, CancellationToken ct) =>
            {
                var place = (await settingsService.GetAsync(ct).ConfigureAwait(false)).Place;
                var now = time.GetUtcNow();
                var zone = PlatformTime.ZoneOf(place, http.Request.Headers[PlatformTime.OffsetHeader]);
                return Results.Ok(new
                {
                    timeZone = place.TimeZone,
                    weekStarts = place.WeekStarts,
                    // What the caller is reading by, which is their own time while the platform names no place.
                    reading = zone.Id,
                    today = PlatformTime.Today(zone, now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    places = Places(now),
                });
            })
            .WithSummary("Read where the platform is, and the places it can be put");

        v1.MapPut(
            "/settings/place",
            async (PlaceRequest request, HttpContext http, AppSettingsService settingsService, TimeProvider time, CancellationToken ct) =>
            {
                var zone = (request.TimeZone ?? string.Empty).Trim();
                // A place this machine does not know would quietly become UTC: it is refused while the person is still choosing.
                if (zone.Length > 0 && !PlatformTime.Knows(zone))
                    return ApiEndpointHelpers.ApiError(StatusCodes.Status400BadRequest, "place_unknown", $"This machine does not know the place '{zone}'.", "Unknown time zone.");

                var settings = await settingsService.GetAsync(ct).ConfigureAwait(false);
                // What the request does not name, it does not change: the day a week starts on is chosen without the place
                // being chosen again, and the other way round.
                if (request.TimeZone is not null)
                    settings.Place.TimeZone = zone;
                var starts = (request.WeekStarts ?? string.Empty).Trim().ToLowerInvariant();
                if (starts is "monday" or "sunday" or "saturday")
                    settings.Place.WeekStarts = starts;
                await settingsService.SaveAsync(settings, ct).ConfigureAwait(false);
                var now = time.GetUtcNow();
                var reading = PlatformTime.ZoneOf(settings.Place, http.Request.Headers[PlatformTime.OffsetHeader]);
                return Results.Ok(new
                {
                    timeZone = settings.Place.TimeZone,
                    weekStarts = settings.Place.WeekStarts,
                    reading = reading.Id,
                    today = PlatformTime.Today(reading, now).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                });
            }
        )
            .WithSummary("Say where the platform is");

        return routes;
    }

    // Every place this machine knows, with how far it is from UTC now and the time it is there, the nearest to UTC first.
    private static IEnumerable<object> Places(DateTimeOffset now) =>
        TimeZoneInfo.GetSystemTimeZones()
            .Select(z => new { id = z.Id, offset = z.GetUtcOffset(now), at = TimeZoneInfo.ConvertTime(now, z) })
            .OrderBy(z => z.offset)
            .ThenBy(z => z.id, StringComparer.Ordinal)
            .Select(z => new
            {
                z.id,
                offset = (z.offset < TimeSpan.Zero ? "-" : "+") + z.offset.Duration().ToString("hh\\:mm", CultureInfo.InvariantCulture),
                at = z.at.ToString("HH:mm", CultureInfo.InvariantCulture),
            });

    // The value an unset setting carries in older settings files.
    private const string Unset = "invalid_credential_id";

    private static async Task<AssistantChoice> AssistantChoiceAsync(BuilderAssistantSettings assistant, LlmConnectionReplacer connections, CancellationToken ct)
    {
        var usable = await connections.ListUsableAsync(ct).ConfigureAwait(false);
        var chosen = string.IsNullOrWhiteSpace(assistant.CredentialsId) || string.Equals(assistant.CredentialsId, Unset, StringComparison.OrdinalIgnoreCase) ? null : assistant.CredentialsId;
        var choices = usable.Select(c => new AssistantConnection(c.Id, c.Name, c.TemplateId)).ToList();
        // What it uses now: the one chosen, when it can still be used; otherwise the first of the list.
        var inUse = chosen is null ? choices.FirstOrDefault() : choices.FirstOrDefault(c => string.Equals(c.Id, chosen, StringComparison.OrdinalIgnoreCase));
        return new AssistantChoice(assistant.Enabled, chosen, inUse, chosen is not null && inUse is null, choices);
    }

    // The settings as they are read: the secret key of the storage never (/settings/files says only whether there is one).
    private static AppSettings WithoutSecrets(AppSettings settings)
    {
        var copy = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(System.Text.Json.JsonSerializer.Serialize(settings))!;
        copy.Files.Storage.SecretKeyProtected = copy.Files.Storage.SecretKeyProtected is { Length: > 0 } ? FileSettingsEndpoints.Masked : null;
        return copy;
    }
}

/// <summary>What is changed of the assistant: the connection chosen (empty: the default), and whether it is available.</summary>
public sealed record AssistantSettingsRequest(string? CredentialsId, bool? Enabled = null);

/// <summary>Whether the workspace tells Agentivity the steps of its journey.</summary>

/// <summary>Where the platform is: a place this machine knows ("Europe/Paris"; empty: UTC), and the day a week starts on there.</summary>
public sealed record PlaceRequest(string? TimeZone, string? WeekStarts = null);

/// <summary>A model connection the assistant can talk to.</summary>
public sealed record AssistantConnection(string Id, string Name, string Provider);

/// <summary>
/// The assistant's model: the connection chosen (null: the default), the one it talks to now, and whether the one chosen can no
/// longer be used (deleted, or its key removed) — the assistant then refuses to work until another is chosen.
/// </summary>
public sealed record AssistantChoice(bool Enabled, string? CredentialsId, AssistantConnection? InUse, bool ChosenUnusable, IReadOnlyList<AssistantConnection> Choices);
