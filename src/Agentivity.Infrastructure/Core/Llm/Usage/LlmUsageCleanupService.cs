using Agentivity.Infrastructure.Identity;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Core.Llm.Usage;

/// <summary>
/// Deletes the calls to the models older than what the contract keeps (<see cref="EditionLimits.HistoryDays"/>), at the start and
/// once a day. A contract that says nothing keeps <see cref="DefaultDays"/>, so the table never grows without end.
/// </summary>
public sealed class LlmUsageCleanupService(ILlmUsageStore store, TimeProvider clock, ILogger<LlmUsageCleanupService> logger, IEdition? edition = null) : BackgroundService
{
    public const int DefaultDays = 365;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1));
        do
        {
            try
            {
                await DeleteExpiredAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "The old calls to the models could not be deleted");
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    /// <summary>Internal for direct unit testing.</summary>
    internal async Task<long> DeleteExpiredAsync(CancellationToken cancellationToken)
    {
        var days = edition?.Limit(EditionLimits.HistoryDays) ?? DefaultDays;
        var deleted = await store.DeleteBeforeAsync(clock.GetUtcNow().AddDays(-days), cancellationToken).ConfigureAwait(false);
        if (deleted > 0)
            logger.LogInformation("Deleted {Count} calls to the models older than {Days} days", deleted, days);
        return deleted;
    }
}
