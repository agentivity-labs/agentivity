using Agentivity.Infrastructure.Core.ImageGeneration;
using Agentivity.Infrastructure.Options;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Options;
using CredentialModel = Agentivity.Domain.Credentials.Credentials;

namespace Agentivity.Infrastructure.Agentic.Library;

/// <summary>What a cover is drawn from: what the Template is, in the author's words.</summary>
public sealed record TemplateCoverBrief(string Name, string? Tagline, string? Description, string? Accent = null, string? Quality = null, int? Variation = null);

/// <summary>A cover picture ready to embed: <c>data:image/webp;base64,...</c>, at most <see cref="TemplateExporter.MaxCoverBytes"/> bytes.</summary>
public sealed record TemplateCover(string DataUri, long SizeBytes);

/// <summary>A connection a cover can be drawn with: one that leads to OpenAI and holds a key.</summary>
public sealed record TemplateCoverConnection(string Id, string Name);

public sealed class TemplateCoverException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>
/// Draws the cover picture of a Template with the image model the user is connected to (an OpenAI connection, or the server's own
/// key). Every cover is drawn in the same house style — <see cref="Style"/> — so the Templates of a catalog look like one family
/// and sit well on the Agentivity site (a rich colored ground, bold flat shapes with deep navy details, simple characters); only the subject changes. The subject is what the
/// Template CHANGES, as a before and an after (a pile of CVs becoming three chosen ones), so the covers say at a glance what each one is for.
/// </summary>
public sealed class TemplateCoverGenerator(IImageGenerationClient images, CredentialsService credentials, IOptions<OpenAIImageOptions> options)
{
    /// <summary>The look shared by every Template cover. Change it here and all new covers follow.</summary>
    public const string Style =
        "A vibrant, joyful flat vector editorial illustration for a software catalog card, landscape 3:2, in the visual language of the Agentivity website. "
        + "The whole frame is filled by an opaque background of one rich, saturated color (given below as the GROUND), with a few large soft shapes in lighter and darker tones of it for depth; never transparent, never a checkerboard, never grey. "
        + "Clean rounded geometry, crisp edges, bold saturated fills (coral #FF6B5B, sunflower #FFC83D, mint #00C896, cyan #00CFFF, violet #6D00F5, white) with deep navy (#0D1B35) for outlines and small details. "
        + "Soft shadows, warm light, strong contrast, full of clear detail, everything drawn large so it fills most of the frame. "
        + "People are simple, friendly stylized characters with rounded bodies and minimal features (no detailed faces), with clear, lively body language. "
        + "No text, no letters, no numbers, no logos, no photo realism.";

    /// <summary>
    /// How the story is staged. One is picked from the name of the Template (and the number of the attempt), so two Templates do not
    /// share the same layout and "draw again" gives another one. Each reads from the problem to what it becomes.
    /// </summary>
    private static readonly string[] Compositions =
    [
        "Staging: the frame split by a bold diagonal, the BEFORE at the bottom left, the AFTER larger at the top right, a bright ribbon of light crossing from one to the other.",
        "Staging: a winding path from left to right, the BEFORE at its start, the AFTER at its end, small helpful sparks travelling along it.",
        "Staging: the BEFORE small and grey-toned on the left, the AFTER big, bright and colorful in the center-right, a sweeping arrow-shaped swoosh between them.",
        "Staging: a big rounded window in the center showing the AFTER, the BEFORE spilling out on the left edge and being sorted as it enters the window.",
        "Staging: two connected rounded platforms, the BEFORE on a lower one on the left, the AFTER on a higher one on the right, a little bridge between them.",
        "Staging: a conveyor of light from left to right, the BEFORE going in messy on the left, the AFTER coming out neat and finished on the right.",
    ];

    /// <summary>
    /// What the picture is about: what the Template changes. The problem it takes away on one side, the result it gives on the other,
    /// and a person relieved by it, so the cover says what the Template is for, not only what it is about.
    /// </summary>
    private const string Subject =
        "SUBJECT: tell, in one picture, what the use case described below CHANGES for the person who uses it, as a BEFORE and an AFTER. "
        + "BEFORE: the concrete problem it takes away, drawn with real-world objects of that theme (an overflowing pile, a tangle, a long queue, a clock running out) and a stressed or overwhelmed character. "
        + "AFTER: the concrete result it gives, the same objects now sorted, checked, delivered or done, and the same character relaxed, pleased or celebrating. "
        + "(Examples: recruiting is a toppling pile of CV sheets and a buried recruiter, becoming three CVs with a gold check mark handed to a smiling recruiter; customer support is an inbox overflowing with angry speech bubbles, becoming calm replies sent and a happy customer; "
        + "a travel planner is a mess of tickets, maps and receipts, becoming a neat itinerary, a suitcase and a palm-tree beach with a relaxed traveller; invoicing is a heap of crumpled receipts, becoming a filed invoice, a coin stack and a satisfied accountant.) "
        + "The AFTER is the larger, brighter and happier part. Do NOT draw an org chart, nodes, hexagons, robots, computers or screens unless the theme itself is about them.";

    /// <summary>The named grounds of the picture (an author may also give any color as #RRGGBB); the house style stays the same.</summary>
    public static readonly IReadOnlyDictionary<string, string> Accents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["navy"] = "a deep royal blue (#1E3A8A blending into #2F5BD3)",
        ["yellow"] = "a warm sunflower yellow (#FFC83D blending into #FFB020)",
        ["lavender"] = "a vivid violet (#6D00F5 blending into #8B5CF6)",
        ["sage"] = "a fresh mint green (#00B386 blending into #00C896)",
        ["sky"] = "a bright cyan blue (#00A8E8 blending into #00CFFF)",
        ["coral"] = "a warm coral (#FF6B5B blending into #FF8A65)",
        ["orange"] = "a bright tangerine orange (#FF7A00 blending into #FF9A3C)",
        ["pink"] = "a vivid raspberry pink (#E91E8C blending into #FF4FA3)",
    };

    /// <summary>The ground when the author picks none: the deep blue of the Agentivity site.</summary>
    public const string DefaultAccent = "navy";

    /// <summary>The detail levels an author can pick, as the image model names them.</summary>
    public static readonly IReadOnlyList<string> Qualities = ["low", "medium", "high"];

    private const int MaxAttempts = 3;
    private static readonly int[] CompressionSteps = [70, 45, 25];

    /// <summary>The prompt for a Template: the shared style, then the subject the picture should suggest.</summary>
    public static string BuildPrompt(TemplateCoverBrief brief)
    {
        var about = string.Join(". ", new[] { brief.Name, brief.Tagline, brief.Description }.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t!.Trim()));
        if (about.Length > 500)
        {
            about = about[..500];
        }

        var ground = Ground(brief.Accent);
        var composition = Compositions[(Stable(brief.Name) + Math.Max(0, brief.Variation ?? 0)) % Compositions.Length];
        return $"{Style} GROUND: {ground}. {Subject} {composition} USE CASE: {about}.";
    }

    // The ground asked for: any color by its hex code (#RRGGBB), or one of the named ones; the blue of the site otherwise.
    private static string Ground(string? accent)
    {
        var given = accent?.Trim();
        if (given is { Length: 7 } && given[0] == '#' && given.Skip(1).All(Uri.IsHexDigit))
        {
            return $"the exact color {given.ToUpperInvariant()}, a rich saturated version of it filling the frame";
        }

        return given is not null && Accents.TryGetValue(given, out var named) ? named : Accents[DefaultAccent];
    }

    // A hash that does not change between runs, unlike string.GetHashCode.
    private static int Stable(string text)
    {
        var hash = 17;
        foreach (var c in text.Trim().ToLowerInvariant())
        {
            hash = unchecked((hash * 31) + c);
        }

        return Math.Abs(hash % 10_000);
    }

    /// <summary>What to say when nothing can draw: the author needs an OpenAI account.</summary>
    public const string NeedsOpenAiAccount = "Drawing a cover needs an OpenAI account: add a connection to OpenAI (api.openai.com) in Administration > Credentials.";

    // Where a connection of an OpenAI type leads when it names no address.
    private const string OpenAiAddress = "https://api.openai.com/v1";
    private static readonly string[] OpenAiTypes = ["openai", "openai_image"];

    /// <summary>Whether a cover can be drawn: a connection that leads to OpenAI, or a key in the server's own configuration.</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken cancellationToken = default) => (await ConnectionsAsync(cancellationToken).ConfigureAwait(false)).Count > 0 || !string.IsNullOrWhiteSpace(options.Value.ApiKey);

    /// <summary>
    /// The connections a cover can be drawn with, whatever their type: those whose address is OpenAI's (api.openai.com) and that hold
    /// a key. The type of a connection says the format it speaks, not who answers: one of an OpenAI type may lead to another service.
    /// </summary>
    public async Task<IReadOnlyList<TemplateCoverConnection>> ConnectionsAsync(CancellationToken cancellationToken = default)
    {
        var all = await credentials.GetAllAsync(cancellationToken).ConfigureAwait(false);
        return [.. all.Where(LeadsToOpenAi).Select(c => new TemplateCoverConnection(c.Id, c.Name))];
    }

    private static bool LeadsToOpenAi(CredentialModel credential)
    {
        if (string.IsNullOrWhiteSpace(credential.GetField("api_key")))
            return false;
        var address = credential.GetField("base_url")?.Trim();
        if (string.IsNullOrEmpty(address))
            address = OpenAiTypes.Contains(credential.TemplateId, StringComparer.OrdinalIgnoreCase) ? OpenAiAddress : null;
        return Uri.TryCreate(address, UriKind.Absolute, out var uri) && string.Equals(uri.Host, "api.openai.com", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Draws the cover with the connection <paramref name="credentialId"/> (one of <see cref="ConnectionsAsync"/>), or, when none is
    /// given, the first of them, or else the server's own key.
    /// </summary>
    public async Task<TemplateCover> GenerateAsync(TemplateCoverBrief brief, string? credentialId = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(brief.Name))
        {
            throw new TemplateCoverException("name_required", "Give the Template a name first: the picture is drawn from it.");
        }

        var usable = await ConnectionsAsync(cancellationToken).ConfigureAwait(false);
        TemplateCoverConnection? credential;
        if (!string.IsNullOrWhiteSpace(credentialId))
        {
            credential = usable.FirstOrDefault(c => c.Id == credentialId);
            if (credential is null)
            {
                var named = (await credentials.GetAllAsync(cancellationToken).ConfigureAwait(false)).FirstOrDefault(c => c.Id == credentialId)?.Name ?? credentialId;
                throw new TemplateCoverException("not_an_openai_connection", $"The connection \"{named}\" does not lead to OpenAI (api.openai.com), or holds no key: a cover is drawn by OpenAI's image model.");
            }
        }
        else
        {
            credential = usable.FirstOrDefault();
        }

        if (credential is null && string.IsNullOrWhiteSpace(options.Value.ApiKey))
        {
            throw new TemplateCoverException("no_image_provider", NeedsOpenAiAccount);
        }

        var quality = brief.Quality is { } q && Qualities.Contains(q, StringComparer.OrdinalIgnoreCase) ? q.ToLowerInvariant() : "medium";
        var prompt = BuildPrompt(brief);
        for (var attempt = 0; attempt < MaxAttempts; attempt++)
        {
            var result = await images
                .GenerateAsync(
                    new ImageGenerationRequest
                    {
                        Prompt = prompt,
                        CredentialsId = credential?.Id,
                        Size = "1536x1024",
                        Quality = quality,
                        Background = "opaque",
                        Count = 1,
                        OutputCompression = CompressionSteps[attempt],
                    },
                    cancellationToken
                )
                .ConfigureAwait(false);

            if (!result.Success)
            {
                throw new TemplateCoverException("generation_failed", result.Error ?? "The picture could not be drawn.");
            }

            var image = result.Images.FirstOrDefault();
            if (image is null || image.Metadata?.ContainsKey("placeholder") == true)
            {
                throw new TemplateCoverException("no_image_provider", "No image model answered: check the OpenAI connection.");
            }

            // A cover travels inside the file: draw again, more compressed, when it is too heavy.
            if (image.Data.Length <= TemplateExporter.MaxCoverBytes)
            {
                return new TemplateCover($"data:{image.MimeType};base64,{Convert.ToBase64String(image.Data)}", image.Data.Length);
            }
        }

        throw new TemplateCoverException("cover_too_large", $"The picture stays above {TemplateExporter.MaxCoverBytes / 1024} KB. Try again, or choose a picture of your own.");
    }
}
