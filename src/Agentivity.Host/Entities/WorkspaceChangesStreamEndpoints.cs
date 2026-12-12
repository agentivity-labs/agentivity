using System.Text.Json;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Storage.Workspace;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Agentivity.Host.Entities;

/// <summary>
/// What changes in the workspace, as it happens, so that an open page shows it without a reload: an agent, a team, a workflow, a
/// prompt, a Data Table, a knowledge base or a trigger made, changed, moved or deleted — by a person, the assistant, an import or
/// the API — and who sees what. Each person is told only of the spaces they see.
/// <para>
/// Route: GET /api/v1/streams/workspace/changes (Server-Sent Events). Each <c>change</c> event carries <c>kind</c> (saved, deleted,
/// moved, folders, access), <c>type</c>, <c>id</c> and <c>spaceId</c> (and <c>toSpaceId</c> for a move), never the content: the page
/// reads again what it shows. <c>access</c> ends the stream: the page connects again, with the rights of now, and reads everything
/// again. Nothing is replayed: a page that connects (again) reads everything it shows.
/// </para>
/// </summary>
public static class WorkspaceChangesStreamEndpoints
{
    public const string Route = "/streams/workspace/changes";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    public static IEndpointRouteBuilder MapWorkspaceChangesStreamApi(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapV1()
            .MapGet(Route, (HttpContext context, [FromServices] WorkspaceChanges changes) => StreamAsync(context, changes))
            .WithName("StreamWorkspaceChanges")
            .WithSummary("What changes in the libraries of the spaces one sees, as it happens (SSE): a page shows it without a reload")
            .Produces(StatusCodes.Status200OK, typeof(string), "text/event-stream")
            .Requires(Permissions.LibraryRead)
            .WithTags("Streams");
        return endpoints;
    }

    private static async Task StreamAsync(HttpContext context, WorkspaceChanges changes)
    {
        var response = context.Response;
        var ct = context.RequestAborted;
        // What the person sees now: a change of rights ends the stream, so it never tells of a space they were taken out of.
        var access = SpaceScope.AccessOf(context);
        var caller = Caller.From(context.User)?.Id;
        var reader = changes.Listen(ct);

        response.StatusCode = StatusCodes.Status200OK;
        response.Headers.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache, no-store";
        response.Headers.Connection = "keep-alive";
        response.Headers.Append("X-Accel-Buffering", "no");

        try
        {
            await response.StartAsync(ct).ConfigureAwait(false);
            await response.WriteAsync("retry: 3000\n", ct).ConfigureAwait(false);
            await WriteAsync(response, "ready", new { }, ct).ConfigureAwait(false);

            using var heartbeat = new PeriodicTimer(TimeSpan.FromSeconds(20));
            var beat = heartbeat.WaitForNextTickAsync(ct).AsTask();
            var next = reader.WaitToReadAsync(ct).AsTask();
            while (!ct.IsCancellationRequested)
            {
                if (await Task.WhenAny(next, beat).ConfigureAwait(false) == beat)
                {
                    await response.WriteAsync(": heartbeat\n\n", ct).ConfigureAwait(false);
                    await response.Body.FlushAsync(ct).ConfigureAwait(false);
                    beat = heartbeat.WaitForNextTickAsync(ct).AsTask();
                    continue;
                }

                if (!await next.ConfigureAwait(false))
                    break;
                while (reader.TryRead(out var change))
                {
                    if (!change.IsFor(access.Sees, caller))
                        continue;
                    await WriteAsync(response, "change", change, ct).ConfigureAwait(false);
                    if (change.Kind == WorkspaceChange.Access)
                        return;
                }

                next = reader.WaitToReadAsync(ct).AsTask();
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The page went away.
        }
    }

    private static async Task WriteAsync(HttpResponse response, string name, object payload, CancellationToken ct)
    {
        await response.WriteAsync($"event: {name}\ndata: {JsonSerializer.Serialize(payload, payload.GetType(), Json)}\n\n", ct).ConfigureAwait(false);
        await response.Body.FlushAsync(ct).ConfigureAwait(false);
    }
}
