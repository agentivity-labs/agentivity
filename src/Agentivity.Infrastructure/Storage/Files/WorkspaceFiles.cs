using System.Text.Json;
using Agentivity.Domain.Arguments;
using Agentivity.Infrastructure.Storage.Workspace;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Agentivity.Infrastructure.Storage.Files;

/// <summary>A file of the workspace with what is known of it: who kept it and when (unknown for the media made before files had a record).</summary>
/// <param name="File">The file.</param>
/// <param name="CreatedBy">The id of who kept it (the caller of the upload); null when it is not known.</param>
/// <param name="CreatedAt">When it was kept.</param>
/// <param name="Recorded">Whether the workspace keeps a record of it, or only knows what the file store says.</param>
public sealed record WorkspaceFile(FileRef File, string? CreatedBy, DateTimeOffset CreatedAt, bool Recorded);

/// <summary>The record of a file, one document per file in the domain <c>files</c> of the workspace.</summary>
internal sealed record WorkspaceFileRecord(string Id, string Area, string Name, string MimeType, long SizeBytes, string? ExecutionId, string? CreatedBy, DateTimeOffset CreatedAt, int? Width = null, int? Height = null)
{
    public FileRef ToFileRef() => new() { Id = Id, Area = Area, Name = Name, MimeType = MimeType, SizeBytes = SizeBytes, ExecutionId = ExecutionId, Width = Width, Height = Height };
}

/// <summary>
/// The files of the workspace, whatever they are: what a person uploads, what a step produces and keeps (a PDF, an export), the
/// images and sounds made. The bytes are in the file store (<see cref="IFileStore"/>, on disk or in an object store); a record of
/// each file kept through here (its name, its type, its size, its execution, who kept it) is one document of the domain
/// <c>files</c>. The images, sounds and uploads made before files had a record are found all the same, by their id, with what the
/// file store knows of them.
/// </summary>
public sealed class WorkspaceFiles
{
    /// <summary>The type of the record of a file.</summary>
    public const string FileType = "files.file";

    /// <summary>The object types of the domain.</summary>
    public static readonly IReadOnlyList<string> ObjectTypes = [FileType];

    /// <summary>How long a file produced is kept before its execution is looked for: the time for the execution to be written.</summary>
    public static readonly TimeSpan SweepGrace = TimeSpan.FromDays(1);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IFileStore _store;
    private readonly IWorkspaceObjectStore _records;
    private readonly IHttpClientFactory? _http;
    private readonly TimeProvider _clock;
    private readonly ILogger _logger;
    private readonly Func<long> _maxBytes;

    /// <param name="store">The file store of the workspace.</param>
    /// <param name="records">Where the records of the files are kept (the domain <c>files</c>).</param>
    /// <param name="http">The clients of the instance: a public address is read through the one for the addresses someone wrote.</param>
    /// <param name="clock">The time.</param>
    /// <param name="logger">What is said of the files.</param>
    /// <param name="maxDataBytes">The largest file a data URL may hold.</param>
    /// <param name="maxBytes">The largest file, read each time (the workspace may change it); <paramref name="maxDataBytes"/> when null.</param>
    public WorkspaceFiles(IFileStore store, IWorkspaceObjectStore records, IHttpClientFactory? http = null, TimeProvider? clock = null, ILogger<WorkspaceFiles>? logger = null, long maxDataBytes = 25L * 1024 * 1024, Func<long>? maxBytes = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _records = records ?? throw new ArgumentNullException(nameof(records));
        _http = http;
        _clock = clock ?? TimeProvider.System;
        _logger = logger ?? (ILogger)NullLogger.Instance;
        _maxBytes = maxBytes ?? (() => maxDataBytes);
        _last = this;
    }

    private static readonly AsyncLocal<WorkspaceFiles?> Ambient = new();
    private static WorkspaceFiles? _last;

    /// <summary>
    /// The files of the instance, for what reads a file without a service to ask (a file given to a model by an agent): those of the
    /// execution at work (<see cref="Use"/>), else those of the instance.
    /// </summary>
    public static WorkspaceFiles? Current => Ambient.Value ?? _last;

    /// <summary>Makes <paramref name="files"/> the files of what runs from here (an execution, and what it starts), until disposed.</summary>
    public static IDisposable Use(WorkspaceFiles? files)
    {
        var before = Ambient.Value;
        Ambient.Value = files;
        return new Restore(before);
    }

    private sealed class Restore(WorkspaceFiles? before) : IDisposable
    {
        public void Dispose() => Ambient.Value = before;
    }

    /// <summary>The largest file a person may give (an upload, a data URL).</summary>
    public long MaxFileBytes => _maxBytes();

    // ── Keeping ──────────────────────────────────────────────────────────

    /// <summary>
    /// Keeps a file in <paramref name="area"/> of the file store, with its record, and returns it. Whole or nothing: what was written
    /// of a file that could not be kept is removed, and the failure is said. An upload is kept as the uploads always were (its
    /// metadata beside it), so the steps that read an upload read it.
    /// </summary>
    public async Task<FileRef> SaveAsync(Stream content, string? name, string? mimeType, string area = FileAreas.Files, string? executionId = null, string? createdBy = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (!FileAreas.All.Contains(area))
            throw new ArgumentException($"'{area}' is not an area of the file store.", nameof(area));

        var id = Guid.NewGuid().ToString("N");
        var fileName = SanitizeName(name);
        var type = string.IsNullOrWhiteSpace(mimeType) || mimeType == "application/octet-stream" ? FileRef.GuessMimeType(fileName) : mimeType.Trim();
        var stored = $"{id}{ExtensionOf(fileName)}";
        var now = _clock.GetUtcNow();

        try
        {
            await _store.WriteAsync(area, stored, content, type, cancellationToken).ConfigureAwait(false);
            var size = (await _store.FindAsync(area, stored, cancellationToken).ConfigureAwait(false))?.Size ?? 0;
            if (area == FileAreas.Uploads)
            {
                // What the steps that read an upload (Extract text, Read document) read of it.
                await _store.WriteAsync(area, $"{id}{FileAreas.MetaSuffix}", JsonSerializer.SerializeToUtf8Bytes(new UploadRef(id, fileName, type, size, now)), "application/json", cancellationToken).ConfigureAwait(false);
            }

            var record = new WorkspaceFileRecord(id, area, fileName, type, size, string.IsNullOrWhiteSpace(executionId) ? null : executionId.Trim(), createdBy, now);
            var saved = await _records.SaveAsync(WorkspaceObjectEnvelope.CreateJson(FileType, id, fileName, JsonSerializer.Serialize(record, Json), new WorkspaceObjectMetadata(now, now)), cancellationToken).ConfigureAwait(false);
            if (!saved.Success)
                throw new InvalidOperationException($"The record of the file '{fileName}' could not be kept: {saved.Error}");

            _logger.LogDebug("File kept: {Id} '{Name}' in {Area} ({Size} bytes)", id, fileName, area, size);
            return record.ToFileRef();
        }
        catch
        {
            await ForgetHalfAsync(area, id).ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Keeps <paramref name="bytes"/> as a file: see <see cref="SaveAsync(Stream, string?, string?, string, string?, string?, CancellationToken)"/>.</summary>
    public async Task<FileRef> SaveAsync(byte[] bytes, string? name, string? mimeType, string area = FileAreas.Files, string? executionId = null, string? createdBy = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        using var content = new MemoryStream(bytes, writable: false);
        return await SaveAsync(content, name, mimeType, area, executionId, createdBy, cancellationToken).ConfigureAwait(false);
    }

    // ── Finding and reading ──────────────────────────────────────────────

    /// <summary>
    /// The file whose id is <paramref name="id"/>, wherever it is kept (what is produced, the uploads, the images, the sounds), with
    /// what is known of it; null when there is none (unknown, or already cleaned up).
    /// </summary>
    public async Task<WorkspaceFile?> FindAsync(string? id, CancellationToken cancellationToken = default)
    {
        if (!IsId(id))
            return null;
        id = id!.Trim();

        var kept = await _records.GetAsync(FileType, id, cancellationToken).ConfigureAwait(false);
        if (kept.Success && Read(kept.Value!.Payload) is { } record)
        {
            // A record whose file is no longer there (an upload cleaned up) is no file.
            return await _store.FindByIdInAsync(id, [record.Area], cancellationToken).ConfigureAwait(false) is null ? null : new WorkspaceFile(record.ToFileRef(), record.CreatedBy, record.CreatedAt, Recorded: true);
        }

        // Made before files had a record: what the file store knows of it.
        if (await _store.FindByIdInAsync(id, FileAreas.Searched, cancellationToken).ConfigureAwait(false) is not { } found)
            return null;
        var name = found.File.Name;
        var type = FileRef.GuessMimeType(name);
        if (found.Area == FileAreas.Uploads && await UploadMetaAsync(id, cancellationToken).ConfigureAwait(false) is { } upload)
        {
            name = upload.Name;
            type = upload.MimeType;
        }

        var file = new FileRef { Id = id, Area = found.Area, Name = name, MimeType = type, SizeBytes = found.File.Size };
        return new WorkspaceFile(file, null, found.File.ModifiedAt, Recorded: false);
    }

    /// <summary>The content of <paramref name="file"/> to read and dispose: where the workspace keeps it, or at its public address. Null when there is none.</summary>
    public async Task<Stream?> OpenReadAsync(FileRef file, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        if (IsId(file.Id) && await _store.FindByIdInAsync(file.Id, file.Area is { Length: > 0 } area && FileAreas.All.Contains(area) ? [area] : FileAreas.Searched, cancellationToken).ConfigureAwait(false) is { } found)
            return await _store.OpenReadAsync(found.Area, found.File.Name, cancellationToken).ConfigureAwait(false);
        if (FileRef.IsWebAddress(file.Url))
        {
            // An address someone wrote: the public internet only.
            var client = _http?.CreateClient(Web.PublicNetwork.FollowingRedirectsHttpClientName) ?? new HttpClient(Web.PublicNetwork.CreateHandler(followRedirects: true));
            return await client.GetStreamAsync(new Uri(file.Url!), cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>The content of the file whose id is <paramref name="id"/>, with the file; null when there is none.</summary>
    public async Task<(Stream Content, WorkspaceFile File)?> OpenReadAsync(string id, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } file || await OpenReadAsync(file.File, cancellationToken).ConfigureAwait(false) is not { } content)
            return null;
        return (content, file);
    }

    /// <summary>The bytes of <paramref name="file"/>; null when there are none.</summary>
    public async Task<byte[]?> ReadAllBytesAsync(FileRef file, CancellationToken cancellationToken = default)
    {
        await using var content = await OpenReadAsync(file, cancellationToken).ConfigureAwait(false);
        if (content is null)
            return null;
        using var copy = new MemoryStream();
        await content.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
        return copy.ToArray();
    }

    /// <summary>The bytes of the file whose id is <paramref name="id"/>; null when there is none.</summary>
    public async Task<byte[]?> ReadAllBytesAsync(string id, CancellationToken cancellationToken = default) =>
        await FindAsync(id, cancellationToken).ConfigureAwait(false) is { } file ? await ReadAllBytesAsync(file.File, cancellationToken).ConfigureAwait(false) : null;

    // ── From anything a step or a request gives ──────────────────────────

    /// <summary>
    /// The file <paramref name="value"/> names, as the workspace knows it: a <see cref="FileRef"/>, an <see cref="ImageRef"/> or an
    /// <see cref="AudioRef"/>, an upload (<c>{"fileId": …}</c> or its id), an address of this instance (<c>/api/v1/files/…</c>,
    /// <c>/api/v1/resources/…</c>), a public http(s) address (read from there when it is read), a data URL (kept as an upload), or
    /// any of them in JSON. Null when it names no file there is.
    /// </summary>
    public async Task<FileRef?> ResolveAsync(object? value, CancellationToken cancellationToken = default)
    {
        if (value is JsonElement { ValueKind: JsonValueKind.String } text)
            value = text.GetString();
        if (value is string written)
        {
            written = written.Trim();
            if (written.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                return await SaveDataUrlAsync(written, cancellationToken).ConfigureAwait(false);
            if (IdInOwnAddress(written) is { } own)
                return (await FindAsync(own, cancellationToken).ConfigureAwait(false))?.File;
        }

        return FileRef.From(value) is { } named ? await KnownAsync(named, cancellationToken).ConfigureAwait(false) : null;
    }

    /// <summary>The files <paramref name="value"/> names: a list of what <see cref="ResolveAsync"/> reads, or one of them. Those that name no file are left out.</summary>
    public async Task<IReadOnlyList<FileRef>> ResolveManyAsync(object? value, CancellationToken cancellationToken = default)
    {
        IEnumerable<object?> items = value switch
        {
            null => [],
            JsonElement { ValueKind: JsonValueKind.Array } array => array.EnumerateArray().Select(e => (object?)e.Clone()),
            WorkflowImagesRef images => images.Images,
            string list when list.TrimStart().StartsWith('[') => ParsedList(list),
            string or JsonElement => [value],
            System.Collections.IDictionary => [value],
            System.Collections.IEnumerable many => many.Cast<object?>(),
            _ => [value],
        };

        var files = new List<FileRef>();
        foreach (var item in items)
        {
            if (await ResolveAsync(item, cancellationToken).ConfigureAwait(false) is { } file)
                files.Add(file);
        }

        return files;
    }

    // ── Files given to an execution ──────────────────────────────────────

    /// <summary>
    /// <paramref name="file"/> kept as long as the execution <paramref name="executionId"/>, which received it (a photo of a message, a
    /// file a workflow starts with): an upload, kept only its days, is copied among the files of the execution (removed with it); a file
    /// already kept (one the execution produced, an image the workflows made, a file on the web) is given as it is.
    /// </summary>
    public async Task<FileRef> KeepForExecutionAsync(FileRef file, string executionId, string? createdBy = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentException.ThrowIfNullOrWhiteSpace(executionId);
        if (file.Area != FileAreas.Uploads)
            return file;

        await using var content = await OpenReadAsync(file, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"The file '{file.Name ?? file.Id}' is not there any more: it was removed, or it is no longer kept.");
        var kept = await SaveAsync(content, file.Name, file.MimeType, FileAreas.Files, executionId, createdBy, cancellationToken).ConfigureAwait(false);
        kept.Width ??= file.Width;
        kept.Height ??= file.Height;
        return kept;
    }

    // ── Retention ────────────────────────────────────────────────────────

    /// <summary>
    /// Deletes the files produced (the area <c>files</c>) whose execution is no longer there (<paramref name="executionExists"/>
    /// says so), a day after they were kept at the soonest; forgets the records of the uploads the cleanup of the uploads removed.
    /// Nothing else is deleted: a file produced with no execution, the uploads (kept their days), the images, the sounds. Returns
    /// how many files were deleted.
    /// </summary>
    public async Task<int> SweepAsync(Func<string, CancellationToken, Task<bool>> executionExists, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(executionExists);
        var now = _clock.GetUtcNow();
        var deleted = 0;
        foreach (var envelope in await _records.ListAsync(FileType, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            if (cancellationToken.IsCancellationRequested)
                break;
            if (Read(envelope.Payload) is not { } record)
                continue;
            try
            {
                if (record.Area == FileAreas.Files && record.ExecutionId is { Length: > 0 } executionId && record.CreatedAt <= now - SweepGrace)
                {
                    if (await executionExists(executionId, cancellationToken).ConfigureAwait(false))
                        continue;
                    await DeleteStoredAsync(FileAreas.Files, record.Id, cancellationToken).ConfigureAwait(false);
                    await _records.DeleteAsync(FileType, record.Id, cancellationToken).ConfigureAwait(false);
                    deleted++;
                }
                else if (record.Area == FileAreas.Uploads && await _store.FindByIdInAsync(record.Id, [FileAreas.Uploads], cancellationToken).ConfigureAwait(false) is null)
                {
                    await _records.DeleteAsync(FileType, record.Id, cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                // Looked at again at the next sweep.
                _logger.LogWarning(ex, "The file {Id} could not be swept; it is looked at again at the next sweep", record.Id);
            }
        }

        if (deleted > 0)
            _logger.LogInformation("Deleted {Count} file(s) whose execution is no longer there", deleted);
        return deleted;
    }

    // ── Helpers ──────────────────────────────────────────────────────────

    // A file as the workspace knows it: its record or what the store says, else the file at its public address; null for none.
    private async Task<FileRef?> KnownAsync(FileRef named, CancellationToken cancellationToken)
    {
        if (await FindAsync(named.Id, cancellationToken).ConfigureAwait(false) is { } found)
            return found.File;
        return FileRef.IsWebAddress(named.Url) ? new FileRef { Id = named.Id, Name = named.Name, MimeType = named.MimeType, SizeBytes = named.SizeBytes, Width = named.Width, Height = named.Height, Url = named.Url, ExecutionId = named.ExecutionId } : null;
    }

    // A data URL (data:image/png;base64,…) kept as an upload: kept its days, like what a person uploads.
    private async Task<FileRef?> SaveDataUrlAsync(string dataUrl, CancellationToken cancellationToken)
    {
        var comma = dataUrl.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0)
            return null;
        var header = dataUrl[5..comma];
        var payload = dataUrl[(comma + 1)..];
        var parts = header.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var type = parts.Length > 0 && parts[0].Contains('/', StringComparison.Ordinal) ? parts[0].ToLowerInvariant() : "text/plain";
        byte[] bytes;
        try
        {
            bytes = parts.Any(p => p.Equals("base64", StringComparison.OrdinalIgnoreCase)) ? Convert.FromBase64String(payload) : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(payload));
        }
        catch (FormatException)
        {
            return null;
        }

        if (bytes.Length > MaxFileBytes)
            throw new InvalidOperationException($"The file given as a data URL is too large: the limit is {MaxFileBytes / (1024 * 1024)} MB.");
        return await SaveAsync(bytes, "file" + ExtensionOfType(type), type, FileAreas.Uploads, cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    // The id in an address of this instance that serves a file (a path: /api/v1/files/{id}(/…) or /api/v1/resources/{id}). A full
    // address is one of the web, read from there.
    private static string? IdInOwnAddress(string text)
    {
        foreach (var prefix in new[] { "/api/v1/files/", "/api/v1/resources/" })
        {
            if (!text.StartsWith(prefix, StringComparison.Ordinal))
                continue;
            var id = Path.GetFileNameWithoutExtension(text[prefix.Length..].Split('/', '?')[0]);
            return IsId(id) ? id : null;
        }

        return null;
    }

    private static IEnumerable<object?> ParsedList(string text)
    {
        try
        {
            using var document = JsonDocument.Parse(text);
            return [.. document.RootElement.EnumerateArray().Select(e => (object?)e.Clone())];
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    private async Task<UploadRef?> UploadMetaAsync(string id, CancellationToken cancellationToken)
    {
        try
        {
            return await _store.ReadAllBytesAsync(FileAreas.Uploads, $"{id}{FileAreas.MetaSuffix}", cancellationToken).ConfigureAwait(false) is { } meta ? JsonSerializer.Deserialize<UploadRef>(meta) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task DeleteStoredAsync(string area, string id, CancellationToken cancellationToken)
    {
        foreach (var file in await _store.ListAsync(area, id + ".", cancellationToken).ConfigureAwait(false))
            await _store.DeleteAsync(area, file.Name, cancellationToken).ConfigureAwait(false);
    }

    // What may have been written of a file that failed: removed, as far as the store lets it (it may be the store that failed).
    private async Task ForgetHalfAsync(string area, string id)
    {
        try
        {
            await DeleteStoredAsync(area, id, CancellationToken.None).ConfigureAwait(false);
            await _records.DeleteAsync(FileType, id, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "What was written of the failed file {Id} could not be removed", id);
        }
    }

    private static WorkspaceFileRecord? Read(string payload)
    {
        try
        {
            return JsonSerializer.Deserialize<WorkspaceFileRecord>(payload, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    // An id is a name a file starts with, never a path nor a pattern.
    private static bool IsId(string? id) => id is { Length: > 0 and <= 64 } && id.Trim().All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>The name a person sees back: the file name only, never a path.</summary>
    private static string SanitizeName(string? name)
    {
        var fileName = Path.GetFileName((name ?? string.Empty).Replace('\\', '/')).Trim();
        if (fileName.Length > 200)
            fileName = fileName[..(200 - Path.GetExtension(fileName).Length)] + Path.GetExtension(fileName);
        return string.IsNullOrWhiteSpace(fileName) ? "file" : fileName;
    }

    /// <summary>Kept on the stored file because readers pick a reader from it; restricted so a crafted name cannot escape its folder.</summary>
    private static string ExtensionOf(string name)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        return extension.Length is > 1 and <= 9 && extension.Skip(1).All(char.IsAsciiLetterOrDigit) ? extension : string.Empty;
    }

    private static string ExtensionOfType(string mimeType) =>
        mimeType switch
        {
            "image/png" => ".png",
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/gif" => ".gif",
            "image/webp" => ".webp",
            "image/svg+xml" => ".svg",
            "application/pdf" => ".pdf",
            "text/plain" => ".txt",
            "text/csv" => ".csv",
            "text/markdown" => ".md",
            "text/html" => ".html",
            "application/json" => ".json",
            "audio/mpeg" => ".mp3",
            "audio/wav" => ".wav",
            _ => string.Empty,
        };
}
