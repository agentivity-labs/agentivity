using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Core.Llm.Usage;

/// <summary>
/// One call to a model, as it is kept for the usage of the workspace. <paramref name="InputTokens"/> is the whole input, what the
/// provider's cache served (<paramref name="CachedInputTokens"/>) or took in (<paramref name="CacheWriteTokens"/>) included.
/// Tokens, not money: no list of prices covers every platform and contract, and tokens are what every provider reports.
/// </summary>
public sealed record LlmUsageRecord(
    DateTimeOffset OccurredAtUtc,
    string Provider,
    string Model,
    int InputTokens,
    int OutputTokens,
    int CachedInputTokens,
    int CacheWriteTokens,
    long DurationMs,
    bool Succeeded,
    string? ExecutionId = null,
    string? EntityKind = null,
    string? EntityId = null,
    string? SpaceId = null,
    string? StepId = null,
    string? StepPath = null,
    string? EntityName = null,
    string? ActorKind = null,
    string? ActorId = null,
    string? ActorName = null,
    string? Error = null
);

/// <summary>What is summed: the calls of a period, of one thing run or of all, of the spaces asked.</summary>
public sealed record LlmUsageQuery(DateTimeOffset SinceUtc, DateTimeOffset? UntilUtc = null, string? EntityKind = null, string? EntityId = null, IReadOnlySet<string>? SpaceIds = null);

/// <summary>The sum of a group of calls.</summary>
public sealed record LlmUsageTotal(string? Key, long Calls, long Executions, long FailedCalls, long InputTokens, long OutputTokens, long TotalDurationMs, long LongestDurationMs);

/// <summary>Where the calls to the models are kept: a table of the workspace's database.</summary>
public interface ILlmUsageStore
{
    ValueTask AddAsync(LlmUsageRecord record, CancellationToken cancellationToken = default);

    /// <summary>The calls by model, the most used first.</summary>
    ValueTask<IReadOnlyList<LlmUsageTotal>> ByModelAsync(LlmUsageQuery query, CancellationToken cancellationToken = default);

    /// <summary>The calls by step of a workflow or member of a team, the most tokens first; under null, those made by none.</summary>
    ValueTask<IReadOnlyList<LlmUsageTotal>> ByStepAsync(LlmUsageQuery query, CancellationToken cancellationToken = default);

    /// <summary>The calls by their whole path (<c>booking/flight</c>), to be summed at any level of a team; under null, those made by none.</summary>
    ValueTask<IReadOnlyList<LlmUsageTotal>> ByPathAsync(LlmUsageQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// The calls by what was run and their whole path in it (<c>team-1|booking/flight</c>, an empty path for the calls of what was run
    /// itself): what each element of an organisation used, wherever it stands.
    /// </summary>
    ValueTask<IReadOnlyList<LlmUsageTotal>> ByEntityPathAsync(LlmUsageQuery query, CancellationToken cancellationToken = default) => ValueTask.FromResult<IReadOnlyList<LlmUsageTotal>>([]);

    /// <summary>The calls of one execution one by one, in the order they ended (a call is noted when it ends).</summary>
    ValueTask<IReadOnlyList<LlmUsageRecord>> CallsOfAsync(string executionId, CancellationToken cancellationToken = default);

    /// <summary>The last name kept with the calls of each agent, team and workflow (what ran, and what made the calls): the name of one deleted since.</summary>
    ValueTask<IReadOnlyDictionary<string, string>> NamesAsync(CancellationToken cancellationToken = default);

    /// <summary>Keeps what an execution did besides calling the models: a step, a call to a tool (<see cref="TraceSpans"/>).</summary>
    ValueTask AddSpanAsync(TraceSpanRecord record, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;

    /// <summary>The steps and calls to tools of one execution, in the order they ended.</summary>
    ValueTask<IReadOnlyList<TraceSpanRecord>> SpansOfAsync(string executionId, CancellationToken cancellationToken = default) => ValueTask.FromResult<IReadOnlyList<TraceSpanRecord>>([]);

    /// <summary>The calls that failed since <paramref name="sinceUtc"/>, the last first, at most <paramref name="limit"/>.</summary>
    ValueTask<IReadOnlyList<LlmUsageRecord>> FailedCallsSinceAsync(DateTimeOffset sinceUtc, int limit, CancellationToken cancellationToken = default) => ValueTask.FromResult<IReadOnlyList<LlmUsageRecord>>([]);

    /// <summary>The steps and calls to tools that failed since <paramref name="sinceUtc"/>, the last first, at most <paramref name="limit"/>.</summary>
    ValueTask<IReadOnlyList<TraceSpanRecord>> FailedSpansSinceAsync(DateTimeOffset sinceUtc, int limit, CancellationToken cancellationToken = default) => ValueTask.FromResult<IReadOnlyList<TraceSpanRecord>>([]);

    /// <summary>Deletes the calls (and the steps and calls to tools) from before <paramref name="beforeUtc"/>; returns how many calls went.</summary>
    ValueTask<long> DeleteBeforeAsync(DateTimeOffset beforeUtc, CancellationToken cancellationToken = default);
}

/// <summary>Takes note of a call to a model. Never throws: a call that was answered is not lost because it could not be counted.</summary>
public interface ILlmUsageMeter
{
    /// <param name="error">Why a call failed (what the provider answered), kept cut.</param>
    ValueTask RecordAsync(string provider, string model, LlmConversationResponse? response, TimeSpan duration, bool succeeded, string? error = null);
}

/// <inheritdoc cref="ILlmUsageMeter"/>
public sealed class LlmUsageMeter(ILlmUsageStore store, TimeProvider clock, ILogger<LlmUsageMeter> logger) : ILlmUsageMeter
{
    public async ValueTask RecordAsync(string provider, string model, LlmConversationResponse? response, TimeSpan duration, bool succeeded, string? error = null)
    {
        try
        {
            var now = clock.GetUtcNow();
            var (input, output, cached, written) = response is null ? (0, 0, 0, 0) : (response.InputTokens, response.OutputTokens, response.CachedInputTokens, response.CacheWriteTokens);
            var owner = LlmCallScope.Current;
            await store.AddAsync(
                new LlmUsageRecord(now, provider, model, input, output, cached, written, (long)duration.TotalMilliseconds, succeeded, owner?.ExecutionId, owner?.EntityKind, owner?.EntityId, owner?.SpaceId, owner?.StepId, owner?.StepPath,
                    owner?.EntityName, owner?.ActorKind, owner?.ActorId, owner?.ActorName, succeeded ? null : TraceSpans.Cut(error)),
                CancellationToken.None
            ).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "A call to the model {Model} could not be counted", model);
        }
    }
}
