using Agentivity.Domain.Arguments;
using Agentivity.Infrastructure.Storage.Files;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.Communication;

/// <summary>A file sent with an e-mail: its name, its type and its bytes.</summary>
public sealed record EmailAttachment(string Name, string MimeType, byte[] Bytes);

/// <summary>
/// The files an e-mail is sent with, read from the files of the workspace (a PDF a step made, the photos of a conversation, an
/// upload): given as files, by their ids, or as addresses. What a service takes at most is checked before anything is sent: a file
/// that is not there, too many files or too heavy ones stop the step and say so, rather than an e-mail going without them.
/// </summary>
public static class EmailAttachments
{
    /// <summary>The most files one e-mail is sent with.</summary>
    public const int MaxCount = 20;

    private const long Mb = 1024 * 1024;

    // What each service takes, the files together, before they are encoded (base64 makes them a third heavier): what the service
    // says of a whole message, less the encoding and some room for the text (read 2026-11-24).
    public const long Smtp = 18 * Mb;
    public const long Resend = 28 * Mb;
    public const long SendGrid = 20 * Mb;
    public const long Postmark = 7 * Mb;
    public const long Brevo = 14 * Mb;

    /// <summary>The files <paramref name="value"/> names, read; none when nothing is given.</summary>
    public static async Task<IReadOnlyList<EmailAttachment>> ReadAsync(object? value, long mostBytes, string service, CancellationToken cancellationToken)
    {
        if (value is null || value is string { Length: 0 } || value is string text && string.IsNullOrWhiteSpace(text))
            return [];
        if (value is System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined })
            return [];

        var files = WorkspaceFiles.Current ?? throw new InvalidOperationException("The files of the workspace cannot be reached here: the attachments cannot be read.");
        var found = await files.ResolveManyAsync(value, cancellationToken).ConfigureAwait(false);
        var named = FileRef.ListFrom(value);
        // A file named that is not there, or a text that names no file: said, rather than the e-mail going without it.
        if (found.Count < named.Count || (found.Count == 0 && value is string written && written.Trim() != "[]"))
        {
            var missing = named.FirstOrDefault(n => found.All(f => f.Id != n.Id));
            throw new InvalidOperationException($"The attachment '{missing?.Name ?? missing?.Id ?? Describe(value)}' is not a file of the workspace: it was removed, it is no longer kept, or it is not a file.");
        }

        if (found.Count > MaxCount)
            throw new InvalidOperationException($"An e-mail is sent with {MaxCount} files at most; {found.Count} were given.");

        var attachments = new List<EmailAttachment>();
        long total = 0;
        foreach (var file in found)
        {
            var bytes = await files.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"The attachment '{file.Name ?? file.Id}' is not there any more: it was removed, or it is no longer kept.");
            total += bytes.LongLength;
            if (total > mostBytes)
                throw new InvalidOperationException($"The attachments are too heavy for {service}: {MbOf(found.Count == 1 ? bytes.LongLength : total)} together at least, {MbOf(mostBytes)} at most. Send fewer or lighter files, or a link to them.");
            var mime = file.MimeType is { Length: > 0 } type ? type : FileRef.GuessMimeType(file.Name);
            attachments.Add(new EmailAttachment(NameOf(file, mime), mime, bytes));
        }

        return attachments;
    }

    private static string NameOf(FileRef file, string mime)
    {
        if (!string.IsNullOrWhiteSpace(file.Name))
            return file.Name;
        var extension = mime switch
        {
            "application/pdf" => ".pdf",
            "image/jpeg" => ".jpg",
            "image/png" => ".png",
            "image/webp" => ".webp",
            "text/plain" => ".txt",
            "text/csv" => ".csv",
            _ => string.Empty,
        };
        return $"file-{file.Id[..Math.Min(8, file.Id.Length)]}{extension}";
    }

    private static string MbOf(long bytes) => $"{bytes / (double)Mb:0.#} MB";

    private static string Describe(object value)
    {
        var text = value.ToString() ?? string.Empty;
        return text.Length > 60 ? text[..57] + "…" : text;
    }
}
