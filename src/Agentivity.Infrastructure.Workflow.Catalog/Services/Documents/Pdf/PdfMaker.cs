using System.Text;
using Agentivity.Domain.Arguments;
using Agentivity.Infrastructure.Storage.Files;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.Documents.Pdf;

/// <summary>What a PDF is asked with, as a step or an agent gives it: the files by their id, their address, or as files.</summary>
/// <param name="Images">The images it may show (one or several files): those the text names are placed there, the others at the end.</param>
public sealed record PdfInputs(string? Title, string Content, object? Images = null, object? Logo = null, string? AccentColor = null, string? PageSize = null, string? Footer = null, string? FileName = null);

/// <summary>A PDF made and kept among the files of the workspace.</summary>
public sealed record MadePdf(FileRef File, int Pages);

/// <summary>
/// Makes the PDF a step or an agent asks for (<see cref="PdfComposer"/>) and keeps it among the files of the workspace, with the
/// execution that made it (kept as long as it is): the images are read from the files they name, an image the text names by its id or
/// its address is read too. Shared by the step Create PDF and the agent's tool.
/// </summary>
public static class PdfMaker
{
    public static async Task<MadePdf> MakeAsync(PdfInputs inputs, string? executionId, string? createdBy, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(inputs);
        if (string.IsNullOrWhiteSpace(inputs.Content) && string.IsNullOrWhiteSpace(inputs.Title))
            throw new PdfCompositionException("The PDF needs a text: write it in Markdown (or simple HTML).");
        var files = WorkspaceFiles.Current ?? throw new PdfCompositionException("The files of the workspace cannot be reached here: the PDF cannot be kept.");

        var content = inputs.Content ?? string.Empty;
        var sources = PdfComposer.ImageSourcesOf(content);
        var images = new List<PdfImage>();

        foreach (var file in await files.ResolveManyAsync(inputs.Images, cancellationToken).ConfigureAwait(false))
        {
            var keys = KeysOf(file);
            images.Add(await ImageOfAsync(files, file, keys, sources.Any(s => keys.Contains(Normal(s), StringComparer.OrdinalIgnoreCase)), cancellationToken).ConfigureAwait(false));
        }

        // An image the text names by itself (its id, its address): read from there, when it is not one of the images given.
        foreach (var source in sources.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (images.Any(i => i.Keys.Contains(Normal(source), StringComparer.OrdinalIgnoreCase)))
                continue;
            if (await files.ResolveAsync(Normal(source), cancellationToken).ConfigureAwait(false) is { } named)
                images.Add(await ImageOfAsync(files, named, [.. KeysOf(named), source, Normal(source)], true, cancellationToken).ConfigureAwait(false));
        }

        PdfImage? logo = null;
        if (inputs.Logo is not null && !(inputs.Logo is string text && string.IsNullOrWhiteSpace(text)))
        {
            var file = await files.ResolveAsync(inputs.Logo, cancellationToken).ConfigureAwait(false) ?? throw new PdfCompositionException("The logo is not a file of the workspace, nor an address on the web.");
            logo = await ImageOfAsync(files, file, KeysOf(file), true, cancellationToken).ConfigureAwait(false);
        }

        var made = PdfComposer.Compose(new PdfRequest(inputs.Title, content, images, logo, inputs.AccentColor, inputs.PageSize, inputs.Footer));
        var kept = await files.SaveAsync(made.Bytes, FileNameOf(inputs.FileName, inputs.Title), "application/pdf", FileAreas.Files, executionId, createdBy, cancellationToken).ConfigureAwait(false);
        return new MadePdf(kept, made.Pages);
    }

    /// <summary>The name the PDF is kept under: the one given, else its title, else report; always ending in .pdf.</summary>
    internal static string FileNameOf(string? given, string? title)
    {
        var name = !string.IsNullOrWhiteSpace(given) ? given.Trim() : !string.IsNullOrWhiteSpace(title) ? title.Trim() : "report";
        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var clean = new StringBuilder();
        foreach (var c in name)
        {
            clean.Append(invalid.Contains(c) || char.IsControl(c) ? '-' : c);
        }

        var result = clean.ToString().Trim(' ', '.', '-');
        if (result.Length == 0)
            result = "report";
        if (result.Length > 120)
            result = result[..120].TrimEnd();
        return result.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) ? result : result + ".pdf";
    }

    private static async Task<PdfImage> ImageOfAsync(WorkspaceFiles files, FileRef file, IReadOnlyList<string> keys, bool named, CancellationToken cancellationToken)
    {
        var label = file.Name ?? file.Id;
        if (file.MimeType is { Length: > 0 } type && !type.StartsWith("image/", StringComparison.OrdinalIgnoreCase) && type != "application/octet-stream")
            throw new PdfCompositionException($"'{label}' is not an image ({type}): only images are placed in a PDF.");
        var bytes = await files.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false)
            ?? throw new PdfCompositionException($"The image '{label}' is not there any more: it was removed, or it is no longer kept.");
        return new PdfImage(keys, Path.GetFileNameWithoutExtension(file.Name ?? string.Empty) is { Length: > 0 } caption ? caption : label, bytes, named);
    }

    private static List<string> KeysOf(FileRef file)
    {
        var keys = new List<string> { file.Id };
        if (!string.IsNullOrWhiteSpace(file.Name))
            keys.Add(file.Name);
        if (!string.IsNullOrWhiteSpace(file.Url))
            keys.Add(file.Url);
        return keys;
    }

    // What a text calls an image by, read as the files are: file:<id> is the id.
    private static string Normal(string source)
    {
        var key = Uri.UnescapeDataString(source.Trim());
        return key.StartsWith("file:", StringComparison.OrdinalIgnoreCase) ? key[5..] : key;
    }
}
