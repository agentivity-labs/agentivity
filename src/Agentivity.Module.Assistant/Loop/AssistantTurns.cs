using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;

namespace Agentivity.Module.Assistant.Loop;

/// <summary>
/// One turn of the assistant going on, apart from whoever watches it: what it did so far is kept, so that a page loaded again reads
/// it from the start and follows the rest. Leaving does not stop it; only <see cref="Stop"/> does.
/// </summary>
public sealed class AssistantTurn : IAssistantEventSink
{
    private readonly List<AssistantEvent> _events = [];
    private readonly CancellationTokenSource _stop = new();
    private TaskCompletionSource _moved = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _ended;

    public string? ChangesetId { get; private set; }

    internal CancellationToken Stopping => _stop.Token;

    internal TaskCompletionSource<string> Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Stop() => _stop.Cancel();

    public ValueTask EmitAsync(AssistantEvent assistantEvent, CancellationToken cancellationToken = default)
    {
        lock (_events)
        {
            _events.Add(assistantEvent);
            if (assistantEvent is RunStarted started)
            {
                ChangesetId = started.ChangesetId;
                Started.TrySetResult(started.ChangesetId);
            }

            Wake();
        }

        return ValueTask.CompletedTask;
    }

    internal void End()
    {
        lock (_events)
        {
            _ended = true;
            Wake();
        }

        // A turn refused before it started has no changeset to tell.
        Started.TrySetResult("");
    }

    private void Wake()
    {
        var moved = _moved;
        _moved = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        moved.TrySetResult();
    }

    /// <summary>Hands <paramref name="sink"/> every event from the start, then each one as it comes, until the turn ends or the watcher leaves.</summary>
    public async Task WatchAsync(IAssistantEventSink sink, CancellationToken cancellationToken)
    {
        var next = 0;
        while (true)
        {
            AssistantEvent[] fresh;
            Task moved;
            bool ended;
            lock (_events)
            {
                fresh = [.. _events.Skip(next)];
                moved = _moved.Task;
                ended = _ended;
            }

            foreach (var e in fresh)
                await sink.EmitAsync(e, cancellationToken).ConfigureAwait(false);
            next += fresh.Length;

            if (ended)
                return;
            await moved.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// The turns going on. A turn belongs to the server, not to the request that asked for it: the request only watches. A person who
/// loaded the page again, or whose page froze, finds the work going on instead of having lost it, and does not start it twice.
/// </summary>
public sealed class AssistantTurns(AssistantLoop loop, IHttpContextAccessor? requests = null, ILogger<AssistantTurns>? logger = null)
{
    private readonly ConcurrentDictionary<string, AssistantTurn> _running = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The turn going on for this changeset, if there is one.</summary>
    public AssistantTurn? Find(string changesetId) => _running.GetValueOrDefault(changesetId);

    public bool IsRunning(string changesetId) => _running.ContainsKey(changesetId);

    /// <summary>Starts a turn; null when one is already going on for this changeset (it is to be watched, not started again).</summary>
    public AssistantTurn? Start(AssistantTurnRequest request)
    {
        var turn = new AssistantTurn();
        if (request.ChangesetId is { } known && !_running.TryAdd(known, turn))
            return null;

        var caller = requests?.HttpContext?.User;
        var spaces = Agentivity.Infrastructure.Identity.SpaceScope.Carried();
        Agentivity.Infrastructure.Experience.Journey.Note(Agentivity.Infrastructure.Experience.JourneyNames.AssistantUsed, personId: Agentivity.Infrastructure.Identity.Caller.From(caller)?.Id);

        // Its own flow: nothing of the request goes on with it, except who asked (the drafts are read as theirs) and the spaces
        // they work in (the work is kept in their space, and reads only what they see).
        using (ExecutionContext.SuppressFlow())
            _ = Agentivity.Infrastructure.Hosting.InactivityCoordinator.Current.Run("assistant.turn", () => RunAsync(turn, request, caller, spaces));
        return turn;
    }

    private async Task RunAsync(AssistantTurn turn, AssistantTurnRequest request, ClaimsPrincipal? caller, Func<IDisposable> spaces)
    {
        if (requests is not null && caller is not null)
            requests.HttpContext = new DefaultHttpContext { User = caller };
        using var inTheirSpaces = spaces();

        // A first message has no changeset until the turn makes one: it is known by then.
        var sink = new Registering(this, turn);
        try
        {
            await loop.RunAsync(request, sink, turn.Stopping).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Stopped by the person: the loop kept what was done.
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Assistant turn failed");
            await turn.EmitAsync(new RunFailed("assistant_error", "The turn stopped on an error: " + StepDetail.Short(ex.Message), StepDetail.Of(ex)), CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            if (turn.ChangesetId is { } id)
                _running.TryRemove(new KeyValuePair<string, AssistantTurn>(id, turn));
            else if (request.ChangesetId is { } known)
                _running.TryRemove(new KeyValuePair<string, AssistantTurn>(known, turn));
            turn.End();
        }
    }

    private sealed class Registering(AssistantTurns turns, AssistantTurn turn) : IAssistantEventSink
    {
        public ValueTask EmitAsync(AssistantEvent e, CancellationToken cancellationToken = default)
        {
            if (e is RunStarted started)
                turns._running.TryAdd(started.ChangesetId, turn);
            return turn.EmitAsync(e, cancellationToken);
        }
    }
}
