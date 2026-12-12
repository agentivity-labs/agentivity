using Agentivity.Domain.Arguments;
using Agentivity.Infrastructure.Core;
using Agentivity.Infrastructure.Web;

namespace Agentivity.Infrastructure.Storage.Files;

/// <summary>Where the bytes of an <see cref="ImageRef"/> are read: its data, the images the workspace keeps by its id, an old local path, or its public address.</summary>
public static class ImageRefs
{
    /// <summary>
    /// The bytes of <paramref name="image"/>; null when none of what it names can be read. A local path is read only outside the
    /// files of the installation, and an address only on the public internet: what is read may go to a model.
    /// </summary>
    public static async Task<byte[]?> ReadBytesAsync(ImageRef image, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (DataOf(image.Url) is { } data)
            return data;

        if (!string.IsNullOrWhiteSpace(image.LocalPath) && File.Exists(image.LocalPath))
            return await File.ReadAllBytesAsync(InstallationFiles.Current.EnsureOutside(image.LocalPath), cancellationToken).ConfigureAwait(false);

        if (!string.IsNullOrWhiteSpace(image.Id) && FileStores.Current is { } files
            && await files.ReadByIdAsync(image.Id, FileAreas.ImageSources, cancellationToken).ConfigureAwait(false) is { } stored)
            return stored;

        if (!string.IsNullOrWhiteSpace(image.Url) && Uri.TryCreate(image.Url, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            using var http = new HttpClient(PublicNetwork.CreateHandler(followRedirects: true));
            return await http.GetByteArrayAsync(uri, cancellationToken).ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>The type of <paramref name="image"/>: the one it says, else the one of its data, else the one its name says.</summary>
    public static string MimeTypeOf(ImageRef image) =>
        image.MimeType is { Length: > 0 } given ? given
        : image.Url is { } url && url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && url.IndexOf(';') is > 5 and var end ? url[5..end]
        : FileRef.GuessMimeType(image.FileName ?? image.LocalPath ?? image.Url);

    // The bytes of a data address (data:image/png;base64,…); null for another address.
    private static byte[]? DataOf(string? url)
    {
        if (url is null || !url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            return null;
        var comma = url.IndexOf(',');
        if (comma < 0 || !url[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
            return null;
        try
        {
            return Convert.FromBase64String(url[(comma + 1)..]);
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
