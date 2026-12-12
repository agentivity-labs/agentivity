using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Domain.Arguments;
using Agentivity.Infrastructure.Core.Llm.Usage;
using Agentivity.Infrastructure.Storage.Files;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>A file of the workspace, read to be sent to a service: its name, its type, its bytes.</summary>
public sealed record GivenFile(string Name, string MimeType, byte[] Bytes);

/// <summary>
/// What the file services (Drive, Dropbox, Box) share with the files of the workspace: a file of the workspace put there (a PDF a
/// step made, a photo of the conversation), and a file read from there kept as a file of the workspace, with the execution that read
/// it, so that a step after it shows it, sends it or reads it.
/// </summary>
public static class ConnectorFiles
{
    public const string FieldName = "workspace_file";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The field of an upload that takes a file of the workspace.</summary>
    public static readonly ConnectorField Given = new(FieldName, "Or a file of the workspace: a PDF a step made, a photo of the conversation (the file, or its ID)", ConnectorFieldKind.File, ConnectorFieldPlace.None);

    /// <summary>The file of the workspace the call gives, read; null when it gives none. A file that is not there is said.</summary>
    public static async Task<GivenFile?> GivenAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        var raw = call.Inputs.Raw(FieldName);
        if (raw is null || raw is string text && string.IsNullOrWhiteSpace(text) || raw is JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined })
            return null;
        if (raw is JsonElement { ValueKind: JsonValueKind.String } written && string.IsNullOrWhiteSpace(written.GetString()))
            return null;

        var files = WorkspaceFiles.Current ?? throw new ConnectorException("The files of the workspace cannot be reached here.");
        var file = await files.ResolveAsync(raw, cancellationToken).ConfigureAwait(false)
            ?? throw new ConnectorException("The file given is not a file of the workspace: it was removed, it is no longer kept, or it is not a file.");
        var bytes = await files.ReadAllBytesAsync(file, cancellationToken).ConfigureAwait(false)
            ?? throw new ConnectorException($"The file '{file.Name ?? file.Id}' is not there any more: it was removed, or it is no longer kept.");
        var name = file.Name is { Length: > 0 } given ? given : file.Id;
        return new GivenFile(name, file.MimeType is { Length: > 0 } type ? type : FileRef.GuessMimeType(name), bytes);
    }

    /// <summary>The most a file read from a service is, to be kept by the workspace.</summary>
    public static long MaxBytes => WorkspaceFiles.Current?.MaxFileBytes ?? 25L * 1024 * 1024;

    /// <summary>
    /// <paramref name="bytes"/> kept as a file of the workspace, with the execution that read it: the result of a download, with
    /// <c>file</c> (the file, for a step that takes one), its <c>file_id</c>, its name, type and size.
    /// </summary>
    public static async Task<JsonObject> KeepAsync(ConnectorCall call, string name, string? mimeType, byte[] bytes, CancellationToken cancellationToken)
    {
        var files = WorkspaceFiles.Current ?? throw new ConnectorException("The files of the workspace cannot be reached here: the file cannot be kept.");
        var executionId = call.Services?.ExecutionId ?? LlmCallScope.Current?.ExecutionId;
        var kept = await files.SaveAsync(bytes, name, mimeType is { Length: > 0 } type && type != "application/octet-stream" ? type : FileRef.GuessMimeType(name), FileAreas.Files, executionId, cancellationToken: cancellationToken).ConfigureAwait(false);
        return new JsonObject
        {
            ["file"] = JsonSerializer.SerializeToNode(kept, Json),
            ["file_id"] = kept.Id,
            ["name"] = kept.Name,
            ["mime_type"] = kept.MimeType,
            ["size_bytes"] = kept.SizeBytes,
        };
    }
}
