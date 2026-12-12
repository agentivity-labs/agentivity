using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agentivity.Module.Assistant.Changesets;
using Agentivity.Module.Assistant.Loop;
using Agentivity.Module.Assistant.Operations;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Agentivity.Module.Assistant.Endpoints;

/// <summary>
/// The conversation with the assistant, as a stream of AG-UI events.
/// <c>POST /api/v1/assistant/messages</c> starts a new piece of work;
/// <c>POST /api/v1/assistant/changesets/{id}/messages</c> continues one;
/// <c>GET /api/v1/assistant/changesets/{id}/conversation</c> reads it back, and says when a turn is going on;
/// <c>GET /api/v1/assistant/changesets/{id}/turn</c> follows that turn, from its start;
/// <c>POST /api/v1/assistant/changesets/{id}/stop</c> stops it. A turn does not depend on the request that started it: closing or
/// loading the page again only stops watching.
/// </summary>
public static class AssistantConversationEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapAssistantConversationEndpoints(this IEndpointRouteBuilder routes)
    {
        var group = routes.MapGroup(AssistantBuilderEndpoints.RoutePrefix).WithTags("Assistant");

        // Which model connection the assistant would use right now (so a run can be labelled), or why there is none.
        group.MapGet(
            "/model",
            async (IAssistantModelProvider models, CancellationToken ct) =>
            {
                try
                {
                    var model = await models.ResolveAsync(ct);
                    return Results.Ok(new { connection = model.ConnectionName });
                }
                catch (AssistantModelUnavailableException ex)
                {
                    return Results.Json(new { code = ex.Code, error = ex.Message }, statusCode: StatusCodes.Status503ServiceUnavailable);
                }
            }
        )
            .WithSummary("Get the model connection the assistant uses");

        // What the saved workspace holds, in numbers and as a fingerprint: enough to show that a turn did not change it.
        group.MapGet(
            "/workspace",
            async (IEntityLookup lookup, CancellationToken ct) =>
            {
                var all = await lookup.ListAsync(limit: 100_000, cancellationToken: ct);
                var lines = all.OrderBy(e => e.Kind, StringComparer.Ordinal).ThenBy(e => e.Id, StringComparer.Ordinal).Select(e => $"{e.Kind}:{e.Id}:{e.Name}");
                var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(';', lines)))).ToLowerInvariant()[..16];
                return Results.Ok(new { total = all.Count, agents = all.Count(e => e.Kind == EntityKinds.Agent), teams = all.Count(e => e.Kind == EntityKinds.Team), workflows = all.Count(e => e.Kind == EntityKinds.Workflow), fingerprint });
            }
        )
            .WithSummary("Count and fingerprint the saved workspace");

        group.MapPost("/messages", (HttpContext context, AssistantTurns turns, SendMessageRequest request, CancellationToken ct) => StreamAsync(context, turns, request, null, ct))
            .WithSummary("Start a conversation with the assistant");

        group.MapPost("/changesets/{id}/messages", (HttpContext context, AssistantTurns turns, string id, SendMessageRequest request, CancellationToken ct) => StreamAsync(context, turns, request, id, ct))
            .WithSummary("Continue the assistant conversation of a changeset");

        group.MapGet(
            "/changesets/{id}/conversation",
            async (IBuilderApi api, AssistantTurns turns, string id, CancellationToken ct) =>
            {
                var changeset = await api.GetChangesetAsync(id, ct);
                return changeset is null ? Results.NotFound(new { error = $"No changeset '{id}'." }) : Results.Ok(new { changesetId = changeset.Id, name = changeset.Name, plan = changeset.Plan, messages = changeset.Conversation, running = turns.IsRunning(changeset.Id) });
            }
        )
            .WithSummary("Read back the conversation of a changeset");

        group.MapGet(
            "/changesets/{id}/turn",
            async (HttpContext context, IBuilderApi api, AssistantTurns turns, string id, CancellationToken ct) =>
            {
                // Only for someone who can read the changeset, and a turn that has ended has nothing more to say than the conversation.
                if (await api.GetChangesetAsync(id, ct) is null || turns.Find(id) is not { } turn)
                {
                    context.Response.StatusCode = StatusCodes.Status204NoContent;
                    return;
                }

                await WatchAsync(context, turn, ct);
            }
        )
            .WithSummary("Follow the turn going on in a changeset, from its start");

        group.MapPost(
            "/changesets/{id}/stop",
            async (IBuilderApi api, AssistantTurns turns, string id, CancellationToken ct) =>
            {
                if (await api.GetChangesetAsync(id, ct) is null)
                    return Results.NotFound(new { error = $"No changeset '{id}'." });
                turns.Find(id)?.Stop();
                return Results.Ok(new { stopped = true });
            }
        )
            .WithSummary("Stop the turn going on in a changeset; what was done is kept");

        return routes;
    }

    private static async Task StreamAsync(HttpContext context, AssistantTurns turns, SendMessageRequest request, string? changesetId, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request.Message))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new { error = "A message is required." }, ct);
            return;
        }

        var turn = turns.Start(new AssistantTurnRequest(request.Message, changesetId ?? request.ChangesetId, request.Context, request.AgentModelId));
        if (turn is null)
        {
            context.Response.StatusCode = StatusCodes.Status409Conflict;
            await context.Response.WriteAsJsonAsync(new { code = "turn_running", error = "The assistant is still working on this. Wait for it to finish, or stop it." }, ct);
            return;
        }

        await WatchAsync(context, turn, ct);
    }

    internal static async Task WatchAsync(HttpContext context, AssistantTurn turn, CancellationToken ct)
    {
        context.Response.Headers.ContentType = "text/event-stream";
        context.Response.Headers.CacheControl = "no-cache, no-store";
        context.Response.Headers.Connection = "keep-alive";
        context.Response.Headers.Append("X-Accel-Buffering", "no");
        await context.Response.StartAsync(ct);

        // A model may think, or write a long answer, for minutes without an event: a proxy on the way (some cut at 100 seconds)
        // takes a stream that says nothing for a dead one and cuts it. A comment line every few seconds says the turn goes on.
        var sink = new SseSink(context.Response);
        using var watching = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var beating = BeatAsync(sink, watching.Token);
        try
        {
            await turn.WatchAsync(sink, ct);
        }
        catch (OperationCanceledException)
        {
            // The person left: the turn goes on, and can be followed again.
        }
        finally
        {
            await watching.CancelAsync();
            await beating;
        }
    }

    /// <summary>How often a stream with nothing to say says it is still there.</summary>
    internal static TimeSpan Heartbeat { get; set; } = TimeSpan.FromSeconds(15);

    private static async Task BeatAsync(SseSink sink, CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(Heartbeat);
            while (await timer.WaitForNextTickAsync(ct))
                await sink.BeatAsync(ct);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ObjectDisposedException or InvalidOperationException)
        {
            // The stream is over, or its reader left.
        }
    }

    private sealed class SseSink(HttpResponse response) : IAssistantEventSink
    {
        private string? _runId;
        private string? _threadId;

        public async ValueTask EmitAsync(AssistantEvent e, CancellationToken cancellationToken = default)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            switch (e)
            {
                case RunStarted s:
                    _runId = s.RunId;
                    _threadId = s.ChangesetId;
                    await Frame("RUN_STARTED", new { type = "RUN_STARTED", runId = s.RunId, threadId = s.ChangesetId, timestamp = now }, cancellationToken);
                    break;
                case AssistantText t:
                    var messageId = Guid.NewGuid().ToString("N");
                    await Frame("TEXT_MESSAGE_START", new { type = "TEXT_MESSAGE_START", messageId, role = "assistant", timestamp = now }, cancellationToken);
                    await Frame("TEXT_MESSAGE_CONTENT", new { type = "TEXT_MESSAGE_CONTENT", messageId, delta = t.Content, timestamp = now }, cancellationToken);
                    await Frame("TEXT_MESSAGE_END", new { type = "TEXT_MESSAGE_END", messageId, timestamp = now }, cancellationToken);
                    break;
                case ToolStarted ts:
                    await Frame("TOOL_CALL_START", new { type = "TOOL_CALL_START", toolCallId = ts.CallId, toolCallName = ts.Tool, summary = ts.Summary, timestamp = now }, cancellationToken);
                    break;
                case ToolFinished tf:
                    await Frame("TOOL_CALL_END", new { type = "TOOL_CALL_END", toolCallId = tf.CallId, timestamp = now }, cancellationToken);
                    await Frame("TOOL_CALL_RESULT", new { type = "TOOL_CALL_RESULT", toolCallId = tf.CallId, content = tf.Summary, ok = tf.Ok, detail = tf.Detail, timestamp = now }, cancellationToken);
                    break;
                case ChangesetChanged c:
                    await Frame("CUSTOM_EVENT", new { type = "CUSTOM_EVENT", name = "changeset_updated", value = c.Summary, timestamp = now }, cancellationToken);
                    break;
                case PlanChanged p:
                    await Frame("CUSTOM_EVENT", new { type = "CUSTOM_EVENT", name = "plan_updated", value = p.Plan, timestamp = now }, cancellationToken);
                    break;
                case Question q:
                    await Frame("CUSTOM_EVENT", new { type = "CUSTOM_EVENT", name = "question", value = new { text = q.Text, options = q.Options, pick = q.Pick }, timestamp = now }, cancellationToken);
                    break;
                case RunFinished f:
                    await Frame("RUN_FINISHED", new { type = "RUN_FINISHED", runId = _runId, threadId = _threadId, reason = f.Reason, steps = f.Steps, tokensUsed = f.TokensUsed, cachedTokens = f.CachedTokens, timestamp = now }, cancellationToken);
                    break;
                case RunFailed x:
                    await Frame("RUN_ERROR", new { type = "RUN_ERROR", code = x.Code, message = x.Message, detail = x.Detail, timestamp = now }, cancellationToken);
                    break;
            }
        }

        // The events and the heartbeat write to the same stream: one at a time.
        private readonly SemaphoreSlim _writing = new(1, 1);

        private ValueTask Frame(string type, object payload, CancellationToken ct) => WriteAsync($"event: {type}\ndata: {JsonSerializer.Serialize(payload, Json)}\n\n", ct);

        /// <summary>A comment line, which a reader of the stream passes over: only there to say the stream is alive.</summary>
        public ValueTask BeatAsync(CancellationToken ct) => WriteAsync(": keep-alive\n\n", ct);

        private async ValueTask WriteAsync(string text, CancellationToken ct)
        {
            await _writing.WaitAsync(ct);
            try
            {
                await response.WriteAsync(text, ct);
                await response.Body.FlushAsync(ct);
            }
            finally
            {
                _writing.Release();
            }
        }
    }
}

public sealed record SendMessageRequest(string Message, string? ChangesetId = null, AssistantContext? Context = null, string? AgentModelId = null);
