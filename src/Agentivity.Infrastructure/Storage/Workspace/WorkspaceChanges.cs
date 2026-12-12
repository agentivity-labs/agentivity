using System.Collections.Concurrent;
using System.Threading.Channels;

namespace Agentivity.Infrastructure.Storage.Workspace;

/// <summary>
/// Something of the workspace that changed, said to the open pages so they show it at once, without a reload.
/// <para>
/// <see cref="Kind"/> is <c>saved</c> (made or changed: renamed, moved to a folder…), <c>deleted</c>, <c>moved</c> (to another space:
/// <see cref="SpaceId"/> is where it was, <see cref="ToSpaceId"/> where it is now), <c>folders</c> (the folders of a library), or
/// <c>access</c> (who sees what: a space, a person or a role changed). <see cref="Type"/> is the library it belongs to, as the Studio
/// names it (agent, team, workflow, prompt, datatable, knowledgebase, trigger, dashboard, or assistant: a piece of work of the assistant, its
/// conversation). Nothing of its content is said: a page reads it again. <see cref="OwnerId"/> is the person it is told to alone (a
/// piece of work of the assistant is personal).
/// </para>
/// </summary>
public sealed record WorkspaceChange(string Kind, string? Type = null, string? Id = null, string? SpaceId = null, string? ToSpaceId = null, [property: System.Text.Json.Serialization.JsonIgnore] string? OwnerId = null)
{
    public const string Saved = "saved";
    public const string Deleted = "deleted";
    public const string Moved = "moved";
    public const string Folders = "folders";
    public const string Access = "access";

    /// <summary>
    /// Whether <paramref name="caller"/>, who sees what <paramref name="sees"/> says, is to be told: of a space they see (before or after
    /// a move), or about everyone; what is someone's own, to them alone (anyone, where no one signs in).
    /// </summary>
    public bool IsFor(Func<string, bool> sees, string? caller = null) =>
        Kind == Access
        || (OwnerId is null || caller is null || OwnerId == caller) && ((SpaceId is null && ToSpaceId is null) || (SpaceId is { } from && sees(from)) || (ToSpaceId is { } to && sees(to)));
}

/// <summary>
/// The changes of the workspace, as they happen, to every page listening (<c>/api/v1/streams/workspace/changes</c>). In memory, for
/// the instance that made them: a page that was not listening (reconnecting) reads everything it shows again.
/// </summary>
public sealed class WorkspaceChanges
{
    // The object types of the libraries the Studio lists, by the name it gives them.
    private static readonly IReadOnlyDictionary<string, string> Listed = BuildListed();

    private readonly ConcurrentDictionary<Guid, Channel<WorkspaceChange>> _listeners = new();

    private static Dictionary<string, string> BuildListed()
    {
        var listed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["trigger"] = "trigger", ["monitoring.dashboard"] = "dashboard" };
        foreach (var (name, type) in WorkspaceSpaces.LibraryTypes)
            listed[type] = name;
        return listed;
    }

    /// <summary>The name the Studio gives the library of <paramref name="objectType"/>; null for what no page lists (drafts, executions…).</summary>
    public static string? ListedAs(string objectType) => Listed.TryGetValue(objectType, out var name) ? name : null;

    public void Publish(WorkspaceChange change)
    {
        foreach (var listener in _listeners.Values)
            listener.Writer.TryWrite(change);
    }

    /// <summary>Listens until <paramref name="cancellationToken"/> ends; a page too slow to read loses the oldest, never blocks a save.</summary>
    public ChannelReader<WorkspaceChange> Listen(CancellationToken cancellationToken)
    {
        var id = Guid.NewGuid();
        var channel = Channel.CreateBounded<WorkspaceChange>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
        _listeners[id] = channel;
        cancellationToken.Register(() =>
        {
            if (_listeners.TryRemove(id, out var gone))
                gone.Writer.TryComplete();
        });
        return channel.Reader;
    }

    /// <summary>How many pages listen now.</summary>
    public int Listeners => _listeners.Count;
}
