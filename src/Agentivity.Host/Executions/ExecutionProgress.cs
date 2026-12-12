using Agentivity.Domain.Run;
using Agentivity.Infrastructure.Agentic;

namespace Agentivity.Host.Executions;

/// <summary>
/// What a customer may read of an execution: who works and how far it is. A strict projection of the inspector, with its field
/// names, made to be opened to a web page: never the inputs, trace, logs, errors, handoffs, transcript or what a manager writes. A
/// field added to the inspector does not reach it on its own.
/// </summary>
internal static class ExecutionProgress
{
    private const string ManagerLed = "manager-led";

    /// <summary>
    /// <paramref name="snapshot"/> as a customer reads it. For a team every member is listed, in the team's order, those not reached
    /// yet as <c>Pending</c>, so a page needs no team definition. <paramref name="team"/> is null for any other kind, or a team deleted since.
    /// </summary>
    public static object Of(RunInspectorSnapshot snapshot, TeamEntity? team, DateTimeOffset startedAt, string? executionState = null, bool jobFinished = false)
    {
        var managerId = team is not null && string.Equals(team.OrchestratorId, ManagerLed, StringComparison.OrdinalIgnoreCase) ? team.Members.FirstOrDefault()?.TopologyPositionId : null;
        return new
        {
            status = snapshot.Status.ToString(),
            startedAt,
            // What a reopened chat needs to offer the same as when it happened: the job is finished, or nothing goes on here any more.
            jobFinished,
            closed = executionState == Agentivity.Infrastructure.Execution.Executions.ExecutionContext.Closed,
            steps = StepsOf(snapshot, team).Select(step => StepOf(step, managerId)).ToList(),
            callSequence = (snapshot.CallSequence ?? []).Where(c => c.OccurredAt is not null).Select(c => new { occurredAt = c.OccurredAt }).ToList(),
        };
    }

    private static IEnumerable<RunStepSnapshot> StepsOf(RunInspectorSnapshot snapshot, TeamEntity? team)
    {
        if (team is null)
            return snapshot.Steps;

        var members = team.Members.Where(m => m.MemberEntityId is not null).ToList();
        var known = members.Select(m => m.MemberEntityId!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return members
            .Select(m => snapshot.Steps.FirstOrDefault(s => string.Equals(s.Id, m.MemberEntityId, StringComparison.OrdinalIgnoreCase)) ?? new RunStepSnapshot(m.MemberEntityId!, m.DisplayName ?? m.MemberEntityId!, StepKind.Agent, null, RunStatus.Pending, new Dictionary<string, object?>(), new Dictionary<string, object?>(), [], AgentTopologyPositionId: m.TopologyPositionId))
            .Concat(snapshot.Steps.Where(s => !known.Contains(s.Id)));
    }

    private static object StepOf(RunStepSnapshot step, string? managerId)
    {
        var isManager = managerId is not null && string.Equals(step.AgentTopologyPositionId, managerId, StringComparison.Ordinal);
        // What a worker made, once its turn is done. Not a step of another kind: only a member of a team has a result for a customer.
        var worker = !isManager && step.AgentTopologyPositionId is not null && step.Status == RunStatus.Completed;
        return new
        {
            id = step.Id,
            name = step.Name,
            agentTopologyPositionId = step.AgentTopologyPositionId,
            isManager,
            status = step.Status.ToString(),
            activity = isManager ? null : step.Activity,
            summary = (string?)null,
            outputs = worker && step.Outputs.TryGetValue("output", out var output) ? new { output } : null,
        };
    }
}
