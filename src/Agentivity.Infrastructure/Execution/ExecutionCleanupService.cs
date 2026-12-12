using Agentivity.Domain.Run;
using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Execution.History;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Options;
using Agentivity.Infrastructure.Repository;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ExecutionContext = Agentivity.Infrastructure.Execution.Executions.ExecutionContext;

namespace Agentivity.Infrastructure.Execution;

/// <summary>
/// Background service that evicts terminated (completed/failed/cancelled) executions — and,
/// since a run is only ever the content of the execution that owns it, cascades the eviction to
/// every run the execution references — from the in-memory <see cref="IRepository{TEntity,TRecord}"/>
/// stores after a configurable TTL. Works for all run types — workflow, agent, team — without
/// knowing their backing stores.
/// </summary>
public sealed class ExecutionCleanupService : BackgroundService
{
    private readonly WorkflowRunRetentionOptions _options;
    private readonly IRepository<RunContext, RunRecord> _runRepository;
    private readonly IRepository<ExecutionContext, ExecutionRecord> _executionRepository;
    private readonly ILogger<ExecutionCleanupService> _logger;
    private readonly IEdition? _edition;
    private readonly ExecutionEraser _eraser;

    /// <summary>What an execution is in when it is finished: only then may it be cleaned, counted from when it ended.</summary>
    public static readonly IReadOnlySet<string> Finished = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "completed", "failed", "cancelled", "closed" };

    public ExecutionCleanupService(
        IOptions<WorkflowRunRetentionOptions> options,
        IRepository<RunContext, RunRecord> runRepository,
        IRepository<ExecutionContext, ExecutionRecord> executionRepository,
        ILogger<ExecutionCleanupService> logger,
        IEdition? edition = null,
        IEnumerable<IExecutionHistoryPart>? parts = null,
        IHistoryStore? history = null
    )
    {
        _eraser = new ExecutionEraser(runRepository, executionRepository, parts, history);
        _edition = edition;
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _runRepository = runRepository ?? throw new ArgumentNullException(nameof(runRepository));
        _executionRepository = executionRepository ?? throw new ArgumentNullException(nameof(executionRepository));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation(
            "Run registry cleanup started. Interval: {Interval} min, TTL: completed={Completed}d failed={Failed}d cancelled={Cancelled}d max={Max}",
            _options.CleanupIntervalMinutes,
            _options.KeepCompletedDays,
            _options.KeepFailedDays,
            _options.KeepCancelledDays,
            _options.MaxRunsToKeep
        );

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(_options.CleanupIntervalMinutes), stoppingToken);

                if (stoppingToken.IsCancellationRequested)
                    break;

                var evicted = await EvictAsync(stoppingToken);
                if (evicted > 0)
                    _logger.LogInformation("Evicted {Count} expired run(s) from registry", evicted);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error during run registry cleanup");
            }
        }

        _logger.LogInformation("Run registry cleanup stopped");
    }

    /// <summary>Internal for direct unit testing — avoids waiting on the real cleanup interval.</summary>
    internal async Task<int> EvictAsync(CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;
        // What the contract keeps, when it says; otherwise what the settings say.
        var contractDays = _edition?.Limit(EditionLimits.HistoryDays);
        var retentionPeriod = TimeSpan.FromDays(contractDays ?? Math.Max(Math.Max(_options.KeepCompletedDays, _options.KeepFailedDays), _options.KeepCancelledDays));
        var evicted = 0;

        // Executions are the parent unit — a run only ever exists as the content of the execution
        // that started it. Evicting the execution first and cascading to its runs keeps the two
        // stores from drifting apart (an execution can never survive as an empty shell, and a run
        // is never orphaned by an execution that vanished around it).
        // Only what is finished, counted from when it ended (its last change); never an execution one of whose questions still waits.
        var expiredExecutions = (await _executionRepository.FindWhereAsync(e => Finished.Contains(e.State) && now >= e.UpdatedAt.Add(retentionPeriod), ct)).Where(e => !Waits(e)).ToList();
        // Each with its runs, questions, conversations and metrics.
        foreach (var execution in expiredExecutions)
            evicted += await _eraser.EraseAsync(execution, ct);

        // Safety net for runs whose execution is still active (e.g. a long-lived standalone agent
        // conversation) but whose own run history has grown past the cap. Not under a contract: it
        // promises so many days, however many runs they hold.
        // Only finished runs, of executions that are finished too: a run that works or waits stays, however many there are.
        var all = await _runRepository.FindAllAsync(ct);
        if (contractDays is null && all.Count > _options.MaxRunsToKeep)
        {
            var unfinished = (await _executionRepository.FindWhereAsync(e => !Finished.Contains(e.State) || Waits(e), ct)).Select(e => e.ExecutionId).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var oldest = all
                .Where(c => c.Status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled && !unfinished.Contains(c.Execution.ExecutionId))
                .OrderBy(c => c.CompletedAt ?? c.CreatedAt)
                .Take(all.Count - _options.MaxRunsToKeep);
            foreach (var context in oldest)
            {
                await _runRepository.DeleteAsync(context.RunId, ct);
                evicted++;
            }
        }

        return evicted;
    }

    private bool Waits(ExecutionContext execution) => _eraser.Parts.Any(p => p.Waits(execution.ExecutionId, execution.RunIds));
}
