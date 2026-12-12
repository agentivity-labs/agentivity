using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Interactions;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflows.Interactions;

/// <summary>
/// Takes up the run of one step of a workflow on its own (the agent of an AI Agent step, what one of its tools waited on having
/// come): the step is built again as its workflow builds it, and runs; once it has ended, its workflow is taken up in its turn and
/// reads what it gave (see <see cref="WorkflowStepRun"/>).
/// </summary>
public sealed class WorkflowStepResumableEngine(WorkflowEngine engine, ILogger<WorkflowStepResumableEngine>? logger = null) : IResumableEngine
{
    public string Kind => WorkflowStepRun.PayloadType;

    public ValueTask<Task> ReenterAsync(RunContext run, InteractionResponse? response, CancellationToken ct)
    {
        if (WorkflowStepRun.Of(run) is not { } step || run.ParentRunId is not { } workflowRunId)
        {
            logger?.LogWarning("Run {RunId} holds no step of a workflow: it cannot be taken up.", run.RunId);
            return ValueTask.FromResult(Task.CompletedTask);
        }

        return ValueTask.FromResult(
            Agentivity.Infrastructure.Hosting.InactivityCoordinator.Current.Run(
                "workflow_step.resume",
                async () =>
                {
                    try
                    {
                        await engine.RunStepOnItsOwnAsync(workflowRunId, step, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (WorkflowWaitException)
                    {
                        // It waits again: its run says so (the step keeps where it stands), its workflow goes on waiting.
                    }
                    catch (Exception ex)
                    {
                        // The step keeps its failure in its run; its workflow fails in its turn when it reads it.
                        logger?.LogError(ex, "The step {NodeId} of run {RunId}, taken up on its own, failed.", step.NodeId, workflowRunId);
                    }
                },
                CancellationToken.None
            )
        );
    }
}
