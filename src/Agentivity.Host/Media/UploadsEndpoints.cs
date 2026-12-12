using Agentivity.Domain.Arguments;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Options;
using Agentivity.Infrastructure.Storage.Files;
using Agentivity.Infrastructure.Workflow.Services.Media;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using static Agentivity.Infrastructure.Http.ApiEndpointHelpers;

namespace Agentivity.Host.Media;

/// <summary>
/// Hands a run the files it reads later — a CV, a contract, the photos of a message. Each file is kept in the uploads of the file
/// store under a GUID (<see cref="WorkspaceFiles"/>, kept the days of <see cref="UploadCacheOptions.RetentionDays"/>), with a record
/// of who uploaded it; the answer is the small reference a widget returns to the workflow, and the file as a <see cref="FileRef"/>.
/// One file (<c>file</c>) answers as it always did, with <c>file</c> besides; several (<c>files</c>, each a file) answer
/// <c>files: [...]</c>. Who uploaded a file reads it back through <c>/api/v1/files/{id}</c>.
/// </summary>
public static class UploadsEndpoints
{
    public static IEndpointRouteBuilder MapUploadsApi(this IEndpointRouteBuilder routes)
    {
        var v1 = routes.MapV1();

        v1.MapPost(
            "/uploads",
            async (HttpContext httpContext, UploadCacheService uploads, WorkspaceFiles files, IOptions<UploadCacheOptions> options, CancellationToken ct) =>
            {
                var maxFiles = Math.Max(1, options.Value.MaxFilesPerRequest);
                // Leave headroom over the files for the multipart envelope: the limit is raised for the uploads only.
                var bodyLimit = (uploads.MaxFileSizeBytes * maxFiles) + (1024 * 1024);
                httpContext.Features.Get<IHttpMaxRequestBodySizeFeature>()!.MaxRequestBodySize = bodyLimit;
                httpContext.Features.Set<IFormFeature>(new FormFeature(httpContext.Request, new Microsoft.AspNetCore.Http.Features.FormOptions { MultipartBodyLengthLimit = bodyLimit, ValueCountLimit = maxFiles + 64 }));

                // A file over the limit gets one answer, whether this endpoint sees it or the server stops reading it first.
                var limitMb = uploads.MaxFileSizeBytes / (1024 * 1024);
                IResult TooLarge() => ApiError(StatusCodes.Status413PayloadTooLarge, code: "file_too_large", userMessage: $"That file is too large: the limit is {limitMb} MB.", detail: $"The limit is {limitMb} MB.");

                if (!httpContext.Request.HasFormContentType)
                {
                    return ApiValidationError(code: "file_required", userMessage: "A file is required.", detail: "Expected multipart/form-data with a 'file' field, or 'files' fields.");
                }

                IFormCollection form;
                try
                {
                    form = await httpContext.Request.ReadFormAsync(ct);
                }
                catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
                {
                    return TooLarge();
                }
                catch (InvalidDataException)
                {
                    return TooLarge();
                }

                var createdBy = Caller.From(httpContext.User)?.Id;
                var several = form.Files.GetFiles("files");
                if (several.Count > 0)
                {
                    if (several.Count > maxFiles)
                    {
                        return ApiValidationError(code: "too_many_files", userMessage: $"That is too many files at once: {maxFiles} at most.", detail: $"{several.Count} files were sent; the limit is {maxFiles}.");
                    }

                    if (several.Any(f => f.Length == 0))
                    {
                        return ApiValidationError(code: "file_required", userMessage: "A file is empty.", detail: "Every 'files' form field holds a file that is not empty.");
                    }

                    if (several.Any(f => f.Length > uploads.MaxFileSizeBytes))
                    {
                        return TooLarge();
                    }

                    var kept = new List<FileRef>();
                    try
                    {
                        foreach (var each in several)
                        {
                            await using var content = each.OpenReadStream();
                            kept.Add(await files.SaveAsync(content, each.FileName, each.ContentType, FileAreas.Uploads, createdBy: createdBy, cancellationToken: ct));
                        }
                    }
                    catch
                    {
                        // Whole or nothing: the files kept before the one that failed go too.
                        foreach (var done in kept)
                            await uploads.DeleteAsync(done.Id, CancellationToken.None);
                        throw;
                    }

                    return Results.Ok(new { files = kept });
                }

                IFormFile? file = form.Files["file"];
                if (file is null || file.Length == 0)
                {
                    return ApiValidationError(code: "file_required", userMessage: "A file is required.", detail: "The 'file' form field is missing or empty.");
                }

                if (file.Length > uploads.MaxFileSizeBytes)
                {
                    return TooLarge();
                }

                await using var stream = file.OpenReadStream();
                FileRef saved = await files.SaveAsync(stream, file.FileName, file.ContentType, FileAreas.Uploads, createdBy: createdBy, cancellationToken: ct);
                return Results.Ok(new { fileId = saved.Id, name = saved.Name, mimeType = saved.MimeType, size = saved.SizeBytes ?? 0, file = saved });
            }
        )
            .WithSummary("Upload a file, or several, for a run to read");

        return routes;
    }
}
