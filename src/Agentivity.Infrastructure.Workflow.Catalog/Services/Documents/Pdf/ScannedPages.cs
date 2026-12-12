using SkiaSharp;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.Documents.Pdf;

/// <summary>A page of a PDF that holds no text, as the image it is (its number from 1, the image as JPEG or PNG).</summary>
public sealed record ScannedPage(int Number, byte[] Image, string MimeType);

/// <summary>
/// The pages of a PDF that hold no text, as images: a scan, a photo of a contract saved as a PDF. A scanner writes each page as one
/// image (most often a JPEG): that image is the page, taken as it is, without drawing the PDF (no browser, nothing native). A page
/// with text is read as text; a page with neither is left out. What the images say is read by a model that sees images.
/// </summary>
public static class ScannedPages
{
    /// <summary>The most pages of a scan read at once: what a model is given in one message, in reason.</summary>
    public const int MaxPages = 20;

    // A page with fewer words than this holds no text to speak of: a scan with a stamp, a page number.
    private const int FewWords = 3;

    /// <summary>The pages of <paramref name="pdf"/> without text, as images; the first <see cref="MaxPages"/> of them.</summary>
    public static IReadOnlyList<ScannedPage> Of(byte[] pdf)
    {
        ArgumentNullException.ThrowIfNull(pdf);
        var pages = new List<ScannedPage>();
        try
        {
            using var document = PdfDocument.Open(pdf);
            foreach (var page in document.GetPages())
            {
                if (pages.Count >= MaxPages)
                    break;
                if (page.GetWords().Count() >= FewWords)
                    continue;
                if (LargestImage(page) is { } image)
                    pages.Add(image with { Number = page.Number });
            }
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            return pages;
        }

        return pages;
    }

    /// <summary>How many pages <paramref name="pdf"/> has; 0 when it cannot be read.</summary>
    public static int PageCount(byte[] pdf)
    {
        try
        {
            using var document = PdfDocument.Open(pdf);
            return document.NumberOfPages;
        }
        catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
        {
            return 0;
        }
    }

    // The page as its largest image, in a type every reader knows: the JPEG a scanner wrote as it is, anything else as PNG.
    private static ScannedPage? LargestImage(Page page)
    {
        foreach (var image in page.GetImages().OrderByDescending(i => (long)i.WidthInSamples * i.HeightInSamples))
        {
            if (image.WidthInSamples < 200 || image.HeightInSamples < 200)
                return null;

            var raw = image.RawBytes.ToArray();
            using (var codec = SKCodec.Create(new SKMemoryStream(raw)))
            {
                if (codec is not null && codec.EncodedFormat == SKEncodedImageFormat.Jpeg)
                    return new ScannedPage(0, raw, "image/jpeg");
            }

            if (image.TryGetPng(out var png) && png is { Length: > 0 })
                return new ScannedPage(0, png, "image/png");
        }

        return null;
    }
}
