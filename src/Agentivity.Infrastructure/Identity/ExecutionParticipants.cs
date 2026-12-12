using Microsoft.AspNetCore.Builder;

namespace Agentivity.Infrastructure.Identity;

/// <summary>
/// A person of the instance an execution is shared with, besides who started it: they read it, and with <paramref name="MayReply"/>
/// they answer it and go on with it too. Only who started it (or who may act on the executions of others) shares it.
/// </summary>
/// <param name="PersonId">The id of the person.</param>
/// <param name="Name">Their name when it was shared.</param>
/// <param name="MayReply">Whether they answer and write, or only read.</param>
/// <param name="SharedById">Who shared it with them.</param>
/// <param name="AskedTo">
/// Not shared but asked: a question of the execution waits for their answer. They read it while it waits; it is never kept.
/// </param>
public sealed record ExecutionParticipant(string PersonId, string Name, bool MayReply, string SharedById, DateTimeOffset SharedAt, bool AskedTo = false)
{
    /// <summary>
    /// The id that stands for everyone of the space of the execution: a question no one is named for, in an execution no one is
    /// behind (a schedule, a webhook started it), is asked to them all, so it is never lost.
    /// </summary>
    public const string EveryoneInTheSpace = "*";
}

/// <summary>What a route does with an execution, which says whether a participant may call it (see <see cref="ExecutionOwnership"/>).</summary>
public enum ExecutionAct
{
    /// <summary>Reads it: every participant.</summary>
    Read,

    /// <summary>Answers it or writes in it: a participant who may reply.</summary>
    Reply,

    /// <summary>Anything else (stop it, close it, share it, delete it): who started it only, never a participant.</summary>
    Manage,
}

/// <summary>The people an execution is shared with, and those its waiting questions are asked to, from what a route names.</summary>
public interface IExecutionParticipants
{
    Task<IReadOnlyList<ExecutionParticipant>> OfExecutionAsync(string executionId, CancellationToken cancellationToken);

    Task<IReadOnlyList<ExecutionParticipant>> OfRunAsync(string runId, CancellationToken cancellationToken);

    Task<IReadOnlyList<ExecutionParticipant>> OfStreamAsync(string streamId, CancellationToken cancellationToken);
}

/// <summary>A person of the instance, as others name them: by their id or their email.</summary>
public sealed record PersonInfo(string Id, string Name, string Email);

/// <summary>The people of the instance (none without sign-in): who a question is asked to, who a conversation is shared with.</summary>
/// <summary>
/// Told when a question is asked: when it names a person of the instance (its respondent, their e-mail or id), they are told by
/// e-mail where to answer it. Nothing on an instance that sends no e-mail.
/// </summary>
public interface IQuestionAskedNotice
{
    Task AskedAsync(string respondent, Guid requestId, string title, string? askedBy, CancellationToken cancellationToken);
}

public interface IPeople
{
    /// <summary>The active person whose id or email is <paramref name="idOrEmail"/>; null for anyone else (a name, a team, nobody).</summary>
    Task<PersonInfo?> FindAsync(string? idOrEmail, CancellationToken cancellationToken);
}

/// <summary>What a participant may do through a route that is not a plain read (see <see cref="ExecutionAct"/>).</summary>
public sealed record ParticipantActMetadata(ExecutionAct Act);

public static class ParticipantRoutes
{
    /// <summary>
    /// Says what the route does with its execution, for its participants: a route that says nothing reads it when it is a GET, and
    /// manages it otherwise.
    /// </summary>
    public static TBuilder ForParticipants<TBuilder>(this TBuilder builder, ExecutionAct act)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(new ParticipantActMetadata(act));
}
