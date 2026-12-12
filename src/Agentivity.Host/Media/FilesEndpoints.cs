using System.Security.Cryptography;
using Agentivity.Infrastructure.Core;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Storage.Files;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using static Agentivity.Infrastructure.Http.ApiEndpointHelpers;

namespace Agentivity.Host.Media;

/// <summary>
/// The links that open a file of the workspace without signing in, for a time: for an e-mail, for whoever approves. A link is the id
/// of the file sealed with the keys of the instance (ASP.NET Data Protection, limited in time): it cannot be made for another file,
/// nor kept beyond its time.
/// </summary>
public static class FileLinks
{
    private const string Purpose = "Agentivity.Files.Link.v1";

    /// <summary>The longest a link opens its file: 7 days.</summary>
    public const int MaxMinutes = 7 * 24 * 60;

    /// <summary>The token of a link to the file <paramref name="fileId"/>, valid until <paramref name="expiresAt"/>.</summary>
    public static string Sign(IDataProtectionProvider protection, string fileId, DateTimeOffset expiresAt) =>
        protection.CreateProtector(Purpose).ToTimeLimitedDataProtector().Protect(fileId, expiresAt);

    /// <summary>The id of the file <paramref name="token"/> opens; null for a token that is not one, or whose time is over.</summary>
    public static string? FileOf(IDataProtectionProvider protection, string? token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return null;
        try
        {
            return protection.CreateProtector(Purpose).ToTimeLimitedDataProtector().Unprotect(token, out _);
        }
        catch (CryptographicException)
        {
            return null;
        }
    }

    /// <summary>
    /// The keys that seal the links, kept with the data of the instance (<c>DataProtection:KeysPath</c>, by default
    /// <c>_data/keys</c>), so that a link made before a restart still opens.
    /// </summary>
    public static IServiceCollection AddFileLinks(this IServiceCollection services, IConfiguration configuration)
    {
        var keys = PathResolver.Resolve(configuration["DataProtection:KeysPath"] is { Length: > 0 } path ? path : "_data/keys");
        services.AddDataProtection().SetApplicationName("Agentivity").PersistKeysToFileSystem(new DirectoryInfo(keys));
        return services;
    }
}

/// <summary>
/// Reading a file of the workspace back (<see cref="WorkspaceFiles"/>): who uploaded it, who may see the execution that produced or
/// received it (who started it, those it is shared with, whoever may see the executions of others), and anyone for an image or a
/// sound (already served to all through <c>/resources/{id}</c>). A link limited in time opens it for anyone, without signing in.
/// Routes: /api/v1/files/{id}, /api/v1/files/{id}/link, /api/v1/files/{id}/content.
/// </summary>
public static class FilesEndpoints
{
    // Types a browser would run as a page of the instance: always downloaded, never shown.
    private static readonly HashSet<string> NeverShown = new(StringComparer.OrdinalIgnoreCase) { "text/html", "application/xhtml+xml", "image/svg+xml", "text/xml", "application/xml", "text/javascript", "application/javascript" };

    public static IEndpointRouteBuilder MapFilesApi(this IEndpointRouteBuilder routes)
    {
        var v1 = routes.MapV1();

        v1.MapGet(
            "/files/{id}",
            async (string id, bool? download, HttpContext http, WorkspaceFiles files, CancellationToken ct) =>
            {
                if (await files.FindAsync(id, ct) is not { } file)
                    return NotFound();
                if (!await MayReadAsync(http, file, ct))
                    return Refused();
                return await ServeAsync(http, files, file, download == true, ct);
            }
        )
            .WithSummary("Read a file of the workspace: one's own, or one of an execution one may see")
            .PeopleOnly()
            .AnyoneSignedIn();

        v1.MapGet(
            "/files/{id}/link",
            async (string id, int? minutes, HttpContext http, WorkspaceFiles files, IDataProtectionProvider protection, TimeProvider clock, CancellationToken ct) =>
            {
                var lasting = minutes ?? 60;
                if (lasting is < 1 or > FileLinks.MaxMinutes)
                    return ApiValidationError(code: "minutes_invalid", userMessage: $"A link lasts from 1 minute to {FileLinks.MaxMinutes / (24 * 60)} days.", detail: $"minutes is between 1 and {FileLinks.MaxMinutes}.");
                if (await files.FindAsync(id, ct) is not { } file)
                    return NotFound();
                if (!await MayReadAsync(http, file, ct))
                    return Refused();

                var expiresAt = clock.GetUtcNow().AddMinutes(lasting);
                var path = $"/api/v1/files/{Uri.EscapeDataString(file.File.Id)}/content?token={Uri.EscapeDataString(FileLinks.Sign(protection, file.File.Id, expiresAt))}";
                return Results.Ok(new { path, url = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}{path}", expiresAt });
            }
        )
            .WithSummary("A link that opens a file without signing in, for a time (60 minutes by default, 7 days at most)")
            .PeopleOnly()
            .AnyoneSignedIn();

        v1.MapGet(
            "/files/{id}/content",
            async (string id, string? token, bool? download, HttpContext http, WorkspaceFiles files, IDataProtectionProvider protection, CancellationToken ct) =>
            {
                if (FileLinks.FileOf(protection, token) is not { } opened || !string.Equals(opened, id, StringComparison.Ordinal))
                    return ApiError(StatusCodes.Status403Forbidden, code: "link_invalid", userMessage: "This link does not open the file: it is not valid, or its time is over.", detail: "The token is missing, not one of this instance, made for another file, or expired.");
                if (await files.FindAsync(id, ct) is not { } file)
                    return NotFound();
                return await ServeAsync(http, files, file, download == true, ct);
            }
        )
            .WithSummary("Open a file through a link limited in time")
            .PublicRoute("A link limited in time opens one file: its token, sealed with the keys of the instance, is checked.");

        return routes;
    }

    /// <summary>
    /// Whether the caller may read <paramref name="file"/>: the owner; anyone for an image or a sound; who kept it; whoever may see
    /// the execution it belongs to (see <see cref="ExecutionOwnership"/>).
    /// </summary>
    public static async Task<bool> MayReadAsync(HttpContext http, WorkspaceFile file, CancellationToken cancellationToken)
    {
        var user = http.User;
        if (Caller.From(user) is not { } caller)
            return false;
        if (caller.Kind == CallerKind.LocalOwner || CallerPermissions.IsOwner(user))
            return true;
        if (file.File.Area is FileAreas.Images or FileAreas.Audio)
            return true;
        if (file.CreatedBy is { Length: > 0 } by && string.Equals(by, caller.Id, StringComparison.Ordinal))
            return true;
        if (file.File.ExecutionId is not { Length: > 0 } executionId)
            return false;

        var services = http.RequestServices;
        if (services.GetService<IExecutionStarters>() is not { } starters)
            return false;
        var startedBy = await starters.OfExecutionAsync(executionId, cancellationToken).ConfigureAwait(false);
        var space = services.GetService<IExecutionSpaces>() is { } spaces ? await spaces.OfExecutionAsync(executionId, cancellationToken).ConfigureAwait(false) : null;
        var participants = services.GetService<IExecutionParticipants>() is { } shared ? await shared.OfExecutionAsync(executionId, cancellationToken).ConfigureAwait(false) : [];
        return ExecutionOwnership.MayReach(user, startedBy, space, SpaceScope.AccessOf(http), participants);
    }

    /// <summary>
    /// Whether the caller may give <paramref name="file"/> to the execution <paramref name="executionId"/> (a photo of a message, a file
    /// a workflow starts with): one they kept (uploaded), an image or a sound of the workspace, a file of this execution; anything for
    /// the owner. A file of another execution is not given by its id: whoever may read it there sends it again, or gives a link.
    /// </summary>
    public static bool MayGive(System.Security.Claims.ClaimsPrincipal user, WorkspaceFile file, string executionId, IReadOnlyList<Agentivity.Domain.Arguments.FileRef> executionFiles)
    {
        if (Caller.From(user) is not { } caller)
            return false;
        if (caller.Kind == CallerKind.LocalOwner || CallerPermissions.IsOwner(user))
            return true;
        if (file.File.Area is FileAreas.Images or FileAreas.Audio)
            return true;
        if (file.CreatedBy is { Length: > 0 } by && string.Equals(by, caller.Id, StringComparison.Ordinal))
            return true;
        return string.Equals(file.File.ExecutionId, executionId, StringComparison.Ordinal) || executionFiles.Any(f => string.Equals(f.Id, file.File.Id, StringComparison.OrdinalIgnoreCase));
    }

    // The file as it is: its type, its name; shown in the browser unless asked to download it (or it is a page a browser would run).
    private static async Task<IResult> ServeAsync(HttpContext http, WorkspaceFiles files, WorkspaceFile file, bool download, CancellationToken cancellationToken)
    {
        if (await files.OpenReadAsync(file.File, cancellationToken) is not { } content)
            return NotFound();
        var type = file.File.MimeType is { Length: > 0 } mime ? mime : "application/octet-stream";
        var name = file.File.Name is { Length: > 0 } given ? given : file.File.Id;
        var disposition = new ContentDispositionHeaderValue(download || NeverShown.Contains(type) ? "attachment" : "inline");
        disposition.SetHttpFileName(name);
        http.Response.Headers[HeaderNames.ContentDisposition] = disposition.ToString();
        http.Response.Headers[HeaderNames.XContentTypeOptions] = "nosniff";
        return Results.Stream(content, type, enableRangeProcessing: content.CanSeek);
    }

    private static IResult NotFound() => ApiNotFound(code: "file_not_found", userMessage: "There is no such file, or it is no longer kept.", detail: "No file of the workspace has this id.");

    private static IResult Refused() =>
        ApiError(StatusCodes.Status403Forbidden, code: "file_not_yours", userMessage: "This file is not yours to read: it belongs to an execution you cannot see.", detail: "Only who kept the file, and whoever may see its execution, read it.");
}
