using Agentivity.Infrastructure.Execution.Runs;

namespace Agentivity.Infrastructure.Core.Llm.Usage;

/// <summary>
/// Whose calls to the models these are, for the time of an execution: it goes with the asynchronous flow, so a client needs to know
/// nothing of what calls it, and what runs inside (a step, a member of a team, what they call) adds itself to the path. A call made
/// outside any execution (the assistant, a test of a prompt) has none.
/// </summary>
public static class LlmCallScope
{
    private static readonly AsyncLocal<LlmCallOwner?> Ambient = new();

    public static LlmCallOwner? Current => Ambient.Value;

    /// <summary>
    /// The calls from here on are those of this execution, until the result is disposed: made by what is run itself (<paramref name="entityName"/>,
    /// its name now, kept with each call so it is still known once it is deleted) until a member or a step says otherwise.
    /// </summary>
    public static IDisposable Begin(string executionId, string entityKind, string entityId, string? spaceId, string? entityName = null) =>
        Enter(new LlmCallOwner(executionId, entityKind, entityId, spaceId) { EntityName = entityName, ActorKind = entityKind, ActorId = entityId, ActorName = entityName });

    /// <summary>
    /// The calls from here on are those of <paramref name="run"/>, taken up again by whatever does so: the ambient owner of its start
    /// is long gone. They count to what its execution ran, which is what Observation reads, whichever run of the tree goes on, at the
    /// place in the tree that run keeps. A run whose execution has no record counts to itself.
    /// </summary>
    public static IDisposable Continue(RunContext run)
    {
        var execution = run.Execution;
        var known = !string.IsNullOrEmpty(execution.EntityId);
        // What makes the calls is the run taken up: an agent of a team, the team itself, a workflow.
        return Enter(new LlmCallOwner(execution.ExecutionId, known ? execution.EntityKind : run.Kind.ToString().ToLowerInvariant(), known ? execution.EntityId : run.EntityId, execution.SpaceId, run.UsagePath?.Split('/')[0], run.UsagePath)
        {
            ActorKind = run.Kind.ToString().ToLowerInvariant(),
            ActorId = run.EntityId,
        });
    }

    /// <summary>The calls from here on are made by <paramref name="id"/>, a step or a member, inside what runs. Nothing outside an execution.</summary>
    public static IDisposable Inside(string id) => Ambient.Value is { } owner && !string.IsNullOrWhiteSpace(id) ? Enter(owner.Inside(id)) : Nothing.Instance;

    /// <summary>
    /// The calls from here on are made by a member of a team at <paramref name="id"/>: the agent, team or workflow it is
    /// (<paramref name="actorKind"/>, <paramref name="actorId"/>, its name now), so what each does is known wherever it works.
    /// </summary>
    public static IDisposable Inside(string id, string actorKind, string actorId, string? actorName) =>
        Ambient.Value is { } owner && !string.IsNullOrWhiteSpace(id)
            ? Enter(owner.Inside(id) with { ActorKind = actorKind, ActorId = actorId, ActorName = actorName })
            : Nothing.Instance;

    private static Restore Enter(LlmCallOwner owner)
    {
        var before = Ambient.Value;
        Ambient.Value = owner;
        return new Restore(before);
    }

    private sealed class Restore(LlmCallOwner? before) : IDisposable
    {
        public void Dispose() => Ambient.Value = before;
    }

    private sealed class Nothing : IDisposable
    {
        public static readonly Nothing Instance = new();

        public void Dispose() { }
    }
}

/// <summary>
/// The execution a call belongs to and who in it made it. <see cref="StepId"/> is the step or member of the thing run itself: that is
/// what its graph shows. <see cref="StepPath"/> goes down to what made the call (<c>booking/flight</c>), for the levels below.
/// </summary>
public sealed record LlmCallOwner(string ExecutionId, string EntityKind, string EntityId, string? SpaceId, string? StepId = null, string? StepPath = null)
{
    /// <summary>The name of what is run, at the time of the call.</summary>
    public string? EntityName { get; init; }

    /// <summary>What makes the call: the agent, team or workflow run, or the member of it that works (agent, team or workflow).</summary>
    public string? ActorKind { get; init; }

    public string? ActorId { get; init; }

    /// <summary>Its name at the time of the call (unknown when a run is taken up again: read where it is kept).</summary>
    public string? ActorName { get; init; }

    public LlmCallOwner Inside(string id) => this with { StepId = StepId ?? id, StepPath = StepPath is null ? id : $"{StepPath}/{id}" };
}
