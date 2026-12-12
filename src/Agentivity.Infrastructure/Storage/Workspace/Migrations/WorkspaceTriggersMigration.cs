using System.Data.Common;

namespace Agentivity.Infrastructure.Storage.Workspace.Migrations;

/// <summary>
/// The schedules become triggers, the first of their kinds: they leave their domain (<c>schedules</c>, or the place set by
/// configuration, found from what it holds) for <see cref="Domain"/>, as objects of the type <c>trigger</c>, their payload as it was
/// (it already says <c>"kind": "schedule"</c>). What end-to-end tests left behind in domains of their own stays where it is.
/// </summary>
public static class WorkspaceTriggersMigration
{
    public const string Name = "Schedules become triggers";

    /// <summary>The domain of the triggers.</summary>
    public const string Domain = "triggers";

    private const string EndToEndTests = "agentivity_e2e_";

    /// <param name="version">Its number in the list of the engine.</param>
    /// <param name="versionsTable">The table of the versions of the objects, where the engine keeps one.</param>
    public static WorkspaceMigration Create(int version, string? versionsTable = null) =>
        new(version, Name, (connection, transaction, cancellationToken) => ApplyAsync(connection, transaction, versionsTable, cancellationToken));

    private static async Task ApplyAsync(DbConnection connection, DbTransaction transaction, string? versionsTable, CancellationToken cancellationToken)
    {
        var domains = new List<string>();
        await using (var held = connection.CreateCommand())
        {
            held.Transaction = transaction;
            held.CommandText = "SELECT DISTINCT domain FROM workspace_objects WHERE lower(object_type) = 'schedule'";
            await using var reader = await held.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                domains.Add(reader.GetString(0));
        }

        foreach (var domain in domains.Where(d => !d.StartsWith(EndToEndTests, StringComparison.Ordinal)))
        {
            foreach (var table in new[] { "workspace_objects", versionsTable })
            {
                if (table is null)
                    continue;
                await using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"UPDATE {table} SET domain = @triggers, object_type = 'trigger' WHERE domain = @domain AND lower(object_type) = 'schedule'";
                foreach (var (name, value) in new[] { ("@triggers", Domain), ("@domain", domain) })
                {
                    var parameter = command.CreateParameter();
                    parameter.ParameterName = name;
                    parameter.Value = value;
                    command.Parameters.Add(parameter);
                }

                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
