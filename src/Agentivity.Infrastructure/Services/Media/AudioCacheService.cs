using Agentivity.Domain.Arguments;
using Agentivity.Infrastructure.Core;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Options;
using Agentivity.Infrastructure.Storage.Files;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Agentivity.Infrastructure.Workflow.Services.Media;

/// <summary>
/// Service for caching audio files (currently: text-to-speech output). The audio counterpart of
/// <see cref="ImageCacheService"/>, trimmed to what audio actually needs — a single "cache these
/// raw bytes" entry point, no URL/base64/file-upload variants and no placeholder generation
/// (there is no meaningful "placeholder sound" the way there's a placeholder image).
/// </summary>
public sealed class AudioCacheService
{
    private const string Area = FileAreas.Audio;
    private readonly IFileStore _files;
    private readonly AudioCacheOptions _options;
    private readonly IMediaResourceUrlResolver _urlResolver;
    private readonly ILogger<AudioCacheService> _logger;
    private readonly IEdition? _edition;

    public AudioCacheService(IOptions<AudioCacheOptions> options, IMediaResourceUrlResolver urlResolver, ILogger<AudioCacheService> logger, IEdition? edition = null, IFileStore? files = null)
    {
        _edition = edition;
        _options = options?.Value ?? new AudioCacheOptions();
        _urlResolver = urlResolver ?? throw new ArgumentNullException(nameof(urlResolver));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _files = files ?? new DiskFileStore(new Dictionary<string, string> { [Area] = PathResolver.Resolve(_options.Directory) });
    }

    /// <summary>Stores raw audio bytes into the cache.</summary>
    public async ValueTask<AudioRef> CacheFromBytesAsync(byte[] bytes, string mimeType = "audio/mpeg", double? durationSeconds = null, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid().ToString("N");
        var extension = GetExtensionFromMimeType(mimeType);
        var fileName = $"{id}{extension}";
        await _files.WriteAsync(Area, fileName, bytes, mimeType, cancellationToken).ConfigureAwait(false);
        var localPath = _files.LocalPathOf(Area, fileName);

        _logger.LogDebug("Audio cached from bytes: {FileName} ({Size} bytes)", fileName, bytes.Length);

        return new AudioRef
        {
            Id = id,
            Url = _urlResolver.ResolveUrl(id),
            LocalPath = localPath,
            FileName = fileName,
            MimeType = mimeType,
            DurationSeconds = durationSeconds,
            FileSizeBytes = bytes.Length,
            CachedAt = DateTimeOffset.UtcNow,
        };
    }

    /// <summary>The file of <paramref name="id"/> in the store (its name carries its extension), or null.</summary>
    public async ValueTask<StoredFile?> FindAsync(string id, CancellationToken cancellationToken = default) =>
        IsId(id) ? await _files.FindByIdAsync(Area, id, cancellationToken: cancellationToken).ConfigureAwait(false) : null;

    /// <summary>The bytes of <paramref name="id"/>, or null when it is not (or no longer) kept.</summary>
    public async ValueTask<byte[]?> ReadBytesAsync(string id, CancellationToken cancellationToken = default) =>
        await FindAsync(id, cancellationToken).ConfigureAwait(false) is { } file ? await _files.ReadAllBytesAsync(Area, file.Name, cancellationToken).ConfigureAwait(false) : null;

    /// <summary>The content of <paramref name="id"/> to read, with its name; null when it is not kept.</summary>
    public async ValueTask<(Stream Content, string Name, string? LocalPath)?> OpenAsync(string id, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } file || await _files.OpenReadAsync(Area, file.Name, cancellationToken).ConfigureAwait(false) is not { } content)
            return null;
        return (content, file.Name, _files.LocalPathOf(Area, file.Name));
    }

    public async ValueTask<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } file)
            return false;
        try
        {
            return await _files.DeleteAsync(Area, file.Name, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to delete cached file: {Id}", id);
            return false;
        }
    }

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
                if (await _files.DeleteAsync(Area, file.Name, cancellationToken).ConfigureAwait(false))
                    deletedCount++;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete expired cache file: {FileName}", file.Name);
            }
        }
        if (deletedCount > 0)
            _logger.LogInformation("Cleaned up {Count} expired {Area} files from cache", deletedCount, Area);
        return deletedCount;
    }

    public async ValueTask<(int FileCount, long TotalSizeBytes)> GetCacheStatsAsync(CancellationToken cancellationToken = default)
    {
        var files = await _files.ListAsync(Area, cancellationToken: cancellationToken).ConfigureAwait(false);
        return (files.Count, files.Sum(f => f.Size));
    }

    // An id is a name of the area without its extension: never a path.
    private static bool IsId(string? id) => !string.IsNullOrWhiteSpace(id) && id.IndexOfAny(['/', '\\', '.', '*', '?']) < 0;

    private static string GetExtensionFromMimeType(string mimeType) =>
        mimeType.ToLowerInvariant() switch
        {
            "audio/mpeg" or "audio/mp3" => ".mp3",
            "audio/wav" or "audio/x-wav" => ".wav",
            "audio/ogg" => ".ogg",
            "audio/webm" => ".webm",
            "audio/flac" => ".flac",
            "audio/aac" => ".aac",
            _ => ".bin",
        };
}
