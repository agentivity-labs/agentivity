using System.Data;
using System.Data.Common;
using System.Globalization;

namespace Agentivity.Infrastructure.Execution.History;

/// <summary>
/// One thing of the history of the workspace, as the database keeps it: an execution, a run, its metrics, a question, a conversation,
/// a message. The record is kept whole, as JSON; what is looked for is beside it.
/// </summary>
/// <param name="Kind">What it is (<see cref="HistoryKinds"/>).</param>
/// <param name="ExecutionId">The execution it belongs to: everything of an execution goes with it.</param>
/// <param name="ParentId">What it is in: the run of a run, the conversation of a message.</param>
/// <param name="OwnerId">What it is of: the agent, team or workflow of a run.</param>
/// <param name="State">Its state, where it is looked for by it (a run's status, an execution's state).</param>
/// <param name="Seq">Its order among those of its parent (the messages of a conversation).</param>
public sealed record HistoryRow(string Kind, string Id, string? ExecutionId, string? ParentId, string? OwnerId, string? State, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, string Record, long Seq = 0);

/// <summary>What is looked for: each condition given narrows it.</summary>
public sealed record HistoryFilter(string? ExecutionId = null, string? ParentId = null, string? OwnerId = null, IReadOnlyCollection<string>? States = null, DateTimeOffset? CreatedSince = null, DateTimeOffset? CreatedBefore = null);

public static class HistoryKinds
{
    public const string Execution = "execution";
    public const string Run = "run";
    public const string Metrics = "metrics";
    public const string Question = "question";
    public const string Thread = "thread";
    public const string Message = "message";
}

/// <summary>
/// The history of the workspace in its database (SQLite, Postgres): the executions, their runs and metrics, the questions and the
/// conversations. Brought by the module of the workspace; without one (a test), the history stays on disk.
/// </summary>
public interface IHistoryStore
{
    ValueTask SaveAsync(HistoryRow row, CancellationToken cancellationToken = default);

    /// <summary>Keeps <paramref name="rows"/> in one transaction; <paramref name="onlyNew"/>: what is already there stays as it is.</summary>
    ValueTask<int> SaveManyAsync(IReadOnlyList<HistoryRow> rows, bool onlyNew, CancellationToken cancellationToken = default);

    ValueTask<HistoryRow?> GetAsync(string kind, string id, CancellationToken cancellationToken = default);

    /// <summary>The rows of <paramref name="kind"/> <paramref name="filter"/> keeps, in their order (created, then seq).</summary>
    ValueTask<IReadOnlyList<HistoryRow>> ListAsync(string kind, HistoryFilter? filter = null, CancellationToken cancellationToken = default);

    ValueTask<bool> DeleteAsync(string kind, string id, CancellationToken cancellationToken = default);

    /// <summary>Deletes everything of an execution but the execution itself, whatever its kind: its runs, metrics, questions, conversations.</summary>
    ValueTask<long> DeleteOfExecutionAsync(string executionId, CancellationToken cancellationToken = default);

    ValueTask<long> CountAsync(string kind, CancellationToken cancellationToken = default);
}

/// <summary>The history in a database reached through ADO.NET: the same SQL for SQLite and Postgres (the table history_records).</summary>
public abstract class DatabaseHistoryStore : IHistoryStore
{
    private const string Columns = "kind, id, execution_id, parent_id, owner_id, state, created_at, updated_at, seq, record";

    protected abstract Task<DbConnection> OpenAsync(CancellationToken cancellationToken);

    public async ValueTask SaveAsync(HistoryRow row, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        Insert(command, row, onlyNew: false);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<int> SaveManyAsync(IReadOnlyList<HistoryRow> rows, bool onlyNew, CancellationToken cancellationToken = default)
    {
        if (rows.Count == 0)
            return 0;
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var written = 0;
        foreach (var row in rows)
        {
            await using var command = connection.CreateCommand();
            command.Transaction = transaction;
            Insert(command, row, onlyNew);
            written += await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return written;
    }

    public async ValueTask<HistoryRow?> GetAsync(string kind, string id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {Columns} FROM history_records WHERE kind = @kind AND id = @id";
        Text(command, "@kind", kind);
        Text(command, "@id", id);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Read(reader) : null;
    }

    public async ValueTask<IReadOnlyList<HistoryRow>> ListAsync(string kind, HistoryFilter? filter = null, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        var where = new List<string> { "kind = @kind" };
        Text(command, "@kind", kind);
        if (filter?.ExecutionId is { } execution)
        {
            where.Add("execution_id = @execution");
            Text(command, "@execution", execution);
        }
        if (filter?.ParentId is { } parent)
        {
            where.Add("parent_id = @parent");
            Text(command, "@parent", parent);
        }
        if (filter?.OwnerId is { } owner)
        {
            where.Add("owner_id = @owner");
            Text(command, "@owner", owner);
        }
        if (filter?.States is { } states)
        {
            var names = states.Select((state, index) => (Name: $"@state{index}", State: state)).ToList();
            foreach (var (name, state) in names)
                Text(command, name, state);
            where.Add(names.Count == 0 ? "1 = 0" : $"state IN ({string.Join(", ", names.Select(n => n.Name))})");
        }
        if (filter?.CreatedSince is { } since)
        {
            where.Add("created_at >= @since");
            Text(command, "@since", Stamp(since));
        }
        if (filter?.CreatedBefore is { } before)
        {
            where.Add("created_at < @before");
            Text(command, "@before", Stamp(before));
        }
        command.CommandText = $"SELECT {Columns} FROM history_records WHERE {string.Join(" AND ", where)} ORDER BY created_at, seq";
        var rows = new List<HistoryRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            rows.Add(Read(reader));
        return rows;
    }

    public async ValueTask<bool> DeleteAsync(string kind, string id, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM history_records WHERE kind = @kind AND id = @id";
        Text(command, "@kind", kind);
        Text(command, "@id", id);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) > 0;
    }

    public async ValueTask<long> DeleteOfExecutionAsync(string executionId, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM history_records WHERE execution_id = @execution AND kind <> @kind";
        Text(command, "@execution", executionId);
        Text(command, "@kind", HistoryKinds.Execution);
        return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<long> CountAsync(string kind, CancellationToken cancellationToken = default)
    {
        await using var connection = await OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM history_records WHERE kind = @kind";
        Text(command, "@kind", kind);
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false), CultureInfo.InvariantCulture);
    }

    private static void Insert(DbCommand command, HistoryRow row, bool onlyNew)
    {
        command.CommandText = $"""
            INSERT INTO history_records ({Columns})
            VALUES (@kind, @id, @execution, @parent, @owner, @state, @created, @updated, @seq, @record)
            ON CONFLICT (kind, id) DO {(onlyNew ? "NOTHING" : """
                UPDATE SET execution_id = excluded.execution_id, parent_id = excluded.parent_id, owner_id = excluded.owner_id, state = excluded.state,
                    updated_at = excluded.updated_at, seq = excluded.seq, record = excluded.record
                """)}
            """;
        Text(command, "@kind", row.Kind);
        Text(command, "@id", row.Id);
        Text(command, "@execution", row.ExecutionId);
        Text(command, "@parent", row.ParentId);
        Text(command, "@owner", row.OwnerId);
        Text(command, "@state", row.State);
        Text(command, "@created", Stamp(row.CreatedAt));
        Text(command, "@updated", Stamp(row.UpdatedAt));
        var seq = command.CreateParameter();
        seq.ParameterName = "@seq";
        seq.DbType = DbType.Int64;
        seq.Value = row.Seq;
        command.Parameters.Add(seq);
        Text(command, "@record", row.Record);
    }

    private static HistoryRow Read(DbDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.IsDBNull(2) ? null : reader.GetString(2),
        reader.IsDBNull(3) ? null : reader.GetString(3),
        reader.IsDBNull(4) ? null : reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        DateTimeOffset.Parse(reader.GetString(6), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
        DateTimeOffset.Parse(reader.GetString(7), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal),
        reader.GetString(9),
        Convert.ToInt64(reader.GetValue(8), CultureInfo.InvariantCulture));

    private static string Stamp(DateTimeOffset at) => at.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    private static void Text(DbCommand command, string name, string? value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.DbType = DbType.String;
        parameter.Value = value is null ? DBNull.Value : value;
        command.Parameters.Add(parameter);
    }

    /// <summary>The table, the same in SQLite and Postgres: brought by a migration of each.</summary>
    public const string CreateTable = """
        CREATE TABLE IF NOT EXISTS history_records (
            kind TEXT NOT NULL,
            id TEXT NOT NULL,
            execution_id TEXT NULL,
            parent_id TEXT NULL,
            owner_id TEXT NULL,
            state TEXT NULL,
            created_at TEXT NOT NULL,
            updated_at TEXT NOT NULL,
            seq BIGINT NOT NULL DEFAULT 0,
            record TEXT NOT NULL,
            PRIMARY KEY (kind, id)
        );
        CREATE INDEX IF NOT EXISTS history_records_execution ON history_records (execution_id);
        CREATE INDEX IF NOT EXISTS history_records_state ON history_records (kind, state);
        CREATE INDEX IF NOT EXISTS history_records_parent ON history_records (kind, parent_id, seq);
        CREATE INDEX IF NOT EXISTS history_records_owner ON history_records (kind, owner_id);
        CREATE INDEX IF NOT EXISTS history_records_created ON history_records (kind, created_at);
        """;

    public const string MigrationName = "The history of the executions, their questions and conversations";
}
