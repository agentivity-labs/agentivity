using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Interactions;
using Agentivity.Infrastructure.Repository;
using ExecutionContext = Agentivity.Infrastructure.Execution.Executions.ExecutionContext;

namespace Agentivity.Host.Identity;

/// <summary>
/// Who started an execution, the space it is in, and the people it is shared with or asked a question, from the execution itself,
/// one of its runs, or its stream.
/// </summary>
public sealed class ExecutionStarters(IRepository<ExecutionContext, ExecutionRecord> executions, IRepository<RunContext, RunRecord> runs, IInteractionRequestStore? questions = null, IPeople? people = null)
    : IExecutionStarters, IExecutionSpaces, IExecutionParticipants
{
    async Task<string?> IExecutionSpaces.OfExecutionAsync(string executionId, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(executionId) ? null : (await executions.FindAsync(executionId, cancellationToken).ConfigureAwait(false))?.SpaceId;

    async Task<string?> IExecutionSpaces.OfRunAsync(string runId, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(runId) || await runs.FindAsync(runId, cancellationToken).ConfigureAwait(false) is not { } run ? null : run.Execution.SpaceId;

    async Task<string?> IExecutionSpaces.OfStreamAsync(string streamId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(streamId))
            return null;
        var owning = await executions.FindWhereAsync(e => string.Equals(e.StreamId, streamId, StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        return owning.Count == 1 ? owning[0].SpaceId : null;
    }

    public async Task<Caller?> OfExecutionAsync(string executionId, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(executionId) ? null : (await executions.FindAsync(executionId, cancellationToken).ConfigureAwait(false))?.StartedBy;

    public async Task<Caller?> OfRunAsync(string runId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(runId) || await runs.FindAsync(runId, cancellationToken).ConfigureAwait(false) is not { } run)
            return null;
        return await OfExecutionAsync(run.Execution.ExecutionId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Caller?> OfStreamAsync(string streamId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(streamId))
            return null;
        var owning = await executions.FindWhereAsync(e => string.Equals(e.StreamId, streamId, StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        return owning.Count == 1 ? owning[0].StartedBy : null;
    }

    async Task<IReadOnlyList<ExecutionParticipant>> IExecutionParticipants.OfExecutionAsync(string executionId, CancellationToken cancellationToken) =>
        string.IsNullOrWhiteSpace(executionId) || await executions.FindAsync(executionId, cancellationToken).ConfigureAwait(false) is not { } execution ? [] : await ParticipantsOfAsync(execution, cancellationToken).ConfigureAwait(false);

    async Task<IReadOnlyList<ExecutionParticipant>> IExecutionParticipants.OfRunAsync(string runId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(runId) || await runs.FindAsync(runId, cancellationToken).ConfigureAwait(false) is not { } run)
            return [];
        return await executions.FindAsync(run.Execution.ExecutionId, cancellationToken).ConfigureAwait(false) is { } execution ? await ParticipantsOfAsync(execution, cancellationToken).ConfigureAwait(false) : [];
    }

    async Task<IReadOnlyList<ExecutionParticipant>> IExecutionParticipants.OfStreamAsync(string streamId, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(streamId))
            return [];
        var owning = await executions.FindWhereAsync(e => string.Equals(e.StreamId, streamId, StringComparison.Ordinal), cancellationToken).ConfigureAwait(false);
        return owning.Count == 1 && await executions.FindAsync(owning[0].ExecutionId, cancellationToken).ConfigureAwait(false) is { } execution ? await ParticipantsOfAsync(execution, cancellationToken).ConfigureAwait(false) : [];
    }

    /// <summary>
    /// The people it is shared with, and those a question of it waiting for an answer is asked to (they read it while it waits): the
    /// people it names, or, when it names no one and no one is behind the execution (a schedule, a webhook), everyone of its space.
    /// </summary>
    public async Task<IReadOnlyList<ExecutionParticipant>> ParticipantsOfAsync(ExecutionContext execution, CancellationToken cancellationToken)
    {
        var participants = execution.Participants.ToList();
        // Over, it waits for no answer: no one reads it for a question of it.
        if (questions is null || !ExecutionContext.MayWait(execution.State))
            return participants;
        foreach (var question in questions.GetPendingRequests().Where(q => IsOf(q, execution)))
        {
            var asked = await AskedToAsync(question, people, cancellationToken).ConfigureAwait(false);
            foreach (var person in asked.Where(a => participants.All(p => p.PersonId != a.Id)))
                participants.Add(new ExecutionParticipant(person.Id, person.Name, MayReply: false, SharedById: string.Empty, question.CreatedAt, AskedTo: true));
            if (asked.Count == 0 && ExecutionOwnership.NobodyBehind(execution.StartedBy, execution.Origin) && participants.All(p => p.PersonId != ExecutionParticipant.EveryoneInTheSpace))
                participants.Add(new ExecutionParticipant(ExecutionParticipant.EveryoneInTheSpace, "Everyone in the space", MayReply: false, SharedById: string.Empty, question.CreatedAt, AskedTo: true));
        }
        return participants;
    }

    /// <summary>The people of the instance a question names, in the order it names them; those it names who are not one are left out.</summary>
    public static async Task<IReadOnlyList<PersonInfo>> AskedToAsync(InteractionRequest question, IPeople? people, CancellationToken cancellationToken)
    {
        if (people is null)
            return [];
        var asked = new List<PersonInfo>();
        foreach (var named in question.Respondents)
        {
            if (await people.FindAsync(named, cancellationToken).ConfigureAwait(false) is { } person && asked.All(a => a.Id != person.Id))
                asked.Add(person);
        }
        return asked;
    }

    /// <summary>Whether a question was asked in this execution: by one of its runs, or saying it.</summary>
    public static bool IsOf(InteractionRequest question, ExecutionContext execution) =>
        string.Equals(question.ExecutionId, execution.ExecutionId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(question.RunId.ToString("D"), execution.ExecutionId, StringComparison.OrdinalIgnoreCase)
        || execution.RunIds.Contains(question.RunId.ToString("D"), StringComparer.OrdinalIgnoreCase);
}
