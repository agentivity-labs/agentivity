using System.Text.Json.Nodes;

using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Recraft as an application: what its connection reaches (the account and its API units) and the styles of the account, to choose
/// one rather than copy its id, or make one from images. The drawing itself goes through the AI Image Generator. Names as in
/// Recraft's API reference, read on 2026-11-04 (https://www.recraft.ai/docs/api-reference/styles).
/// </summary>
public static class RecraftOperations
{
    public const string TemplateId = "recraft";
    public const string StyleList = "styles";

    /// <summary>The models a style is made for; it is then used with that model only. Recraft makes a style for V4 Styles when none is said.</summary>
    public static readonly IReadOnlyList<string> StyleModels =
        ["recraftv4_styles", "recraftv4_styles_vector", "recraftv4_styles_pro", "recraftv4_styles_pro_vector", "recraftv4_1", "recraftv4_1_vector", "recraftv4_1_pro", "recraftv4_1_pro_vector", "recraftv3", "recraftv3_vector", "recraftv2", "recraftv2_vector"];

    public const int MaxStyleImages = 10;
    public const long MaxStyleBytes = 64L * 1024 * 1024;
    public const long MaxStyleImageBytes = 20L * 1024 * 1024;

    // One page: Recraft gives all the styles of the account at once.
    private static readonly ConnectorPagination OnePage = new("styles", "next", "cursor", "limit", 500);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "recraft",
        DisplayName = "Recraft",
        CredentialsTemplateId = TemplateId,
        TokenField = "api_key",
        BaseUrl = "https://external.api.recraft.ai/v1",
        ConnectionTest = new ConnectorSessionTest(
            "users/me",
            answer => $"Connected to Recraft{(ConnectorJson.Text(answer?["name"]) is { Length: > 0 } name ? $" as {name}" : "")}: {ConnectorJson.Text(answer?["credits"]) ?? "?"} API units left."
        ),
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = StyleList,
                Path = "styles",
                Pagination = OnePage,
                ValuePath = "id",
                Label = StyleLabel,
            },
        ],
        Resources = [],
    };

    /// <summary>
    /// A style as the list shows it: Recraft keeps no name, so its whole id, as Recraft gives it when the style is made, then its
    /// base style and when it was made (UTC), when Recraft says them.
    /// </summary>
    public static string? StyleLabel(JsonNode item)
    {
        if (ConnectorJson.Text(item["id"]) is not { Length: > 0 } id)
            return null;
        var parts = new List<string> { id };
        if (ConnectorJson.Text(item["style"]) is { Length: > 0 } style)
            parts.Add(style);
        if (DateTimeOffset.TryParse(ConnectorJson.Text(item["creation_time"]), out var at))
            parts.Add($"{at.UtcDateTime:yyyy-MM-dd HH:mm} UTC");
        return string.Join("  ·  ", parts);
    }

    /// <summary>What Recraft would refuse of a style to make, said before anything is sent (and charged).</summary>
    public static void CheckStyle(string model, IReadOnlyList<RecraftStyleImage> images)
    {
        if (!StyleModels.Contains(model))
            throw new ConnectorException($"'{model}' cannot have styles. Choose one of: {string.Join(", ", StyleModels)}.");
        if (images.Count is 0 or > MaxStyleImages)
            throw new ConnectorException($"A style is made from 1 to {MaxStyleImages} images.");

        long total = 0;
        foreach (var image in images)
        {
            if (!image.DataUrl.StartsWith("data:image/png;base64,", StringComparison.OrdinalIgnoreCase)
                && !image.DataUrl.StartsWith("data:image/jpeg;base64,", StringComparison.OrdinalIgnoreCase)
                && !image.DataUrl.StartsWith("data:image/webp;base64,", StringComparison.OrdinalIgnoreCase))
                throw new ConnectorException($"{image.Name} is not a PNG, JPG or WEBP image.");
            var bytes = (image.DataUrl.Length - image.DataUrl.IndexOf(',') - 1) * 3L / 4;
            if (bytes > MaxStyleImageBytes)
                throw new ConnectorException($"{image.Name} is over 20 MB.");
            total += bytes;
        }

        if (total > MaxStyleBytes)
            throw new ConnectorException("The images of a style come to 64 MB at most.");
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;

        string? message = ConnectorJson.Text(reply.Json?["message"]) ?? ConnectorJson.Text(reply.Json?["detail"]) ?? ConnectorJson.Text(reply.Json?["error"]);
        return reply.Status switch
        {
            401 or 403 => "Recraft refused the API key. Check that it is complete and has not been revoked.",
            402 => "The Recraft account has no API units left. Add some in Recraft, under API.",
            429 => "Recraft is limiting this connection. Try again in a moment.",
            _ => message is null ? null : $"Recraft: {message}",
        };
    }
}

/// <summary>One image of a style to make: its name, for what is said of it, and its content as a data URL.</summary>
public sealed record RecraftStyleImage(string Name, string DataUrl);

/// <summary>A style made: its id, its base style and the model it is for.</summary>
public sealed record RecraftStyleMade(string Id, string Style, string Model);

public sealed class RecraftService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(RecraftOperations.Definition, credentialsService, httpClientFactory, logger, configuration)
{
    /// <summary>
    /// Makes a style from 1 to 10 images (PNG, JPG or WEBP, 64 MB in all), for <paramref name="model"/>. Recraft charges it
    /// (about $0.005). <paramref name="style"/> and <paramref name="match"/> left empty take Recraft's own defaults.
    /// </summary>
    public async Task<RecraftStyleMade> CreateStyleAsync(string credentialsId, string model, string? style, string? match, IReadOnlyList<RecraftStyleImage> images, CancellationToken cancellationToken)
    {
        RecraftOperations.CheckStyle(model, images);

        var body = new JsonObject { ["model"] = model, ["image_urls"] = new JsonArray([.. images.Select(i => (JsonNode)i.DataUrl)]) };
        if (!string.IsNullOrWhiteSpace(style))
            body["style"] = style.Trim();
        if (!string.IsNullOrWhiteSpace(match))
            body["match"] = match.Trim();

        ConnectorSession session = await OpenAsync(credentialsId, cancellationToken).ConfigureAwait(false);
        // Not sent twice: a second call would make, and charge, a second style.
        JsonNode? answer = await session.SendAsync(HttpMethod.Post, "styles", null, body, retryAll: false, cancellationToken).ConfigureAwait(false);
        var id = ConnectorJson.Text(answer?["id"]) is { Length: > 0 } made ? made : throw new ConnectorException("Recraft made the style but gave no id.");
        return new RecraftStyleMade(id, ConnectorJson.Text(answer?["style"]) ?? style ?? "", model);
    }
}
