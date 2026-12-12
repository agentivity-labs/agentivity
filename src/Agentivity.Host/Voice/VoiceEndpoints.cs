using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Models;
using Agentivity.Infrastructure.Workflow.Catalog.Services.AI;
using Agentivity.Infrastructure.Workflow.Services;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using static Agentivity.Infrastructure.Http.ApiEndpointHelpers;

namespace Agentivity.Host.Voice;

/// <summary>
/// Voice dictation endpoints — server-side transcription for the chat input's mic button.
/// Routes: /api/v1/voice
///
/// Deliberately OpenAI Whisper only for now (via the existing <see cref="SpeechToTextService"/>,
/// already used by the workflow node of the same name) — no local/offline inference. If a
/// platform credential isn't configured, voice is off in the app: the client is expected to
/// check <c>/voice/status</c> before ever showing the mic button, and this file's own
/// not-configured checks are a defensive backstop, not the primary UX.
/// </summary>
public static class VoiceEndpoints
{
    private const long MaxUploadBytes = 25 * 1024 * 1024; // 25 MB — comfortably covers several minutes of 16-bit mono WAV dictation.

    public static IEndpointRouteBuilder MapVoiceApi(this IEndpointRouteBuilder routes)
    {
        var v1 = routes.MapV1();

        v1.MapGet(
            "/voice/status",
            async (AppSettingsService appSettingsService, CredentialsService credentials, CancellationToken ct) =>
            {
                AppSettings appSettings = await appSettingsService.GetAsync(ct);
                return Results.Ok(new { available = await IsConfiguredAsync(appSettings.SpeechToText, credentials, ct) });
            }
        )
            .WithSummary("Check whether voice dictation is available");

        v1.MapPost(
            "/voice/transcribe",
            async (HttpContext httpContext, AppSettingsService appSettingsService, SpeechToTextService speechToTextService, CredentialsService credentials, CancellationToken ct) =>
            {
                AppSettings appSettings = await appSettingsService.GetAsync(ct);
                SpeechToTextSettings settings = appSettings.SpeechToText;
                if (!await IsConfiguredAsync(settings, credentials, ct))
                {
                    return ApiError(StatusCodes.Status503ServiceUnavailable, code: "stt_not_configured", userMessage: "Voice transcription isn't configured.", detail: "Voice dictation is off, or its OpenAI connection has no key: turn it on in Administration > Voice dictation.");
                }

                httpContext.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = MaxUploadBytes;

                if (!httpContext.Request.HasFormContentType)
                {
                    return ApiValidationError(code: "audio_required", userMessage: "An audio file is required.", detail: "Expected multipart/form-data with an 'audio' file field.");
                }

                var form = await httpContext.Request.ReadFormAsync(ct);
                IFormFile? audio = form.Files["audio"];
                if (audio is null || audio.Length == 0)
                {
                    return ApiValidationError(code: "audio_required", userMessage: "An audio file is required.", detail: "The 'audio' form field is missing or empty.");
                }

                string? language = form["language"].FirstOrDefault();

                await using var stream = new MemoryStream();
                await audio.CopyToAsync(stream, ct);

                try
                {
                    TranscriptionResult result = await speechToTextService.TranscribeAsync(settings.CredentialsId, stream.ToArray(), audio.FileName, language, contextPrompt: null, ct);
                    return Results.Ok(new { text = result.Text, language = result.Language, durationSeconds = result.DurationSeconds });
                }
                catch (Exception ex)
                {
                    return ApiError(StatusCodes.Status503ServiceUnavailable, code: "stt_transcription_failed", userMessage: "Voice transcription failed.", detail: ex.Message);
                }
            }
        )
            .WithSummary("Transcribe a recorded audio clip to text");

        // Chosen in the administration: on or off, and the OpenAI connection that transcribes. Turning it on with none named takes the
        // first one that holds a key.
        v1.MapGet("/settings/voice", async (AppSettingsService settingsService, CredentialsService credentials, CancellationToken ct) =>
                Results.Ok(await ChoiceAsync((await settingsService.GetAsync(ct).ConfigureAwait(false)).SpeechToText, credentials, ct).ConfigureAwait(false)))
            .WithSummary("Read whether voice dictation is on, and its connection");

        v1.MapPut(
            "/settings/voice",
            async (VoiceSettingsRequest request, AppSettingsService settingsService, CredentialsService credentials, CancellationToken ct) =>
            {
                var usable = await UsableAsync(credentials, ct).ConfigureAwait(false);
                var settings = await settingsService.GetAsync(ct).ConfigureAwait(false);
                var named = string.IsNullOrWhiteSpace(request.CredentialsId) ? null : request.CredentialsId.Trim();
                var chosen = named ?? Chosen(settings.SpeechToText);
                if (request.Enabled)
                {
                    // None named: the one already chosen while it can still transcribe, otherwise the first.
                    if (named is null && !usable.Any(c => string.Equals(c.Id, chosen, StringComparison.OrdinalIgnoreCase)))
                        chosen = usable.FirstOrDefault()?.Id;
                    if (chosen is null || !usable.Any(c => string.Equals(c.Id, chosen, StringComparison.OrdinalIgnoreCase)))
                        return ApiError(StatusCodes.Status400BadRequest, "voice_connection_unusable", "Voice dictation needs an OpenAI connection that holds a key: add one in Credentials, then choose it here.", $"Credentials '{chosen}' are not an OpenAI connection with a key.");
                }

                settings.SpeechToText.Enabled = request.Enabled;
                if (chosen is not null)
                    settings.SpeechToText.CredentialsId = chosen;
                await settingsService.SaveAsync(settings, ct).ConfigureAwait(false);
                return Results.Ok(await ChoiceAsync(settings.SpeechToText, credentials, ct).ConfigureAwait(false));
            }
        )
            .WithSummary("Turn voice dictation on or off, and choose its connection");

        return routes;
    }

    // The value an unset setting carries.
    private const string Unset = "invalid_credential_id";

    private static string? Chosen(SpeechToTextSettings settings) =>
        string.IsNullOrWhiteSpace(settings.CredentialsId) || string.Equals(settings.CredentialsId, Unset, StringComparison.OrdinalIgnoreCase) ? null : settings.CredentialsId;

    // Whisper is OpenAI's: only an OpenAI connection with a key can transcribe, the one of the models or the one of the images (an
    // installation that set dictation before this choice existed often named the latter).
    private static readonly string[] OpenAiTemplates = ["openai", "openai_image"];

    private static async Task<IReadOnlyList<VoiceConnection>> UsableAsync(CredentialsService credentials, CancellationToken ct) =>
        [.. (await credentials.GetAllAsync(ct).ConfigureAwait(false))
            .Where(c => OpenAiTemplates.Contains(c.TemplateId, StringComparer.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(c.GetField("api_key")))
            .Select(c => new VoiceConnection(c.Id, c.Name, c.TemplateId.ToLowerInvariant()))];

    private static async Task<VoiceChoice> ChoiceAsync(SpeechToTextSettings settings, CredentialsService credentials, CancellationToken ct)
    {
        var usable = await UsableAsync(credentials, ct).ConfigureAwait(false);
        var chosen = Chosen(settings);
        var inUse = chosen is null ? null : usable.FirstOrDefault(c => string.Equals(c.Id, chosen, StringComparison.OrdinalIgnoreCase));
        return new VoiceChoice(settings.Enabled && inUse is not null, chosen, settings.Enabled && chosen is not null && inUse is null, usable);
    }

    private static async Task<bool> IsConfiguredAsync(SpeechToTextSettings settings, CredentialsService credentials, CancellationToken ct) =>
        (await ChoiceAsync(settings, credentials, ct).ConfigureAwait(false)).Enabled;
}

/// <summary>Voice dictation on or off, and the connection that transcribes (empty: the one already chosen, or the first).</summary>
public sealed record VoiceSettingsRequest(bool Enabled, string? CredentialsId = null);

/// <summary>An OpenAI connection that holds a key: one that can transcribe.</summary>
public sealed record VoiceConnection(string Id, string Name, string Provider);

/// <summary>
/// Whether the mic is offered (on, with a connection that can transcribe), the connection chosen, whether it was turned on but its
/// connection is gone or has no key any more, and the connections that can be chosen.
/// </summary>
public sealed record VoiceChoice(bool Enabled, string? CredentialsId, bool ChosenUnusable, IReadOnlyList<VoiceConnection> Choices);
