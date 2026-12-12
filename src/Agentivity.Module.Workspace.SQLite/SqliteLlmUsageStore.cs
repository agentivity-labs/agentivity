using System.Data.Common;
using Agentivity.Infrastructure.Core.Llm.Usage;

namespace Agentivity.Module.Workspace.SQLite;

/// <summary>The calls to the models in the file of the workspace.</summary>
public sealed class SqliteLlmUsageStore(string databasePath) : DatabaseLlmUsageStore
{
    private readonly string _databasePath = Path.GetFullPath(databasePath);

    protected override async Task<DbConnection> OpenAsync(CancellationToken cancellationToken) => await SqliteWorkspaceDatabase.OpenAsync(_databasePath, cancellationToken).ConfigureAwait(false);
}
