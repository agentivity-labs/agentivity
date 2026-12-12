using Agentivity.Domain.Arguments;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Core;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Options;
using Agentivity.Infrastructure.Storage.Files;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Agentivity.Infrastructure.Workflow.Services.Media;

/// <summary>
/// Service for caching images from various sources (URL, base64, file upload).
/// Manages the image cache directory and handles cleanup of expired images.
/// </summary>
public sealed class ImageCacheService
{
    private const string Area = FileAreas.Images;
    private readonly IFileStore _files;
    private readonly ImageCacheOptions _options;
    private readonly HttpClient _httpClient;
    private readonly IMediaResourceUrlResolver _urlResolver;
    private readonly ILogger<ImageCacheService> _logger;
    private readonly IEdition? _edition;

    public ImageCacheService(IOptions<ImageCacheOptions> options, HttpClient httpClient, IMediaResourceUrlResolver urlResolver, ILogger<ImageCacheService> logger, IEdition? edition = null, IFileStore? files = null)
    {
        _edition = edition;
        _options = options?.Value ?? new ImageCacheOptions();
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _urlResolver = urlResolver ?? throw new ArgumentNullException(nameof(urlResolver));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));

        _files = files ?? new DiskFileStore(new Dictionary<string, string> { [Area] = PathResolver.Resolve(_options.Directory) });
    }

    /// <summary>
    /// Stores an image from a URL into the cache.
    /// </summary>
    public async ValueTask<ImageRef> CacheFromUrlAsync(string url, string? desiredSize = null, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Caching image from URL: {Url}", url);

        var id = Guid.NewGuid().ToString("N");
        var response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        var contentType = response.Content.Headers.ContentType?.MediaType ?? "image/png";
        var extension = GetExtensionFromMimeType(contentType);
        var fileName = $"{id}{extension}";
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        await _files.WriteAsync(Area, fileName, bytes, contentType, cancellationToken).ConfigureAwait(false);
        var localPath = _files.LocalPathOf(Area, fileName);

        _logger.LogDebug("Image cached from URL: {FileName} ({Size} bytes)", fileName, bytes.Length);

        return new ImageRef
        {
            Id = id,
            Url = url,
            LocalPath = localPath,
            FileName = fileName,
            MimeType = contentType,
            FileSizeBytes = bytes.Length,
            DesiredSize = desiredSize,
            CachedAt = DateTimeOffset.UtcNow,
        };
    }

    /// <summary>
    /// Stores an image from base64 data into the cache.
    /// </summary>
    public async ValueTask<ImageRef> CacheFromBase64Async(string base64Data, string mimeType = "image/png", string? desiredSize = null, CancellationToken cancellationToken = default)
    {
        // Check cancellation before starting
        cancellationToken.ThrowIfCancellationRequested();

        _logger.LogDebug("Caching image from base64 data");

        var id = Guid.NewGuid().ToString("N");
        var extension = GetExtensionFromMimeType(mimeType);
        var fileName = $"{id}{extension}";
        var bytes = Convert.FromBase64String(base64Data);

        // Written without the cancellation token: the write is short and should complete.
        await _files.WriteAsync(Area, fileName, bytes, mimeType, CancellationToken.None).ConfigureAwait(false);
        var localPath = _files.LocalPathOf(Area, fileName);

        _logger.LogDebug("Image cached from base64: {FileName} ({Size} bytes)", fileName, bytes.Length);

        var imageRef = new ImageRef
        {
            Id = id,
            Url = _urlResolver.ResolveUrl(id),
            LocalPath = localPath,
            FileName = fileName,
            MimeType = mimeType,
            FileSizeBytes = bytes.Length,
            DesiredSize = desiredSize,
            CachedAt = DateTimeOffset.UtcNow,
        };

        return imageRef;
    }

    /// <summary>
    /// Stores a local file into the cache (copy).
    /// </summary>
    public async ValueTask<ImageRef> CacheFromFileAsync(string sourcePath, string? desiredSize = null, CancellationToken cancellationToken = default)
    {
        _logger.LogDebug("Caching image from file: {SourcePath}", sourcePath);

        // A file of the installation copied here would be among the media the workflows read.
        InstallationFiles.Current.EnsureOutside(sourcePath);

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException("Source image file not found.", sourcePath);
        }

        var id = Guid.NewGuid().ToString("N");
        var extension = Path.GetExtension(sourcePath);
        var fileName = $"{id}{extension}";
        long size;
        await using (var source = File.OpenRead(sourcePath))
        {
            size = source.Length;
            await _files.WriteAsync(Area, fileName, source, GuessMimeType(extension), cancellationToken).ConfigureAwait(false);
        }
        var localPath = _files.LocalPathOf(Area, fileName);

        _logger.LogDebug("Image cached from file: {FileName} ({Size} bytes)", fileName, size);

        return new ImageRef
        {
            Id = id,
            Url = _urlResolver.ResolveUrl(id),
            LocalPath = localPath,
            FileName = fileName,
            MimeType = GuessMimeType(extension),
            FileSizeBytes = size,
            DesiredSize = desiredSize,
            CachedAt = DateTimeOffset.UtcNow,
        };
    }

    /// <summary>
    /// Stores raw bytes into the cache.
    /// </summary>
    public async ValueTask<ImageRef> CacheFromBytesAsync(byte[] bytes, string mimeType = "image/png", string? desiredSize = null, CancellationToken cancellationToken = default)
    {
        var id = Guid.NewGuid().ToString("N");
        var extension = GetExtensionFromMimeType(mimeType);
        var fileName = $"{id}{extension}";
        await _files.WriteAsync(Area, fileName, bytes, mimeType, cancellationToken).ConfigureAwait(false);
        var localPath = _files.LocalPathOf(Area, fileName);

        _logger.LogDebug("Image cached from bytes: {FileName} ({Size} bytes)", fileName, bytes.Length);

        return new ImageRef
        {
            Id = id,
            Url = _urlResolver.ResolveUrl(id),
            LocalPath = localPath,
            FileName = fileName,
            MimeType = mimeType,
            FileSizeBytes = bytes.Length,
            DesiredSize = desiredSize,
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

    /// <summary>
    /// Gets or creates a placeholder image for the specified size.
    /// Placeholder images are reused across requests with the same size.
    /// </summary>
    public async ValueTask<ImageRef> GetOrCreatePlaceholderAsync(string size, CancellationToken cancellationToken = default)
    {
        var normalizedSize = NormalizePlaceholderSize(size);
        var placeholderId = $"placeholder_{normalizedSize}";
        var fileName = $"{placeholderId}.png";
        var placeholderPath = _files.LocalPathOf(Area, fileName);

        // Check if placeholder already exists
        if (await _files.FindAsync(Area, fileName, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            return new ImageRef
            {
                Id = placeholderId,
                Url = _urlResolver.ResolveUrl(placeholderId),
                LocalPath = placeholderPath,
                FileName = fileName,
                MimeType = "image/png",
                FileSizeBytes = existing.Size,
                DesiredSize = size,
                CachedAt = DateTimeOffset.UtcNow,
            };
        }

        // Generate placeholder image
        var (width, height) = ParseSizeDimensions(normalizedSize);
        var data = GeneratePlaceholderPng(width, height);

        await _files.WriteAsync(Area, fileName, data, "image/png", cancellationToken).ConfigureAwait(false);

        _logger.LogDebug("Created placeholder image: {FileName} ({Width}x{Height})", fileName, width, height);

        return new ImageRef
        {
            Id = placeholderId,
            Url = _urlResolver.ResolveUrl(placeholderId),
            LocalPath = placeholderPath,
            FileName = fileName,
            MimeType = "image/png",
            FileSizeBytes = data.Length,
            DesiredSize = size,
            CachedAt = DateTimeOffset.UtcNow,
        };
    }

    private static string NormalizePlaceholderSize(string size)
    {
        // Map friendly size names to dimensions
        return size?.Trim().ToLowerInvariant() switch
        {
            "landscape_large" or "landscape" or "wide" or "2048x1024" => "2048x1024",
            "landscape_medium" or "1536x1024" => "1536x1024",
            "portrait_large" or "portrait" or "1024x2048" => "1024x2048",
            "square_large" or "square" or "square_medium" or "1024x1024" => "1024x1024",
            "square_small" or "512x512" => "512x512",
            "thumbnail" or "256x256" => "256x256",
            _ => "1024x1024",
        };
    }

    private static (int Width, int Height) ParseSizeDimensions(string normalizedSize)
    {
        var parts = normalizedSize.Split('x');
        if (parts.Length == 2 && int.TryParse(parts[0], out var width) && int.TryParse(parts[1], out var height))
        {
            return (width, height);
        }

        return (1024, 1024);
    }

    private static byte[] GeneratePlaceholderPng(int width, int height)
    {
        // Generate a simple PNG with a solid gray background and centered text
        // This creates a minimal valid PNG file
        using var ms = new MemoryStream();

        // PNG signature
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

        // IHDR chunk
        WriteChunk(
            ms,
            "IHDR",
            writer =>
            {
                writer.Write(ToBigEndian(width));
                writer.Write(ToBigEndian(height));
                writer.Write((byte)8); // bit depth
                writer.Write((byte)2); // color type (RGB)
                writer.Write((byte)0); // compression
                writer.Write((byte)0); // filter
                writer.Write((byte)0); // interlace
            }
        );

        // IDAT chunk - compressed image data
        var rawData = new byte[(width * 3 + 1) * height];
        var idx = 0;
        for (var y = 0; y < height; y++)
        {
            rawData[idx++] = 0; // filter byte (none)
            for (var x = 0; x < width; x++)
            {
                // Gray color (#808080)
                rawData[idx++] = 0x80;
                rawData[idx++] = 0x80;
                rawData[idx++] = 0x80;
            }
        }

        using var compressedMs = new MemoryStream();
        using (var deflate = new System.IO.Compression.DeflateStream(compressedMs, System.IO.Compression.CompressionLevel.Fastest, leaveOpen: true))
        {
            deflate.Write(rawData);
        }

        var compressedData = compressedMs.ToArray();

        // Wrap in zlib format (header + data + adler32)
        var zlibData = new byte[2 + compressedData.Length + 4];
        zlibData[0] = 0x78; // zlib header
        zlibData[1] = 0x01; // fastest compression
        Array.Copy(compressedData, 0, zlibData, 2, compressedData.Length);
        var adler = ComputeAdler32(rawData);
        zlibData[^4] = (byte)(adler >> 24);
        zlibData[^3] = (byte)(adler >> 16);
        zlibData[^2] = (byte)(adler >> 8);
        zlibData[^1] = (byte)adler;

        WriteChunk(ms, "IDAT", writer => writer.Write(zlibData));

        // IEND chunk
        WriteChunk(ms, "IEND", _ => { });

        return ms.ToArray();
    }

    private static void WriteChunk(MemoryStream ms, string type, Action<BinaryWriter> writeData)
    {
        using var dataMs = new MemoryStream();
        using (var writer = new BinaryWriter(dataMs, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            writeData(writer);
        }

        var data = dataMs.ToArray();
        var typeBytes = System.Text.Encoding.ASCII.GetBytes(type);

        // Length
        ms.Write(ToBigEndianBytes(data.Length));

        // Type + Data for CRC
        var crcData = new byte[4 + data.Length];
        Array.Copy(typeBytes, 0, crcData, 0, 4);
        Array.Copy(data, 0, crcData, 4, data.Length);

        // Type
        ms.Write(typeBytes);

        // Data
        ms.Write(data);

        // CRC
        var crc = ComputeCrc32(crcData);
        ms.Write(ToBigEndianBytes((int)crc));
    }

    private static byte[] ToBigEndianBytes(int value)
    {
        return [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];
    }

    private static int ToBigEndian(int value)
    {
        return ((value & 0xFF) << 24) | ((value & 0xFF00) << 8) | ((value >> 8) & 0xFF00) | ((value >> 24) & 0xFF);
    }

    private static uint ComputeAdler32(byte[] data)
    {
        uint a = 1,
            b = 0;
        foreach (var d in data)
        {
            a = (a + d) % 65521;
            b = (b + a) % 65521;
        }
        return (b << 16) | a;
    }

    private static uint ComputeCrc32(byte[] data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc >> 1) ^ (0xEDB88320 * (crc & 1));
            }
        }
        return ~crc;
    }

    private static string GetExtensionFromMimeType(string mimeType)
    {
        return mimeType.ToLowerInvariant() switch
        {
            "image/png" => ".png",
            "image/jpeg" => ".jpg",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "image/svg+xml" => ".svg",
            "image/bmp" => ".bmp",
            _ => ".bin",
        };
    }

    private static string GuessMimeType(string extension)
    {
        return extension.ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".gif" => "image/gif",
            ".svg" => "image/svg+xml",
            ".bmp" => "image/bmp",
            _ => "application/octet-stream",
        };
    }
}
