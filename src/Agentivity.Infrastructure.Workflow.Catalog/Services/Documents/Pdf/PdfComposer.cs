using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using HtmlAgilityPack;
using Markdig;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Shapes;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;
using SkiaSharp;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.Documents.Pdf;

/// <summary>What a PDF is made of: a title, its text (Markdown, or simple HTML), the brand (a logo, a color), the page.</summary>
/// <param name="Images">The images the text names (by their id, their name or their address), as the files they are; and those it does not name, placed at the end.</param>
public sealed record PdfRequest(
    string? Title,
    string Content,
    IReadOnlyList<PdfImage> Images,
    PdfImage? Logo = null,
    string? AccentColor = null,
    string? PageSize = null,
    string? Footer = null
);

/// <param name="Keys">What the text may call it by: its id, its name, its address.</param>
/// <param name="Named">Whether the text names it, or it only comes with the request (it is then placed at the end).</param>
public sealed record PdfImage(IReadOnlyList<string> Keys, string Caption, byte[] Bytes, bool Named = true);

public sealed record PdfResult(byte[] Bytes, int Pages);

/// <summary>A PDF that cannot be made as asked, said plainly: the step that makes it stops.</summary>
public sealed class PdfCompositionException(string message) : InvalidOperationException(message);

/// <summary>
/// Lays out a report as a PDF, on the server, without a browser (MigraDoc and PDFsharp, MIT): the Markdown is read as HTML (Markdig),
/// and the HTML (headings, paragraphs, bold and italics, lists, tables, images, quotes, code, rules) is placed on A4 or Letter pages,
/// in HankenGrotesk (the font goes with the service: a server may have none), the headings and the tables in the brand's color, a
/// logo at the top of each page, the page number at the bottom. A photo is turned upright and made light before it is placed.
/// </summary>
public static partial class PdfComposer
{
    /// <summary>The most characters of text a PDF is made from.</summary>
    public const int MaxContentChars = 500_000;

    /// <summary>The most images in one PDF.</summary>
    public const int MaxImages = 100;

    private const string FontFamily = "HankenGrotesk";
    private static readonly Color Ink = new(0x1f, 0x29, 0x37);
    private static readonly Color Muted = new(0x6b, 0x72, 0x80);
    private static readonly Color Rule = new(0xd1, 0xd5, 0xdb);
    private static readonly Color Soft = new(0xf3, 0xf4, 0xf6);
    private static readonly Color DefaultAccent = new(0x1e, 0x3a, 0x8a);

    private static readonly MarkdownPipeline Markdown = new MarkdownPipelineBuilder().UsePipeTables().UseGridTables().UseAutoLinks().UseEmphasisExtras().Build();
    private static readonly Lock FontsLock = new();

    /// <summary>The PDF of <paramref name="request"/>.</summary>
    public static PdfResult Compose(PdfRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Content.Length > MaxContentChars)
            throw new PdfCompositionException($"The text is too long for one PDF: {request.Content.Length:N0} characters, {MaxContentChars:N0} at most.");
        if (request.Images.Count > MaxImages)
            throw new PdfCompositionException($"A PDF takes {MaxImages} images at most; {request.Images.Count} were given.");

        UseFonts();
        var accent = ColorOf(request.AccentColor);
        var document = new Document();
        document.Info.Title = request.Title ?? string.Empty;
        DefineStyles(document, accent);

        var section = document.AddSection();
        var setup = document.DefaultPageSetup.Clone();
        var format = PageFormatOf(request.PageSize);
        setup.PageFormat = format;
        PageSetup.GetPageSize(format, out var width, out var height);
        setup.PageWidth = width;
        setup.PageHeight = height;
        setup.TopMargin = Unit.FromCentimeter(request.Logo is null ? 2.2 : 3);
        setup.BottomMargin = Unit.FromCentimeter(2.2);
        setup.LeftMargin = Unit.FromCentimeter(2.2);
        setup.RightMargin = Unit.FromCentimeter(2.2);
        setup.HeaderDistance = Unit.FromCentimeter(1.1);
        setup.FooterDistance = Unit.FromCentimeter(1);
        section.PageSetup = setup;

        var page = new Page(width.Point - setup.LeftMargin.Point - setup.RightMargin.Point, height.Point - setup.TopMargin.Point - setup.BottomMargin.Point);
        var images = new Images(request.Images, page);

        if (request.Logo is { } logo)
        {
            var header = section.Headers.Primary.AddParagraph();
            header.Format.Alignment = ParagraphAlignment.Left;
            var placed = header.AddImage(images.Source(logo));
            placed.LockAspectRatio = true;
            placed.Height = Unit.FromCentimeter(1.1);
        }

        var footer = section.Footers.Primary.AddParagraph();
        footer.Style = StyleNames.Footer;
        footer.Format.TabStops.AddTabStop(Unit.FromPoint(page.Width), TabAlignment.Right);
        if (!string.IsNullOrWhiteSpace(request.Footer))
        {
            footer.AddText(request.Footer.Trim());
            footer.AddTab();
        }

        footer.AddPageField();
        footer.AddText(" / ");
        footer.AddNumPagesField();

        if (!string.IsNullOrWhiteSpace(request.Title))
            section.AddParagraph(request.Title.Trim(), "Title");

        var root = HtmlOf(request.Content);
        var writer = new Writer(images, accent, page);
        writer.Blocks(root.DocumentNode, new SectionBlocks(section), 0);

        var rest = request.Images.Where(i => !i.Named && !images.Placed.Contains(i)).ToList();
        if (rest.Count > 0)
        {
            foreach (var image in rest)
            {
                writer.Image(new SectionBlocks(section), image, image.Caption);
            }
        }

        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        var pages = renderer.PdfDocument.PageCount;
        using var output = new MemoryStream();
        renderer.PdfDocument.Save(output, false);
        return new PdfResult(output.ToArray(), pages);
    }

    /// <summary>The addresses of the images <paramref name="content"/> shows (Markdown or HTML), in their order.</summary>
    public static IReadOnlyList<string> ImageSourcesOf(string content) =>
        HtmlOf(content).DocumentNode.SelectNodes("//img")?.Select(i => i.GetAttributeValue("src", string.Empty)).Where(s => s.Length > 0).ToList() ?? [];

    private static HtmlDocument HtmlOf(string content)
    {
        content = Unfenced(content);
        var root = new HtmlDocument();
        root.LoadHtml(LooksLikeHtml(content) ? content : Markdig.Markdown.ToHtml(content, Markdown));
        return root;
    }

    /// <summary>
    /// The text a model wrapped whole in a block of Markdown or HTML (```markdown … ```), as models often answer: the report, not a
    /// block of code showing it (found on a real run: the whole report was laid out as code, its photos left at the end).
    /// </summary>
    internal static string Unfenced(string content)
    {
        var match = WholeFence().Match(content);
        return match.Success && !match.Groups[1].Value.Contains("\n```", StringComparison.Ordinal) ? match.Groups[1].Value : content;
    }

    [GeneratedRegex(@"^\s*```[ \t]*(?:markdown|md|html)?[ \t]*\r?\n([\s\S]*?)\r?\n[ \t]*```\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex WholeFence();

    // The text is HTML when it starts as HTML does; Markdown otherwise (which may hold some HTML of its own).
    private static bool LooksLikeHtml(string content)
    {
        var start = content.TrimStart();
        return start.StartsWith("<!doctype", StringComparison.OrdinalIgnoreCase) || HtmlStart().IsMatch(start);
    }

    [GeneratedRegex(@"^<(html|body|div|section|article|h[1-6]|p|table|ul|ol|header|main)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlStart();

    private static PageFormat PageFormatOf(string? size) =>
        (size ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "" or "a4" => PageFormat.A4,
            "letter" or "us letter" => PageFormat.Letter,
            "legal" => PageFormat.Legal,
            "a5" => PageFormat.A5,
            "a3" => PageFormat.A3,
            _ => throw new PdfCompositionException($"'{size}' is not a page size: A4, Letter, Legal, A5 or A3."),
        };

    /// <summary>The brand's color from <c>#1e3a8a</c> (or <c>1e3a8a</c>, <c>#13a</c>); the default blue when none is given.</summary>
    internal static Color ColorOf(string? hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
            return DefaultAccent;
        var digits = hex.Trim().TrimStart('#');
        if (digits.Length == 3)
            digits = string.Concat(digits.Select(c => $"{c}{c}"));
        if (digits.Length != 6 || !uint.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
            throw new PdfCompositionException($"'{hex}' is not a color: write it as #1e3a8a.");
        return new Color((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
    }

    private static void DefineStyles(Document document, Color accent)
    {
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = FontFamily;
        normal.Font.Size = 10.5;
        normal.Font.Color = Ink;
        normal.ParagraphFormat.SpaceAfter = Unit.FromPoint(6);
        normal.ParagraphFormat.LineSpacingRule = LineSpacingRule.Multiple;
        normal.ParagraphFormat.LineSpacing = 1.2;

        var title = document.Styles.AddStyle("Title", StyleNames.Normal);
        title.Font.Size = 22;
        title.Font.Bold = true;
        title.Font.Color = accent;
        title.ParagraphFormat.SpaceAfter = Unit.FromPoint(14);

        double[] sizes = [17, 14, 12, 11, 10.5, 10.5];
        for (var level = 1; level <= 6; level++)
        {
            var heading = document.Styles[$"Heading{level}"]!;
            heading.Font.Size = sizes[level - 1];
            heading.Font.Bold = true;
            heading.Font.Color = level <= 2 ? accent : Ink;
            heading.ParagraphFormat.SpaceBefore = Unit.FromPoint(level <= 2 ? 14 : 10);
            heading.ParagraphFormat.SpaceAfter = Unit.FromPoint(6);
            heading.ParagraphFormat.KeepWithNext = true;
        }

        var footer = document.Styles[StyleNames.Footer]!;
        footer.Font.Size = 8.5;
        footer.Font.Color = Muted;

        var caption = document.Styles.AddStyle("Caption", StyleNames.Normal);
        caption.Font.Size = 9;
        caption.Font.Italic = true;
        caption.Font.Color = Muted;
        caption.ParagraphFormat.Alignment = ParagraphAlignment.Center;
        caption.ParagraphFormat.SpaceAfter = Unit.FromPoint(10);

        var code = document.Styles.AddStyle("Code", StyleNames.Normal);
        code.Font.Size = 9;
        code.ParagraphFormat.Shading.Color = Soft;
        code.ParagraphFormat.LeftIndent = Unit.FromPoint(6);
        code.ParagraphFormat.RightIndent = Unit.FromPoint(6);
        code.ParagraphFormat.LineSpacing = 1.05;

        var quote = document.Styles.AddStyle("Quote", StyleNames.Normal);
        quote.Font.Italic = true;
        quote.Font.Color = Muted;
        quote.ParagraphFormat.LeftIndent = Unit.FromPoint(14);
        quote.ParagraphFormat.Borders.Left.Width = 2;
        quote.ParagraphFormat.Borders.Left.Color = accent;
        quote.ParagraphFormat.Borders.DistanceFromLeft = Unit.FromPoint(8);
    }

    // The font of every text: HankenGrotesk, its regular and its bold, an italic leaned. Set once for the whole process.
    private static void UseFonts()
    {
        if (GlobalFontSettings.FontResolver is EmbeddedFonts)
            return;
        lock (FontsLock)
        {
            if (GlobalFontSettings.FontResolver is not EmbeddedFonts)
                GlobalFontSettings.FontResolver = new EmbeddedFonts();
        }
    }

    private sealed class EmbeddedFonts : IFontResolver
    {
        private static readonly Lazy<byte[]> Regular = new(() => Read("HankenGrotesk-Regular.ttf"));
        private static readonly Lazy<byte[]> Bold = new(() => Renamed(Read("HankenGrotesk-Bold.ttf")));

        // The bold file says it is the regular one (its names were left as the variable font's): PDFsharp keeps fonts by their name,
        // so it is given a name of its own, as long as the old one (the bytes of the font do not move).
        private static byte[] Renamed(byte[] font)
        {
            foreach (var (from, to) in new[] { ("HankenGrotesk-Regular", "HankenGrotesk-Bold700"), ("Hanken Grotesk Regular", "Hanken Grotesk Bold700") })
            {
                var was = Encoding.BigEndianUnicode.GetBytes(from);
                var now = Encoding.BigEndianUnicode.GetBytes(to);
                for (var at = font.AsSpan().IndexOf(was); at >= 0; at = font.AsSpan().IndexOf(was))
                {
                    now.CopyTo(font, at);
                }
            }

            return font;
        }

        public FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic) => new(bold ? "HankenGrotesk-Bold" : "HankenGrotesk-Regular", false, italic);

        public byte[]? GetFont(string faceName) => faceName == "HankenGrotesk-Bold" ? Bold.Value : Regular.Value;

        private static byte[] Read(string file)
        {
            var assembly = typeof(PdfComposer).Assembly;
            var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("." + file, StringComparison.Ordinal));
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            return bytes.ToArray();
        }
    }

    private sealed record Page(double Width, double Height);

    // The images of the PDF, as MigraDoc reads them: upright, light, JPEG (or PNG for one with transparency), by what the text calls them.
    private sealed class Images(IReadOnlyList<PdfImage> given, Page page)
    {
        private readonly Dictionary<PdfImage, (string Source, int Width, int Height)> _prepared = [];

        public HashSet<PdfImage> Placed { get; } = [];

        public PdfImage? Find(string? key)
        {
            if (string.IsNullOrWhiteSpace(key))
                return null;
            key = Uri.UnescapeDataString(key.Trim());
            if (key.StartsWith("file:", StringComparison.OrdinalIgnoreCase))
                key = key[5..];
            return given.FirstOrDefault(i => i.Keys.Any(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase)));
        }

        public string Source(PdfImage image) => Prepare(image).Source;

        // Its size on the page: as wide as the text at most, and never taller than a third of it or so: two rooms of a report, each with its photo, fit on a page (one per page on a real run).
        public (double Width, double Height) SizeOf(PdfImage image)
        {
            var (_, width, height) = Prepare(image);
            var w = Math.Min(page.Width, width * 0.75);
            var h = w * height / Math.Max(1, width);
            var most = page.Height * 0.36;
            return h > most ? (most * width / Math.Max(1, height), most) : (w, h);
        }

        private (string Source, int Width, int Height) Prepare(PdfImage image)
        {
            if (_prepared.TryGetValue(image, out var ready))
                return ready;
            var fitted = Fit(image.Bytes) ?? throw new PdfCompositionException($"The image '{image.Caption}' cannot be read: it is not an image, or not one of a known type.");
            return _prepared[image] = ("base64:" + Convert.ToBase64String(fitted.Bytes), fitted.Width, fitted.Height);
        }

        private const int MaxSide = 1800;

        private static (byte[] Bytes, int Width, int Height)? Fit(byte[] bytes)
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
            var final = resized ?? upright;
            using var encoded = SKImage.FromBitmap(final);
            var transparent = final.AlphaType != SKAlphaType.Opaque && codec.EncodedFormat is SKEncodedImageFormat.Png or SKEncodedImageFormat.Webp or SKEncodedImageFormat.Gif;
            using var data = transparent ? encoded.Encode(SKEncodedImageFormat.Png, 100) : encoded.Encode(SKEncodedImageFormat.Jpeg, 82);
            return data is null ? null : (data.ToArray(), final.Width, final.Height);
        }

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

    // Where blocks go: the section (the page), or a cell of a table.
    private interface IBlocks
    {
        Paragraph AddParagraph();
        Image AddImage(string source);
        Table? AddTable();
    }

    private sealed class SectionBlocks(Section section) : IBlocks
    {
        public Paragraph AddParagraph() => section.AddParagraph();

        public Image AddImage(string source) => section.AddImage(source);

        public Table? AddTable() => section.AddTable();
    }

    private sealed class CellBlocks(Cell cell) : IBlocks
    {
        public Paragraph AddParagraph() => cell.AddParagraph();

        public Image AddImage(string source) => cell.AddImage(source);

        public Table? AddTable() => null;
    }

    private readonly record struct Inline(bool Bold = false, bool Italic = false, bool Code = false, bool Link = false, bool Strike = false);

    private sealed class Writer(Images images, Color accent, Page page)
    {
        private static readonly HashSet<string> BlockTags = ["p", "h1", "h2", "h3", "h4", "h5", "h6", "ul", "ol", "table", "blockquote", "pre", "hr", "div", "section", "article", "header", "footer", "main", "figure", "dl", "body", "html"];

        public void Blocks(HtmlNode container, IBlocks target, int depth)
        {
            Paragraph? loose = null;
            foreach (var node in container.ChildNodes)
            {
                var tag = node.Name.ToLowerInvariant();
                if (node.NodeType == HtmlNodeType.Comment || tag is "head" or "script" or "style" or "title")
                    continue;

                if (node.NodeType == HtmlNodeType.Text || !BlockTags.Contains(tag))
                {
                    // Text and inline elements between blocks: one paragraph of their own. An image alone is placed as a block.
                    if (tag == "img")
                    {
                        loose = null;
                        Image(target, node);
                        continue;
                    }

                    if (node.NodeType == HtmlNodeType.Text && string.IsNullOrWhiteSpace(Decode(node.InnerText)) && loose is null)
                        continue;
                    loose ??= target.AddParagraph();
                    Inlines(loose, node, new Inline(), target);
                    continue;
                }

                loose = null;
                switch (tag)
                {
                    case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                        var heading = target.AddParagraph();
                        heading.Style = $"Heading{tag[1]}";
                        InlinesOf(heading, node, new Inline(), target);
                        break;
                    case "p" when node.ChildNodes.All(c => c.Name == "img" || (c.NodeType == HtmlNodeType.Text && string.IsNullOrWhiteSpace(c.InnerText))) && node.ChildNodes.Any(c => c.Name == "img"):
                        // Images alone in a paragraph (Markdown's way): each placed as a block.
                        foreach (var img in node.ChildNodes.Where(c => c.Name == "img"))
                        {
                            Image(target, img);
                        }

                        break;
                    case "p":
                        Paragraph(target, node, null);
                        break;
                    case "ul" or "ol":
                        List(target, node, tag == "ol", depth);
                        break;
                    case "table":
                        Table(target, node);
                        break;
                    case "blockquote":
                        foreach (var paragraph in node.ChildNodes.Any(c => BlockTags.Contains(c.Name)) ? node.ChildNodes.Where(c => c.NodeType == HtmlNodeType.Element) : [node])
                        {
                            Paragraph(target, paragraph, "Quote");
                        }

                        break;
                    case "pre":
                        var code = target.AddParagraph();
                        code.Style = "Code";
                        var lines = Decode(node.InnerText).TrimEnd('\n', '\r').Split('\n');
                        for (var i = 0; i < lines.Length; i++)
                        {
                            if (i > 0)
                                code.AddLineBreak();
                            code.AddText(lines[i].TrimEnd('\r').Replace("\t", "    ", StringComparison.Ordinal));
                        }

                        break;
                    case "hr":
                        var rule = target.AddParagraph();
                        rule.Format.Borders.Bottom.Width = 0.75;
                        rule.Format.Borders.Bottom.Color = Rule;
                        rule.Format.SpaceAfter = Unit.FromPoint(10);
                        break;
                    default:
                        Blocks(node, target, depth);
                        break;
                }
            }
        }

        public void Image(IBlocks target, PdfImage image, string? caption)
        {
            images.Placed.Add(image);
            var (width, height) = images.SizeOf(image);
            var holder = target.AddParagraph();
            holder.Format.Alignment = ParagraphAlignment.Center;
            holder.Format.LineSpacingRule = LineSpacingRule.Single;
            holder.Format.KeepWithNext = !string.IsNullOrWhiteSpace(caption);
            holder.Format.SpaceBefore = Unit.FromPoint(4);
            holder.Format.SpaceAfter = Unit.FromPoint(string.IsNullOrWhiteSpace(caption) ? 10 : 3);
            var placed = holder.AddImage(images.Source(image));
            placed.LockAspectRatio = true;
            placed.Width = Unit.FromPoint(width);
            placed.Height = Unit.FromPoint(height);
            if (!string.IsNullOrWhiteSpace(caption))
            {
                var under = target.AddParagraph();
                under.Style = "Caption";
                under.AddText(caption.Trim());
            }
        }

        private void Image(IBlocks target, HtmlNode img)
        {
            var source = img.GetAttributeValue("src", string.Empty);
            var image = images.Find(source) ?? throw new PdfCompositionException($"The image '{Shorten(source)}' is not one of the files given: name it by the id, the name or the address of a file given with the text.");
            var caption = Decode(img.GetAttributeValue("alt", string.Empty)).Trim();
            Image(target, image, caption.Length > 0 ? caption : null);
        }

        private void Paragraph(IBlocks target, HtmlNode node, string? style)
        {
            var paragraph = target.AddParagraph();
            if (style is not null)
                paragraph.Style = style;
            InlinesOf(paragraph, node, new Inline(), target);
        }

        private void List(IBlocks target, HtmlNode list, bool numbered, int depth)
        {
            var number = list.GetAttributeValue("start", 1);
            foreach (var item in list.ChildNodes.Where(c => c.Name.Equals("li", StringComparison.OrdinalIgnoreCase)))
            {
                var paragraph = target.AddParagraph();
                var indent = 14 + (depth * 14);
                paragraph.Format.LeftIndent = Unit.FromPoint(indent);
                paragraph.Format.FirstLineIndent = Unit.FromPoint(-11);
                paragraph.Format.SpaceAfter = Unit.FromPoint(3);
                paragraph.Format.TabStops.AddTabStop(Unit.FromPoint(indent));
                var checkbox = item.SelectSingleNode("./input[@type='checkbox']") ?? item.SelectSingleNode("./p/input[@type='checkbox']");
                paragraph.AddText(checkbox is not null ? (checkbox.Attributes.Contains("checked") ? "☑" : "☐") : numbered ? $"{number++}." : depth % 2 == 0 ? "•" : "–");
                paragraph.AddTab();
                foreach (var child in item.ChildNodes)
                {
                    var tag = child.Name.ToLowerInvariant();
                    if (tag is "ul" or "ol")
                        List(target, child, tag == "ol", depth + 1);
                    else if (tag == "p")
                        InlinesOf(paragraph, child, new Inline(), target);
                    else if (tag != "input")
                        Inlines(paragraph, child, new Inline(), target);
                }
            }

            if (depth == 0)
                target.AddParagraph().Format.SpaceAfter = Unit.FromPoint(2);
        }

        private void Table(IBlocks target, HtmlNode node)
        {
            var rows = node.SelectNodes(".//tr")?.ToList() ?? [];
            if (rows.Count == 0)
                return;
            var columns = rows.Max(r => r.ChildNodes.Count(c => c.Name is "td" or "th"));
            if (columns == 0)
                return;
            var table = target.AddTable() ?? throw new PdfCompositionException("A table inside a table cannot be laid out: put it after the table.");
            table.Borders.Width = 0.5;
            table.Borders.Color = Rule;
            table.Format.SpaceAfter = Unit.FromPoint(0);
            table.TopPadding = Unit.FromPoint(3);
            table.BottomPadding = Unit.FromPoint(3);
            table.LeftPadding = Unit.FromPoint(5);
            table.RightPadding = Unit.FromPoint(5);
            for (var i = 0; i < columns; i++)
            {
                table.AddColumn(Unit.FromPoint(page.Width / columns));
            }

            foreach (var source in rows)
            {
                var cells = source.ChildNodes.Where(c => c.Name is "td" or "th").ToList();
                var header = cells.Count > 0 && cells.All(c => c.Name == "th");
                var row = table.AddRow();
                if (header)
                {
                    row.HeadingFormat = true;
                    row.Shading.Color = accent;
                    row.Format.Font.Bold = true;
                    row.Format.Font.Color = Colors.White;
                }

                for (var i = 0; i < cells.Count && i < columns; i++)
                {
                    var cell = row.Cells[i];
                    var align = cells[i].GetAttributeValue("align", string.Empty) is { Length: > 0 } given ? given : AlignOf(cells[i].GetAttributeValue("style", string.Empty));
                    var into = new CellBlocks(cell);
                    if (cells[i].ChildNodes.Any(c => BlockTags.Contains(c.Name)))
                    {
                        Blocks(cells[i], into, 0);
                    }
                    else
                    {
                        var paragraph = cell.AddParagraph();
                        paragraph.Format.SpaceAfter = 0;
                        InlinesOf(paragraph, cells[i], new Inline(), into);
                    }

                    foreach (var paragraph in cell.Elements.OfType<Paragraph>())
                    {
                        paragraph.Format.Alignment = align switch
                        {
                            "right" => ParagraphAlignment.Right,
                            "center" => ParagraphAlignment.Center,
                            _ => ParagraphAlignment.Left,
                        };
                    }
                }
            }

            target.AddParagraph().Format.SpaceAfter = Unit.FromPoint(4);
        }

        private static string AlignOf(string style)
        {
            var match = Regex.Match(style, @"text-align\s*:\s*(left|right|center)", RegexOptions.IgnoreCase);
            return match.Success ? match.Groups[1].Value.ToLowerInvariant() : string.Empty;
        }

        private void InlinesOf(Paragraph paragraph, HtmlNode node, Inline inline, IBlocks target)
        {
            foreach (var child in node.ChildNodes)
            {
                Inlines(paragraph, child, inline, target);
            }

            TrimEnd(paragraph);
        }

        private void Inlines(Paragraph paragraph, HtmlNode node, Inline inline, IBlocks target)
        {
            if (node.NodeType == HtmlNodeType.Text)
            {
                var text = Collapse(Decode(node.InnerText));
                if (text.Length == 0)
                    return;
                if (EndsWithSpaceOrEmpty(paragraph))
                    text = text.TrimStart();
                if (text.Length == 0)
                    return;
                // Only what the text asks is set: the rest comes from the paragraph's style (a heading is bold by its own).
                var run = paragraph.AddFormattedText(text);
                if (inline.Bold)
                    run.Bold = true;
                if (inline.Italic)
                    run.Italic = true;
                if (inline.Link)
                {
                    run.Color = accent;
                    run.Underline = Underline.Single;
                }

                if (inline.Code)
                    run.Size = 9.5;
                if (inline.Strike)
                    run.Color = Muted;
                return;
            }

            if (node.NodeType != HtmlNodeType.Element)
                return;

            switch (node.Name.ToLowerInvariant())
            {
                case "strong" or "b":
                    Children(paragraph, node, inline with { Bold = true }, target);
                    break;
                case "em" or "i":
                    Children(paragraph, node, inline with { Italic = true }, target);
                    break;
                case "code" or "kbd" or "samp":
                    Children(paragraph, node, inline with { Code = true }, target);
                    break;
                case "del" or "s" or "strike":
                    Children(paragraph, node, inline with { Strike = true }, target);
                    break;
                case "a" when string.IsNullOrWhiteSpace(node.GetAttributeValue("href", string.Empty)):
                    Children(paragraph, node, inline, target);
                    break;
                case "a":
                    var href = node.GetAttributeValue("href", string.Empty);
                    var linked = paragraph.AddHyperlink(href, HyperlinkType.Web);
                    var shown = Collapse(Decode(node.InnerText)).Trim();
                    var run = linked.AddFormattedText(shown.Length > 0 ? shown : href);
                    run.Color = accent;
                    run.Underline = Underline.Single;
                    if (inline.Bold)
                        run.Bold = true;
                    if (inline.Italic)
                        run.Italic = true;
                    break;
                case "br":
                    paragraph.AddLineBreak();
                    break;
                case "img":
                    // An image in a line of text: placed after it, as a block of its own.
                    Image(target, node);
                    break;
                case "input" or "script" or "style":
                    break;
                default:
                    Children(paragraph, node, inline, target);
                    break;
            }
        }

        private void Children(Paragraph paragraph, HtmlNode node, Inline inline, IBlocks target)
        {
            foreach (var child in node.ChildNodes)
            {
                Inlines(paragraph, child, inline, target);
            }
        }

        private static bool EndsWithSpaceOrEmpty(Paragraph paragraph)
        {
            var last = paragraph.Elements.LastObject;
            return last switch
            {
                null => true,
                FormattedText formatted => formatted.Elements.LastObject is not MigraDoc.DocumentObjectModel.Text text || text.Content.EndsWith(' '),
                MigraDoc.DocumentObjectModel.Text text => text.Content.EndsWith(' '),
                Character => true,
                _ => false,
            };
        }

        private static void TrimEnd(Paragraph paragraph)
        {
            if (paragraph.Elements.LastObject is FormattedText { Elements.LastObject: MigraDoc.DocumentObjectModel.Text text })
                text.Content = text.Content.TrimEnd();
        }

        private static string Collapse(string text) => Whitespace().Replace(text, " ");

        private static string Decode(string text) => HtmlEntity.DeEntitize(text) ?? string.Empty;

        private static string Shorten(string text) => text.Length > 80 ? text[..77] + "…" : text;
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Whitespace();
}
