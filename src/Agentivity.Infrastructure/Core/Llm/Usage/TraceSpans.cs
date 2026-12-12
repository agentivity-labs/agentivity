using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Core.Llm.Usage;

/// <summary>
/// What an execution did besides calling the models, kept to be shown in its trace: a step of a workflow (<see cref="TraceSpans.Step"/>)
/// or a call to a tool by an agent (<see cref="TraceSpans.Tool"/>: a tool of the catalog, a connector, an MCP server, a workflow run
/// as a tool). Noted when it ends, at the place of the execution it ran at (<paramref name="StepPath"/>, as the calls to the models);
/// <paramref name="Detail"/> is the type of the step, or what gives the tool. The monitoring notes, the same way, the start and end of
/// an execution and its questions to people (<see cref="TraceSpans.Measured"/>): measured, never shown in a trace.
/// </summary>
public sealed record TraceSpanRecord(
    DateTimeOffset OccurredAtUtc,
    string ExecutionId,
    string Kind,
    string Name,
    string? Detail,
    string? StepPath,
    long DurationMs,
    bool Succeeded,
    string? Error = null,
    string? ActorName = null
)
{
    /// <summary>The space it was in (since migration 13).</summary>
    public string? SpaceId { get; init; }

    /// <summary>What was run: agent, team or workflow, and its id.</summary>
    public string? EntityKind { get; init; }
    public string? EntityId { get; init; }

    /// <summary>What did it: what was run, or the member of it that works.</summary>
    public string? ActorKind { get; init; }
    public string? ActorId { get; init; }
}

/// <summary>
/// Takes note of what an execution does besides calling the models (<see cref="TraceSpanRecord"/>), for whatever runs in the ambient
/// execution (<see cref="LlmCallScope"/>): nothing outside an execution. Never throws: what ran is not lost because it could not be
/// noted. The store is given once, when the host starts (<see cref="TraceSpansStartup"/>); before that, nothing is noted.
/// </summary>
public static class TraceSpans
{
    public const string Step = "step";
    public const string Tool = "tool";

    /// <summary>An execution started; ended (its state in the detail: completed, failed, cancelled).</summary>
    public const string ExecutionStarted = "execution.started";
    public const string Execution = "execution";

    /// <summary>A question to a person asked; answered (how long it waited); still waiting (noted at each pass, how long so far).</summary>
    public const string QuestionAsked = "question.asked";
    public const string QuestionAnswered = "question.answered";
    public const string QuestionWaiting = "question.waiting";

    /// <summary>What a trace shows, and the errors read: the steps and the calls to tools.</summary>
    public static readonly IReadOnlyList<string> Traced = [Step, Tool];

    /// <summary>The most kept of an error: its start says what went wrong.</summary>
    private const int MostError = 500;

    private static ILlmUsageStore? _store;
    private static ILogger? _logger;

    /// <summary>Where they are noted from now on (null: nowhere).</summary>
    /// <summary>An error as it is kept: none when it says nothing, cut past <see cref="MostError"/> characters.</summary>
    public static string? Cut(string? error) => string.IsNullOrWhiteSpace(error) ? null : error.Length > MostError ? error[..MostError] + "…" : error;

    public static void Use(ILlmUsageStore? store, ILogger? logger = null)
    {
        _store = store;
        _logger = logger;
    }

    /// <summary>Notes what ended now after <paramref name="duration"/>, at the place of the execution it ran at.</summary>
    public static async ValueTask NoteAsync(string kind, string name, string? detail, TimeSpan duration, bool succeeded, string? error = null)
    {
        if (_store is not { } store || LlmCallScope.Current is not { } owner || string.IsNullOrEmpty(owner.ExecutionId))
            return;
        try
        {
            var said = Cut(error);
            await store.AddSpanAsync(
                new TraceSpanRecord(DateTimeOffset.UtcNow, owner.ExecutionId, kind, name, detail, owner.StepPath, (long)Math.Max(0, duration.TotalMilliseconds), succeeded, said, owner.ActorName)
                {
                    SpaceId = owner.SpaceId,
                    EntityKind = owner.EntityKind,
                    EntityId = owner.EntityId,
                    ActorKind = owner.ActorKind ?? owner.EntityKind,
                    ActorId = owner.ActorId ?? owner.EntityId,
                },
                CancellationToken.None
            ).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "What {Name} did could not be noted in the trace of its execution", name);
        }
    }
}

/// <summary>Gives <see cref="TraceSpans"/> its store when the host starts.</summary>
public sealed class TraceSpansStartup(ILlmUsageStore store, ILogger<TraceSpansStartup> logger) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        TraceSpans.Use(store, logger);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
