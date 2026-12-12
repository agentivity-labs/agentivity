using System.Security.Claims;
using Agentivity.Infrastructure.Storage.Workspace;
using Microsoft.AspNetCore.Builder;

namespace Agentivity.Infrastructure.Identity;

/// <summary>
/// An execution is private to who started it: they see it and act on it, and so do the owner of the instance and whoever may see
/// the executions of others (<see cref="Permissions.RunsOthers"/>, for the whole instance or in the space of the execution). The
/// one rule every route that lists, reads or acts on an execution uses, whatever names it: the execution, one of its runs, its stream.
/// The people it is shared with read it, and answer it when they may reply (<see cref="ExecutionParticipant"/>).
/// </summary>
public static class ExecutionOwnership
{
    /// <param name="startedBy">Who started the execution; null for one no one is known to have started (no one's: as someone else's).</param>
    /// <param name="spaceId">The space of the execution.</param>
    /// <param name="access">What the caller sees by space, with their roles in each.</param>
    /// <param name="participants">The people it is shared with, or asked a question.</param>
    /// <param name="act">What the caller does with it: only a read or a reply is ever a participant's.</param>
    public static bool MayReach(ClaimsPrincipal user, Caller? startedBy, string? spaceId, SpaceAccess access, IReadOnlyList<ExecutionParticipant>? participants = null, ExecutionAct act = ExecutionAct.Read)
    {
        // Through an App, one reaches only what one started through it, whoever one is in the instance (its owner included); and a
        // person signed in through a key that sees another key's conversations, when they may see the executions of others (an
        // adviser of an agency app, the conversations of the clients' app), those its users started.
        if (AgentivityAuthentication.AppOf(user) is not null)
            return startedBy is not null && Caller.From(user) is { } appCaller && (startedBy.IsSameAs(appCaller) || SeenThroughKey(user, appCaller, startedBy, spaceId, access));
        // No one to say who started it (an execution from before sign-in, or started by nobody signed in): it is no one's, so only
        // who may read the executions of others reads it, as for someone else's. Without anyone signed in (no sign-in), all are open.
        if (Caller.From(user) is not { } caller)
            return startedBy is null;
        if (caller.Kind == CallerKind.LocalOwner || CallerPermissions.IsOwner(user) || (startedBy is not null && startedBy.IsSameAs(caller)))
            return true;
        var space = string.IsNullOrEmpty(spaceId) ? WorkspaceSpaces.Default : spaceId;
        if (IsParticipant(caller, participants, act, inTheSpace: access.Sees(space)))
            return true;
        if (CallerPermissions.Has(user, Permissions.RunsOthers))
            return true;
        return access.PermissionsBySpace.TryGetValue(space, out var inSpace) && inSpace.Contains(Permissions.RunsOthers);
    }

    // A person signed in through a key that sees the key a user of which started it, in the key's space, and who may see the
    // executions of others there: the owner, through their role in the whole instance, or through their role in that space.
    private static bool SeenThroughKey(ClaimsPrincipal user, Caller caller, Caller startedBy, string? spaceId, SpaceAccess access)
    {
        if (caller.Kind != CallerKind.User || startedBy.Kind != CallerKind.AppUser || !startedBy.Id.StartsWith("app:", StringComparison.Ordinal))
            return false;
        var rest = startedBy.Id["app:".Length..];
        var colon = rest.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || !AgentivityAuthentication.AppSeesOf(user).Contains(rest[..colon], StringComparer.Ordinal))
            return false;
        var space = string.IsNullOrEmpty(spaceId) ? WorkspaceSpaces.Default : spaceId;
        if (!AgentivityAuthentication.AppSpacesOf(user).Contains(space, StringComparer.Ordinal))
            return false;
        return CallerPermissions.IsOwner(user)
            || CallerPermissions.Has(user, Permissions.RunsOthers)
            || (access.PermissionsBySpace.TryGetValue(space, out var inSpace) && inSpace.Contains(Permissions.RunsOthers));
    }

    /// <summary>
    /// No one is behind it: a trigger started it (a schedule, a webhook, an application's event), or no person did. The trigger owns
    /// nothing: a question no one is named for there is asked to everyone of its space.
    /// </summary>
    public static bool NobodyBehind(Caller? startedBy, string? origin) =>
        startedBy is null
        || (origin is { Length: > 0 } && (origin.StartsWith("schedule:", StringComparison.OrdinalIgnoreCase) || origin.StartsWith("webhook:", StringComparison.OrdinalIgnoreCase) || origin.StartsWith("app:", StringComparison.OrdinalIgnoreCase)));

    /// <summary>Whether the caller, a person of the instance (signed in or through a key of theirs), is a participant who may do <paramref name="act"/>.</summary>
    /// <param name="inTheSpace">The caller has the space of the execution: everyone of it is a participant of a question asked to them all.</param>
    public static bool IsParticipant(Caller caller, IReadOnlyList<ExecutionParticipant>? participants, ExecutionAct act = ExecutionAct.Read, bool inTheSpace = false) =>
        caller.Kind is CallerKind.User
        && act != ExecutionAct.Manage
        && participants?.Any(p => (string.Equals(p.PersonId, caller.Id, StringComparison.Ordinal) || (inTheSpace && p.PersonId == ExecutionParticipant.EveryoneInTheSpace)) && (act == ExecutionAct.Read || p.MayReply)) == true;

    /// <summary>What a request does with the execution its route names, for its participants: see <see cref="ParticipantActMetadata"/>.</summary>
    public static ExecutionAct ActOf(string method, ParticipantActMetadata? said) =>
        said?.Act ?? (string.Equals(method, "GET", StringComparison.OrdinalIgnoreCase) || string.Equals(method, "HEAD", StringComparison.OrdinalIgnoreCase) ? ExecutionAct.Read : ExecutionAct.Manage);
}

/// <summary>A route on an execution that someone else than who started it may call: answering a question asked to them.</summary>
public sealed class AnsweredByOthersMetadata;

public static class AnsweredByOthersRoutes
{
    /// <summary>
    /// Says the route answers a question of an execution, which may be asked to another person than who started it: the
    /// execution being someone else's does not stop the answer (the question itself says who answers).
    /// </summary>
    public static TBuilder AnsweredByOthers<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(new AnsweredByOthersMetadata());
}
