using System.Data.Common;

namespace Agentivity.Infrastructure.Storage.Workspace.Migrations;

/// <summary>
/// Brings agents, teams and workflows into one domain, <see cref="WorkspaceDomainTypes.Library"/>, with one tree of folders. The
/// domains they leave are found from what they hold, so a place set by configuration comes along; what end-to-end tests left behind in
/// domains of their own stays where it is, out of sight. Folders taken over from the JSON workspace have an id made from their path,
/// so two domains can hold the same id: it is told apart first. Two folders of the same name, under the same parent and in the same
/// space, become the older one, and what they hold goes with it; a draft of the assistant that named the one that goes names the one
/// that stays. Nothing but the folder left empty is removed.
/// </summary>
public static class WorkspaceLibraryMigration
{
    public const string Name = "Agents, teams and workflows in one library";

    private static readonly string[] FormerDomains = ["agentic", "workflows"];
    private const string EndToEndTests = "agentivity_e2e_";

    private sealed record Folder(string Id, string Name, string? ParentId, string SpaceId);

    /// <param name="version">Its number in the list of the engine.</param>
    /// <param name="versionsTable">The table of the versions of the objects, where the engine keeps one.</param>
    public static WorkspaceMigration Create(int version, string? versionsTable = null) =>
        new(version, Name, (connection, transaction, cancellationToken) => ApplyAsync(connection, transaction, versionsTable, cancellationToken));

    private static async Task ApplyAsync(DbConnection connection, DbTransaction transaction, string? versionsTable, CancellationToken cancellationToken)
    {
        var domains = new SortedSet<string>(FormerDomains, StringComparer.Ordinal);
        await using (var held = Command(connection, transaction, "SELECT DISTINCT domain FROM workspace_objects WHERE lower(object_type) IN ('agent', 'team', 'workflow.definition')"))
        await using (var reader = await held.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
        {
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                domains.Add(reader.GetString(0));
        }

        domains.Remove(WorkspaceDomainTypes.Library);
        domains.RemoveWhere(d => d.StartsWith(EndToEndTests, StringComparison.Ordinal));

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var domain in domains)
        {
            foreach (var folderId in await FolderIdsAsync(connection, transaction, domain, cancellationToken).ConfigureAwait(false))
            {
                if (seen.Add(folderId))
                    continue;
                var own = Guid.NewGuid().ToString("N");
                await ExecuteAsync(connection, transaction, "UPDATE workspace_objects SET folder_id = @own WHERE domain = @domain AND folder_id = @id", cancellationToken, ("@own", own), ("@domain", domain), ("@id", folderId)).ConfigureAwait(false);
                await ExecuteAsync(connection, transaction, "UPDATE workspace_folders SET parent_id = @own WHERE domain = @domain AND parent_id = @id", cancellationToken, ("@own", own), ("@domain", domain), ("@id", folderId)).ConfigureAwait(false);
                await ExecuteAsync(connection, transaction, "UPDATE workspace_folders SET folder_id = @own WHERE domain = @domain AND folder_id = @id", cancellationToken, ("@own", own), ("@domain", domain), ("@id", folderId)).ConfigureAwait(false);
            }
        }

        foreach (var domain in domains)
        {
            foreach (var table in new[] { "workspace_folders", "workspace_objects", versionsTable })
            {
                if (table is not null)
                    await ExecuteAsync(connection, transaction, $"UPDATE {table} SET domain = @library WHERE domain = @domain", cancellationToken, ("@library", WorkspaceDomainTypes.Library), ("@domain", domain)).ConfigureAwait(false);
            }
        }

        foreach (var (gone, kept) in Duplicates(await FoldersAsync(connection, transaction, cancellationToken).ConfigureAwait(false)))
        {
            await ExecuteAsync(connection, transaction, "UPDATE workspace_objects SET folder_id = @kept WHERE domain = @library AND folder_id = @gone", cancellationToken, ("@kept", kept), ("@library", WorkspaceDomainTypes.Library), ("@gone", gone)).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, "UPDATE workspace_folders SET parent_id = @kept WHERE domain = @library AND parent_id = @gone", cancellationToken, ("@kept", kept), ("@library", WorkspaceDomainTypes.Library), ("@gone", gone)).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, "DELETE FROM workspace_folders WHERE domain = @library AND folder_id = @gone", cancellationToken, ("@library", WorkspaceDomainTypes.Library), ("@gone", gone)).ConfigureAwait(false);
            await ExecuteAsync(connection, transaction, "UPDATE workspace_objects SET payload = replace(payload, @gone, @kept) WHERE lower(object_type) = 'assistant.changeset' AND payload LIKE @holding", cancellationToken, ("@gone", $"\"{gone}\""), ("@kept", $"\"{kept}\""), ("@holding", $"%\"{gone}\"%")).ConfigureAwait(false);
        }
    }

    private static async Task<List<string>> FolderIdsAsync(DbConnection connection, DbTransaction transaction, string domain, CancellationToken cancellationToken)
    {
        var ids = new List<string>();
        await using var command = Command(connection, transaction, "SELECT folder_id FROM workspace_folders WHERE domain = @domain");
        Add(command, "@domain", domain);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            ids.Add(reader.GetString(0));
        return ids;
    }

    private static async Task<List<Folder>> FoldersAsync(DbConnection connection, DbTransaction transaction, CancellationToken cancellationToken)
    {
        var folders = new List<Folder>();
        await using var command = Command(connection, transaction, "SELECT folder_id, name, parent_id, space_id FROM workspace_folders WHERE domain = @library ORDER BY created_at, folder_id");
        Add(command, "@library", WorkspaceDomainTypes.Library);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            folders.Add(new Folder(reader.GetString(0), reader.GetString(1), await reader.IsDBNullAsync(2, cancellationToken).ConfigureAwait(false) ? null : reader.GetString(2), reader.GetString(3)));
        return folders;
    }

    // From the top down: folders that become one bring their children together, and those may be the same in turn.
    private static List<(string Gone, string Kept)> Duplicates(List<Folder> folders)
    {
        var children = folders.Where(f => f.ParentId is not null).ToLookup(f => f.ParentId!, StringComparer.Ordinal);
        var duplicates = new List<(string Gone, string Kept)>();

        void Merge(IEnumerable<Folder> siblings)
        {
            foreach (var same in siblings.GroupBy(f => (f.SpaceId, Name: f.Name.ToUpperInvariant())))
            {
                var kept = same.First();
                duplicates.AddRange(same.Skip(1).Select(f => (f.Id, kept.Id)));
                Merge(same.SelectMany(f => children[f.Id]));
            }
        }

        Merge(folders.Where(f => f.ParentId is null));
        return duplicates;
    }

    private static DbCommand Command(DbConnection connection, DbTransaction transaction, string sql)
    {
        var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        return command;
    }

    private static async Task ExecuteAsync(DbConnection connection, DbTransaction transaction, string sql, CancellationToken cancellationToken, params (string Name, string Value)[] parameters)
    {
        await using var command = Command(connection, transaction, sql);
        foreach (var (name, value) in parameters)
            Add(command, name, value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void Add(DbCommand command, string name, string value)
    {
        var parameter = command.CreateParameter();
        parameter.ParameterName = name;
        parameter.Value = value;
        command.Parameters.Add(parameter);
    }
}
