using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Repository;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ExecutionContext = Agentivity.Infrastructure.Execution.Executions.ExecutionContext;

namespace Agentivity.Infrastructure.Storage.Files;

/// <summary>
/// Once a day, the files produced whose execution is no longer there (deleted, or cleaned from the history) are deleted with it
/// (<see cref="WorkspaceFiles.SweepAsync"/>). The uploads keep their days (their own cleanup); nothing else is deleted. An instance
/// with no history of executions sweeps nothing.
/// </summary>
public sealed class WorkspaceFilesSweep(WorkspaceFiles files, IServiceProvider services, ILogger<WorkspaceFilesSweep> logger) : BackgroundService
{
    /// <summary>How long after the start the first sweep comes: the instance is up first.</summary>
    public static readonly TimeSpan FirstSweepAfter = TimeSpan.FromMinutes(10);

    public static readonly TimeSpan Interval = TimeSpan.FromDays(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(FirstSweepAfter, stoppingToken).ConfigureAwait(false);
            while (!stoppingToken.IsCancellationRequested)
            {
                await SweepOnceAsync(stoppingToken).ConfigureAwait(false);
                await Task.Delay(Interval, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The instance stops.
        }
    }

    /// <summary>One sweep: the files produced whose execution is no longer there are deleted.</summary>
    public async Task<int> SweepOnceAsync(CancellationToken cancellationToken)
    {
        if (services.GetService<IRepository<ExecutionContext, ExecutionRecord>>() is not { } executions)
            return 0;
        try
        {
            return await files.SweepAsync(async (id, ct) => await executions.FindAsync(id, ct).ConfigureAwait(false) is not null, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            logger.LogError(ex, "The files produced could not be swept; they are at the next sweep");
            return 0;
        }
    }
}
