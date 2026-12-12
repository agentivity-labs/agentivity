using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Agentivity.Infrastructure.Options;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Agentivity.Infrastructure.Core.ImageGeneration;

/// <summary>
/// Image generation through the OpenAI images API, at OpenAI or at any provider that speaks it (Recraft, a gateway): the
/// connection says where to ask and with which key. OpenAI's own settings (quality, format, moderation) go to OpenAI only, and an
/// answer is read as images in base64 or as addresses to fetch.
/// </summary>
public sealed class OpenAIImageClient : IImageGenerationClient
{
    private readonly HttpClient _httpClient;
    private readonly OpenAIImageOptions _options;
    private readonly CredentialsService _credentialsService;
    private readonly ILogger<OpenAIImageClient> _logger;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public OpenAIImageClient(HttpClient httpClient, IOptions<OpenAIImageOptions> options, CredentialsService credentialsService, ILogger<OpenAIImageClient> logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _options = options?.Value ?? new OpenAIImageOptions();
        _credentialsService = credentialsService ?? throw new ArgumentNullException(nameof(credentialsService));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string ProviderName => "OpenAI";

    public async ValueTask<ImageGenerationResult> GenerateAsync(ImageGenerationRequest request, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(request.Prompt))
        {
            return ImageGenerationResult.Fail("Prompt is required");
        }

        // The connection says where to ask and with which key; without one, the server's own key goes to the configured address.
        string? apiKey = null;
        var endpoint = _options.Endpoint;
        if (!string.IsNullOrWhiteSpace(request.CredentialsId))
        {
            var credentials = await _credentialsService.GetByIdAsync(request.CredentialsId, cancellationToken);
            // A connection named that is not there says so: drawing nothing, or with the server's key, would look like it worked.
            if (credentials is null)
                return ImageGenerationResult.Fail($"The connection '{request.CredentialsId}' of the image model step does not exist in this workspace: choose one of yours on that step.");

            apiKey = credentials.GetField("api_key");
            if (credentials.GetField("base_url")?.Trim().TrimEnd('/') is { Length: > 0 } baseUrl)
            {
                endpoint = baseUrl + "/images/generations";
            }
            else if (credentials.TemplateId == "recraft")
            {
                endpoint = "https://external.api.recraft.ai/v1/images/generations";
            }

            _logger.LogDebug("Using API key from credentials: {CredentialsId}", request.CredentialsId);
        }
        else
        {
            // No connection chosen: the server's own key, when it has one.
            apiKey = _options.ApiKey;
        }

        if (string.IsNullOrWhiteSpace(apiKey))
        {
            _logger.LogWarning("No API key for image generation");
            return ImageGenerationResult.Fail(string.IsNullOrWhiteSpace(request.CredentialsId)
                ? "No connection is chosen on the image model step: choose one with an API key."
                : "The connection of the image model step has no API key: add it to the connection.");
        }

        // Check if already cancelled before starting
        if (cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning("Image generation cancelled before starting");
            return ImageGenerationResult.Fail("Operation was cancelled before starting");
        }

        var stopwatch = Stopwatch.StartNew();
        var provider = ProviderOf(endpoint);
        var atOpenAI = provider == "OpenAI";

        // Create a timeout-based CancellationTokenSource linked to the incoming token
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(_options.TimeoutSeconds));

        try
        {
            _logger.LogInformation("Starting OpenAI image generation: count={Count}, quality={Quality}, size={Size}, timeout={Timeout}s", request.Count, request.Quality, request.Size, _options.TimeoutSeconds);

            var payload = new Dictionary<string, object>
            {
                ["prompt"] = WithStyle(request.Prompt, request.Style),
                ["n"] = Math.Clamp(request.Count, 1, 10),
            };
            // Recraft draws its own sizes: a shape it knows ("3:2"), or none, for one read from the description.
            if (provider != "Recraft")
                payload["size"] = MapSize(request.Size);
            else if (RecraftSizeOf(request.Size) is { } recraftSize)
                payload["size"] = recraftSize;
            if (atOpenAI)
            {
                payload["model"] = ModelOf(request.Model);
                payload["quality"] = MapQuality(request.Quality);
                payload["output_format"] = "webp";
                payload["moderation"] = "low";
            }
            else if (request.Model?.Trim() is { Length: > 0 } model)
            {
                // Another provider has models of its own: the one named is sent as it is, none leaves its own default.
                payload["model"] = model;
            }

            if (!string.IsNullOrWhiteSpace(request.Background))
            {
                payload["background"] = request.Background;
            }

            if (atOpenAI && request.OutputCompression is { } compression)
            {
                payload["output_compression"] = Math.Clamp(compression, 0, 100);
            }

            foreach (var (name, value) in request.ExtraParameters ?? new Dictionary<string, JsonElement>())
                payload[name] = value;

            var jsonPayload = JsonSerializer.Serialize(payload);
            _logger.LogDebug("OpenAI request payload: {Payload}", jsonPayload);

            var content = new StringContent(jsonPayload, Encoding.UTF8, "application/json");

            _logger.LogDebug("Sending request to OpenAI endpoint: {Endpoint}", endpoint);

            // Create request with Authorization header
            using var requestMessage = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = content };
            requestMessage.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);

            var response = await _httpClient.SendAsync(requestMessage, timeoutCts.Token).ConfigureAwait(false);

            stopwatch.Stop();
            _logger.LogInformation("OpenAI responded in {ElapsedMs}ms with status {StatusCode}", stopwatch.ElapsedMilliseconds, response.StatusCode);

            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                _logger.LogError("OpenAI image generation failed: {StatusCode} - {Body}", response.StatusCode, responseBody);

                // Extract error message from response body if possible
                var errorMessage = ExtractErrorMessage(responseBody);
                return ImageGenerationResult.Fail($"{provider} API error: {response.StatusCode} - {errorMessage}");
            }

            var result = JsonSerializer.Deserialize<OpenAIImageResponse>(responseBody, JsonOptions);
            if (result?.Data is null || result.Data.Count == 0)
            {
                return ImageGenerationResult.Fail($"No images returned from {provider}");
            }

            var images = new List<GeneratedImage>();
            foreach (var item in result.Data)
            {
                if (!string.IsNullOrWhiteSpace(item.B64Json))
                {
                    var bytes = Convert.FromBase64String(item.B64Json);
                    images.Add(new GeneratedImage { Data = bytes, MimeType = MimeTypeOf(bytes, atOpenAI ? "image/webp" : "image/png"), RevisedPrompt = item.RevisedPrompt });
                }
                else if (Uri.TryCreate(item.Url, UriKind.Absolute, out var address) && (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp))
                {
                    // A provider that answers with an address (Recraft does): the image is fetched now, the address does not last.
                    using var fetched = await _httpClient.GetAsync(address, timeoutCts.Token).ConfigureAwait(false);
                    if (!fetched.IsSuccessStatusCode)
                    {
                        return ImageGenerationResult.Fail($"{provider} gave an image that could not be fetched: {fetched.StatusCode}");
                    }

                    var bytes = await fetched.Content.ReadAsByteArrayAsync(timeoutCts.Token).ConfigureAwait(false);
                    images.Add(new GeneratedImage { Data = bytes, MimeType = MimeTypeOf(bytes, fetched.Content.Headers.ContentType?.MediaType ?? "image/png"), RevisedPrompt = item.RevisedPrompt });
                }
            }

            if (images.Count == 0)
            {
                return ImageGenerationResult.Fail($"{provider} answered with no image it could read");
            }

            _logger.LogInformation("Generated {Count} image(s) with {Provider} in {ElapsedMs}ms", images.Count, provider, stopwatch.ElapsedMilliseconds);

            return ImageGenerationResult.Ok(images);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            // Timeout occurred (not external cancellation)
            stopwatch.Stop();
            _logger.LogWarning("OpenAI image generation timed out after {ElapsedMs}ms. Consider increasing OpenAIImage:TimeoutSeconds in appsettings.json.", stopwatch.ElapsedMilliseconds);
            return ImageGenerationResult.Fail($"Image generation timed out after {_options.TimeoutSeconds} seconds. " + "OpenAI image generation can take 30-90 seconds for high quality.");
        }
        catch (OperationCanceledException)
        {
            // External cancellation requested - rethrow to let workflow handle it
            throw;
        }
        catch (HttpRequestException ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Network error calling OpenAI after {ElapsedMs}ms: {Message}", stopwatch.ElapsedMilliseconds, ex.Message);
            return ImageGenerationResult.Fail($"Network error: {ex.Message}");
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            _logger.LogError(ex, "Error generating image with OpenAI after {ElapsedMs}ms", stopwatch.ElapsedMilliseconds);
            return ImageGenerationResult.Fail($"Image generation failed: {ex.Message}");
        }
    }

    // Who answers, for what it is told and what a failure says: OpenAI itself, or the host of an OpenAI-compatible provider.
    private static string ProviderOf(string endpoint)
    {
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri))
            return "OpenAI";
        if (uri.Host.EndsWith("openai.com", StringComparison.OrdinalIgnoreCase))
            return "OpenAI";
        return uri.Host.EndsWith("recraft.ai", StringComparison.OrdinalIgnoreCase) ? "Recraft" : uri.Host;
    }

    // What the bytes are, read from their first bytes: a provider's word for it, or the default, otherwise.
    private static string MimeTypeOf(byte[] bytes, string fallback)
    {
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return "image/png";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return "image/jpeg";
        if (bytes.Length >= 12 && Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" && Encoding.ASCII.GetString(bytes, 8, 4) == "WEBP")
            return "image/webp";
        if (bytes.Length >= 4 && Encoding.ASCII.GetString(bytes, 0, 4) == "GIF8")
            return "image/gif";
        var head = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 256)).TrimStart();
        if (head.StartsWith("<svg", StringComparison.OrdinalIgnoreCase) || (head.StartsWith("<?xml", StringComparison.OrdinalIgnoreCase) && head.Contains("<svg", StringComparison.OrdinalIgnoreCase)))
            return "image/svg+xml";
        return fallback.StartsWith("image/", StringComparison.OrdinalIgnoreCase) ? fallback : "image/png";
    }

    private static string? RecraftSizeOf(string? size)
    {
        var value = size?.Trim().ToLowerInvariant() ?? string.Empty;
        if (System.Text.RegularExpressions.Regex.IsMatch(value, @"^\d{1,2}:\d{1,2}$") || System.Text.RegularExpressions.Regex.IsMatch(value, @"^\d{2,5}x\d{2,5}$"))
            return value;
        if (value.StartsWith("landscape", StringComparison.Ordinal) || value == "wide")
            return "3:2";
        if (value.StartsWith("portrait", StringComparison.Ordinal))
            return "2:3";
        return value.StartsWith("square", StringComparison.Ordinal) ? "1:1" : null;
    }

    private static string MapSize(string size)
    {
        // OpenAI gpt-image-1 supported sizes:
        // 1024x1024, 1024x1536, 1536x1024, auto
        const string s1024 = "1024x1024";
        const string sLandscape = "1536x1024";
        const string sPortrait = "1024x1536";

        var value = size?.Trim().ToLowerInvariant() ?? string.Empty;

        // Friendly aliases
        return value switch
        {
            "landscape_large" or "landscape" or "wide" or "landscape_medium" or "landscape_small" => sLandscape,
            "portrait_large" or "portrait" or "portrait_medium" or "portrait_small" => sPortrait,
            "square_large" or "square" or "square_medium" or "square_small" or "512x512" or "256x256" => s1024,
            "1024x1024" => s1024,
            "1536x1024" => sLandscape,
            "1024x1536" => sPortrait,
            "auto" => "auto",
            // A size the provider names itself (Recraft draws 1365x1024, 1024x1820…) is sent as it is.
            _ when System.Text.RegularExpressions.Regex.IsMatch(value, @"^\d{2,5}x\d{2,5}$") => value,
            _ => s1024,
        };
    }

    private static string ExtractErrorMessage(string responseBody)
    {
        try
        {
            using var doc = JsonDocument.Parse(responseBody);
            if (doc.RootElement.TryGetProperty("error", out var errorElement))
            {
                if (errorElement.TryGetProperty("message", out var messageElement))
                {
                    return messageElement.GetString() ?? responseBody;
                }
            }
            return responseBody;
        }
        catch
        {
            return responseBody;
        }
    }

    // The image models of OpenAI today (gpt-image); a step saved for DALL-E ("dall-e-3") is drawn with the default one.
    private string ModelOf(string? model) =>
        model?.Trim() is { Length: > 0 } chosen && chosen.StartsWith("gpt-image", StringComparison.OrdinalIgnoreCase) ? chosen : _options.DefaultModel;

    // "standard" and "hd" are the qualities of DALL-E: read as those of today.
    private static string MapQuality(string quality)
    {
        return quality.ToLowerInvariant() switch
        {
            "low" => "low",
            "medium" or "standard" => "medium",
            "high" or "hd" => "high",
            _ => "medium",
        };
    }

    private static string WithStyle(string prompt, string? style) => style?.Trim().ToLowerInvariant() switch
    {
        "vivid" => prompt + "\n\nStyle: vivid — saturated colours, strong contrast, dramatic light.",
        "natural" => prompt + "\n\nStyle: natural — realistic colours and soft, true-to-life light.",
        _ => prompt,
    };

    // Response DTOs
    private sealed class OpenAIImageResponse
    {
        public List<OpenAIImageData>? Data { get; set; }
    }

    private sealed class OpenAIImageData
    {
        public string? B64Json { get; set; }
        public string? Url { get; set; }
        public string? RevisedPrompt { get; set; }
    }
}
