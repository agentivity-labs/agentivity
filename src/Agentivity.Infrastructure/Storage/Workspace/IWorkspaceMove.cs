namespace Agentivity.Infrastructure.Storage.Workspace;

/// <summary>A workspace filled from the file of another store: what it says of the copy.</summary>
public interface IWorkspaceMove
{
    /// <summary>The rows copied from its SQLite file, every count checked; null when it was not filled from a file.</summary>
    Task<long?> CopiedRowsAsync(CancellationToken cancellationToken);
}
