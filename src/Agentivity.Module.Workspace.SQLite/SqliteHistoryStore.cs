using System.Data.Common;
using Agentivity.Infrastructure.Execution.History;

namespace Agentivity.Module.Workspace.SQLite;

/// <summary>The history of the executions, their questions and conversations, in the database of the workspace.</summary>
public sealed class SqliteHistoryStore(string databasePath) : DatabaseHistoryStore
{
    protected override async Task<DbConnection> OpenAsync(CancellationToken cancellationToken) => await SqliteWorkspaceDatabase.OpenAsync(Path.GetFullPath(databasePath), cancellationToken).ConfigureAwait(false);
}
