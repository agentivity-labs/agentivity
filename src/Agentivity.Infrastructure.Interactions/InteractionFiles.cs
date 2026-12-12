using System.Text.Json;
using Agentivity.Domain.Arguments;
using Agentivity.Infrastructure.Storage.Files;

namespace Agentivity.Infrastructure.Interactions;

/// <summary>
/// The files a person is shown with a request (the photos of a visit, the PDF to approve): they ride on the request under
/// <see cref="Key"/>, as JSON. A channel that draws them (the chat) shows the images as a gallery and the documents as a list to
/// open; any other names them in its text (<see cref="ToText"/>). They are read from the workspace by whoever may see the execution.
/// </summary>
public static class InteractionFiles
{
    /// <summary>The key of the files in the metadata of their request, as JSON.</summary>
    public const string Key = "interaction.files";

    /// <summary>The most files shown with one request.</summary>
    public const int MaxFiles = 20;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The files <paramref name="value"/> names (what a step gives: files, their ids), as the workspace knows them (with their
    /// names and types); none for nothing given. A file that is not there stops the step: an approval without what it is about
    /// would be given blind.
    /// </summary>
    public static async Task<IReadOnlyList<FileRef>> ResolveAsync(object? value, CancellationToken cancellationToken)
    {
        if (value is null || value is string text && string.IsNullOrWhiteSpace(text))
            return [];
        var named = FileRef.ListFrom(value);
        IReadOnlyList<FileRef> files = WorkspaceFiles.Current is { } workspace ? await workspace.ResolveManyAsync(value, cancellationToken).ConfigureAwait(false) : named;
        if (files.Count < named.Count)
        {
            var missing = named.First(n => files.All(f => f.Id != n.Id));
            throw new InvalidOperationException($"The file '{missing.Name ?? missing.Id}' to show is not a file of the workspace: it was removed, or it is no longer kept.");
        }

        return files.Count > MaxFiles ? throw new InvalidOperationException($"A request shows {MaxFiles} files at most; {files.Count} were given.") : files;
    }

    /// <summary>Puts <paramref name="files"/> on <paramref name="metadata"/>; nothing when there is none.</summary>
    public static void Put(IDictionary<string, object?> metadata, IReadOnlyList<FileRef> files)
    {
        if (files.Count > 0)
            metadata[Key] = JsonSerializer.Serialize(files, Json);
    }

    /// <summary>The files a request carries; none when it has none.</summary>
    public static IReadOnlyList<FileRef> Of(InteractionRequest request)
    {
        if (request.Metadata?.TryGetValue(Key, out var raw) != true || raw is null)
            return [];
        var text = raw is JsonElement { ValueKind: JsonValueKind.String } element ? element.GetString() : raw is JsonElement other ? other.GetRawText() : raw.ToString();
        if (string.IsNullOrWhiteSpace(text))
            return [];
        try
        {
            return JsonSerializer.Deserialize<List<FileRef>>(text, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The files named in a text, for a channel that cannot show them (one line each).</summary>
    public static string ToText(IReadOnlyList<FileRef> files) =>
        files.Count == 0 ? string.Empty : "Files: " + string.Join(", ", files.Select(f => f.Name ?? f.Id));

    /// <summary>Where a person signed in reads the file: the address of the instance, relative.</summary>
    public static string AddressOf(FileRef file) => $"/api/v1/files/{Uri.EscapeDataString(file.Id)}";
}
