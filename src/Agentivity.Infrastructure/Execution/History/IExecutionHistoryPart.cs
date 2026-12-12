namespace Agentivity.Infrastructure.Execution.History;

/// <summary>
/// What a store keeps of an execution beside it (its questions, its conversations), for the cleanup of the history: whether something
/// of it is not finished (a question still waiting keeps the execution, however old), and forgetting it once the execution goes.
/// </summary>
public interface IExecutionHistoryPart
{
    /// <summary>Whether something of the execution, or of one of its runs, is not finished yet.</summary>
    bool Waits(string executionId, IReadOnlyCollection<string> runIds);

    /// <summary>Forgets what is kept of the execution (in memory, and where it is kept when it is not the history of the workspace).</summary>
    ValueTask ForgetAsync(string executionId, IReadOnlyCollection<string> runIds, CancellationToken cancellationToken = default);
}
