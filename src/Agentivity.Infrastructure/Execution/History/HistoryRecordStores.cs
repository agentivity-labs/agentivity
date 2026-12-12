using System.Collections.Concurrent;
using System.Text.Json;
using Agentivity.Domain.Run;
using Agentivity.Infrastructure.Core.Json;
using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Execution.Executions.Metrics;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Repository;

namespace Agentivity.Infrastructure.Execution.History;

/// <summary>
/// A store of records of the history kept in the database (<see cref="IHistoryStore"/>), each as the JSON its disk store wrote: a
/// file taken over is a row as it is. What it is looked for by is said by <see cref="RowOf"/>. Changing a record is one at a time per
/// id, as on disk: the instance runs on one machine.
/// </summary>
public abstract class HistoryRecordStore<TRecord>(IHistoryStore history, string kind, Func<TRecord, string> idSelector, HistoryTakeOver? takeOver = null) : AbstractStore<TRecord>(idSelector)
    where TRecord : class
{
    private static readonly JsonSerializerOptions Json = JsonDefaults.Default;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _changing = new(StringComparer.OrdinalIgnoreCase);

    protected IHistoryStore History { get; } = history;

    // What was on disk before is in the database before anything is read or written there (once).
    private Task Ready() => takeOver?.EnsureAsync() ?? Task.CompletedTask;

    protected string Kind { get; } = kind;

    /// <summary>What the record is looked for by: its execution, its parent, its owner, its state, when it was made.</summary>
    protected abstract (string? ExecutionId, string? ParentId, string? OwnerId, string? State, DateTimeOffset CreatedAt) Describe(TRecord record);

    /// <summary>The row of <paramref name="record"/>, kept from <paramref name="json"/> (what was written, or the file taken over).</summary>
    public HistoryRow RowOf(TRecord record, string? json = null)
    {
        var (execution, parent, owner, state, created) = Describe(record);
        return new HistoryRow(Kind, IdSelector(record), execution, parent, owner, state, created, DateTimeOffset.UtcNow, json ?? JsonSerializer.Serialize(record, Json));
    }

    public static TRecord? Parse(string json) => JsonSerializer.Deserialize<TRecord>(json, Json);

    public override async ValueTask AddAsync(TRecord record, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(record);
        await Ready().ConfigureAwait(false);
        await History.SaveAsync(RowOf(record), cancellationToken).ConfigureAwait(false);
    }

    public override async ValueTask<TRecord?> FindAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await Ready().ConfigureAwait(false);
        return await History.GetAsync(Kind, id, cancellationToken).ConfigureAwait(false) is { } row ? Parse(row.Record) : null;
    }

    public override async ValueTask DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        await Ready().ConfigureAwait(false);
        await History.DeleteAsync(Kind, id, cancellationToken).ConfigureAwait(false);
    }

    public override ValueTask<IReadOnlyList<TRecord>> FindAllAsync(CancellationToken cancellationToken = default) => ListAsync(null, cancellationToken);

    protected async ValueTask<IReadOnlyList<TRecord>> ListAsync(HistoryFilter? filter, CancellationToken cancellationToken)
    {
        await Ready().ConfigureAwait(false);
        return [.. (await History.ListAsync(Kind, filter, cancellationToken).ConfigureAwait(false)).Select(r => Parse(r.Record)).OfType<TRecord>()];
    }

    // One change at a time per record: what is read is what is changed.
    public override async ValueTask UpdateAsync(string id, Func<TRecord, TRecord> mutator, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentNullException.ThrowIfNull(mutator);
        var gate = _changing.GetOrAdd(id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is { } existing)
                await AddAsync(mutator(existing), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }
}

/// <summary>The executions in the history of the workspace.</summary>
public sealed class HistoryExecutionRecordStore(IHistoryStore history, HistoryTakeOver? takeOver = null) : HistoryRecordStore<ExecutionRecord>(history, HistoryKinds.Execution, r => r.ExecutionId, takeOver), IExecutionRecordStore
{
    protected override (string?, string?, string?, string?, DateTimeOffset) Describe(ExecutionRecord r) => (r.ExecutionId, null, r.EntityId, r.State?.ToLowerInvariant(), r.CreatedAt);

    public ValueTask SaveAsync(ExecutionRecord record, CancellationToken ct = default) => AddAsync(record, ct);

    public ValueTask<ExecutionRecord?> GetAsync(string executionId, CancellationToken ct = default) => FindAsync(executionId, ct);

    public ValueTask UpdateChannelAsync(string executionId, string channelType, string threadId, CancellationToken ct = default) =>
        UpdateAsync(executionId, record =>
        {
            var channels = new Dictionary<string, string>(record.Channels, StringComparer.OrdinalIgnoreCase) { [channelType] = threadId };
            return record with { Channels = channels, UpdatedAt = DateTimeOffset.UtcNow };
        }, ct);

    public ValueTask<IReadOnlyList<ExecutionRecord>> ListActiveAsync(CancellationToken ct = default) => ListAsync(new HistoryFilter(States: ["active"]), ct);

    public ValueTask<IReadOnlyList<ExecutionRecord>> ListByStatesAsync(IReadOnlyCollection<string> states, CancellationToken ct = default) =>
        ListAsync(new HistoryFilter(States: [.. states.Select(s => s.ToLowerInvariant())]), ct);

    public ValueTask<IReadOnlyList<ExecutionRecord>> ListAsync(ExecutionQuery query, CancellationToken ct = default) =>
        ListAsync(new HistoryFilter(States: query.States is { Count: > 0 } states ? [.. states.Select(s => s.ToLowerInvariant())] : null, CreatedSince: query.From, CreatedBefore: query.To), ct);
}

/// <summary>The runs in the history of the workspace: their status is what the recovery looks for after a restart.</summary>
public sealed class HistoryRunRecordStore(IHistoryStore history, HistoryTakeOver? takeOver = null) : HistoryRecordStore<RunRecord>(history, HistoryKinds.Run, r => r.RunId, takeOver), IRunRecordStore
{
    protected override (string?, string?, string?, string?, DateTimeOffset) Describe(RunRecord r) => (r.ExecutionId, r.ParentRunId, r.EntityId, r.Status.ToString().ToLowerInvariant(), r.CreatedAt);

    public ValueTask SaveAsync(RunRecord record, CancellationToken cancellationToken = default) => AddAsync(record, cancellationToken);

    public ValueTask<RunRecord?> GetAsync(string runId, CancellationToken cancellationToken = default) => FindAsync(runId, cancellationToken);

    public ValueTask<IReadOnlyList<RunRecord>> ListByStateAsync(RunStatus state, CancellationToken cancellationToken = default) =>
        ListAsync(new HistoryFilter(States: [state.ToString().ToLowerInvariant()]), cancellationToken);

    public async ValueTask<IReadOnlyList<RunRecord>> ListChildrenAsync(string parentRunId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(parentRunId);
        return [.. (await ListAsync(new HistoryFilter(ParentId: parentRunId), cancellationToken).ConfigureAwait(false)).OrderByDescending(r => r.CreatedAt)];
    }

    public async ValueTask<IReadOnlyList<RunRecord>> ListByOwnerAsync(string entityId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entityId);
        return [.. (await ListAsync(new HistoryFilter(OwnerId: entityId), cancellationToken).ConfigureAwait(false)).OrderByDescending(r => r.CreatedAt)];
    }
}

/// <summary>The metrics of the executions in the history of the workspace.</summary>
public sealed class HistoryExecutionMetricsStore(IHistoryStore history, HistoryTakeOver? takeOver = null) : HistoryRecordStore<ExecutionMetricsRecord>(history, HistoryKinds.Metrics, r => r.ExecutionId, takeOver), IExecutionMetricsStore
{
    protected override (string?, string?, string?, string?, DateTimeOffset) Describe(ExecutionMetricsRecord r) => (r.ExecutionId, null, null, null, r.CompletedAtUtc);

    public ValueTask<ExecutionMetricsRecord?> GetAsync(string executionId, CancellationToken cancellationToken = default) => FindAsync(executionId, cancellationToken);

    public async ValueTask<IReadOnlyList<ExecutionMetricsRecord>> ListSinceAsync(DateTimeOffset sinceUtc, CancellationToken cancellationToken = default) =>
        [.. (await ListAsync(new HistoryFilter(CreatedSince: sinceUtc), cancellationToken).ConfigureAwait(false)).OrderByDescending(r => r.CompletedAtUtc)];
}
