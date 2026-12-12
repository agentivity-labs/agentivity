using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Execution.History;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Repository;
using ExecutionContext = Agentivity.Infrastructure.Execution.Executions.ExecutionContext;

namespace Agentivity.Infrastructure.Execution;

/// <summary>
/// Erases an execution with all it holds: its runs, its questions, its conversations and metrics, in the database and in memory. What
/// is erased is chosen by who asks: the cleanup of the history (only what is finished), the deletion of a demo (all its visitors
/// started, which no one can take up again).
/// </summary>
public sealed class ExecutionEraser(
    IRepository<RunContext, RunRecord> runs,
    IRepository<ExecutionContext, ExecutionRecord> executions,
    IEnumerable<IExecutionHistoryPart>? parts = null,
    IHistoryStore? history = null)
{
    private readonly IReadOnlyList<IExecutionHistoryPart> _parts = [.. parts ?? []];

    /// <summary>The parts that keep something of the executions beside them (their questions, their conversations).</summary>
    public IReadOnlyList<IExecutionHistoryPart> Parts => _parts;

    /// <summary>Erases <paramref name="execution"/>; how many records went (the execution and its runs).</summary>
    public async Task<int> EraseAsync(ExecutionContext execution, CancellationToken cancellationToken = default)
    {
        var erased = 0;
        foreach (var runId in execution.RunIds)
        {
            await runs.DeleteAsync(runId, cancellationToken).ConfigureAwait(false);
            erased++;
        }
        foreach (var part in _parts)
            await part.ForgetAsync(execution.ExecutionId, execution.RunIds, cancellationToken).ConfigureAwait(false);
        if (history is not null)
            await history.DeleteOfExecutionAsync(execution.ExecutionId, cancellationToken).ConfigureAwait(false);
        await executions.DeleteAsync(execution.ExecutionId, cancellationToken).ConfigureAwait(false);
        return erased + 1;
    }

    /// <summary>Erases every execution <paramref name="which"/> chooses, whatever its state; how many executions went.</summary>
    public async Task<int> EraseWhereAsync(Func<ExecutionContext, bool> which, CancellationToken cancellationToken = default)
    {
        var chosen = await executions.FindWhereAsync(which, cancellationToken).ConfigureAwait(false);
        foreach (var execution in chosen)
            await EraseAsync(execution, cancellationToken).ConfigureAwait(false);
        return chosen.Count;
    }
}
