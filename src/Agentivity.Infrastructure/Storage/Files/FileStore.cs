using Agentivity.Infrastructure.Core;
using Microsoft.Extensions.Configuration;

namespace Agentivity.Infrastructure.Storage.Files;

/// <summary>
/// The file store cannot be reached, or refuses what is asked: said as it is (where, and what it answered),
/// in a 503 a person can act on, never as an unexpected error. The keys are never in it.
/// </summary>
public sealed class FileStoreUnavailableException(string message, Exception inner) : Exception(message, inner), Agentivity.Infrastructure.Http.IUserFacingError
{
    public int HttpStatus => 503;

    public string Code => "file_store_unavailable";

    public string UserMessage => Message;
}

/// <summary>A file kept in an area of the file store: its name, its size, when it was last written.</summary>
public sealed record StoredFile(string Name, long Size, DateTimeOffset ModifiedAt);

/// <summary>
/// The areas of the file store: the media of the workspace (what people upload, the images and sounds made) and the files the
/// executions produce and keep (a PDF, an export), kept as long as their execution.
/// </summary>
public static class FileAreas
{
    public const string Uploads = "uploads";
    public const string Images = "images";
    public const string Audio = "audio";

    /// <summary>What is produced and kept (a PDF, an export): kept as long as the execution that produced it.</summary>
    public const string Files = "files";

    public static readonly IReadOnlyList<string> All = [Uploads, Images, Audio, Files];

    /// <summary>Where a file of the workspace may be, looked for by its id: what is kept first, then the uploads and the media.</summary>
    public static readonly IReadOnlyList<string> Searched = [Files, Uploads, Images, Audio];

    /// <summary>Where an image given by its id may be: the images made first, then the files kept and the uploads.</summary>
    public static readonly IReadOnlyList<string> ImageSources = [Images, Files, Uploads];

    /// <summary>The name of what an area keeps beside a file (the metadata of an upload), never a file of its own.</summary>
    public const string MetaSuffix = ".meta.json";
}

/// <summary>
/// The one access to the files of the workspace: on the disk of the instance (by default, its folders as they always were), or in
/// another store a module offers. Nothing of the workspace reads a file another way.
/// </summary>
public interface IFileStore
{
    /// <summary>Where the files are: "disk", or the kind of another store.</summary>
    string Kind { get; }

    Task WriteAsync(string area, string name, Stream content, string? contentType = null, CancellationToken cancellationToken = default);

    /// <summary>The content of the file, to read and dispose; null when there is none.</summary>
    Task<Stream?> OpenReadAsync(string area, string name, CancellationToken cancellationToken = default);

    Task<StoredFile?> FindAsync(string area, string name, CancellationToken cancellationToken = default);

    /// <summary>The files of an area whose name starts with <paramref name="prefix"/> (all of them without one).</summary>
    Task<IReadOnlyList<StoredFile>> ListAsync(string area, string? prefix = null, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(string area, string name, CancellationToken cancellationToken = default);

    /// <summary>The path of the file on the disk of the instance, when it is there (the disk store); null otherwise.</summary>
    string? LocalPathOf(string area, string name);
}

public static class FileStoreExtensions
{
    public static async Task WriteAsync(this IFileStore store, string area, string name, byte[] bytes, string? contentType = null, CancellationToken cancellationToken = default)
    {
        using var content = new MemoryStream(bytes, writable: false);
        await store.WriteAsync(area, name, content, contentType, cancellationToken).ConfigureAwait(false);
    }

    public static async Task<byte[]?> ReadAllBytesAsync(this IFileStore store, string area, string name, CancellationToken cancellationToken = default)
    {
        await using var content = await store.OpenReadAsync(area, name, cancellationToken).ConfigureAwait(false);
        if (content is null)
            return null;
        using var copy = new MemoryStream();
        await content.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
        return copy.ToArray();
    }

    /// <summary>The first file of an area named <c>{id}.*</c> (an id with its extension), skipping those <paramref name="except"/> says.</summary>
    public static async Task<StoredFile?> FindByIdAsync(this IFileStore store, string area, string id, Func<string, bool>? except = null, CancellationToken cancellationToken = default) =>
        (await store.ListAsync(area, id + ".", cancellationToken).ConfigureAwait(false)).FirstOrDefault(f => except is null || !except(f.Name));

    /// <summary>
    /// The file whose id is <paramref name="id"/> in the first of <paramref name="areas"/> that keeps it (what is kept beside a file,
    /// its metadata, is never taken for it), with its area; null when none does, or when <paramref name="id"/> is no id.
    /// </summary>
    public static async Task<(StoredFile File, string Area)?> FindByIdInAsync(this IFileStore store, string id, IEnumerable<string> areas, CancellationToken cancellationToken = default)
    {
        if (!IsId(id))
            return null;
        foreach (var area in areas)
        {
            // A file is "{id}{extension}": a name with the id alone (no extension) is one too.
            var found = (await store.ListAsync(area, id, cancellationToken).ConfigureAwait(false))
                .FirstOrDefault(f => !f.Name.EndsWith(FileAreas.MetaSuffix, StringComparison.Ordinal) && (f.Name == id || f.Name.StartsWith(id + ".", StringComparison.Ordinal)));
            if (found is not null)
                return (found, area);
        }

        return null;
    }

    /// <summary>The bytes of the file whose id is <paramref name="id"/> in the first of <paramref name="areas"/> that keeps it; null when none does.</summary>
    public static async Task<byte[]?> ReadByIdAsync(this IFileStore store, string id, IEnumerable<string> areas, CancellationToken cancellationToken = default) =>
        await store.FindByIdInAsync(id, areas, cancellationToken).ConfigureAwait(false) is { } found
            ? await store.ReadAllBytesAsync(found.Area, found.File.Name, cancellationToken).ConfigureAwait(false)
            : null;

    // An id is a name a file starts with, never a path nor a pattern: letters, digits, '-' and '_'.
    private static bool IsId(string? id) => id is { Length: > 0 and <= 64 } && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}

/// <summary>The files in folders of the disk of the instance: one folder per area, the names as given.</summary>
public sealed class DiskFileStore(IReadOnlyDictionary<string, string> folders) : IFileStore
{
    public string Kind => "disk";

    private string Folder(string area)
    {
        if (!folders.TryGetValue(area, out var folder))
            throw new ArgumentException($"'{area}' is not an area of the file store.", nameof(area));
        Directory.CreateDirectory(folder);
        return folder;
    }

    private string PathOf(string area, string name)
    {
        // A name is a file of its folder, never a path out of it.
        if (string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name is "." or "..")
            throw new ArgumentException($"'{name}' is not the name of a file.", nameof(name));
        return Path.Combine(Folder(area), name);
    }

    public async Task WriteAsync(string area, string name, Stream content, string? contentType = null, CancellationToken cancellationToken = default)
    {
        await using var file = File.Create(PathOf(area, name));
        await content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
    }

    public Task<Stream?> OpenReadAsync(string area, string name, CancellationToken cancellationToken = default)
    {
        var path = PathOf(area, name);
        return Task.FromResult<Stream?>(File.Exists(path) ? File.OpenRead(path) : null);
    }

    public Task<StoredFile?> FindAsync(string area, string name, CancellationToken cancellationToken = default)
    {
        var info = new FileInfo(PathOf(area, name));
        return Task.FromResult(info.Exists ? new StoredFile(info.Name, info.Length, info.LastWriteTimeUtc) : null);
    }

    public Task<IReadOnlyList<StoredFile>> ListAsync(string area, string? prefix = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<StoredFile>>([.. new DirectoryInfo(Folder(area)).EnumerateFiles((prefix ?? string.Empty) + "*").Select(f => new StoredFile(f.Name, f.Length, f.LastWriteTimeUtc))]);

    public Task<bool> DeleteAsync(string area, string name, CancellationToken cancellationToken = default)
    {
        var path = PathOf(area, name);
        if (!File.Exists(path))
            return Task.FromResult(false);
        File.Delete(path);
        return Task.FromResult(true);
    }

    public string? LocalPathOf(string area, string name) => PathOf(area, name);
}

/// <summary>Which file store the instance uses, from its settings.</summary>
public static class FileStores
{
    /// <summary>The file store of the instance, for what reads a file without a service to ask (an image given to a model).</summary>
    public static IFileStore? Current { get; private set; }

    /// <summary><c>Files:Store</c>: <c>disk</c> (by default: the folders the media options name), or a kind a module offers.</summary>
    public static SwitchableFileStore From(IConfiguration configuration, IReadOnlyDictionary<string, string> diskFolders)
    {
        // One store for all who keep it, which the workspace may point at its own storage while the instance runs.
        var store = new SwitchableFileStore(Make(configuration, diskFolders));
        Current = store;
        return store;
    }

    // The kinds of store a module offers besides the disk, by the name Files:Store gives them.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Func<IConfigurationSection, IFileStore>> Kinds = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A kind of store a module offers (<c>Files:Store</c> = <paramref name="kind"/>), made from the section <c>Files:&lt;kind&gt;</c>.</summary>
    public static void AddKind(string kind, Func<IConfigurationSection, IFileStore> make) => Kinds[kind] = make;

    private static IFileStore Make(IConfiguration configuration, IReadOnlyDictionary<string, string> diskFolders)
    {
        var kind = configuration["Files:Store"]?.Trim().ToLowerInvariant();
        if (kind is null or "" or "disk")
            return new DiskFileStore(diskFolders);
        return Kinds.TryGetValue(kind, out var make)
            ? make(configuration.GetSection($"Files:{kind}"))
            : throw new InvalidOperationException($"Files:Store is '{configuration["Files:Store"]}': this instance keeps its files on disk.");
    }

    /// <summary>The folders of the media on disk, as their options name them (resolved).</summary>
    public static IReadOnlyDictionary<string, string> DiskFolders(string uploads, string images, string audio, string? files = null) => new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [FileAreas.Uploads] = PathResolver.Resolve(uploads),
        [FileAreas.Images] = PathResolver.Resolve(images),
        [FileAreas.Audio] = PathResolver.Resolve(audio),
        [FileAreas.Files] = PathResolver.Resolve(files ?? DefaultFilesDirectory),
    };

    /// <summary>Where the files the executions produce are kept on disk, unless <c>Files:Directory</c> says otherwise.</summary>
    public const string DefaultFilesDirectory = "_data/workspace-files";

    /// <summary>The folder of the files produced, as the settings say (<c>Files:Directory</c>).</summary>
    public static string FilesDirectory(IConfiguration configuration) => configuration["Files:Directory"] is { Length: > 0 } folder ? folder : DefaultFilesDirectory;
}
