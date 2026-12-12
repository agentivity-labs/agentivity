using System.Globalization;
using System.Text.Json;
using SkiaSharp;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.Core.Image;

/// <summary>
/// The operations of Image Edit, done one after the other with SkiaSharp, on the server: no provider sees the image. Each one
/// takes the image as the previous one left it. Sizes are in pixels; text sizes, margins and focus points in percent of the
/// image, so that one list of operations suits images of any size.
/// </summary>
internal static class ImageEditor
{
    /// <summary>The formats of the platforms by name, as a creator asks for them, in the pixels the platforms recommend.</summary>
    internal static readonly IReadOnlyDictionary<string, (int Width, int Height)> Formats = new Dictionary<string, (int, int)>(StringComparer.OrdinalIgnoreCase)
    {
        ["instagram_square"] = (1080, 1080),
        ["instagram_portrait"] = (1080, 1350),
        ["story"] = (1080, 1920),
        ["linkedin"] = (1200, 627),
        ["linkedin_square"] = (1200, 1200),
        ["x"] = (1600, 900),
        ["facebook"] = (1200, 630),
        ["youtube_thumbnail"] = (1280, 720),
        ["pinterest"] = (1000, 1500),
    };

    internal const string OperationNames = "crop, resize, fit, rotate, flip, adjust, blur, sharpen, text, overlay, border, round";

    // Catmull-Rom keeps edges sharp when scaling; an image drawn at its own size is copied as it is.
    private static readonly SKSamplingOptions Smooth = new(SKCubicResampler.CatmullRom);
    private static readonly Lazy<SKTypeface> Regular = new(() => FontOf("HankenGrotesk-Regular.ttf"));
    private static readonly Lazy<SKTypeface> Bold = new(() => FontOf("HankenGrotesk-Bold.ttf"));

    /// <summary>Applies the operations in their order. <paramref name="overlayOf"/> gives the image an overlay names.</summary>
    public static SKImage Apply(SKImage image, JsonElement operations, Func<string, SKImage> overlayOf)
    {
        if (operations.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            return image;
        if (operations.ValueKind != JsonValueKind.Array)
            throw new InvalidOperationException("The operations are a JSON list: [{\"op\": \"fit\", \"size\": \"story\"}, …].");

        var index = 0;
        foreach (var operation in operations.EnumerateArray())
        {
            index++;
            var name = operation.ValueKind == JsonValueKind.Object && operation.TryGetProperty("op", out var op) ? op.GetString() ?? "" : "";
            try
            {
                image = name.ToLowerInvariant() switch
                {
                    "crop" => Crop(image, operation),
                    "resize" => Resize(image, operation),
                    "fit" => Fit(image, operation),
                    "rotate" => Rotate(image, operation),
                    "flip" => Flip(image, operation),
                    "adjust" => Adjust(image, operation),
                    "blur" => Filtered(image, SKImageFilter.CreateBlur((float)Number(operation, "radius", 8), (float)Number(operation, "radius", 8))),
                    "sharpen" => Sharpen(image, operation),
                    "text" => Text(image, operation),
                    "overlay" => Overlay(image, operation, overlayOf),
                    "border" => Border(image, operation),
                    "round" => Round(image, operation),
                    _ => throw new InvalidOperationException($"\"op\" is one of: {OperationNames}."),
                };
            }
            catch (Exception error) when (error is InvalidOperationException or FormatException or JsonException or KeyNotFoundException)
            {
                throw new InvalidOperationException($"Operation {index} ({(name.Length > 0 ? name : "no op")}): {error.Message}", error);
            }
        }

        return image;
    }

    /// <summary>The images the overlays of the list name, to fetch before applying it.</summary>
    public static IEnumerable<string> OverlaysOf(JsonElement operations) =>
        operations.ValueKind != JsonValueKind.Array
            ? []
            : operations
                .EnumerateArray()
                .Where(o => o.ValueKind == JsonValueKind.Object && string.Equals(Text(o, "op"), "overlay", StringComparison.OrdinalIgnoreCase))
                .Select(o => Text(o, "image"))
                .OfType<string>()
                .Distinct(StringComparer.Ordinal);

    // A rectangle given in pixels, or the largest one of a shape (an aspect, or the shape of a size) around the focus point;
    // with a size, the crop is then scaled to it.
    private static SKImage Crop(SKImage image, JsonElement op)
    {
        if (op.TryGetProperty("x", out _) || op.TryGetProperty("width", out _) && !op.TryGetProperty("size", out _) && !op.TryGetProperty("aspect", out _))
        {
            var x = (int)Number(op, "x", 0);
            var y = (int)Number(op, "y", 0);
            var width = (int)Number(op, "width", image.Width - x);
            var height = (int)Number(op, "height", image.Height - y);
            var rect = SKRectI.Intersect(new SKRectI(x, y, x + width, y + height), new SKRectI(0, 0, image.Width, image.Height));
            if (rect.Width <= 0 || rect.Height <= 0)
                throw new InvalidOperationException($"the rectangle is outside the image ({image.Width}×{image.Height}).");
            return Draw(rect.Width, rect.Height, canvas => canvas.DrawImage(image, SKRect.Create(rect.Left, rect.Top, rect.Width, rect.Height), SKRect.Create(rect.Width, rect.Height), Smooth, null));
        }

        var size = SizeOf(op);
        var aspect = AspectOf(op) ?? (size is { } s ? (double)s.Width / s.Height : throw new InvalidOperationException("give x, y, width, height, or an aspect (\"4:5\"), or a size."));
        var area = FocusedArea(image, aspect, op);
        var (outWidth, outHeight) = size ?? ((int)Math.Round(area.Width), (int)Math.Round(area.Height));
        return Draw(outWidth, outHeight, canvas => canvas.DrawImage(image, area, SKRect.Create(outWidth, outHeight), Smooth, null));
    }

    // contain (the default): the whole image within the size; cover: fills it, cropping around the focus; stretch: exactly the size.
    private static SKImage Resize(SKImage image, JsonElement op)
    {
        var size = SizeOf(op);
        var width = size?.Width ?? (int)Number(op, "width", 0);
        var height = size?.Height ?? (int)Number(op, "height", 0);
        if (width <= 0 && height <= 0)
            throw new InvalidOperationException("give a width, a height, or a size (\"1080x1350\", \"story\").");
        if (width <= 0)
            width = (int)Math.Round(image.Width * (double)height / image.Height);
        if (height <= 0)
            height = (int)Math.Round(image.Height * (double)width / image.Width);

        switch ((Text(op, "fit") ?? "contain").ToLowerInvariant())
        {
            case "cover":
                var area = FocusedArea(image, (double)width / height, op);
                return Draw(width, height, canvas => canvas.DrawImage(image, area, SKRect.Create(width, height), Smooth, null));
            case "stretch":
                return Draw(width, height, canvas => canvas.DrawImage(image, SKRect.Create(width, height), Smooth, null));
            case "contain":
                var scale = Math.Min((double)width / image.Width, (double)height / image.Height);
                var (w, h) = ((int)Math.Round(image.Width * scale), (int)Math.Round(image.Height * scale));
                return Draw(w, h, canvas => canvas.DrawImage(image, SKRect.Create(w, h), Smooth, null));
            default:
                throw new InvalidOperationException("\"fit\" is contain, cover or stretch.");
        }
    }

    // The whole image in a format, the space left filled with the image itself blurred (the default) or a colour: nothing is cut.
    private static SKImage Fit(SKImage image, JsonElement op)
    {
        int width, height;
        if (SizeOf(op) is { } size)
            (width, height) = size;
        else if (AspectOf(op) is { } aspect)
            (width, height) = aspect > (double)image.Width / image.Height ? ((int)Math.Round(image.Height * aspect), image.Height) : (image.Width, (int)Math.Round(image.Width / aspect));
        else
            throw new InvalidOperationException("give a size (\"1080x1920\", \"story\") or an aspect (\"9:16\").");

        var background = Text(op, "background") ?? "blur";
        var scale = Math.Min((double)width / image.Width, (double)height / image.Height);
        var inner = SKRect.Create((float)((width - image.Width * scale) / 2), (float)((height - image.Height * scale) / 2), (float)(image.Width * scale), (float)(image.Height * scale));
        return Draw(
            width,
            height,
            canvas =>
            {
                if (background.Equals("blur", StringComparison.OrdinalIgnoreCase))
                {
                    var cover = Math.Max((double)width / image.Width, (double)height / image.Height);
                    var full = SKRect.Create((float)((width - image.Width * cover) / 2), (float)((height - image.Height * cover) / 2), (float)(image.Width * cover), (float)(image.Height * cover));
                    var sigma = Math.Max(width, height) / 40f;
                    using var blurred = new SKPaint { ImageFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp), ColorFilter = SKColorFilter.CreateBlendMode(new SKColor(0, 0, 0, 60), SKBlendMode.SrcATop) };
                    canvas.DrawImage(image, full, Smooth, blurred);
                }
                else
                {
                    canvas.Clear(ColorOf(background, "background") ?? SKColors.Transparent);
                }

                canvas.DrawImage(image, inner, Smooth, null);
            }
        );
    }

    private static SKImage Rotate(SKImage image, JsonElement op)
    {
        var degrees = Number(op, "degrees", 90) % 360;
        var radians = degrees * Math.PI / 180;
        var (cos, sin) = (Math.Abs(Math.Cos(radians)), Math.Abs(Math.Sin(radians)));
        var width = (int)Math.Round(image.Width * cos + image.Height * sin);
        var height = (int)Math.Round(image.Width * sin + image.Height * cos);
        var background = ColorOf(Text(op, "background"), "background") ?? SKColors.Transparent;
        return Draw(
            width,
            height,
            canvas =>
            {
                canvas.Clear(background);
                canvas.Translate(width / 2f, height / 2f);
                canvas.RotateDegrees((float)degrees);
                canvas.DrawImage(image, -image.Width / 2f, -image.Height / 2f, degrees % 90 == 0 ? SKSamplingOptions.Default : Smooth, null);
            }
        );
    }

    private static SKImage Flip(SKImage image, JsonElement op)
    {
        var vertical = (Text(op, "direction") ?? "horizontal").ToLowerInvariant() switch
        {
            "horizontal" => false,
            "vertical" => true,
            _ => throw new InvalidOperationException("\"direction\" is horizontal or vertical."),
        };
        return Draw(
            image.Width,
            image.Height,
            canvas =>
            {
                canvas.Scale(vertical ? 1 : -1, vertical ? -1 : 1, image.Width / 2f, image.Height / 2f);
                canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default, null);
            }
        );
    }

    // brightness, contrast, saturation: from -100 to 100, 0 changing nothing.
    private static SKImage Adjust(SKImage image, JsonElement op)
    {
        var brightness = (float)Math.Clamp(Number(op, "brightness", 0), -100, 100) / 200f;
        var contrast = 1 + (float)Math.Clamp(Number(op, "contrast", 0), -100, 100) / 100f;
        var saturation = 1 + (float)Math.Clamp(Number(op, "saturation", 0), -100, 100) / 100f;
        var (r, g, b) = (0.2126f * (1 - saturation), 0.7152f * (1 - saturation), 0.0722f * (1 - saturation));
        var shift = 0.5f * (1 - contrast) + brightness;
        float[] matrix =
        [
            contrast * (r + saturation), contrast * g, contrast * b, 0, shift,
            contrast * r, contrast * (g + saturation), contrast * b, 0, shift,
            contrast * r, contrast * g, contrast * (b + saturation), 0, shift,
            0, 0, 0, 1, 0,
        ];
        using var paint = new SKPaint { ColorFilter = SKColorFilter.CreateColorMatrix(matrix) };
        return Draw(image.Width, image.Height, canvas => canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default, paint));
    }

    // amount from 0 to 100.
    private static SKImage Sharpen(SKImage image, JsonElement op)
    {
        var a = (float)Math.Clamp(Number(op, "amount", 50), 0, 100) / 100f;
        float[] kernel = [0, -a, 0, -a, 1 + 4 * a, -a, 0, -a, 0];
        return Filtered(image, SKImageFilter.CreateMatrixConvolution(new SKSizeI(3, 3), kernel, 1, 0, new SKPointI(1, 1), SKShaderTileMode.Clamp, true));
    }

    private static SKImage Filtered(SKImage image, SKImageFilter filter)
    {
        using var paint = new SKPaint { ImageFilter = filter };
        return Draw(image.Width, image.Height, canvas => canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default, paint));
    }

    // A text over the image, wrapped to its width: size in percent of the image's height, a shadow unless it has a background.
    private static SKImage Text(SKImage image, JsonElement op)
    {
        var text = Text(op, "text");
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("\"text\" is empty.");

        var size = (float)(image.Height * Number(op, "size", 6) / 100);
        using var font = new SKFont(Boolean(op, "bold", true) ? Bold.Value : Regular.Value, size);
        var margin = (float)(Math.Min(image.Width, image.Height) * Number(op, "margin", 5) / 100);
        var maxWidth = (float)(image.Width * Number(op, "max_width", 90) / 100);
        var lines = Wrapped(text, font, maxWidth);
        var lineHeight = size * 1.2f;
        var blockWidth = lines.Max(l => font.MeasureText(l));
        var blockHeight = lineHeight * lines.Count;
        var (ax, ay) = PositionOf(Text(op, "position") ?? "bottom");
        var padding = size * 0.4f;
        var left = ax switch
        {
            0 => margin + padding,
            1 => image.Width - margin - padding - blockWidth,
            _ => (image.Width - blockWidth) / 2,
        };
        var top = ay switch
        {
            0 => margin + padding,
            1 => image.Height - margin - padding - blockHeight,
            _ => (image.Height - blockHeight) / 2,
        };
        var color = ColorOf(Text(op, "color"), "color") ?? SKColors.White;
        var background = ColorOf(Text(op, "background"), "background");

        return Draw(
            image.Width,
            image.Height,
            canvas =>
            {
                canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default, null);
                if (background is { } fill)
                {
                    using var box = new SKPaint { Color = fill, IsAntialias = true };
                    canvas.DrawRoundRect(SKRect.Create(left - padding, top - padding, blockWidth + 2 * padding, blockHeight + 2 * padding), size * 0.2f, size * 0.2f, box);
                }

                using var paint = new SKPaint { Color = color, IsAntialias = true };
                if (background is null && Boolean(op, "shadow", true))
                    paint.ImageFilter = SKImageFilter.CreateDropShadow(0, size / 20, size / 12, size / 12, new SKColor(0, 0, 0, 160));
                for (var i = 0; i < lines.Count; i++)
                {
                    var lineWidth = font.MeasureText(lines[i]);
                    var x = ax switch
                    {
                        0 => left,
                        1 => left + blockWidth - lineWidth,
                        _ => left + (blockWidth - lineWidth) / 2,
                    };
                    canvas.DrawText(lines[i], x, top + i * lineHeight + size * 0.95f, SKTextAlign.Left, font, paint);
                }
            }
        );
    }

    // Another image laid on this one, a logo or a watermark: width in percent of this one, opacity from 0 to 100.
    private static SKImage Overlay(SKImage image, JsonElement op, Func<string, SKImage> overlayOf)
    {
        var name = Text(op, "image");
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException("\"image\" says which image to lay: an address or a step's image.");

        var logo = overlayOf(name);
        var width = (float)(image.Width * Number(op, "width", 20) / 100);
        var height = width * logo.Height / logo.Width;
        var margin = (float)(Math.Min(image.Width, image.Height) * Number(op, "margin", 4) / 100);
        var (ax, ay) = PositionOf(Text(op, "position") ?? "bottom-right");
        var x = ax == 0 ? margin : ax == 1 ? image.Width - margin - width : (image.Width - width) / 2;
        var y = ay == 0 ? margin : ay == 1 ? image.Height - margin - height : (image.Height - height) / 2;
        var opacity = (byte)Math.Round(Math.Clamp(Number(op, "opacity", 100), 0, 100) * 2.55);
        using var paint = new SKPaint { Color = new SKColor(0, 0, 0, opacity) };
        return Draw(
            image.Width,
            image.Height,
            canvas =>
            {
                canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default, null);
                canvas.DrawImage(logo, SKRect.Create(x, y, width, height), Smooth, paint);
            }
        );
    }

    // A frame around the image, which makes it larger.
    private static SKImage Border(SKImage image, JsonElement op)
    {
        var width = (int)Number(op, "width", 20);
        var color = ColorOf(Text(op, "color"), "color") ?? SKColors.White;
        return Draw(
            image.Width + 2 * width,
            image.Height + 2 * width,
            canvas =>
            {
                canvas.Clear(color);
                canvas.DrawImage(image, width, width, SKSamplingOptions.Default, null);
            }
        );
    }

    // Rounded corners, transparent around: radius in pixels, 5 % of the shorter side when not given. Kept only by PNG and WebP.
    private static SKImage Round(SKImage image, JsonElement op)
    {
        var radius = (float)Number(op, "radius", Math.Min(image.Width, image.Height) * 0.05);
        return Draw(
            image.Width,
            image.Height,
            canvas =>
            {
                using var path = new SKPath();
                path.AddRoundRect(SKRect.Create(image.Width, image.Height), radius, radius);
                canvas.ClipPath(path, antialias: true);
                canvas.DrawImage(image, 0, 0, SKSamplingOptions.Default, null);
            }
        );
    }

    private static SKImage Draw(int width, int height, Action<SKCanvas> draw)
    {
        if (width <= 0 || height <= 0 || (long)width * height > 100_000_000)
            throw new InvalidOperationException($"an image of {width}×{height} pixels cannot be made.");
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Premul)) ?? throw new InvalidOperationException($"an image of {width}×{height} pixels cannot be made.");
        surface.Canvas.Clear(SKColors.Transparent);
        draw(surface.Canvas);
        return surface.Snapshot();
    }

    // The largest rectangle of the aspect within the image, centred on the focus point (focus_x, focus_y in percent, 50 by default).
    private static SKRect FocusedArea(SKImage image, double aspect, JsonElement op)
    {
        var (width, height) = aspect > (double)image.Width / image.Height ? (image.Width, image.Width / aspect) : (image.Height * aspect, (double)image.Height);
        var x = Math.Clamp(image.Width * Number(op, "focus_x", 50) / 100 - width / 2, 0, image.Width - width);
        var y = Math.Clamp(image.Height * Number(op, "focus_y", 50) / 100 - height / 2, 0, image.Height - height);
        return SKRect.Create((float)x, (float)y, (float)width, (float)height);
    }

    // A size: a platform's format by name, or "WxH".
    private static (int Width, int Height)? SizeOf(JsonElement op)
    {
        var size = Text(op, "size");
        if (string.IsNullOrWhiteSpace(size))
            return null;
        if (Formats.TryGetValue(size.Trim(), out var format))
            return format;
        var parts = size.Split(['x', 'X', '×'], StringSplitOptions.TrimEntries);
        if (parts.Length == 2 && int.TryParse(parts[0], out var width) && int.TryParse(parts[1], out var height) && width > 0 && height > 0)
            return (width, height);
        throw new InvalidOperationException($"\"size\" '{size}' is not \"1080x1350\" nor one of: {string.Join(", ", Formats.Keys)}.");
    }

    private static double? AspectOf(JsonElement op)
    {
        var aspect = Text(op, "aspect");
        if (string.IsNullOrWhiteSpace(aspect))
            return null;
        var parts = aspect.Split(':', StringSplitOptions.TrimEntries);
        if (parts.Length == 2 && double.TryParse(parts[0], CultureInfo.InvariantCulture, out var w) && double.TryParse(parts[1], CultureInfo.InvariantCulture, out var h) && w > 0 && h > 0)
            return w / h;
        throw new InvalidOperationException($"\"aspect\" '{aspect}' is not like \"4:5\".");
    }

    private static (int X, int Y) PositionOf(string position) =>
        position.Trim().ToLowerInvariant() switch
        {
            "top-left" => (0, 0),
            "top" => (2, 0),
            "top-right" => (1, 0),
            "left" => (0, 2),
            "center" or "centre" => (2, 2),
            "right" => (1, 2),
            "bottom-left" => (0, 1),
            "bottom" => (2, 1),
            "bottom-right" => (1, 1),
            _ => throw new InvalidOperationException("\"position\" is top-left, top, top-right, left, center, right, bottom-left, bottom or bottom-right."),
        };

    private static List<string> Wrapped(string text, SKFont font, float maxWidth)
    {
        var lines = new List<string>();
        foreach (var paragraph in text.Replace("\r", "").Split('\n'))
        {
            var line = "";
            foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = line.Length == 0 ? word : line + " " + word;
                if (line.Length > 0 && font.MeasureText(candidate) > maxWidth)
                {
                    lines.Add(line);
                    line = word;
                }
                else
                {
                    line = candidate;
                }
            }

            lines.Add(line);
        }

        return lines;
    }

    // #RGB, #RRGGBB or #RRGGBBAA (the alpha last, as in CSS); none or empty for no colour.
    internal static SKColor? ColorOf(string? value, string field)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Equals("none", StringComparison.OrdinalIgnoreCase))
            return null;
        if (text.Equals("transparent", StringComparison.OrdinalIgnoreCase))
            return SKColors.Transparent;
        var hex = text.TrimStart('#');
        if (hex.Length == 3)
            hex = string.Concat(hex.Select(c => $"{c}{c}"));
        if ((hex.Length == 6 || hex.Length == 8) && uint.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgba))
            return hex.Length == 6 ? new SKColor((byte)(rgba >> 16), (byte)(rgba >> 8), (byte)rgba) : new SKColor((byte)(rgba >> 24), (byte)(rgba >> 16), (byte)(rgba >> 8), (byte)rgba);
        throw new InvalidOperationException($"\"{field}\" '{value}' is not a hex colour such as #FFFFFF or #00000080.");
    }

    private static string? Text(JsonElement op, string name) =>
        op.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.String => value.GetString(),
                JsonValueKind.Null => null,
                _ => value.GetRawText(),
            }
            : null;

    private static double Number(JsonElement op, string name, double fallback)
    {
        if (!op.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
            return fallback;
        if (value.ValueKind == JsonValueKind.Number)
            return value.GetDouble();
        if (value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString()?.TrimEnd('%', ' '), CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        throw new InvalidOperationException($"\"{name}\" is a number.");
    }

    private static bool Boolean(JsonElement op, string name, bool fallback) =>
        op.TryGetProperty(name, out var value)
            ? value.ValueKind switch
            {
                JsonValueKind.True => true,
                JsonValueKind.False => false,
                JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) ? parsed : fallback,
                _ => fallback,
            }
            : fallback;

    private static SKTypeface FontOf(string file)
    {
        var assembly = typeof(ImageEditor).Assembly;
        var name = assembly.GetManifestResourceNames().Single(n => n.EndsWith("." + file, StringComparison.Ordinal));
        using var stream = assembly.GetManifestResourceStream(name)!;
        return SKTypeface.FromStream(stream) ?? throw new InvalidOperationException($"The font {file} could not be read.");
    }
}
