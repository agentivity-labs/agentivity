using System.Data;
using System.Data.Common;
using System.Globalization;

namespace Agentivity.Infrastructure.Core.Llm.Usage;

/// <summary>
/// <see cref="ILlmUsageStore"/> in the table <c>llm_usage</c>, the same SQL on every engine. Dates are kept as text in one fixed form,
/// in UTC, so they compare as they read.
/// </summary>
public abstract class DatabaseLlmUsageStore : ILlmUsageStore
{
    private const string Totals = """
        COUNT(*), COUNT(DISTINCT execution_id), SUM(CASE WHEN succeeded = 0 THEN 1 ELSE 0 END), SUM(input_tokens), SUM(output_tokens),
        SUM(duration_ms), MAX(duration_ms)
        """;

    protected abstract Task<DbConnection> OpenAsync(CancellationToken cancellationToken);

    public async ValueTask AddAsync(LlmUsageRecord record, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO llm_usage (occurred_at, provider, model, input_tokens, output_tokens, cached_input_tokens, cache_write_tokens, duration_ms, succeeded, execution_id, entity_kind, entity_id, space_id, step_id, step_path, entity_name, actor_kind, actor_id, actor_name, error)
            VALUES (@at, @provider, @model, @input, @output, @cached, @written, @duration, @succeeded, @execution, @kind, @entity, @space, @step, @path, @entityName, @actorKind, @actor, @actorName, @error)
            """;
        Text(command, "@at", Stamp(record.OccurredAtUtc));
        Text(command, "@provider", record.Provider);
        Text(command, "@model", record.Model);
        Number(command, "@input", record.InputTokens);
        Number(command, "@output", record.OutputTokens);
        Number(command, "@cached", record.CachedInputTokens);
        Number(command, "@written", record.CacheWriteTokens);
        Number(command, "@duration", record.DurationMs);
        Number(command, "@succeeded", record.Succeeded ? 1 : 0);
        Text(command, "@execution", record.ExecutionId);
        Text(command, "@kind", record.EntityKind);
        Text(command, "@entity", record.EntityId);
        Text(command, "@space", record.SpaceId);
        Text(command, "@step", record.StepId);
        Text(command, "@path", record.StepPath);
        Text(command, "@entityName", record.EntityName);
        Text(command, "@actorKind", record.ActorKind);
        Text(command, "@actor", record.ActorId);
        Text(command, "@actorName", record.ActorName);
        Text(command, "@error", record.Error);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private const string CallColumns = """
        occurred_at, provider, model, input_tokens, output_tokens, cached_input_tokens, cache_write_tokens, duration_ms, succeeded,
        execution_id, entity_kind, entity_id, space_id, step_id, step_path, entity_name, actor_kind, actor_id, actor_name, error
        """;

    private const string SpanColumns = "occurred_at, execution_id, kind, name, detail, step_path, duration_ms, succeeded, error, actor_name";

    public async ValueTask<IReadOnlyList<LlmUsageRecord>> FailedCallsSinceAsync(DateTimeOffset sinceUtc, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {CallColumns} FROM llm_usage WHERE succeeded = 0 AND occurred_at >= @since ORDER BY id DESC LIMIT @limit";
        Text(command, "@since", Stamp(sinceUtc));
        Number(command, "@limit", limit);
        return await CallsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<TraceSpanRecord>> FailedSpansSinceAsync(DateTimeOffset sinceUtc, int limit, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {SpanColumns} FROM trace_spans WHERE succeeded = 0 AND occurred_at >= @since AND kind IN ('step', 'tool') ORDER BY id DESC LIMIT @limit";
        Text(command, "@since", Stamp(sinceUtc));
        Number(command, "@limit", limit);
        return await SpansAsync(command, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<LlmUsageRecord>> CallsOfAsync(string executionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {CallColumns} FROM llm_usage WHERE execution_id = @execution ORDER BY id";
        Text(command, "@execution", executionId);
        return await CallsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<LlmUsageRecord>> CallsAsync(DbCommand command, CancellationToken cancellationToken)
    {
        var calls = new List<LlmUsageRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        string? Read(int i) => reader.IsDBNull(i) ? null : reader.GetValue(i).ToString();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            calls.Add(new LlmUsageRecord(
                DateTimeOffset.Parse(reader.GetValue(0).ToString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                Read(1) ?? "",
                Read(2) ?? "",
                (int)Whole(reader, 3),
                (int)Whole(reader, 4),
                (int)Whole(reader, 5),
                (int)Whole(reader, 6),
                Whole(reader, 7),
                Whole(reader, 8) != 0,
                Read(9), Read(10), Read(11), Read(12), Read(13), Read(14), Read(15), Read(16), Read(17), Read(18), Read(19)));
        }

        return calls;
    }

    public async ValueTask AddSpanAsync(TraceSpanRecord record, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO trace_spans (occurred_at, execution_id, kind, name, detail, step_path, duration_ms, succeeded, error, actor_name, space_id, entity_kind, entity_id, actor_kind, actor_id)
            VALUES (@at, @execution, @kind, @name, @detail, @path, @duration, @succeeded, @error, @actorName, @space, @entityKind, @entity, @actorKind, @actor)
            """;
        Text(command, "@at", Stamp(record.OccurredAtUtc));
        Text(command, "@execution", record.ExecutionId);
        Text(command, "@kind", record.Kind);
        Text(command, "@name", record.Name);
        Text(command, "@detail", record.Detail);
        Text(command, "@path", record.StepPath);
        Number(command, "@duration", record.DurationMs);
        Number(command, "@succeeded", record.Succeeded ? 1 : 0);
        Text(command, "@error", record.Error);
        Text(command, "@actorName", record.ActorName);
        Text(command, "@space", record.SpaceId);
        Text(command, "@entityKind", record.EntityKind);
        Text(command, "@entity", record.EntityId);
        Text(command, "@actorKind", record.ActorKind);
        Text(command, "@actor", record.ActorId);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<TraceSpanRecord>> SpansOfAsync(string executionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {SpanColumns} FROM trace_spans WHERE execution_id = @execution AND kind IN ('step', 'tool') ORDER BY id";
        Text(command, "@execution", executionId);
        return await SpansAsync(command, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<IReadOnlyList<TraceSpanRecord>> SpansAsync(DbCommand command, CancellationToken cancellationToken)
    {
        var spans = new List<TraceSpanRecord>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        string? Read(int i) => reader.IsDBNull(i) ? null : reader.GetValue(i).ToString();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            spans.Add(new TraceSpanRecord(
                DateTimeOffset.Parse(reader.GetValue(0).ToString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
                Read(1) ?? "",
                Read(2) ?? "",
                Read(3) ?? "",
                Read(4),
                Read(5),
                Whole(reader, 6),
                Whole(reader, 7) != 0,
                Read(8),
                Read(9)));
        }

        return spans;
    }

    public async ValueTask<IReadOnlyDictionary<string, string>> NamesAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        // The last name of each: what ran, then what made the calls (a name kept since migration 10).
        command.CommandText = """
            SELECT entity_id, entity_name, MAX(id) FROM llm_usage WHERE entity_name IS NOT NULL GROUP BY entity_id, entity_name
            UNION ALL
            SELECT actor_id, actor_name, MAX(id) FROM llm_usage WHERE actor_name IS NOT NULL GROUP BY actor_id, actor_name
            """;
        var latest = new Dictionary<string, (string Name, long At)>(StringComparer.Ordinal);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            if (reader.IsDBNull(0) || reader.IsDBNull(1))
                continue;
            var at = Convert.ToInt64(reader.GetValue(2), System.Globalization.CultureInfo.InvariantCulture);
            var id = reader.GetValue(0).ToString()!;
            if (!latest.TryGetValue(id, out var known) || known.At < at)
                latest[id] = (reader.GetValue(1).ToString()!, at);
        }

        return latest.ToDictionary(e => e.Key, e => e.Value.Name, StringComparer.Ordinal);
    }

    public ValueTask<IReadOnlyList<LlmUsageTotal>> ByModelAsync(LlmUsageQuery query, CancellationToken cancellationToken = default) => GroupAsync("model", "COUNT(*) DESC", query, cancellationToken);

    public ValueTask<IReadOnlyList<LlmUsageTotal>> ByStepAsync(LlmUsageQuery query, CancellationToken cancellationToken = default) => GroupAsync("step_id", "SUM(input_tokens + output_tokens) DESC", query, cancellationToken);

    public ValueTask<IReadOnlyList<LlmUsageTotal>> ByPathAsync(LlmUsageQuery query, CancellationToken cancellationToken = default) => GroupAsync("step_path", "step_path", query, cancellationToken);

    public ValueTask<IReadOnlyList<LlmUsageTotal>> ByEntityPathAsync(LlmUsageQuery query, CancellationToken cancellationToken = default) =>
        GroupAsync("COALESCE(entity_id, '') || '|' || COALESCE(step_path, '')", "1", query, cancellationToken);

    public async ValueTask<long> DeleteBeforeAsync(DateTimeOffset beforeUtc, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM llm_usage WHERE occurred_at < @before";
        Text(command, "@before", Stamp(beforeUtc));
        var gone = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await using var spans = connection.CreateCommand();
        spans.CommandText = "DELETE FROM trace_spans WHERE occurred_at < @before";
        Text(spans, "@before", Stamp(beforeUtc));
        await spans.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        return gone;
    }

    private async ValueTask<IReadOnlyList<LlmUsageTotal>> GroupAsync(string column, string order, LlmUsageQuery query, CancellationToken cancellationToken)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var where = new List<string> { "occurred_at >= @since" };
        Text(command, "@since", Stamp(query.SinceUtc));
        if (query.UntilUtc is { } until)
        {
            where.Add("occurred_at < @until");
            Text(command, "@until", Stamp(until));
        }
        if (query.EntityKind is { } kind)
        {
            where.Add("entity_kind = @kind");
            Text(command, "@kind", kind);
        }
        if (query.EntityId is { } entity)
        {
            where.Add("entity_id = @entity");
            Text(command, "@entity", entity);
        }
        if (query.SpaceIds is { } spaces)
        {
            var names = spaces.Select((space, index) => (Name: $"@space{index}", Space: space)).ToList();
            foreach (var (name, space) in names)
                Text(command, name, space);
            where.Add(names.Count == 0 ? "1 = 0" : $"space_id IN ({string.Join(", ", names.Select(n => n.Name))})");
        }

        command.CommandText = $"SELECT {column}, {Totals} FROM llm_usage WHERE {string.Join(" AND ", where)} GROUP BY {column} ORDER BY {order}";

        var totals = new List<LlmUsageTotal>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            totals.Add(new LlmUsageTotal(
                reader.IsDBNull(0) ? null : reader.GetString(0),
                Whole(reader, 1),
                Whole(reader, 2),
                Whole(reader, 3),
                Whole(reader, 4),
                Whole(reader, 5),
                Whole(reader, 6),
                Whole(reader, 7)
            ));
        }
        return totals;
    }

    private static long Whole(DbDataReader reader, int column) => reader.IsDBNull(column) ? 0 : Convert.ToInt64(reader.GetValue(column), CultureInfo.InvariantCulture);

    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    private static void Text(DbCommand command, string name, string? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.String;
        parameter.Value = value is null ? DBNull.Value : value;
        command.Parameters.Add(parameter);
    }

    private static void Number(DbCommand command, string name, long value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.Int64;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
