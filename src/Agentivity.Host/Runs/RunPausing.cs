using Agentivity.Infrastructure.Agentic.Team;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Interactions;
using Agentivity.Infrastructure.Repository;
using Agentivity.Observability.Contracts.Events;

namespace Agentivity.Host.Runs;

/// <summary>
/// Pausing and taking up a run, for the routes of the executions and of the runs. Where every run going on can pause durably (a
/// workflow), the pause goes through <see cref="DurableRunService"/>: the runs stop at their next safe point and are saved, nothing
/// waits in memory, and the server may stop meanwhile. Elsewhere (a team, until it can), the pause waits in memory as before.
/// </summary>
internal static class RunPausing
{
    /// <summary>Pauses the run; false when it cannot be in its current state.</summary>
    public static async ValueTask<bool> PauseAsync(RunContext entry, DurableRunService? durable, IRepository<RunContext, RunRecord> runRepository, ITeamEngine? teamEngine, CancellationToken ct)
    {
        if (durable is not null && Guid.TryParse(entry.RunId, out var runGuid) && await durable.PausesDurablyAsync(runGuid, ct).ConfigureAwait(false))
            return (await durable.PauseAsync(runGuid, ct).ConfigureAwait(false)).Success;

        if (!entry.TryPause())
            return false;
        await runRepository.AddAsync(entry, ct).ConfigureAwait(false);
        // For team runs, also pause the team engine's graph host.
        if (entry.Kind == RunKind.Team && teamEngine is not null)
            await teamEngine.PauseAsync(entry.RunId, ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Takes the paused run up again; false when it is not paused.</summary>
    public static async ValueTask<bool> UnpauseAsync(RunContext entry, DurableRunService? durable, IRepository<RunContext, RunRecord> runRepository, ITeamEngine? teamEngine, CancellationToken ct)
    {
        if (durable is not null && DurableRunService.IsPausedDurably(entry) && Guid.TryParse(entry.RunId, out var runGuid))
            return (await durable.ResumePausedAsync(runGuid, ct).ConfigureAwait(false)).Success;

        if (!entry.TryResume())
            return false;
        await runRepository.AddAsync(entry, ct).ConfigureAwait(false);
        // For team runs, also resume the team engine's graph host.
        if (entry.Kind == RunKind.Team && teamEngine is not null)
            await teamEngine.ResumeAsync(entry.RunId, ct).ConfigureAwait(false);
        return true;
    }
}
