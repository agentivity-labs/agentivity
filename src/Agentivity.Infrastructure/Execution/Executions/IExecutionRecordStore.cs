using Agentivity.Infrastructure.Repository;

namespace Agentivity.Infrastructure.Execution.Executions;

/// <summary>
/// Extends <see cref="IStore{TRecord}"/> so it can be handed directly to
/// <see cref="AbstractRepository{TEntity,TRecord}"/> — purely additive, <c>SaveAsync</c>/<c>GetAsync</c>
/// are kept alongside the inherited <c>AddAsync</c>/<c>FindAsync</c> for existing callers (zero breaking change).
/// </summary>
public interface IExecutionRecordStore : IStore<ExecutionRecord>
{
    ValueTask SaveAsync(ExecutionRecord record, CancellationToken ct = default);
    ValueTask<ExecutionRecord?> GetAsync(string executionId, CancellationToken ct = default);
    ValueTask UpdateChannelAsync(string executionId, string channelType, string threadId, CancellationToken ct = default);
    ValueTask<IReadOnlyList<ExecutionRecord>> ListActiveAsync(CancellationToken ct = default);

    /// <summary>Lists every record currently in one of <paramref name="states"/> (e.g. "active", "paused", "failed") — generalizes <see cref="ListActiveAsync"/>.</summary>
    ValueTask<IReadOnlyList<ExecutionRecord>> ListByStatesAsync(IReadOnlyCollection<string> states, CancellationToken ct = default);

    /// <summary>
    /// The records <paramref name="query"/> keeps: in one of its states (any when none), started from <see cref="ExecutionQuery.From"/>
    /// and before <see cref="ExecutionQuery.To"/>. A store with a database looks for them there; the others read them all.
    /// </summary>
    async ValueTask<IReadOnlyList<ExecutionRecord>> ListAsync(ExecutionQuery query, CancellationToken ct = default) =>
        [.. (query.States is { Count: > 0 } states ? await ListByStatesAsync(states, ct).ConfigureAwait(false) : await FindAllAsync(ct).ConfigureAwait(false)).Where(query.Keeps)];
}

/// <summary>What executions are looked for: by state, by when they were started (from, included; to, excluded).</summary>
public sealed record ExecutionQuery(IReadOnlyCollection<string>? States = null, DateTimeOffset? From = null, DateTimeOffset? To = null)
{
    public bool Keeps(ExecutionRecord record) =>
        (States is not { Count: > 0 } || States.Contains(record.State, StringComparer.OrdinalIgnoreCase))
        && (From is not { } from || record.CreatedAt >= from)
        && (To is not { } to || record.CreatedAt < to);
}
