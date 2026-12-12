using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Agentivity.Infrastructure.Identity;

/// <summary>What a user of an App reaches on a route (see <see cref="AppAccessExtensions.ForApps"/>).</summary>
public enum AppAccess
{
    /// <summary>The route answers them like anyone: nothing of the instance (the catalog of widgets, the icons).</summary>
    Anyone,

    /// <summary>Starting an execution: only of what the App opens, and only continuing an execution they started.</summary>
    StartsWhatItOpens,

    /// <summary>The route names an execution (<c>{executionId}</c>): only one they started.</summary>
    ItsExecution,

    /// <summary>The route names a run (<c>{runId}</c>): only one of an execution they started.</summary>
    ItsRun,

    /// <summary>The route names the stream of an execution (<c>{streamId}</c>): only the stream of one they started.</summary>
    ItsStream,

    /// <summary>A list of executions: only what they started, each user with their own conversations.</summary>
    TheirList,

    /// <summary>A list of agents, teams and workflows: with a key, only the Solutions it opens.</summary>
    WhatItOpens,

    /// <summary>The Data Tables and Knowledge Bases of the key's space: their rows, their documents (for a key that may use its assets).</summary>
    Assets,

    /// <summary>The MCP server (for a key that may serve an AI assistant).</summary>
    Mcp,
}

/// <summary>Which route a user of an App reaches. A route that does not say is closed to them.</summary>
public sealed record AppAccessMetadata(AppAccess Access);

public static class AppAccessExtensions
{
    /// <summary>Opens the route to the users of Apps, as far as <paramref name="access"/> says.</summary>
    public static TBuilder ForApps<TBuilder>(this TBuilder builder, AppAccess access)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(new AppAccessMetadata(access));

    /// <summary>
    /// What a key must be allowed to reach a route opened as <paramref name="access"/>: running (<c>run</c>), its assets
    /// (<c>assets</c>), the MCP server (<c>mcp</c>), or nothing (what anyone reaches). The permissions of a key are in KeyPermissions.
    /// </summary>
    public static string? KeyPermissionOf(AppAccess access) => access switch
    {
        AppAccess.Anyone => null,
        AppAccess.Assets => "assets",
        AppAccess.Mcp => "mcp",
        _ => "run",
    };
}

/// <summary>Who started an execution, found from what a route names: the execution, one of its runs, or its stream.</summary>
public interface IExecutionStarters
{
    Task<Caller?> OfExecutionAsync(string executionId, CancellationToken cancellationToken);

    Task<Caller?> OfRunAsync(string runId, CancellationToken cancellationToken);

    Task<Caller?> OfStreamAsync(string streamId, CancellationToken cancellationToken);
}

/// <summary>
/// The space an execution is in (that of the element it runs), found from what a route names: the execution, one of its runs, or
/// its stream. Null when there is no such thing.
/// </summary>
public interface IExecutionSpaces
{
    Task<string?> OfExecutionAsync(string executionId, CancellationToken cancellationToken);

    Task<string?> OfRunAsync(string runId, CancellationToken cancellationToken);

    Task<string?> OfStreamAsync(string streamId, CancellationToken cancellationToken);
}

/// <summary>
/// How many executions each user of an App started lately: at most what the App allows a minute, and a visitor of a demo what the
/// demo allows a day. Kept in memory: an instance runs on one machine.
/// </summary>
public sealed class AppStarts(TimeProvider clock)
{
    private readonly Dictionary<(string Key, TimeSpan Window), Queue<DateTimeOffset>> _starts = [];
    private readonly Lock _gate = new();

    /// <summary>
    /// Notes a start under every limit (what is counted, how many, over how long); how long to wait when one of them is full, and
    /// then it is noted under none.
    /// </summary>
    public TimeSpan? TryStart(IReadOnlyList<(string Key, int Most, TimeSpan Window)> limits)
    {
        var now = clock.GetUtcNow();
        lock (_gate)
        {
            TimeSpan? wait = null;
            foreach (var (key, most, window) in limits)
            {
                if (!_starts.TryGetValue((key, window), out var starts))
                    _starts[(key, window)] = starts = new Queue<DateTimeOffset>();
                while (starts.Count > 0 && now - starts.Peek() >= window)
                    starts.Dequeue();
                if (starts.Count >= most && (starts.Peek() + window - now) is var until && (wait is null || until > wait))
                    wait = until;
            }
            if (wait is not null)
                return wait;
            foreach (var (key, _, window) in limits)
                _starts[(key, window)].Enqueue(now);
            return null;
        }
    }
}
