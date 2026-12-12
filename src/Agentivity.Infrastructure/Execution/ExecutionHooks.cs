using System.Security.Claims;

namespace Agentivity.Infrastructure.Execution;

/// <summary>
/// Told when the conversations a person keeps changed in a way the executions themselves do not say (one closed by hand, shared,
/// archived…). Nothing listens without a module that shows them elsewhere.
/// </summary>
public interface IConversationChanges
{
    void Changed();
}

/// <summary>
/// What may refuse a new execution before it starts, besides the rights of the caller: a module that limits what some callers start.
/// Going on with an execution already started is never asked.
/// </summary>
public interface IExecutionStartGate
{
    /// <returns>Null when it may start; otherwise the error code and the words for the person (answered 403).</returns>
    ValueTask<(string Error, string Message)?> RefusalAsync(ClaimsPrincipal caller, string? entityId, CancellationToken cancellationToken);
}

/// <summary>
/// What may hold back all new work of the instance for a while (new executions, and new turns of those that ended): an answer to
/// an execution going on is never held. Nothing holds it without a module that does.
/// </summary>
public interface INewWorkGate
{
    /// <returns>Null when new work may start; otherwise what is answered, and its status.</returns>
    (object Body, int Status)? Refusal();
}

/// <summary>The questions waiting for the answer of the caller of a request: the execution each waits in, once per question.</summary>
public interface ICallerQuestions
{
    Task<IReadOnlyList<string>> WaitingExecutionIdsAsync(Microsoft.AspNetCore.Http.HttpContext http, CancellationToken cancellationToken);
}

/// <summary>What the lists of executions share, whatever lists them.</summary>
public static class ExecutionListing
{
    /// <summary>Whether a list made through an App shows what ran: only what the App opens (<paramref name="reach"/>); null, everything.</summary>
    public static bool ShownByApp(IReadOnlySet<string>? reach, string? entityId) => reach is null || reach.Contains(entityId ?? string.Empty);

    /// <summary>"started" when the caller started it, "reply" or "read" when it is shared with them, null otherwise.</summary>
    public static string? ParticipationOf(ClaimsPrincipal user, Identity.Caller? startedBy, IReadOnlyList<Identity.ExecutionParticipant>? participants)
    {
        if (Identity.Caller.From(user) is not { } me)
            return null;
        if (startedBy is not null && startedBy.IsSameAs(me))
            return "started";
        return Identity.ExecutionOwnership.IsParticipant(me, participants, Identity.ExecutionAct.Reply) ? "reply" : Identity.ExecutionOwnership.IsParticipant(me, participants) ? "read" : null;
    }

    /// <summary>
    /// The name of each agent, team and workflow a list of executions can show, by id, read once for the list: a list shows what
    /// runs by its name, not by its id. Empty when the library cannot be read (the list is still given, without names).
    /// </summary>
    public static async Task<IReadOnlyDictionary<string, string>> EntityNamesAsync(Executable.IExecutableResolver resolver, CancellationToken ct)
    {
        try
        {
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var definition in await resolver.ListAsync(null, ct).ConfigureAwait(false))
                if (!string.IsNullOrWhiteSpace(definition.Name))
                    names[definition.Id] = definition.Name;
            return names;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new Dictionary<string, string>();
        }
    }
}
