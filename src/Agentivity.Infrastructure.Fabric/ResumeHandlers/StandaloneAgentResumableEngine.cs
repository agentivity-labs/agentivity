using Agentivity.Domain.Run;
using Agentivity.Infrastructure.Agentic;
using Agentivity.Infrastructure.Agentic.Agent;
using Agentivity.Infrastructure.Execution.Executable;
using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Interactions;
using Agentivity.Infrastructure.Registry;
using Agentivity.Infrastructure.Repository;
using Agentivity.Observability.Contracts;
using Agentivity.Observability.Contracts.Events;
using Microsoft.Extensions.Logging;
using Agentivity.Infrastructure.Execution.Runs;

namespace Agentivity.Infrastructure.Fabric;

/// <summary>
/// <see cref="IResumableEngine"/> for standalone agent runs. The agent suspended on a HIL gate
/// via <see cref="HilWaitProxy"/>; re-invoking it loads the session (marker
/// <c>[[HIL_PENDING:…]]</c>), injects the stored response and continues the ReAct loop.
/// </summary>
public sealed class StandaloneAgentResumableEngine(
    IAgenticRepository catalogue,
    StandaloneAgent standaloneAgent,
    ILogger<StandaloneAgentResumableEngine>? logger = null,
    IRepository<RunContext, RunRecord>? runRepository = null,
    IRunEventBus? eventBus = null,
    IExecutionRecordStore? executionStore = null
) : IResumableEngine
{
    public string Kind => "agent";

    // Paused, an agent at the top of its execution stops between two of its rounds, its conversation saved, and goes on with it
    // when taken up again. An agent called by a team or a workflow is a step in progress of its caller: it ends its turn.
    public bool SuspendsOnRequest => true;

    public ValueTask SuspendAsync(RunContext run, CancellationToken ct)
    {
        if (run.ParentRunId is null)
            run.Control?.RequestSuspend();
        return ValueTask.CompletedTask;
    }

    public async ValueTask<Task> ReenterAsync(RunContext run, InteractionResponse? response, CancellationToken ct)
    {
        // A resume runs as the execution did: a closed box in its own space, whatever the spaces of who answered.
        using var unlimited = Agentivity.Infrastructure.Identity.SpaceScope.Unlimited(run.Execution.SpaceId);
        var agentId = run.EntityId;
        if (agentId is null || run.Payload is not { } payload)
        {
            logger?.LogWarning("Agent run {RunId} has no progress payload — cannot re-enter.", run.RunId);
            return Task.CompletedTask;
        }
        var progress = AgentProgress.FromRecord(payload);

        // After a durable pause it goes on with its conversation; a fresh control, so that it can be paused again.
        run.GoesOnFromPause = run.Status == RunStatus.Paused;
        if (run.Control is null || run.Control.SuspendRequested)
            run.Control = new RunControl();

        var agentResult = await catalogue.GetAgentAsync(agentId, ct).ConfigureAwait(false);
        if (!agentResult.IsSuccess || agentResult.Value is null)
        {
            logger?.LogWarning("Agent '{AgentId}' of run {RunId} could not be resolved — cannot re-enter.", agentId, run.RunId);
            return Task.CompletedTask;
        }

        // Running again until it settles: its inspector and the count of executions going on at once read it.
        run.SetStatus(RunStatus.Running);
        if (runRepository is not null)
            await runRepository.AddAsync(run, ct).ConfigureAwait(false);

        var args = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["input"] = progress.Input };
        var executionId = run.Execution.ExecutionId;
        var streamId = run.Execution.StreamId;
        var entryNodeId = agentResult.Value.Graph.EntryNode;

        return Agentivity.Infrastructure.Hosting.InactivityCoordinator.Current.Run(
            "agent.resume",
            async () =>
            {
                try
                {
                    var result = await standaloneAgent.RunAsync(agentResult.Value, args, run, CancellationToken.None).ConfigureAwait(false);
                    if (run.ParentRunId is null)
                        await ReportTurnOutcomeAsync(run.RunId, agentId, entryNodeId, executionId, streamId, progress.Input, result, CancellationToken.None).ConfigureAwait(false);
                    else
                    {
                        // Called by another run: how its turn ends is its own run's; the run that called it is taken up next and
                        // reads it there, and the execution ends with its top run, not here.
                        var outcome = AgentExecutable.ResultOf(result, agentResult.Value);
                        await ChildRunLedger.SetOutcomeAsync(runRepository, run.RunId, outcome, CancellationToken.None).ConfigureAwait(false);
                        if (outcome.Status == ExecutableStatus.Completed)
                            await AgentProgressWriter.SetPayloadAsync(runRepository, run.RunId, progress.Input, outcome.Content, CancellationToken.None).ConfigureAwait(false);
                    }
                }
                catch (RunPausedException)
                {
                    // Paused durably again: its conversation is saved, it goes on from there when taken up again.
                    run.SetStatus(RunStatus.Paused);
                    if (runRepository is not null)
                        await runRepository.AddAsync(run, CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    logger?.LogError(ex, "Agent HIL resume failed for run {RunId} (agent {AgentId}).", run.RunId, agentId);
                    // Called by another run: its run fails, and the run that called it fails in its turn when it reads it.
                    if (run.ParentRunId is null)
                        await ReportFailureAsync(run.RunId, agentId, executionId, streamId, ex, CancellationToken.None).ConfigureAwait(false);
                    else
                        await ChildRunLedger.SetStateAsync(runRepository, run.RunId, RunStatus.Failed, ex.Message, CancellationToken.None).ConfigureAwait(false);
                }
            },
            CancellationToken.None
        );
    }

    /// <summary>
    /// Mirrors <c>RunsService.StartAgentRunAsync</c>'s catch block: without this, a resume that
    /// throws leaves the run silently stuck — no <see cref="RunStatus.Failed"/> ever written, no
    /// <c>run_failed</c> event ever published, so the frontend has no way to learn the run is dead
    /// and stays showing it as still in progress indefinitely (the same class of bug as the missing
    /// <c>streamId</c> on <see cref="ReportTurnOutcomeAsync"/> — silent to the client either way).
    /// </summary>
    private async ValueTask ReportFailureAsync(string runId, string agentId, string executionId, string? streamId, Exception ex, CancellationToken ct)
    {
        var failedAt = DateTimeOffset.UtcNow;

        if (runRepository is not null)
        {
            var failedCtx = await runRepository.FindAsync(runId, ct).ConfigureAwait(false);
            if (failedCtx is not null)
            {
                failedCtx.SetStatus(RunStatus.Failed, ex.Message, failedAt);
                failedCtx.AppendError(ex.Message);
                await runRepository.AddAsync(failedCtx, ct).ConfigureAwait(false);
            }
        }

        if (executionStore is not null)
        {
            var existing = await executionStore.GetAsync(executionId, ct).ConfigureAwait(false);
            if (existing is not null)
                await executionStore.SaveAsync(existing with { State = "failed", UpdatedAt = failedAt }, ct).ConfigureAwait(false);
        }

        eventBus?.Publish(
            new RunEvent(
                RunId: runId,
                DefinitionId: agentId,
                RunKind: RunKind.Agent,
                Kind: RunEventKind.run_failed,
                EventName: "agent_run_failed",
                OccurredAtUtc: failedAt,
                Payload: new { error = ex.Message },
                Terminal: true,
                ExecutionId: executionId,
                StreamId: streamId
            )
        );
    }

    /// <summary>
    /// Shared with <c>RunsService.StartAgentRunAsync</c> and <c>ExecutionService.StartAgentAsync</c>
    /// via <see cref="AgentTurnOutcomeReporter"/> — see its doc comment for why this needed to stop
    /// being reimplemented independently at each call site (this one was missing entirely, which
    /// left a resumed run's status stuck at whatever the FIRST suspension left it in, with no
    /// completion signal ever reaching the frontend). Only the execution-record state update stays
    /// local: <see cref="AgentTurnOutcomeReporter"/> deliberately doesn't own that part.
    /// <para>
    /// <paramref name="streamId"/> must be forwarded: the frontend's chat/run panels subscribe to
    /// the StreamId-keyed channel (<c>/api/v1/streams/{streamId}/events</c>), not the RunId-keyed
    /// stream — a <c>run_completed</c> published without it never reaches the client that's actually
    /// listening, leaving the UI stuck showing the run as still in progress after a HIL resume
    /// (confirmed in production: input box stayed disabled, no RUN_FINISHED frame ever arrived).
    /// </para>
    /// </summary>
    private async ValueTask ReportTurnOutcomeAsync(string runId, string agentId, string? entryNodeId, string executionId, string? streamId, string input, AgentRunResult result, CancellationToken ct)
    {
        // Node/step status must be committed BEFORE the top-level run status flips to Completed —
        // see the identical fix (and its reasoning) in RunsService.StartAgentRunAsync /
        // ExecutionService.StartAgentAsync. This resume path was missing it entirely (not just
        // racy): a run that finalizes via HIL resume never touched node status at all, leaving the
        // node frozen on whatever it showed before the resume (confirmed in production: node stuck
        // blue after a run that HTTP-level reported "completed").
        if (result.Status != ExecutableStatus.WaitingFor && runRepository is not null)
        {
            var completedCtx = await runRepository.FindAsync(runId, ct).ConfigureAwait(false);
            completedCtx?.UpsertStep(agentId, step => { step.Status = RunStatus.Completed; step.Outputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["output"] = result.Response }; });
            if (entryNodeId is not null)
                completedCtx?.UpsertStep(entryNodeId, step => step.Status = RunStatus.Completed);
            // The run's final content, as when the run completes without a pause.
            await AgentProgressWriter.SetPayloadAsync(runRepository, runId, input, result.Response, ct).ConfigureAwait(false);
            if (entryNodeId is not null)
                eventBus?.Publish(new RunEvent(RunId: runId, DefinitionId: agentId, RunKind: RunKind.Agent, Kind: RunEventKind.node_updated, EventName: "node_updated", OccurredAtUtc: DateTimeOffset.UtcNow, ExecutionId: executionId, StreamId: streamId));
        }

        var completed = await AgentTurnOutcomeReporter.ReportAsync(runRepository, eventBus, runId, agentId, executionId, result.Status, result.Response, ct, streamId).ConfigureAwait(false);

        if (executionStore is not null)
        {
            var existing = await executionStore.GetAsync(executionId, ct).ConfigureAwait(false);
            if (existing is not null)
                await executionStore.SaveAsync(existing with { State = completed ? "completed" : "paused", UpdatedAt = DateTimeOffset.UtcNow }, ct).ConfigureAwait(false);
        }
    }
}
