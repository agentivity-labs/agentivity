using Agentivity.Domain.Run;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Identity;

namespace Agentivity.Infrastructure.Execution.Executions;

/// <summary>
/// What an execution counts in the month. A conversation holds several jobs and stays open without limit: started, it counts one,
/// its first job included; each job after that counts when it finishes, so a thank-you costs nothing; questions and turns do not
/// count. A person writing on and on with no job declared counts one job per <see cref="MessagesPerJob"/> of their messages.
/// </summary>
public static class ExecutionJobs
{
    public const int MessagesPerJob = 20;

    /// <summary>
    /// The top run of <paramref name="execution"/> has settled. When it completed and its job is finished (<see cref="RunContext.JobFinished"/>),
    /// the job is counted unless it was already. Which run settles does not matter: a first start or one taken up after a question.
    /// </summary>
    public static async ValueTask SettleAsync(RunContext run, ExecutionContext execution, MonthlyRuns? monthlyRuns, CancellationToken ct = default)
    {
        if (run.Status != RunStatus.Completed || !run.JobFinished)
            return;

        if (execution.NoteJobFinished() && monthlyRuns is not null)
            await monthlyRuns.TryStartAsync(null, ct).ConfigureAwait(false);
    }

    /// <summary>A message of the person went in, answering a question: it counts towards the cap, never refused for it.</summary>
    public static async ValueTask NoteAnswerAsync(ExecutionContext execution, MonthlyRuns? monthlyRuns, CancellationToken ct = default)
    {
        if (execution.NoteMessage() && monthlyRuns is not null)
            await monthlyRuns.TryStartAsync(null, ct).ConfigureAwait(false);
    }
}
