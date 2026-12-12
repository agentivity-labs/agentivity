using Agentivity.Domain.Common;
using Agentivity.Domain.Run;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Core.Diagnostics;
using Agentivity.Infrastructure.Graph;
using Agentivity.Infrastructure.Registry;
using Agentivity.Infrastructure.Repository;
using Agentivity.Infrastructure.Workflows.ControlFlow;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Observability.Abstractions;
using Microsoft.Extensions.Logging;
using Agentivity.Infrastructure.Execution.Runs;

namespace Agentivity.Infrastructure.Workflows;

/// <summary>
/// Graph orchestrator that drives a full workflow execution as a single <see cref="GraphExecution"/>.
/// Each workflow node becomes a <see cref="WorkflowNodeTask"/>; this orchestrator decides which
/// tasks to submit next based on the node dependency graph and the results of completed tasks.
/// </summary>
internal sealed class WorkflowGraphOrchestrator : GraphOrchestrator
{
    // ── Shared context ────────────────────────────────────────────────────────
    private readonly WorkflowGraphContext _context;

    // ── Workflow definition ───────────────────────────────────────────────────
    private readonly WorkflowEntity _definition;
    // Where nodes come from: Create(...) for a node to run a step with (new each time), GetPrototype(...) to ask about a type.
    private readonly INodeFactory _nodes;

    // ── Execution tracking ────────────────────────────────────────────────────
    private readonly Dictionary<string, int> _remainingPredecessors;
    private readonly Dictionary<string, WorkflowNodeTask> _submittedTasks = new(StringComparer.OrdinalIgnoreCase);
    // The steps started and not yet done, and the links that close a loop (see WorkflowLoops).
    private readonly HashSet<string> _inFlight = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<WorkflowConnection> _backLinks;

    // The loops running right now, innermost last: a body that leads back to one of them closes the round instead of starting it again.
    private readonly List<string> _loopsRunning = [];

    // The step of a loop body that waits (a person's answer, or something it called that waits), set by the step and read by the
    // loop that runs it: the loop keeps it as where to take the item up again.
    private string? _waitingInBody;

    // ── Run metadata ──────────────────────────────────────────────────────────
    private readonly Guid _runId;
    private readonly string _runIdStr;
    private readonly string _workflowId;
    private readonly DateTime _runStartedAtUtc;
    private readonly RunContext? _parentContext;

    // ── Infrastructure ────────────────────────────────────────────────────────
    private readonly IRepository<RunContext, RunRecord> _runRepository;
    private readonly IAgentTelemetryEmitter _telemetryEmitter;
    private readonly ISystemResourceMonitor _resourceMonitor;
    private readonly ILogger _logger;

    // ── Initial nodes (used for resume) ──────────────────────────────────────
    private readonly IReadOnlyList<string>? _initialNodeIds;

    // ── Delegates back to WorkflowEngine private methods ─────────────────────
    private readonly Func<Guid, WorkflowRunStreamNotification, bool, ValueTask> _notifyAsync;
    private readonly Func<Guid, string, string, string, Dictionary<string, object?>, CancellationToken, ValueTask> _emitNodeStartedAsync;
    private readonly Func<Guid, string, string, string, Dictionary<string, object?>, CancellationToken, ValueTask> _emitNodeCompletedAsync;

    private static readonly IReadOnlyDictionary<string, object?> EmptyDict = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

    // ── GraphOrchestrator contract ────────────────────────────────────────────

    public override GraphExecutionContext Context => _context;

    // ── Public accessors ──────────────────────────────────────────────────────

    internal Guid RunId => _runId;
    internal string WorkflowId => _workflowId;
    internal WorkflowGraphContext WorkflowContext => _context;
    internal IReadOnlyList<string> ExecutedNodes => _context.ExecutedNodes;

    /// <summary>
    /// Why the run failed, when it failed without a node task failing — a control-flow node (a loop, a switch) that could not
    /// finish, or a node that returned nothing. The graph then simply has no next step and ends "completed"; whoever reads the
    /// graph's outcome must check this too, or such a run is reported as a success.
    /// </summary>
    internal string? Failure { get; private set; }


    internal IReadOnlyDictionary<string, int> GetRemainingPredecessors() => _remainingPredecessors;

    internal List<string> GetPendingNodeIds() => _remainingPredecessors.Where(kvp => kvp.Value == 0 && !_context.VisitedNodes.Contains(kvp.Key)).Select(kvp => kvp.Key).ToList();

    // ── Constructor ───────────────────────────────────────────────────────────

    internal WorkflowGraphOrchestrator(
        Guid runId,
        WorkflowEntity definition,
        INodeFactory nodes,
        Dictionary<string, int> remainingPredecessors,
        WorkflowGraphContext context,
        IRepository<RunContext, RunRecord> runRepository,
        IAgentTelemetryEmitter telemetryEmitter,
        ILogger logger,
        string workflowId,
        DateTime runStartedAtUtc,
        RunContext? parentContext,
        Func<Guid, WorkflowRunStreamNotification, bool, ValueTask> notifyAsync,
        Func<Guid, string, string, string, Dictionary<string, object?>, CancellationToken, ValueTask> emitNodeStartedAsync,
        Func<Guid, string, string, string, Dictionary<string, object?>, CancellationToken, ValueTask> emitNodeCompletedAsync,
        IReadOnlyList<string>? initialNodeIds = null,
        ISystemResourceMonitor? resourceMonitor = null
    )
    {
        _runId = runId;
        _runIdStr = runId.ToString("D");
        _definition = definition;
        _nodes = nodes;
        _remainingPredecessors = new Dictionary<string, int>(remainingPredecessors, StringComparer.OrdinalIgnoreCase);
        _context = context;
        _runRepository = runRepository;
        _telemetryEmitter = telemetryEmitter;
        _logger = logger;
        _workflowId = workflowId;
        _runStartedAtUtc = runStartedAtUtc;
        _parentContext = parentContext;
        _notifyAsync = notifyAsync;
        _emitNodeStartedAsync = emitNodeStartedAsync;
        _emitNodeCompletedAsync = emitNodeCompletedAsync;
        _initialNodeIds = initialNodeIds;
        _resourceMonitor = resourceMonitor ?? NullSystemResourceMonitor.Instance;
        _backLinks = WorkflowLoops.BackLinksOf(definition);
    }

    // ── Sync bridging helpers over the async IRepository surface ────────────
    // FindAsync's cache-hit path is synchronous under the hood (ConcurrentDictionary
    // lookup, no I/O) — same reasoning applied elsewhere in this codebase (WorkflowEngine.cs).

    private RunContext? GetRun(string runId) => _runRepository.FindAsync(runId).AsTask().GetAwaiter().GetResult();

    private void UpsertStep(string runId, string stepId, Action<RunStepEntry> configure) => GetRun(runId)?.UpsertStep(stepId, configure);

    private void AppendError(string runId, string message) => GetRun(runId)?.AppendError(message);

    private void UpsertTransition(string runId, RunStepTransitionSnapshot transition) => GetRun(runId)?.UpsertTransition(transition);

    private RunControl? GetRunControl(string runId) => GetRun(runId)?.Control;

    private void AppendStepLog(string runId, string stepId, string message) => GetRun(runId)?.AppendStepLog(stepId, message);

    // ── GraphOrchestrator.OnStartAsync ────────────────────────────────────────

    public override async ValueTask<IReadOnlyList<GraphTask>> OnStartAsync(GraphSession session, CancellationToken ct)
    {
        var tasks = new List<GraphTask>();

        if (_initialNodeIds is { Count: > 0 })
        {
            // Resume mode: caller specifies which nodes to start with
            foreach (var nodeId in _initialNodeIds)
            {
                var task = await CreateAndEmitNodeTaskAsync(nodeId, [], ct).ConfigureAwait(false);
                if (task is not null)
                    tasks.Add(task);
            }
        }
        else
        {
            // Normal mode: start with all nodes that have no predecessors
            foreach (var kvp in _remainingPredecessors)
            {
                if (kvp.Value == 0 && !_context.VisitedNodes.Contains(kvp.Key))
                {
                    var task = await CreateAndEmitNodeTaskAsync(kvp.Key, [], ct).ConfigureAwait(false);
                    if (task is not null)
                        tasks.Add(task);
                }
            }

            // Ensure the entry node comes first if specified
            if (!string.IsNullOrWhiteSpace(_definition.EntryNode) && tasks.Count > 1)
            {
                tasks = tasks.OrderByDescending(t => string.Equals(t.Id, _definition.EntryNode, StringComparison.OrdinalIgnoreCase)).ToList();
            }
        }

        return tasks;
    }

    // ── GraphOrchestrator.OnTaskCompletedAsync ────────────────────────────────

    public override async ValueTask<IReadOnlyList<GraphTask>?> OnTaskCompletedAsync(string taskId, GraphTaskStatus status, object? output, string? error, GraphSession session, CancellationToken ct)
    {
        if (!_submittedTasks.TryGetValue(taskId, out var nodeTask))
        {
            _logger.LogWarning("OnTaskCompletedAsync: task '{TaskId}' not found in submitted tasks", taskId);
            return null;
        }

        // What the task ran: the step, whichever round of a loop it was.
        var nodeId = nodeTask.NodeId;
        _inFlight.Remove(nodeId);

        var state = _context.State;

        // ── Failed ────────────────────────────────────────────────────────────
        if (status == GraphTaskStatus.Failed)
        {
            var errMsg = error ?? $"Node '{nodeId}' failed.";
            UpsertStep(
                _runIdStr,
                nodeId,
                step =>
                {
                    step.Status = RunStatus.Failed;
                    step.Error = errMsg;
                }
            );
            AppendError(_runIdStr, errMsg);
            await _notifyAsync(_runId, WorkflowRunStreamNotifications.NodeUpdated(_runId, nodeId, WorkflowNodeRunState.Failed.ToString()), false).ConfigureAwait(false);
            await _notifyAsync(_runId, WorkflowRunStreamNotifications.RunUpdated(_runId, reason: "failed", state: WorkflowRunState.Failed.ToString()), true).ConfigureAwait(false);
            return null;
        }

        // ── Suspended — control_flow ──────────────────────────────────────────
        if (status == GraphTaskStatus.Suspended && nodeTask.ControlFlowResult is not null)
        {
            var controlResult = nodeTask.ControlFlowResult;

            // Find the node definition
            var nodeDef = _definition.FindNode(nodeId);
            if (nodeDef is null)
            {
                _logger.LogError("Control flow node '{NodeId}' not found in definition", nodeId);
                return null;
            }

            if (_nodes.GetPrototype(nodeDef.NodeType) is not IControlFlowNode)
            {
                _logger.LogError("Node '{NodeId}' is not a control flow node", nodeId);
                return null;
            }

            // Store any outputs from the control flow evaluation
            if (controlResult.Outputs is not null)
            {
                foreach (var pair in controlResult.Outputs)
                {
                    state[$"{nodeId}.{pair.Key}"] = pair.Value;
                }
            }

            OperationResult<WorkflowRunResult> cfOpResult;
            switch (controlResult.Type)
            {
                case ControlFlowType.Loop:
                    try
                    {
                        cfOpResult = await ExecuteLoopAsync(nodeId, controlResult, ct).ConfigureAwait(false);
                    }
                    catch (Agentivity.Infrastructure.Workflows.Interactions.WorkflowWaitException waiting)
                    {
                        // The run waits at the loop: taken up again, the loop goes on from the item and the step that waited.
                        _context.RecordHilSuspension(nodeId, waiting);
                        throw;
                    }

                    break;

                case ControlFlowType.LoopComplete:
                case ControlFlowType.Continue:
                case ControlFlowType.Branch:
                    var resultOutputs = new Dictionary<string, object?>(controlResult.Outputs ?? new Dictionary<string, object?>(), StringComparer.OrdinalIgnoreCase) { ["__control_flow_type"] = controlResult.Type.ToString(), ["__exit_port"] = controlResult.ExitPort ?? controlResult.CompletePort };
                    cfOpResult = OperationResult<WorkflowRunResult>.Success(new WorkflowRunResult(_definition, resultOutputs, _context.ExecutedNodes));
                    break;

                case ControlFlowType.Skip:
                    _logger.LogDebug("Skipping downstream nodes for {NodeId}", nodeId);
                    var skipOutputs = new Dictionary<string, object?>(controlResult.Outputs ?? new Dictionary<string, object?>(), StringComparer.OrdinalIgnoreCase);
                    cfOpResult = OperationResult<WorkflowRunResult>.Success(new WorkflowRunResult(_definition, skipOutputs, _context.ExecutedNodes));
                    break;

                default:
                    _logger.LogError("Unknown control flow type: {Type}", controlResult.Type);
                    return null;
            }

            if (cfOpResult.IsFailure)
            {
                var cfErr = cfOpResult.Error ?? "Control flow failed";
                UpsertStep(
                    _runIdStr,
                    nodeId,
                    step =>
                    {
                        step.Status = RunStatus.Failed;
                        step.Error = cfErr;
                    }
                );
                AppendError(_runIdStr, cfErr);
                Failure ??= cfErr;
                await _notifyAsync(_runId, WorkflowRunStreamNotifications.NodeUpdated(_runId, nodeId, WorkflowNodeRunState.Failed.ToString()), false).ConfigureAwait(false);
                await _notifyAsync(_runId, WorkflowRunStreamNotifications.RunUpdated(_runId, reason: "failed", state: WorkflowRunState.Failed.ToString()), true).ConfigureAwait(false);
                return null;
            }

            _context.ExecutedNodes.Add(nodeId);
            _context.VisitedNodes.Add(nodeId);

            var controlOutputs = cfOpResult.Value?.State ?? new Dictionary<string, object?>();

            foreach (var pair in controlOutputs)
            {
                if (!pair.Key.StartsWith("__"))
                {
                    state[$"{nodeId}.{pair.Key}"] = pair.Value;
                }
            }

            var controlOutputsTyped = new Dictionary<string, object?>(controlOutputs, StringComparer.OrdinalIgnoreCase);
            UpsertStep(
                _runIdStr,
                nodeId,
                step =>
                {
                    step.Status = RunStatus.Completed;
                    step.Outputs = controlOutputsTyped;
                }
            );
            await _notifyAsync(_runId, WorkflowRunStreamNotifications.NodeUpdated(_runId, nodeId, WorkflowNodeRunState.Completed.ToString()), false).ConfigureAwait(false);
            await _emitNodeCompletedAsync(_runId, _workflowId, nodeId, nodeDef.NodeType, state, ct).ConfigureAwait(false);

            // Enqueue successors via exit_port
            var nextTasks = await EnqueueNextNodesForControlFlowAsync(nodeId, controlOutputsTyped, ct).ConfigureAwait(false);
            return nextTasks.Count > 0 ? nextTasks : Array.Empty<GraphTask>();
        }

        // ── Completed — standard node ─────────────────────────────────────────
        var handlerResult = nodeTask.HandlerResult;
        if (handlerResult is null)
        {
            _logger.LogWarning("Node '{NodeId}' completed but returned no result", nodeId);
            var noResultErr = $"Node '{nodeId}' returned no result.";
            UpsertStep(
                _runIdStr,
                nodeId,
                step =>
                {
                    step.Status = RunStatus.Failed;
                    step.Error = noResultErr;
                }
            );
            AppendError(_runIdStr, noResultErr);
            Failure ??= noResultErr;
            await _notifyAsync(_runId, WorkflowRunStreamNotifications.RunUpdated(_runId, reason: "failed", state: WorkflowRunState.Failed.ToString()), true).ConfigureAwait(false);
            return null;
        }

        // Write outputs into shared state (not the exit the step chose)
        foreach (var pair in handlerResult)
        {
            if (!pair.Key.StartsWith("__", StringComparison.Ordinal))
                state[$"{nodeId}.{pair.Key}"] = pair.Value;
        }

        _context.ExecutedNodes.Add(nodeId);
        _context.VisitedNodes.Add(nodeId);

        var exits = handlerResult.ToDictionary(kvp => kvp.Key, kvp => (object?)kvp.Value, StringComparer.OrdinalIgnoreCase);
        var outputs = exits.Where(kvp => !kvp.Key.StartsWith("__", StringComparison.Ordinal)).ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);
        // A step that failed and went on by its Error exit is shown as failed; the workflow goes on all the same.
        var failed = StepExits.WentByError(exits);

        UpsertStep(
            _runIdStr,
            nodeId,
            step =>
            {
                step.Status = failed ? RunStatus.Failed : RunStatus.Completed;
                step.Error = failed ? outputs[StepExits.Error]?.ToString() : step.Error;
                step.Outputs = outputs;
            }
        );
        await _notifyAsync(_runId, WorkflowRunStreamNotifications.NodeUpdated(_runId, nodeId, (failed ? WorkflowNodeRunState.Failed : WorkflowNodeRunState.Completed).ToString()), false).ConfigureAwait(false);

        // Resolve node type for telemetry
        var completedNodeDef = _definition.FindNode(nodeId);
        var completedNodeType = completedNodeDef?.NodeType ?? nodeId;
        await _emitNodeCompletedAsync(_runId, _workflowId, nodeId, completedNodeType, state, ct).ConfigureAwait(false);

        // Find and submit ready successors, by the exits the step goes on by
        var successorTasks = await GetReadySuccessorsAsync(nodeId, exits, ct).ConfigureAwait(false);
        return successorTasks.Count > 0 ? successorTasks : Array.Empty<GraphTask>();
    }

    // ── Private helpers ───────────────────────────────────────────────────────

    /// <summary>
    /// Creates a <see cref="WorkflowNodeTask"/> for the given node, emits node-started telemetry,
    /// and registers the task in <see cref="_submittedTasks"/>.
    /// Returns null for resource nodes (they are skipped and marked visited).
    /// </summary>
    private async ValueTask<WorkflowNodeTask?> CreateAndEmitNodeTaskAsync(string nodeId, string[] dependsOn, CancellationToken ct)
    {
        var nodeDef = _definition.FindNode(nodeId);
        if (nodeDef is null)
        {
            _logger.LogWarning("Node '{NodeId}' not found in workflow definition", nodeId);
            return null;
        }

        if (_nodes.GetPrototype(nodeDef.NodeType) is not { } nodeKind)
        {
            _logger.LogWarning("No node registered with type '{NodeType}' for node '{NodeId}'", nodeDef.NodeType, nodeId);
            return null;
        }

        if (nodeKind is ResourceNode)
        {
            // Resource nodes are skipped — mark as visited immediately
            _context.VisitedNodes.Add(nodeId);
            return null;
        }

        // Tell the client this node is now running (STEP_STARTED) — the loop-body path already does; without it a normal node was only ever announced once it had finished.
        await _notifyAsync(_runId, WorkflowRunStreamNotifications.NodeUpdated(_runId, nodeDef.Id, WorkflowNodeRunState.Running.ToString()), false).ConfigureAwait(false);
        // Emit node-started telemetry before the task is scheduled
        await _emitNodeStartedAsync(_runId, _workflowId, nodeDef.Id, nodeDef.NodeType, _context.State, ct).ConfigureAwait(false);

        // A step that merges branches (First Of) is told which of its linked inputs did not come this round: in a loop, what a
        // branch not taken this time left in an earlier round is not to be picked.
        if (nodeKind is IPartialExecutionNode)
            _context.State[$"__not_arrived_{nodeId}"] = InputsNotArrived(nodeId);

        // The graph keeps one task per id: a step a loop runs again is a new task, its id the step's with the round.
        var round = _context.ExecutedNodes.Count(n => string.Equals(n, nodeId, StringComparison.OrdinalIgnoreCase)) + 1;
        var taskId = round == 1 ? nodeId : $"{nodeId}#{round}";

        var nodeImpl = _nodes.Create(nodeDef.NodeType); // a new node for this execution of the step — never one that served another
        var task = new WorkflowNodeTask(_definition, nodeDef, nodeImpl, _context.State, _runId, _runRepository, _telemetryEmitter, _logger, dependsOn: dependsOn, resourceMonitor: _resourceMonitor, taskId: taskId);

        _submittedTasks[taskId] = task;
        _inFlight.Add(nodeId);
        return task;
    }

    /// <summary>
    /// A link back to <paramref name="head"/>, a step already passed: a new round. The head and every step after it run again —
    /// each waits only for what comes before it in the round, what came from outside it having already come — and the links
    /// from them are shown as not yet followed. Their outputs stay until each runs again, so a step of the round can read the one
    /// before it (the changes asked, the version to revise). Null, with <see cref="Failure"/> said, when the round cannot start.
    /// </summary>
    private async ValueTask<GraphTask?> GoRoundAgainAsync(WorkflowConnection backLink, CancellationToken ct)
    {
        var head = backLink.To;
        var round = WorkflowLoops.RoundFrom(_definition, head, _backLinks);

        if (round.FirstOrDefault(_inFlight.Contains) is { } running)
            return await CannotGoRoundAsync(head, $"The workflow went back to '{head}' while '{running}', which runs again from there, was still running: the two rounds would mix. Join the branches before going back.").ConfigureAwait(false);

        var rounds = _context.ExecutedNodes.Count(n => string.Equals(n, head, StringComparison.OrdinalIgnoreCase));
        if (rounds >= WorkflowLoops.MaxRounds)
            return await CannotGoRoundAsync(head, $"The workflow went back to '{head}' {rounds} times, the most a loop may: it stops there rather than turn forever. Check the condition that ends the loop.").ConfigureAwait(false);

        foreach (var nodeId in round)
        {
            _context.VisitedNodes.Remove(nodeId);
            _remainingPredecessors[nodeId] = string.Equals(nodeId, head, StringComparison.OrdinalIgnoreCase)
                ? 0
                : _definition.Connections.Count(c => WorkflowLoops.IsFlow(c) && !_backLinks.Contains(c) && string.Equals(c.To, nodeId, StringComparison.OrdinalIgnoreCase) && round.Contains(c.From));
        }

        // Every link into or out of the round starts again not followed — but the one just followed back, which brings this round.
        foreach (var link in _definition.Connections.Where(c => WorkflowLoops.IsFlow(c) && c != backLink && (round.Contains(c.From) || round.Contains(c.To))))
            UpsertTransition(_runIdStr, new RunStepTransitionSnapshot(FromStepId: link.From, ToStepId: link.To, Content: EmptyDict, Traversed: false, Timestamp: DateTimeOffset.UtcNow, FromPort: link.FromPort, ToPort: link.ToPort));

        _logger.LogDebug("Workflow {RunId} goes round again from {NodeId} (round {Round})", _runId, head, rounds + 1);
        return await CreateAndEmitNodeTaskAsync(head, [], ct).ConfigureAwait(false);
    }

    private List<string> InputsNotArrived(string nodeId)
    {
        var followed = GetRun(_runIdStr)?.Transitions.Where(t => t.Traversed && string.Equals(t.ToStepId, nodeId, StringComparison.OrdinalIgnoreCase)).Select(t => t.ToPort ?? string.Empty).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        return [.. _definition.Connections.Where(c => WorkflowLoops.IsFlow(c) && string.Equals(c.To, nodeId, StringComparison.OrdinalIgnoreCase) && !followed.Contains(c.ToPort)).Select(c => c.ToPort).Distinct(StringComparer.OrdinalIgnoreCase)];
    }

    private async ValueTask<GraphTask?> CannotGoRoundAsync(string head, string reason)
    {
        UpsertStep(
            _runIdStr,
            head,
            step =>
            {
                step.Status = RunStatus.Failed;
                step.Error = reason;
            }
        );
        AppendError(_runIdStr, reason);
        Failure ??= reason;
        await _notifyAsync(_runId, WorkflowRunStreamNotifications.NodeUpdated(_runId, head, WorkflowNodeRunState.Failed.ToString()), false).ConfigureAwait(false);
        await _notifyAsync(_runId, WorkflowRunStreamNotifications.RunUpdated(_runId, reason: "failed", state: WorkflowRunState.Failed.ToString()), true).ConfigureAwait(false);
        return null;
    }

    /// <summary>
    /// Returns non-resource outgoing connections from <paramref name="nodeId"/>.
    /// </summary>
    private IReadOnlyList<WorkflowConnection> GetOutgoingConnections(string nodeId) =>
        _definition.Connections.Where(c => string.Equals(c.From, nodeId, StringComparison.OrdinalIgnoreCase) && !string.Equals(c.FromPort, "resource", StringComparison.OrdinalIgnoreCase) && !string.Equals(c.ToPort, "resource", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>
    /// A node is ready once every incoming connection has been traversed — except a node that merges
    /// conditional branches (<see cref="IPartialExecutionNode"/>, e.g. FirstOf): only one of its branches
    /// ever runs, so waiting for all of them would leave it, and everything after it, unreached forever.
    /// Such a node decides for itself from how many of its incoming connections were traversed.
    /// </summary>
    private bool IsReadyToEnqueue(string nodeId, int remainingPredecessors)
    {
        if (remainingPredecessors == 0)
            return true;

        var nodeDef = _definition.FindNode(nodeId);
        if (nodeDef is null || _nodes.GetPrototype(nodeDef.NodeType) is not IPartialExecutionNode partialNode)
            return false;

        var total = _definition.Connections.Count(c => string.Equals(c.To, nodeId, StringComparison.OrdinalIgnoreCase) && WorkflowLoops.IsFlow(c) && !_backLinks.Contains(c));
        return partialNode.ShouldExecuteWithTraversedConnections(Math.Max(0, total - remainingPredecessors), total);
    }

    /// <summary>
    /// Decrements predecessor counts for successors of <paramref name="completedNodeId"/>
    /// and returns tasks that are now ready (remainingPredecessors == 0 and not yet visited/submitted).
    /// </summary>
    private async ValueTask<List<GraphTask>> GetReadySuccessorsAsync(string completedNodeId, IDictionary<string, object?> exits, CancellationToken ct)
    {
        var readyTasks = new List<GraphTask>();
        var outgoing = GetOutgoingConnections(completedNodeId).Where(c => StepExits.IsFollowed(c, exits)).ToList();

        foreach (var connection in outgoing)
        {
            var next = connection.To;

            UpsertTransition(_runIdStr, new RunStepTransitionSnapshot(FromStepId: connection.From, ToStepId: connection.To, Content: EmptyDict, Traversed: true, Timestamp: DateTimeOffset.UtcNow, FromPort: connection.FromPort, ToPort: connection.ToPort));
            await _notifyAsync(_runId, WorkflowRunStreamNotifications.ConnectionUpdated(_runId, connection.From, connection.FromPort, connection.To, connection.ToPort), false).ConfigureAwait(false);

            // A link back to a step already passed: a new round from there.
            if (_backLinks.Contains(connection))
            {
                if (await GoRoundAgainAsync(connection, ct).ConfigureAwait(false) is { } again)
                    readyTasks.Add(again);
                continue;
            }

            if (_context.VisitedNodes.Contains(next) || _inFlight.Contains(next))
                continue;

            if (_remainingPredecessors.TryGetValue(next, out var count) && count > 0)
            {
                _remainingPredecessors[next] = count - 1;
            }

            if (_remainingPredecessors.TryGetValue(next, out var updated) && IsReadyToEnqueue(next, updated))
            {
                var task = await CreateAndEmitNodeTaskAsync(next, [], ct).ConfigureAwait(false);
                if (task is not null)
                    readyTasks.Add(task);
            }
        }

        return readyTasks;
    }

    /// <summary>
    /// Finds successors connected via the exit port from a control-flow result
    /// and returns tasks ready to run.
    /// </summary>
    private async ValueTask<List<GraphTask>> EnqueueNextNodesForControlFlowAsync(string nodeId, IDictionary<string, object?> outputs, CancellationToken ct)
    {
        var exitPort = "out";
        if (outputs.TryGetValue("__exit_port", out var portValue) && portValue is string port)
        {
            exitPort = port;
        }

        var connections = _definition
            .Connections.Where(c =>
                string.Equals(c.From, nodeId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(c.FromPort, exitPort, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(c.FromPort, "resource", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(c.ToPort, "resource", StringComparison.OrdinalIgnoreCase)
            )
            .ToList();

        var readyTasks = new List<GraphTask>();

        foreach (var connection in connections)
        {
            var next = connection.To;

            UpsertTransition(_runIdStr, new RunStepTransitionSnapshot(FromStepId: connection.From, ToStepId: connection.To, Content: EmptyDict, Traversed: true, Timestamp: DateTimeOffset.UtcNow, FromPort: connection.FromPort, ToPort: connection.ToPort));
            await _notifyAsync(_runId, WorkflowRunStreamNotifications.ConnectionUpdated(_runId, connection.From, connection.FromPort, connection.To, connection.ToPort), false).ConfigureAwait(false);

            // A link back to a step already passed: a new round from there.
            if (_backLinks.Contains(connection))
            {
                if (await GoRoundAgainAsync(connection, ct).ConfigureAwait(false) is { } again)
                    readyTasks.Add(again);
                continue;
            }

            if (_context.VisitedNodes.Contains(next) || _inFlight.Contains(next))
                continue;

            if (_remainingPredecessors.TryGetValue(next, out var count) && count > 0)
            {
                _remainingPredecessors[next] = count - 1;
            }

            if (!_remainingPredecessors.TryGetValue(next, out var updated) || IsReadyToEnqueue(next, updated))
            {
                var task = await CreateAndEmitNodeTaskAsync(next, [], ct).ConfigureAwait(false);
                if (task is not null)
                    readyTasks.Add(task);
            }
        }

        return readyTasks;
    }

    /// <summary>Executes a loop control-flow node inline: each item runs through the body of the loop.</summary>
    private async ValueTask<OperationResult<WorkflowRunResult>> ExecuteLoopAsync(string loopNodeId, ControlFlowResult controlResult, CancellationToken ct)
    {
        var state = _context.State;
        var items = controlResult.LoopItems ?? [];
        var statePrefix = controlResult.StateKeyPrefix ?? loopNodeId;
        var loopPort = controlResult.LoopPort;

        _logger.LogDebug("Executing loop for {NodeId} with {Count} items", loopNodeId, items.Count);

        var loopBodyNodes = _definition.Connections.Where(c => string.Equals(c.From, loopNodeId, StringComparison.OrdinalIgnoreCase) && string.Equals(c.FromPort, loopPort, StringComparison.OrdinalIgnoreCase)).Select(c => c.To).ToList();

        if (loopBodyNodes.Count == 0)
        {
            _logger.LogWarning("No nodes connected to loop port '{Port}' of {NodeId}", loopPort, loopNodeId);
        }

        // Taken up again after a wait: from the item and the step of its body that waited, the steps before it in that round done.
        var resumeKey = LoopResumeKey(loopNodeId);
        var (startAt, startBranch, startNode) = LoopResume.Read(state.TryGetValue(resumeKey, out var kept) ? kept : null);
        state.Remove(resumeKey);
        // The answer was given to the run at the loop, where it waited: it is for the step of the body that asked (a loop inside
        // this one passes it on the same way).
        if (startNode is not null && state.Remove($"__interaction_response_{loopNodeId}", out var answer))
            state[$"__interaction_response_{startNode}"] = answer;

        _loopsRunning.Add(loopNodeId);
        try
        {
            for (var i = startAt; i < items.Count; i++)
            {
                var item = items[i];
                state[$"{statePrefix}.current_item"] = item;
                state[$"{statePrefix}.current_index"] = i;
                state[$"{statePrefix}.total_count"] = items.Count;
                state[$"{statePrefix}.is_first"] = (i == 0);
                state[$"{statePrefix}.is_last"] = (i == items.Count - 1);

                _logger.LogDebug("Loop {NodeId}: iteration {Index}/{Total}", loopNodeId, i + 1, items.Count);

                var resuming = i == startAt && startNode is not null;
                for (var b = resuming ? startBranch : 0; b < loopBodyNodes.Count; b++)
                {
                    var from = resuming && b == startBranch ? startNode! : loopBodyNodes[b];
                    OperationResult<WorkflowRunResult> iterResult;
                    try
                    {
                        iterResult = await ExecuteLoopBodyNodeAsync(from, i + 1, ct).ConfigureAwait(false);
                    }
                    catch (Agentivity.Infrastructure.Workflows.Interactions.WorkflowWaitException)
                    {
                        // A question on this item pauses the whole execution: the loop keeps its place, and the answer takes this
                        // item up again at the step that waited, then the next items.
                        state[resumeKey] = LoopResume.Write(i, b, _waitingInBody ?? from);
                        _waitingInBody = loopNodeId;
                        throw;
                    }

                    if (iterResult.IsFailure)
                        return iterResult;
                }
            }
        }
        finally
        {
            _loopsRunning.Remove(loopNodeId);
        }

        state[$"{statePrefix}.count"] = items.Count;
        state[$"{statePrefix}.completed"] = true;

        var outputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase)
        {
            ["count"] = items.Count,
            ["__control_flow_type"] = ControlFlowType.LoopComplete.ToString(),
            ["__exit_port"] = controlResult.CompletePort,
        };

        return OperationResult<WorkflowRunResult>.Success(new WorkflowRunResult(_definition, outputs, _context.ExecutedNodes));
    }

    private async ValueTask<OperationResult<WorkflowRunResult>> ExecuteLoopBodyNodeAsync(string nodeId, int callNumber, CancellationToken ct)
    {
        var state = _context.State;

        var nodeDef = _definition.FindNode(nodeId);
        if (nodeDef is null)
        {
            var msg = $"Loop body node '{nodeId}' not found in workflow.";
            _logger.LogError(msg);
            return OperationResult<WorkflowRunResult>.Failure(msg);
        }

        if (_nodes.GetPrototype(nodeDef.NodeType) is not { } nodeKind)
        {
            var msg = $"No workflow node registered with name '{nodeDef.NodeType}'.";
            _logger.LogError(msg);
            return OperationResult<WorkflowRunResult>.Failure(msg);
        }

        if (nodeKind is ResourceNode)
            return OperationResult<WorkflowRunResult>.Success(new WorkflowRunResult(_definition, new Dictionary<string, object?>(), _context.ExecutedNodes));

        // An If, a Switch or a loop inside the body: it chooses where the round goes, exactly as it does in the main graph.
        if (nodeKind is IControlFlowNode)
            return await ExecuteLoopBodyControlFlowAsync(nodeDef, callNumber, ct).ConfigureAwait(false);

        var nodeImpl = _nodes.Create(nodeDef.NodeType); // a new node for this call (each iteration of the loop is a call)

        _logger.LogDebug("Executing loop body node {NodeId} ({Handler})", nodeDef.Id, nodeImpl.Name);

        UpsertStep(
            _runIdStr,
            nodeDef.Id,
            step =>
            {
                step.Name = nodeDef.Id;
                step.Status = RunStatus.Running;
                step.Inputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            }
        );
        await _notifyAsync(_runId, WorkflowRunStreamNotifications.NodeUpdated(_runId, nodeDef.Id, WorkflowNodeRunState.Running.ToString()), false).ConfigureAwait(false);
        await _emitNodeStartedAsync(_runId, _workflowId, nodeDef.Id, nodeDef.NodeType, state, ct).ConfigureAwait(false);

        var config = new NodeConfig(_definition, nodeDef, state);
        var workflowRun = GetRun(_runIdStr);
        var runExecution = workflowRun?.Execution;
        var services = new WorkflowRunServices(
            runId: _runId,
            checkpointAsync: async ct2 =>
            {
                if (GetRunControl(_runIdStr) is { } ctrl)
                    await ctrl.CheckpointAsync(ct2).ConfigureAwait(false);
            },
            publishStatus: msg => AppendStepLog(_runIdStr, nodeDef.Id, msg),
            updateTrace: updater =>
            {
                // Debug trace not supported in generic IRunRepository — no-op
            },
            logger: _logger,
            executionId: runExecution?.ExecutionId,
            streamId: runExecution?.StreamId,
            callNumber: callNumber,
            run: workflowRun
        );

        try
        {
            config.ResolveAll();
        }
        catch (Exception ex)
        {
            var msg = $"Failed to resolve inputs for loop body node '{nodeDef.Id}': {ex.Message}";
            _logger.LogError(ex, "Input resolution failed for loop body node {NodeId}", nodeDef.Id);
            return OperationResult<WorkflowRunResult>.Failure(msg);
        }

        IDictionary<string, object?>? handlerResult;
        try
        {
            handlerResult = await nodeImpl.ExecuteAsync(config, services, ct).ConfigureAwait(false);
        }
        catch (Agentivity.Infrastructure.Workflows.Interactions.WorkflowWaitException)
        {
            // It is run again when the execution is taken up: it finds then what it waited for.
            _waitingInBody = nodeDef.Id;
            UpsertStep(_runIdStr, nodeDef.Id, step => step.Status = RunStatus.WaitingForInput);
            _logger.LogInformation("Loop body node {NodeId} waits: the run waits with it", nodeDef.Id);
            throw;
        }
        catch (Exception ex)
        {
            var msg = $"Execution of loop body node '{nodeDef.Id}' failed: {ex.Message}";
            _logger.LogError(ex, "Loop body node {NodeId} execution failed", nodeDef.Id);
            // It goes on by its Error exit when that exit leads somewhere (StepExits), otherwise the loop stops.
            handlerResult = StepExits.GoOnByError(_definition, nodeDef.Id, msg);
            if (handlerResult is null)
                return OperationResult<WorkflowRunResult>.Failure(msg);
        }

        if (handlerResult is null)
        {
            var msg = $"Loop body node '{nodeDef.Id}' returned no result.";
            return OperationResult<WorkflowRunResult>.Failure(msg);
        }

        foreach (var pair in handlerResult)
        {
            if (!pair.Key.StartsWith("__", StringComparison.Ordinal))
                state[$"{nodeId}.{pair.Key}"] = pair.Value;
        }

        var loopExits = handlerResult.ToDictionary(kvp => kvp.Key, kvp => (object?)kvp.Value, StringComparer.OrdinalIgnoreCase);
        var loopOutputs = loopExits.Where(kvp => !kvp.Key.StartsWith("__", StringComparison.Ordinal)).ToDictionary(kvp => kvp.Key, kvp => kvp.Value, StringComparer.OrdinalIgnoreCase);
        var loopStepFailed = StepExits.WentByError(loopExits);
        UpsertStep(
            _runIdStr,
            nodeDef.Id,
            step =>
            {
                step.Status = loopStepFailed ? RunStatus.Failed : RunStatus.Completed;
                step.Error = loopStepFailed ? loopOutputs[StepExits.Error]?.ToString() : step.Error;
                step.Outputs = loopOutputs;
            }
        );
        await _notifyAsync(_runId, WorkflowRunStreamNotifications.NodeUpdated(_runId, nodeDef.Id, WorkflowNodeRunState.Completed.ToString()), false).ConfigureAwait(false);
        await _emitNodeCompletedAsync(_runId, _workflowId, nodeDef.Id, nodeDef.NodeType, state, ct).ConfigureAwait(false);

        // Recurse into successors: by Out, or by the exit the step chose (Error, when it failed)
        var exitPort = StepExits.ChosenExit(loopExits) ?? "out";
        var followed = await FollowInLoopBodyAsync(nodeId, exitPort, callNumber, ct).ConfigureAwait(false);
        if (followed.IsFailure)
            return followed;

        return OperationResult<WorkflowRunResult>.Success(new WorkflowRunResult(_definition, loopOutputs, _context.ExecutedNodes));
    }

    /// <summary>
    /// Runs an If, a Switch or another loop that sits inside a loop body, and goes on by the exit it chose. Without this the
    /// body stopped at the first If: a workflow built and validated with no error, and did nothing from there on.
    /// </summary>
    private async ValueTask<OperationResult<WorkflowRunResult>> ExecuteLoopBodyControlFlowAsync(WorkflowNodeDefinition nodeDef, int callNumber, CancellationToken ct)
    {
        var state = _context.State;
        var controlFlow = (IControlFlowNode)_nodes.Create(nodeDef.NodeType); // a new node for this call, as for any other step of the body

        UpsertStep(
            _runIdStr,
            nodeDef.Id,
            step =>
            {
                step.Name = nodeDef.Id;
                step.Status = RunStatus.Running;
                step.Inputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            }
        );
        await _notifyAsync(_runId, WorkflowRunStreamNotifications.NodeUpdated(_runId, nodeDef.Id, WorkflowNodeRunState.Running.ToString()), false).ConfigureAwait(false);
        await _emitNodeStartedAsync(_runId, _workflowId, nodeDef.Id, nodeDef.NodeType, state, ct).ConfigureAwait(false);

        var config = new NodeConfig(_definition, nodeDef, state);
        var workflowRun = GetRun(_runIdStr);
        var runExecution = workflowRun?.Execution;
        var services = new WorkflowRunServices(
            runId: _runId,
            checkpointAsync: async ct2 =>
            {
                if (GetRunControl(_runIdStr) is { } ctrl)
                    await ctrl.CheckpointAsync(ct2).ConfigureAwait(false);
            },
            publishStatus: msg => AppendStepLog(_runIdStr, nodeDef.Id, msg),
            updateTrace: _ => { },
            logger: _logger,
            executionId: runExecution?.ExecutionId,
            streamId: runExecution?.StreamId,
            callNumber: callNumber,
            run: workflowRun
        );

        ControlFlowResult chosen;
        try
        {
            config.ResolveAll();
            chosen = await controlFlow.EvaluateAsync(config, services, ct).ConfigureAwait(false);
        }
        catch (Agentivity.Infrastructure.Workflows.Interactions.WorkflowWaitException)
        {
            _waitingInBody = nodeDef.Id;
            UpsertStep(_runIdStr, nodeDef.Id, step => step.Status = RunStatus.WaitingForInput);
            throw;
        }
        catch (Exception ex)
        {
            var failed = $"Loop body node '{nodeDef.Id}' failed to choose where to go: {ex.Message}";
            _logger.LogError(ex, "Control flow evaluation failed for loop body node {NodeId}", nodeDef.Id);
            return Stopped(nodeDef.Id, failed);
        }

        var outputs = new Dictionary<string, object?>(chosen.Outputs ?? new Dictionary<string, object?>(), StringComparer.OrdinalIgnoreCase);
        foreach (var pair in outputs)
            state[$"{nodeDef.Id}.{pair.Key}"] = pair.Value;

        string? exitPort;
        switch (chosen.Type)
        {
            case ControlFlowType.Branch:
                exitPort = chosen.ExitPort;
                break;

            case ControlFlowType.Loop:
                if (_loopsRunning.Contains(nodeDef.Id))
                    return Stopped(nodeDef.Id, LoopBodyLimits.CannotRunInsideItself(nodeDef.Id));
                var nested = await ExecuteLoopAsync(nodeDef.Id, chosen, ct).ConfigureAwait(false);
                if (nested.IsFailure)
                    return nested;
                exitPort = chosen.CompletePort;
                break;

            case ControlFlowType.LoopComplete:
                exitPort = chosen.CompletePort;
                break;

            case ControlFlowType.Continue:
                exitPort = chosen.ExitPort ?? "out";
                break;

            case ControlFlowType.Skip:
                exitPort = null; // Nothing after it in this round.
                break;

            default:
                return Stopped(nodeDef.Id, $"Loop body node '{nodeDef.Id}' asked for something this loop does not know how to do ({chosen.Type}).");
        }

        UpsertStep(
            _runIdStr,
            nodeDef.Id,
            step =>
            {
                step.Status = RunStatus.Completed;
                step.Outputs = outputs;
            }
        );
        await _notifyAsync(_runId, WorkflowRunStreamNotifications.NodeUpdated(_runId, nodeDef.Id, WorkflowNodeRunState.Completed.ToString()), false).ConfigureAwait(false);
        await _emitNodeCompletedAsync(_runId, _workflowId, nodeDef.Id, nodeDef.NodeType, state, ct).ConfigureAwait(false);

        if (exitPort is not null)
        {
            var followed = await FollowInLoopBodyAsync(nodeDef.Id, exitPort, callNumber, ct).ConfigureAwait(false);
            if (followed.IsFailure)
                return followed;
        }

        return OperationResult<WorkflowRunResult>.Success(new WorkflowRunResult(_definition, outputs, _context.ExecutedNodes));
    }

    /// <summary>What comes after a body step by the exit it took, run in turn. A link back to a loop already running closes the round.</summary>
    private async ValueTask<OperationResult<WorkflowRunResult>> FollowInLoopBodyAsync(string nodeId, string exitPort, int callNumber, CancellationToken ct)
    {
        var successors = _definition
            .Connections.Where(c => string.Equals(c.From, nodeId, StringComparison.OrdinalIgnoreCase) && string.Equals(c.FromPort, exitPort, StringComparison.OrdinalIgnoreCase))
            .Select(c => c.To)
            .ToList();

        foreach (var successorId in successors)
        {
            if (_loopsRunning.Contains(successorId, StringComparer.OrdinalIgnoreCase))
                continue; // Back to the loop that is running: this round is done, the next item starts it again.

            var successorResult = await ExecuteLoopBodyNodeAsync(successorId, callNumber, ct).ConfigureAwait(false);
            if (successorResult.IsFailure)
                return successorResult;
        }

        return OperationResult<WorkflowRunResult>.Success(new WorkflowRunResult(_definition, new Dictionary<string, object?>(), _context.ExecutedNodes));
    }

    private static string LoopResumeKey(string loopNodeId) => $"__loop_resume.{loopNodeId}";

    /// <summary>A body step that cannot go on: the step is marked failed, and the loop stops with what happened.</summary>
    private OperationResult<WorkflowRunResult> Stopped(string nodeId, string why)
    {
        UpsertStep(
            _runIdStr,
            nodeId,
            step =>
            {
                step.Status = RunStatus.Failed;
                step.Error = why;
            }
        );
        return OperationResult<WorkflowRunResult>.Failure(why);
    }
}
