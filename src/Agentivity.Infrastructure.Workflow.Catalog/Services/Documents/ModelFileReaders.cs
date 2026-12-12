using Agentivity.Infrastructure.Storage.Files;
using Agentivity.Infrastructure.Workflow.Catalog.Services.Documents.Models;
using SkiaSharp;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.Documents;

/// <summary>
/// What the files given to a model need from this catalog (<see cref="ModelFiles"/>): the readers of documents (the ones of Extract
/// text and Read document), and the image library, to make a photo fit for every model (smaller, upright, JPEG).
/// </summary>
public static class ModelFileReaders
{
    /// <summary>The longest side of an image made fit for a model: what the providers read in full detail.</summary>
    public const int MaxSide = 2048;

    private static readonly IDocumentTextExtractionDispatcher Documents = DefaultDocumentExtraction.CreateDispatcher();

    /// <summary>Gives <see cref="ModelFiles"/> its readers.</summary>
    public static void Install()
    {
        ModelFiles.ReadDocument = ReadAsync;
        ModelFiles.FitImage = Fit;
    }

    private static async ValueTask<DocumentText> ReadAsync(byte[] bytes, string name, string? mimeType, CancellationToken cancellationToken)
    {
        var fileName = Path.HasExtension(name) ? name : name + ExtensionOf(mimeType);
        var read = await Documents.ExtractAsync(new DocumentExtractionRequest(bytes, fileName, mimeType), cancellationToken).ConfigureAwait(false);
        // A scan: its pages without text, as the images they are, for a model that sees them.
        IReadOnlyList<DocumentPage>? pages = fileName.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? [.. Pdf.ScannedPages.Of(bytes).Select(p => new DocumentPage(p.Number, p.Image, p.MimeType))] : null;
        return read.Success ? new DocumentText(read.Markdown is { Length: > 0 } markdown ? markdown : read.Text, null, pages) : new DocumentText(null, read.Error, pages);
    }

    private static string ExtensionOf(string? mimeType) =>
        mimeType?.ToLowerInvariant() switch
        {
            "application/pdf" => ".pdf",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ".docx",
            "text/markdown" => ".md",
            "text/plain" or "text/csv" => ".txt",
            _ => string.Empty,
        };

    /// <summary>The image upright (as the camera held it), its longest side at most <see cref="MaxSide"/>, as JPEG; null when it cannot be read.</summary>
    public static FittedImage? Fit(byte[] bytes)
    {
        using var codec = SKCodec.Create(new SKMemoryStream(bytes));
        if (codec is null)
            return null;
        using var decoded = SKBitmap.Decode(codec);
        if (decoded is null)
            return null;

        using var upright = Upright(decoded, codec.EncodedOrigin);
        var scale = Math.Min(1d, (double)MaxSide / Math.Max(upright.Width, upright.Height));
        var width = Math.Max(1, (int)Math.Round(upright.Width * scale));
        var height = Math.Max(1, (int)Math.Round(upright.Height * scale));
        using var resized = scale < 1 ? upright.Resize(new SKImageInfo(width, height), new SKSamplingOptions(SKCubicResampler.Mitchell)) : null;
        using var image = SKImage.FromBitmap(resized ?? upright);
        foreach (var quality in new[] { 85, 70, 55 })
        {
            using var data = image.Encode(SKEncodedImageFormat.Jpeg, quality);
            if (data is not null && data.Size <= ModelFiles.MaxImageBytes)
                return new FittedImage(data.ToArray(), "image/jpeg");
        }

        return null;
    }

    // A photo taken on its side says so (EXIF): turned as it was taken, else the model sees it lying down.
    private static SKBitmap Upright(SKBitmap bitmap, SKEncodedOrigin origin)
    {
        var (degrees, swap) = origin switch
        {
            SKEncodedOrigin.BottomRight => (180, false),
            SKEncodedOrigin.RightTop => (90, true),
            SKEncodedOrigin.LeftBottom => (270, true),
            _ => (0, false),
        };
        if (degrees == 0)
            return bitmap.Copy();

        var turned = new SKBitmap(swap ? bitmap.Height : bitmap.Width, swap ? bitmap.Width : bitmap.Height);
        using var canvas = new SKCanvas(turned);
        canvas.Translate(turned.Width / 2f, turned.Height / 2f);
        canvas.RotateDegrees(degrees);
        canvas.Translate(-bitmap.Width / 2f, -bitmap.Height / 2f);
        canvas.DrawBitmap(bitmap, 0, 0);
        return turned;
    }
}
