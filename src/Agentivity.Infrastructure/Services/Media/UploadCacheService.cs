using System.Text.Json;
using System.Text.RegularExpressions;
using Agentivity.Infrastructure.Core;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Options;
using Agentivity.Infrastructure.Storage.Files;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Agentivity.Infrastructure.Workflow.Services.Media;

/// <summary>What is known about an uploaded file — the reference a run passes around instead of the bytes.</summary>
public sealed record UploadRef(string Id, string Name, string MimeType, long SizeBytes, DateTimeOffset CachedAt);

/// <summary>
/// Cache for files a person uploads to a run — same mechanism as <see cref="ImageCacheService"/> and
/// <see cref="AudioCacheService"/>: each file is stored under a GUID-derived name in the file store of the workspace (its folder
/// on disk, or an object store: <see cref="IFileStore"/>), and <see cref="UploadCacheCleanupService"/> removes it after the
/// retention period. Unlike generated media, an upload is private input: it is never served over HTTP, only read back
/// server-side by id (a workflow node, an agent tool).
/// </summary>
public sealed class UploadCacheService
{
    private static readonly Regex IdPattern = new("^[0-9a-f]{32}$", RegexOptions.Compiled);
    private const string MetaSuffix = ".meta.json";
    private const string Area = FileAreas.Uploads;

    private readonly IFileStore _files;
    private readonly UploadCacheOptions _options;
    private readonly ILogger<UploadCacheService> _logger;
    private readonly IEdition? _edition;

    public UploadCacheService(IOptions<UploadCacheOptions> options, ILogger<UploadCacheService> logger, IEdition? edition = null, IFileStore? files = null)
    {
        _edition = edition;
        _options = options?.Value ?? new UploadCacheOptions();
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _files = files ?? new DiskFileStore(new Dictionary<string, string> { [Area] = PathResolver.Resolve(_options.Directory) });
    }

    /// <summary>The largest file the instance takes at all (<c>UploadCache:MaxFileSizeMb</c>): what the workspace may not go above.</summary>
    public long CeilingBytes => (long)_options.MaxFileSizeMb * 1024 * 1024;

    // The workspace's own limit (its settings), under the ceiling; none: the ceiling.
    private long? _chosenBytes;

    /// <summary>The largest file taken: the workspace's own limit, never above the ceiling of the instance.</summary>
    public long MaxFileSizeBytes => _chosenBytes is { } chosen && chosen < CeilingBytes ? chosen : CeilingBytes;

    /// <summary>The workspace's own limit, in MB (its settings); null or 0: the ceiling of the instance. Taken at once, without a restart.</summary>
    public void UseMaxFileSizeMb(int? megabytes) => _chosenBytes = megabytes is > 0 ? (long)megabytes.Value * 1024 * 1024 : null;

    /// <summary>Stores an upload and returns the reference to hand to the run.</summary>
    public async ValueTask<UploadRef> SaveAsync(Stream content, string? originalName, string? mimeType, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);

        var id = Guid.NewGuid().ToString("N");
        var name = SanitizeName(originalName);
        var stored = $"{id}{ExtensionOf(name)}";
        var type = string.IsNullOrWhiteSpace(mimeType) ? "application/octet-stream" : mimeType;

        // Whole or nothing: what was written of an upload that could not be kept goes, and the failure is said.
        UploadRef uploaded;
        try
        {
            await _files.WriteAsync(Area, stored, content, type, cancellationToken).ConfigureAwait(false);
            var size = (await _files.FindAsync(Area, stored, cancellationToken).ConfigureAwait(false))?.Size ?? 0;
            uploaded = new UploadRef(id, name, type, size, DateTimeOffset.UtcNow);
            await _files.WriteAsync(Area, $"{id}{MetaSuffix}", JsonSerializer.SerializeToUtf8Bytes(uploaded), "application/json", cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await ForgetHalfAsync(id).ConfigureAwait(false);
            throw;
        }

        _logger.LogDebug("Upload cached: {Id} '{Name}' ({Size} bytes)", id, name, uploaded.SizeBytes);
        return uploaded;
    }

    /// <summary>The upload's metadata, or null when the id is unknown, malformed or already cleaned up.</summary>
    public async ValueTask<UploadRef?> FindAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!IsValidId(id) || await FileOfAsync(id, cancellationToken).ConfigureAwait(false) is null)
            return null;
        try
        {
            return await _files.ReadAllBytesAsync(Area, $"{id}{MetaSuffix}", cancellationToken).ConfigureAwait(false) is { } meta ? JsonSerializer.Deserialize<UploadRef>(meta) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The upload's bytes, or null when it is unknown or already cleaned up.</summary>
    public async ValueTask<byte[]?> ReadBytesAsync(string id, CancellationToken cancellationToken = default) =>
        IsValidId(id) && await FileOfAsync(id, cancellationToken).ConfigureAwait(false) is { } file
            ? await _files.ReadAllBytesAsync(Area, file.Name, cancellationToken).ConfigureAwait(false)
            : null;

    public async ValueTask<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!IsValidId(id))
            return false;

        var deleted = false;
        foreach (var file in await _files.ListAsync(Area, id + ".", cancellationToken).ConfigureAwait(false))
        {
            try
            {
                deleted |= await _files.DeleteAsync(Area, file.Name, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete cached upload file: {Name}", file.Name);
            }
        }

        return deleted;
    }

    /// <summary>Removes uploads not updated for longer than the retention period (a file and its metadata go together); newer files are left alone.</summary>
    public async ValueTask<int> CleanupExpiredAsync(CancellationToken cancellationToken = default)
    {
        var cutoff = DateTimeOffset.UtcNow.AddDays(-(_edition?.Limit(EditionLimits.HistoryDays) ?? _options.RetentionDays));
        var deletedCount = 0;

        foreach (var file in await _files.ListAsync(Area, cancellationToken: cancellationToken).ConfigureAwait(false))
        {
            if (cancellationToken.IsCancellationRequested)
                break;
            if (file.ModifiedAt >= cutoff)
                continue;
            try
            {
                await _files.DeleteAsync(Area, file.Name, cancellationToken).ConfigureAwait(false);
                if (!file.Name.EndsWith(MetaSuffix, StringComparison.Ordinal))
                    deletedCount++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete expired upload file: {FileName}", file.Name);
            }
        }

        if (deletedCount > 0)
            _logger.LogInformation("Cleaned up {Count} expired uploads from cache", deletedCount);

        return deletedCount;
    }

    public async ValueTask<(int FileCount, long TotalSizeBytes)> GetCacheStatsAsync(CancellationToken cancellationToken = default)
    {
        var files = (await _files.ListAsync(Area, cancellationToken: cancellationToken).ConfigureAwait(false)).Where(f => !f.Name.EndsWith(MetaSuffix, StringComparison.Ordinal)).ToList();
        return (files.Count, files.Sum(f => f.Size));
    }

    // What may have been written of an upload that failed: removed, as far as the store lets it (it may be the store that failed).
    private async Task ForgetHalfAsync(string id)
    {
        try
        {
            await DeleteAsync(id, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "What was written of the failed upload {Id} could not be removed; the cleanup removes it after the retention period", id);
        }
    }

    private static bool IsValidId(string? id) => IdPattern.IsMatch(id ?? string.Empty);

    private Task<StoredFile?> FileOfAsync(string id, CancellationToken cancellationToken) =>
        _files.FindByIdAsync(Area, id, name => name.EndsWith(MetaSuffix, StringComparison.Ordinal), cancellationToken);

    /// <summary>The name a person sees back: the file name only, never a path.</summary>
    private static string SanitizeName(string? originalName)
    {
        var name = Path.GetFileName((originalName ?? string.Empty).Replace('\\', '/'));
        return string.IsNullOrWhiteSpace(name) ? "upload" : name;
    }

    /// <summary>Kept on the stored file because extractors pick a reader from it; restricted so a crafted name cannot escape the directory.</summary>
    private static string ExtensionOf(string name)
    {
        var extension = Path.GetExtension(name).ToLowerInvariant();
        return extension.Length is > 1 and <= 9 && extension.Skip(1).All(char.IsAsciiLetterOrDigit) ? extension : string.Empty;
    }
}
