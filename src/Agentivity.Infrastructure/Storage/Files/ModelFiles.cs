using System.Text;
using Agentivity.Domain.Arguments;
using Agentivity.Infrastructure.Core.Llm;

namespace Agentivity.Infrastructure.Storage.Files;

/// <summary>What a model is given of the files of a message: the images it sees, and the text that names every file (and holds what a document says).</summary>
/// <param name="Images">The images, each named just before it (<see cref="ImageAttachment.Label"/>), in the order of the files.</param>
/// <param name="Text">The list of the files, by number, name and id, with the text of the documents; null when there is no file.</param>
public sealed record FilesForModel(IReadOnlyList<ImageAttachment> Images, string? Text)
{
    public static readonly FilesForModel None = new([], null);
}

/// <summary>A file to give to a model, and its bytes when the caller already holds them (an old image reference read from its path).</summary>
public sealed record ModelFile(FileRef File, byte[]? Bytes = null);

/// <summary>
/// The text of a document, as the readers of documents give it; <see cref="Error"/> says why there is none. <see cref="Pages"/> are its
/// pages that hold no text (a scan), as images: a model that sees images reads them.
/// </summary>
public sealed record DocumentText(string? Text, string? Error = null, IReadOnlyList<DocumentPage>? Pages = null);

/// <summary>A page of a document that holds no text, as an image: its number from 1, its bytes, its type.</summary>
public sealed record DocumentPage(int Number, byte[] Bytes, string MimeType);

/// <summary>An image made fit for a model (smaller, in a type every model reads): its bytes and its type.</summary>
public sealed record FittedImage(byte[] Bytes, string MimeType);

/// <summary>A file a model cannot be given, said plainly: the step that gives it stops, with what to do.</summary>
public sealed class FilesForModelException(string message) : InvalidOperationException(message);

/// <summary>
/// The files of a message, as a model receives them: each one numbered and named (<c>File 3: IMG_2041.jpg (image/jpeg, id …)</c>),
/// so that it can say which is which and give them back by their id (<c>{room, files: [ids]}</c>); an image is shown, named just
/// before it; a document (PDF, Word, text) is given by its text. Whatever reads files for a model (an agent, a member of a team, the
/// AI steps of a workflow) goes through here, so they all give them the same way.
/// </summary>
public static class ModelFiles
{
    /// <summary>The most files given to a model at once, as an upload takes them.</summary>
    public const int MaxFiles = 20;

    /// <summary>The longest text of one document given to a model; the rest is said to be left out.</summary>
    public const int MaxDocumentCharacters = 60_000;

    /// <summary>The image types every model reads as they are; another (HEIC, BMP…) is made one of them first, when it can be.</summary>
    public static readonly IReadOnlySet<string> ReadTypes = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "image/jpeg", "image/png", "image/gif", "image/webp" };

    /// <summary>The largest image given as it is (the smallest limit of the providers is 5 MB); a larger one is made smaller first.</summary>
    public const long MaxImageBytes = 4L * 1024 * 1024;

    /// <summary>How the text of a document is read (bytes, file name, type): set by the catalog of steps, which holds the readers of documents.</summary>
    public static Func<byte[], string, string?, CancellationToken, ValueTask<DocumentText>>? ReadDocument { get; set; }

    /// <summary>How an image is made fit for a model (smaller, JPEG): set by the catalog of steps, which holds the image library; null when it cannot.</summary>
    public static Func<byte[], FittedImage?>? FitImage { get; set; }

    /// <summary>The files <paramref name="value"/> names (what a step or a request gives), as files to give to a model.</summary>
    public static IReadOnlyList<ModelFile> Of(object? value) => [.. FileRef.ListFrom(value).Select(f => new ModelFile(f))];

    /// <summary>
    /// What a model is given of <paramref name="files"/>. A file that is not there any more, an image no model reads, or more than
    /// <see cref="MaxFiles"/> files stop the step, with what is wrong: a model answering without the photo it was asked about would
    /// answer something else.
    /// </summary>
    public static async Task<FilesForModel> PrepareAsync(IReadOnlyList<ModelFile> files, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0)
            return FilesForModel.None;
        if (files.Count > MaxFiles)
            throw new FilesForModelException($"{files.Count} files were given at once: a model is given {MaxFiles} at most. Send them in several messages.");

        var collected = new Collected();
        collected.List.AppendLine(files.Count == 1 ? "A file is given with this message." : $"{files.Count} files are given with this message.");
        collected.List.AppendLine("When you speak of one, name it by its number and its name; give its id where a file is expected.");

        for (var i = 0; i < files.Count; i++)
        {
            var file = await KnownAsync(files[i].File, files[i].Bytes is not null, cancellationToken).ConfigureAwait(false);
            await AddFileAsync(collected, LabelOf(i + 1, file), file, files[i].Bytes, cancellationToken).ConfigureAwait(false);
        }

        return collected.ToFiles();
    }

    /// <summary>What is gathered for a model, file after file: the images it sees, the list that names them, the text of the documents.</summary>
    internal sealed class Collected
    {
        public List<ImageAttachment> Images { get; } = [];
        public StringBuilder List { get; } = new();
        public StringBuilder Documents { get; } = new();

        public FilesForModel ToFiles() => new(Images, (List.ToString() + Documents).TrimEnd());
    }

    // A file given by its id alone: its name and type are the workspace's (else a photo would be taken for a document).
    internal static async Task<FileRef> KnownAsync(FileRef file, bool hasBytes, CancellationToken cancellationToken) =>
        file.Name is not { Length: > 0 } && file.MimeType is not { Length: > 0 } && !hasBytes && WorkspaceFiles.Current is { } workspace
        && await workspace.FindAsync(file.Id, cancellationToken).ConfigureAwait(false) is { } known
            ? known.File
            : file;

    /// <summary>A file given to a model under <paramref name="label"/>: an image is shown, a document given by its text (its scanned pages shown).</summary>
    internal static async Task AddFileAsync(Collected collected, string label, FileRef file, byte[]? given, CancellationToken cancellationToken)
    {
        var name = file.Name is { Length: > 0 } n ? n : file.Id;
        var bytes = given ?? await ReadAsync(file, cancellationToken).ConfigureAwait(false)
            ?? throw new FilesForModelException($"The file '{name}' is not there any more: it was removed, or it is no longer kept. Send it again.");

        if (file.IsImage)
        {
            AddImage(collected, label, bytes, file.MimeType ?? FileRef.GuessMimeType(file.Name), name);
            return;
        }

        var (read, pages) = await ReadDocumentAsync(bytes, file, name, cancellationToken).ConfigureAwait(false);
        foreach (var page in pages)
        {
            var image = Fit(page.Bytes, page.MimeType, $"{name}, page {page.Number}");
            collected.Images.Add(new ImageAttachment(Convert.ToBase64String(image.Bytes), image.MimeType, $"{label}, page {page.Number}"));
        }

        var scanned = pages.Count == 0 ? string.Empty : pages.Count == 1 ? $"page {pages[0].Number} is a scan, shown as an image" : $"pages {string.Join(", ", pages.Select(p => p.Number))} are scans, shown as images";
        if (read is null)
        {
            collected.List.Append("- ").Append(label).Append(": a scanned document, ").Append(scanned).AppendLine(" with this message.");
            return;
        }

        collected.List.Append("- ").Append(label).Append(": a document, its text below").AppendLine(scanned.Length > 0 ? $"; {scanned}." : ".");
        collected.Documents.AppendLine().Append("Text of ").Append(label).AppendLine(":").AppendLine("<<<").AppendLine(read).AppendLine(">>>");
    }

    /// <summary>An image shown to a model under <paramref name="label"/> (made fit for it first when it must be).</summary>
    internal static void AddImage(Collected collected, string label, byte[] bytes, string mimeType, string name)
    {
        var image = Fit(bytes, mimeType, name);
        collected.Images.Add(new ImageAttachment(Convert.ToBase64String(image.Bytes), image.MimeType, label));
        collected.List.Append("- ").Append(label).AppendLine(": an image, shown with this message.");
    }

    /// <summary>How a file is named to a model: its number, its name, its type, its id when the workspace keeps it.</summary>
    public static string LabelOf(int number, FileRef file)
    {
        var name = file.Name is { Length: > 0 } given ? given : file.Id;
        var type = file.MimeType is { Length: > 0 } mime ? mime : FileRef.GuessMimeType(file.Name);
        return file.Url is { Length: > 0 } && file.Area is null ? $"File {number}: {name} ({type})" : $"File {number}: {name} ({type}, id {file.Id})";
    }

    /// <summary>The prompt, with what names the files after it (nothing changes without files).</summary>
    public static string WithFiles(string prompt, FilesForModel files) =>
        files.Text is { Length: > 0 } text ? (string.IsNullOrWhiteSpace(prompt) ? text : $"{prompt}\n\n{text}") : prompt;

    private static async Task<byte[]?> ReadAsync(FileRef file, CancellationToken cancellationToken)
    {
        if (WorkspaceFiles.Current is { } workspace)
            return await workspace.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false);
        if (FileStores.Current is { } store && !string.IsNullOrWhiteSpace(file.Id))
            return await store.ReadByIdAsync(file.Id, file.Area is { Length: > 0 } area && FileAreas.All.Contains(area) ? [area] : FileAreas.Searched, cancellationToken).ConfigureAwait(false);
        return null;
    }

    // An image every model reads, under the smallest of their limits: as it is when it is one, else made one (smaller, JPEG).
    private static FittedImage Fit(byte[] bytes, string mimeType, string name)
    {
        if (ReadTypes.Contains(mimeType) && bytes.LongLength <= MaxImageBytes)
            return new FittedImage(bytes, mimeType);
        if (FitImage?.Invoke(bytes) is { } fitted)
            return fitted;
        throw ReadTypes.Contains(mimeType)
            ? new FilesForModelException($"The image '{name}' is {bytes.LongLength / (1024.0 * 1024):0.#} MB, and could not be made smaller: a model reads images of {MaxImageBytes / (1024 * 1024)} MB at most.")
            : new FilesForModelException($"The image '{name}' is of type {mimeType}, which the models do not read and which could not be turned into one they read. Send it as JPEG or PNG.");
    }

    // The text of a document (null for a scan with none) and its pages without text, as images.
    private static async Task<(string? Text, IReadOnlyList<DocumentPage> Pages)> ReadDocumentAsync(byte[] bytes, FileRef file, string name, CancellationToken cancellationToken)
    {
        if (ReadDocument is null)
            throw new FilesForModelException($"The document '{name}' cannot be read here: no reader of documents is installed.");
        var read = await ReadDocument(bytes, file.Name is { Length: > 0 } n ? n : name, file.MimeType, cancellationToken).ConfigureAwait(false);
        var pages = read.Pages ?? [];
        if (read.Text is not { Length: > 0 } text || string.IsNullOrWhiteSpace(text))
        {
            return pages.Count > 0
                ? (null, pages)
                : throw new FilesForModelException($"The document '{name}' could not be read: {read.Error ?? "it holds no text, and no page of it is an image to read"}.");
        }

        return (text.Length <= MaxDocumentCharacters ? text : $"{text[..MaxDocumentCharacters]}\n[… the rest of the document, {text.Length - MaxDocumentCharacters} characters, is left out]", pages);
    }
}
