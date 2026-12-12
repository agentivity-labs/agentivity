using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Models;
using Agentivity.Infrastructure.Storage.Files;
using Agentivity.Infrastructure.Workflow.Services;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using Agentivity.Infrastructure.Options;

namespace Agentivity.Host.Settings;

/// <summary>The largest file the workspace takes. Null: the ceiling of the instance.</summary>
public sealed record FileLimitRequest(int? MaxFileSizeMb);

/// <summary>
/// The files of the workspace in its settings: the largest one taken (under the ceiling of the instance), and where they are kept
/// (another storage only where a module offers it). Routes: /api/v1/settings/files.
/// </summary>
public static class FileSettingsEndpoints
{
    /// <summary>A secret given back masked: the one kept stays.</summary>
    public const string Masked = "••••••••";

    public static IEndpointRouteBuilder MapFileSettingsApi(this IEndpointRouteBuilder routes)
    {
        var v1 = routes.MapV1();

        v1.MapGet("/settings/files", async (AppSettingsService settings, UploadCacheService uploads, IFileStore store, IOptions<UploadCacheOptions> options, [Microsoft.AspNetCore.Mvc.FromServices] IFileStorageView? storage, CancellationToken ct) =>
                Results.Ok(Describe((await settings.GetAsync(ct).ConfigureAwait(false)).Files, uploads, store, storage, options.Value)))
            .WithSummary("Read the largest file the workspace takes, and where its files are kept");

        v1.MapPut(
                "/settings/files",
                async (FileLimitRequest request, AppSettingsService settings, UploadCacheService uploads, IFileStore store, IOptions<UploadCacheOptions> options, [Microsoft.AspNetCore.Mvc.FromServices] IFileStorageView? storage, CancellationToken ct) =>
                {
                    var ceiling = (int)(uploads.CeilingBytes / (1024 * 1024));
                    if (request.MaxFileSizeMb is { } size && (size < 1 || size > ceiling))
                        return ApiEndpointHelpers.ApiValidationError(code: "file_size_invalid", userMessage: $"The largest file is between 1 and {ceiling} MB on this instance.", detail: $"maxFileSizeMb is between 1 and {ceiling}.");

                    var all = await settings.GetAsync(ct).ConfigureAwait(false);
                    all.Files.MaxFileSizeMb = request.MaxFileSizeMb is { } chosen && chosen < ceiling ? chosen : null;
                    await settings.SaveAsync(all, ct).ConfigureAwait(false);
                    uploads.UseMaxFileSizeMb(all.Files.MaxFileSizeMb);
                    return Results.Ok(Describe(all.Files, uploads, store, storage, options.Value));
                }
            )
            .WithSummary("Change the largest file the workspace takes (at most the ceiling of the instance)");

        return routes;
    }

    // What the settings say, as the Studio shows them: where the files are kept as a module says it, else the instance's own place.
    private static object Describe(FileSettings files, UploadCacheService uploads, IFileStore store, IFileStorageView? storage, UploadCacheOptions options) =>
        new
        {
            maxFileSizeMb = files.MaxFileSizeMb,
            effectiveMaxFileSizeMb = uploads.MaxFileSizeBytes / (1024 * 1024),
            ceilingMb = uploads.CeilingBytes / (1024 * 1024),
            maxFilesPerRequest = options.MaxFilesPerRequest,
            storageAvailable = storage?.Available ?? false,
            storage = storage?.Describe(files) ?? new { kind = "managed", inUse = "managed", managedKind = store.Kind },
        };
}
