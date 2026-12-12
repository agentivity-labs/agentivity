using Agentivity.Infrastructure.Execution.Executable;
using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Storage.Workspace;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Agentivity.Host.Executions;

/// <summary>
/// An agent, a team or a workflow deleted takes its executions that still go on or wait with it: they are stopped, and their
/// questions withdrawn, whoever deleted it and however (its page, the assistant, a Template). Seen on agl: the executions of a
/// team deleted stayed paused, and their questions waited in everyone's list for ever. At start, those of what was deleted before
/// are stopped the same way.
/// </summary>
internal sealed class DeletedEntityExecutions(WorkspaceChanges changes, IServiceScopeFactory scopes, ILogger<DeletedEntityExecutions> logger) : BackgroundService
{
    private static readonly HashSet<string> Running = new(StringComparer.OrdinalIgnoreCase) { "agent", "team", "workflow" };

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var told = changes.Listen(stoppingToken);
        await StopOrphansAsync(stoppingToken).ConfigureAwait(false);
        try
        {
            await foreach (var change in told.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                if (change.Kind == WorkspaceChange.Deleted && change.Type is { } type && Running.Contains(type) && change.Id is { } id)
                    await StopOfAsync([id], $"its {type} was deleted", stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "The executions of what is deleted are no longer stopped");
        }
    }

    // What was deleted before this rule: an execution going on or waiting whose agent, team or workflow is no longer there.
    private async Task StopOrphansAsync(CancellationToken ct)
    {
        try
        {
            using var scope = scopes.CreateScope();
            using var everywhere = SpaceScope.Unlimited();
            var resolver = scope.ServiceProvider.GetRequiredService<IExecutableResolver>();
            var there = (await resolver.ListAsync(null, ct).ConfigureAwait(false)).Select(d => d.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            // Nothing read (the library not ready): nothing is taken for gone.
            if (there.Count == 0)
                return;
            var records = scope.ServiceProvider.GetRequiredService<IExecutionRecordStore>();
            var gone = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var id in (await records.ListByStatesAsync(["active", "paused"], ct).ConfigureAwait(false))
                .Where(e => Running.Contains(e.EntityKind ?? string.Empty) && !string.IsNullOrEmpty(e.EntityId) && !there.Contains(e.EntityId))
                .Select(e => e.EntityId).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                // Missing from the list is not enough: it is taken for gone only when it cannot be found by its id either.
                try
                {
                    await resolver.ResolveAsync(id, ct).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                    gone.Add(id);
                }
            }

            if (gone.Count > 0)
                await StopOfAsync(gone, "what it runs was deleted", ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "The executions of what was deleted before could not be looked for");
        }
    }

    // Held as work in progress (InactivityCoordinator).
    private Task StopOfAsync(IEnumerable<string> entityIds, string why, CancellationToken ct) =>
        Agentivity.Infrastructure.Hosting.InactivityCoordinator.Current.Run("executions.stop", () => StopNowAsync(entityIds, why, ct), ct);

    private async Task StopNowAsync(IEnumerable<string> entityIds, string why, CancellationToken ct)
    {
        using var scope = scopes.CreateScope();
        using var everywhere = SpaceScope.Unlimited();
        var closing = scope.ServiceProvider.GetRequiredService<ExecutionClosing>();
        foreach (var entityId in entityIds)
        {
            try
            {
                foreach (var stopped in await closing.CancelOfAsync(entityId, ct).ConfigureAwait(false))
                    logger.LogInformation("Execution {Execution} stopped: {Why}", stopped, why);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "The executions of {Entity} could not be stopped ({Why})", entityId, why);
            }
        }
    }
}
