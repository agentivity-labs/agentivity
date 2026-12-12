using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Interactions;
using Agentivity.Infrastructure.Repository;
using Agentivity.Observability.Contracts;
using Agentivity.Observability.Contracts.Events;
using ExecutionContext = Agentivity.Infrastructure.Execution.Executions.ExecutionContext;

namespace Agentivity.Host.Executions;

/// <summary>
/// Stops an execution for good: each of its runs is cancelled, every question it waits on is withdrawn (those its members asked
/// too, not only its current run's), and the execution says "cancelled" in memory as on disk. The one way to stop one: its cancel
/// route, and the deletion of what it runs (an execution of something deleted can never go on, and its questions would wait for ever).
/// </summary>
public sealed class ExecutionClosing(IRepository<ExecutionContext, ExecutionRecord> executions, IRepository<RunContext, RunRecord> runs, IInteractionRequestStore questions, IExecutionRecordStore records, IRunEventBus? events = null)
{
    /// <summary>Stops the executions of what <paramref name="entityId"/> is (an agent, a team, a workflow) that go on or wait; their ids.</summary>
    public async Task<IReadOnlyList<string>> CancelOfAsync(string entityId, CancellationToken ct)
    {
        var stopped = new List<string>();
        foreach (var record in (await records.ListByStatesAsync(["active", "paused"], ct).ConfigureAwait(false)).Where(r => string.Equals(r.EntityId, entityId, StringComparison.OrdinalIgnoreCase)))
        {
            // One whose runs had all ended already is not stopped by this: it says what its runs did, and the cleanup takes it.
            if ((await CancelAsync(record.ExecutionId, ct).ConfigureAwait(false)).Outcome == ExecutionCancelOutcome.Cancelled)
                stopped.Add(record.ExecutionId);
        }

        return stopped;
    }

    /// <summary>
    /// Stops the execution of that id. It says "cancelled" only when one of its runs accepted to stop, or when no run of it is
    /// known and it still went on or waited: an execution whose runs had all ended keeps the state they left (completed,
    /// failed…), so that it is not shown stopped and the cleanup still takes it in its time. The outcome says which, with the
    /// state the execution is in.
    /// </summary>
    public async Task<ExecutionCancel> CancelAsync(string executionId, CancellationToken ct)
    {
        if (await executions.FindAsync(executionId, ct).ConfigureAwait(false) is not { } execution)
            return new(ExecutionCancelOutcome.NotFound, null);

        var known = false;
        var stopped = false;
        RunContext? current = null;
        foreach (var runId in execution.RunIds.Append(execution.CurrentRunId).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (await runs.FindAsync(runId, ct).ConfigureAwait(false) is not { } run)
                continue;
            known = true;
            if (string.Equals(runId, execution.CurrentRunId, StringComparison.OrdinalIgnoreCase))
                current = run;
            if (run.TryCancel())
            {
                stopped = true;
                await runs.AddAsync(run, ct).ConfigureAwait(false);
                // Said on the run's stream too: an editor that follows it live learns it is over.
                events?.Publish(new RunEvent(RunId: run.RunId, DefinitionId: run.Kind.ToString().ToLowerInvariant(), RunKind: run.Kind, Kind: RunEventKind.run_cancelled, EventName: "run_cancelled", OccurredAtUtc: DateTimeOffset.UtcNow, Terminal: true, ExecutionId: executionId));
            }
        }

        if (!stopped && (known || !ExecutionContext.MayWait(execution.State)))
            return new(ExecutionCancelOutcome.AlreadyEnded, current is null ? execution.State : ExecutionContext.StateOf(current.Status));

        // Its questions go with it, whichever of its runs asked them: the form is no longer offered, and an answer has nothing to take up.
        foreach (var question in questions.GetPendingRequests().Where(q => Agentivity.Host.Identity.ExecutionStarters.IsOf(q, execution)).ToList())
            questions.RemoveRequest(question.Id);

        execution.SetState("cancelled");
        await executions.AddAsync(execution, ct).ConfigureAwait(false);
        return new(ExecutionCancelOutcome.Cancelled, "cancelled");
    }
}

/// <summary>What asking to stop an execution did.</summary>
public enum ExecutionCancelOutcome
{
    /// <summary>There is no execution of that id.</summary>
    NotFound,

    /// <summary>It was stopped: it now says "cancelled".</summary>
    Cancelled,

    /// <summary>Its runs had all ended already: nothing was changed.</summary>
    AlreadyEnded,
}

/// <summary>The outcome of a cancel, and the state the execution is in after it (null when there is none).</summary>
public readonly record struct ExecutionCancel(ExecutionCancelOutcome Outcome, string? State);
