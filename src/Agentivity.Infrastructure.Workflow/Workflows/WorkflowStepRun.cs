using System.Text.Json;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Repository;

namespace Agentivity.Infrastructure.Workflows;

/// <summary>
/// The run of one step of a workflow that is a run of its own (the agent of an AI Agent step), as its run keeps it: the workflow
/// and the step it belongs to, which call of the step it is (in a loop), and, once it has ended, what it gave. The step is built
/// again from the workflow's definition and the state its workflow keeps while it waits at that step: the run can be taken up on
/// its own, and its workflow, taken up after it, reads what it gave instead of running it a second time.
/// </summary>
public sealed record WorkflowStepRun(string WorkflowId, string NodeId, int? CallNumber, Dictionary<string, JsonElement>? Outcome = null) : IRecordConvertible<JsonElement>
{
    /// <summary>The kind of what such a run holds: the engine of that name takes it up.</summary>
    public const string PayloadType = "workflow_step";

    public JsonElement ToRecord() => JsonSerializer.SerializeToElement(this);

    /// <summary>What <paramref name="run"/> holds, or null when it holds something else.</summary>
    public static WorkflowStepRun? Of(RunContext run) => run.PayloadType == PayloadType && run.Payload is { } payload ? payload.Deserialize<WorkflowStepRun>() : null;

    /// <summary>What the step gave, as the step gives it to its workflow; null while it has not ended.</summary>
    public Dictionary<string, object?>? Gave() => Outcome is null ? null : WorkflowStateSerializer.DeserializeState(Outcome);

    /// <summary>The same run, once the step gave <paramref name="outputs"/>.</summary>
    public WorkflowStepRun Ended(IDictionary<string, object?> outputs) => this with { Outcome = WorkflowStateSerializer.SerializeState(new Dictionary<string, object?>(outputs, StringComparer.OrdinalIgnoreCase)) };
}
