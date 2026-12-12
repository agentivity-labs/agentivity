using Agentivity.Infrastructure.Storage.Files;
using Agentivity.Domain.Run;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Agentic.Agent;
using Agentivity.Infrastructure.Agentic.Agent.Guardrails;
using Agentivity.Infrastructure.Agentic.Agent.Policies;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Core.Llm;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Fabric;
using Agentivity.Infrastructure.Repository;
using Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Llm;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Infrastructure.Workflows.Interactions;
using Agentivity.Infrastructure.Workflows.Resources;
using Agentivity.Observability.Abstractions;
using Agentivity.Observability.Contracts;
using Agentivity.Observability.Contracts.Correlation;
using Agentivity.Observability.Contracts.Events;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Agents;

/// <summary>
/// Multi-step AI agent node with native LLM tool calling.
/// Keeps agent tools strictly separated from other tool families such as content tools.
/// </summary>
public sealed partial class AiNode : BaseAINode, IWorkflowNodeReconfigurable
{
    private readonly AgentHost _agentEngineProxy;
    private readonly InteractionStore _interactionStore;
    private readonly IRunEventBus? _eventBus;
    private readonly IRepository<RunContext, RunRecord>? _runs;

    public AiNode(ILlmClientFactory llmClientFactory, InteractionStore interactionStore, AgentHost agentEngineProxy, ILogger<AiNode> logger, IRunEventBus? eventBus = null, IRepository<RunContext, RunRecord>? runs = null)
        : base("ai.node", llmClientFactory, logger)
    {
        _agentEngineProxy = agentEngineProxy ?? throw new ArgumentNullException(nameof(agentEngineProxy));
        _interactionStore = interactionStore ?? throw new ArgumentNullException(nameof(interactionStore));
        _eventBus = eventBus;
        _runs = runs;

        DefineMetadata("AI Agent", "Runs a multi-step LLM agent with native tool calling, and searches the Knowledge Bases connected to it.", "ai.agents", whenToUse: "To have an AI work through a task step by step in this workflow, with the model, tools, knowledge and people you plug into it. Not for a single question and answer: use LLM Prompt instead; to reuse an agent saved in your library, use Agent.");
        DefineEffects(NodeEffects.Costs | NodeEffects.Delegates);

        DefineInputPort("in", "In", "Entry point", maxConnections: 1, color: "#FF607D8B");
        DefineOutputPort("out", "Out", "Default output port");

        DefineResourceInputPort("llm_model", "LLM Model", ResourcePortCategory.LlmModel, "LLM provider and model configuration", color: "#FF9AA0D6");
        DefineResourceInputPort("knowledge", "Knowledge Bases", ResourcePortCategory.KnowledgeSource, "The Knowledge Bases the agent searches, each with the Knowledge Base step (optional)", maxConnections: -1, isRequired: false, color: "#FF9EBC99");
        DefineResourceInputPort("channel", "Human Loop Channel", ResourcePortCategory.InteractionChannel, "Human interaction channel used when the agent needs human input (optional)", isRequired: false, color: "#FFD7C07C");
        DefineResourceInputPort("session", "Agent Session", ResourcePortCategory.AIAgentSession, "Persistent conversation session store (optional)", isRequired: false, color: "#FFD9A79F");
        DefineResourceInputPort("tools", "AI Agent Tools", ResourcePortCategory.AIAgentTool, "LLM-callable AI agent tools", maxConnections: -1, isRequired: false, color: "#FFAFBCC1");
        DefineResourceInputPort("policies", "AI Agent Policies", ResourcePortCategory.AIAgentPolicy, "Composable policy layers applied to the agent runtime (optional)", maxConnections: -1, isRequired: false, color: "#FFB5A7CF");
        DefineResourceInputPort("guardrails", "AI Agent Guardrails", ResourcePortCategory.AIAgentGuardrail, "Composable runtime guardrails applied to selected agent surfaces (optional)", maxConnections: -1, isRequired: false, color: "#FFD9B09F");

        var supportedAgentModes = _agentEngineProxy.ModeRuntimes.Select(modeRuntime => (modeRuntime.ModeId, modeRuntime.DisplayName)).ToList();
        string defaultAgentMode = supportedAgentModes.FirstOrDefault().ModeId ?? throw new InvalidOperationException("The configured agent engine does not expose any runtime mode.");

        DefineChoice(
            "agent_mode",
            supportedAgentModes,
            "Agent execution mode",
            defaultAgentMode,
            ui: new ArgumentUiMetadata
            {
                Tab = "General",
                Group = "Prompting",
                Order = 5,
            },
            triggersReconfigure: true,
            required: false
        );

        DefineInput(
            "system_prompt",
            ArgumentType.Text,
            "System instructions (optional)",
            "",
            ui: new ArgumentUiMetadata
            {
                Tab = "General",
                Group = "Prompting",
                Order = 20,
            },
            required: false
        );
        DefineInput(
            "prompt",
            ArgumentType.Text,
            "User prompt (required)",
            "{{input}}",
            ui: new ArgumentUiMetadata
            {
                Tab = "General",
                Group = "Prompting",
                Order = 10,
            },
            required: true
        );
        DefineInput(
            "images",
            ArgumentType.ImageRef,
            "Files given to the model with the prompt: one or several, images (a photo, shown to a model that sees images) or documents (a PDF, a Word file, given by their text). Each is numbered and named, with its id, so the answer can say which is which.",
            ui: new ArgumentUiMetadata
            {
                Tab = "General",
                Group = "Prompting",
                Order = 15,
            },
            required: false
        );

        DefineInput(
            "temperature",
            ArgumentType.Number,
            "Creativity (0-2)",
            0.2,
            ui: new ArgumentUiMetadata
            {
                Tab = "Advanced",
                Group = "Sampling",
                Order = 10,
            },
            required: false
        );
        DefineInput(
            "max_iterations",
            ArgumentType.Number,
            "Maximum number of rounds — one call to the model, then the tools it asked for (leave empty for no limit)",
            ui: new ArgumentUiMetadata
            {
                Tab = "Advanced",
                Group = "Limits",
                Order = 30,
            },
            required: false
        );
        DefineInput(
            "response_quality_threshold",
            ArgumentType.Number,
            "Minimum response quality score before finalization (0 disables the quality pass)",
            0,
            ui: new ArgumentUiMetadata
            {
                Tab = "Advanced",
                Group = "Response",
                Order = 35,
                Min = 0,
                Max = 10,
                Step = 0.5,
            },
            required: false
        );

        // Mode-specific runtime parameters — registered via OnReconfigure for the default mode.
        // When agent_mode changes in the editor, OnReconfigure is called by the reconfigure endpoint.
        OnReconfigure(null!, new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["agent_mode"] = defaultAgentMode });

        DefineChoice(
            "tool_choice_mode",
            [("auto", "Auto"), ("required", "Required"), ("none", "None")],
            "Tool usage strategy",
            "auto",
            ui: new ArgumentUiMetadata
            {
                Tab = "Advanced",
                Group = "Tools",
                Order = 30,
            },
            required: false
        );
        DefineInput(
            "allow_parallel_tool_calls",
            ArgumentType.Boolean,
            "Allow the model to ask for several tools in the same round",
            false,
            ui: new ArgumentUiMetadata
            {
                Tab = "Advanced",
                Group = "Tools",
                Order = 40,
            },
            required: false
        );
        DefineInput(
            "response_schema",
            ArgumentType.Text,
            "JSON Schema for the final response (optional)",
            "",
            ui: new ArgumentUiMetadata
            {
                Tab = "General",
                Group = "Response",
                Order = 50,
            },
            required: false
        );
        DefineInput(
            "allows_human_questions",
            ArgumentType.Boolean,
            "Allow this agent to ask the user a question and wait for a reply. Turn off to guarantee it always delivers its final answer directly instead of pausing the run.",
            true,
            ui: new ArgumentUiMetadata
            {
                Tab = "Advanced",
                Group = "Interaction",
                Order = 45,
            },
            required: false
        );
        DefineInput(
            "session_id",
            ArgumentType.Text,
            "Session identifier (leave empty to create a new one when a session resource is connected)",
            "",
            ui: new ArgumentUiMetadata
            {
                Tab = "Session Binding",
                Group = "Identity",
                Order = 10,
            },
            required: false
        );
        DefineInput(
            "session_scope_hint",
            ArgumentType.Text,
            "Optional scope hint used by forked session resources",
            "",
            ui: new ArgumentUiMetadata
            {
                Tab = "Session Binding",
                Group = "Identity",
                Order = 20,
            },
            required: false
        );
        DefineInput(
            "restore_session",
            ArgumentType.Boolean,
            "Restore previous conversation history from the connected session resource",
            true,
            ui: new ArgumentUiMetadata
            {
                Tab = "Session Binding",
                Group = "Persistence",
                Order = 30,
            },
            required: false
        );
        DefineInput(
            "persist_session",
            ArgumentType.Boolean,
            "Persist the conversation history to the connected session resource",
            true,
            ui: new ArgumentUiMetadata
            {
                Tab = "Session Binding",
                Group = "Persistence",
                Order = 40,
            },
            required: false
        );

        DefineOutput("response", ArgumentType.Text, "Final agent response");
        DefineOutput("finish_reason", ArgumentType.Text, "Final LLM finish reason");
        DefineOutput("iterations", ArgumentType.Number, "Number of rounds the agent took");
        DefineOutput("tool_calls", ArgumentType.Text, "Executed tool calls as JSON");
        DefineOutput("guardrail_warnings", ArgumentType.Text, "JSON array of non-blocking guardrail matches (guardrail_id, stage, message) — branch on this with an If/Switch to decide what to do (empty array when nothing matched)");
        DefineOutput("session_id", ArgumentType.Text, "Resolved session identifier when a session resource is connected");
        DefineOutput("session_scope", ArgumentType.Text, "Resolved session scope");
        DefineOutput("session_restored", ArgumentType.Boolean, "Whether an existing session history was restored");
        DefineOutput("session_message_count", ArgumentType.Number, "Number of conversation messages currently stored in the session");

        DefineIcon(NodeIcon.Embedded("aillm"));
    }

    /// <inheritdoc />
    public void OnReconfigure(WorkflowNodeDefinition currentNode, IReadOnlyDictionary<string, object?> currentValues)
    {
        // Remove all previously registered mode-specific runtime parameter inputs.
        var allRuntimeParamKeys = _agentEngineProxy.ModeRuntimes.SelectMany(r => r.RuntimeArguments.Keys).ToHashSet(StringComparer.OrdinalIgnoreCase);
        RemoveInputsWhere(key => allRuntimeParamKeys.Contains(key));

        // Resolve the selected mode and register its parameters under its own UI tab.
        string? modeId = currentValues.TryGetValue("agent_mode", out object? m) ? m?.ToString() : null;
        string defaultModeId = _agentEngineProxy.ModeRuntimes.First().ModeId;
        IAgenticModeRuntime runtime = _agentEngineProxy.ResolveRuntime(modeId ?? defaultModeId).ModeRuntime;

        foreach (string key in runtime.RuntimeArguments.Keys)
        {
            ArgumentDefinition value = runtime.RuntimeArguments[key];
            InjectInput(key, value);
        }
    }

    public override async ValueTask<NodeResult> ExecuteAsync(NodeConfig config, WorkflowRunServices services, CancellationToken ct = default)
    {
        ArgumentInputValues args = GetInputs(config);

        ExecutionCorrelationContext agentCorrelation = BuildAgentCorrelationContext(config, services);

        try
        {
            bool restoreSession = args.GetBoolean("restore_session") ?? true;
            bool persistSession = args.GetBoolean("persist_session") ?? true;

            // The turn of this step is a run of its own: once it has ended (taken up on its own, what one of its tools waited on
            // having come), what it gave is given back as it is; it is not run a second time.
            var (runContext, stepRunKey, gave) = await StepRunAsync(config, services, ct).ConfigureAwait(false);
            if (gave is not null)
            {
                config.State.Remove(stepRunKey);
                return gave;
            }

            // What its tools call (a workflow of the library) runs under its run, as what any agent's tools call.
            var agentServices = services.InRun(runContext);

            // ── Pre-run preparation ───────────────────────────────────────────
            PreparedAgentHumanLoopContext humanLoopContext = WorkflowHilProxy.PrepareHumanLoopContext(config, services);

            // ── Context-specific proxies ──────────────────────────────────────
            var sessionProxy = new WorkflowSessionProxy(config, services, args.GetText("session_id"), args.GetText("session_scope_hint"), restoreSession, persistSession);
            var toolsProxy = new WorkflowToolsProxy(config, agentServices);
            var hilProxy = new WorkflowHilProxy(humanLoopContext, await sessionProxy.LoadAsync(ct).ConfigureAwait(false), config, services, _interactionStore);
            var traceProxy = new WorkflowTraceProxy(config, services);

            var resolver = new DelegateAgentDefinitionResolver((_, _, resolveCt) => ResolveDefinitionAsync(args, config, agentServices, _agentEngineProxy, agentCorrelation, resolveCt));
            // The step's agent reports as the step of its workflow, as it always has, though its turn is a run of its own.
            var stepTelemetry = services.TelemetryEmitter is { } emitter ? new StepTelemetry(emitter, agentCorrelation) : null;
            var agentExecutable = new AgentExecutable(agentDefinition: null, _agentEngineProxy, telemetryEmitter: stepTelemetry);

            var genericArgs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["input"] = args.GetText("prompt") };

            // ── Unified pipeline (resolve + run + persist) ─────────────────────
            AgentRunResult result;
            try
            {
                result = await agentExecutable.ExecuteAgentAsync(genericArgs, runContext, toolsProxy, sessionProxy, hilProxy, traceProxy, humanLoopContext, resolver, ct).ConfigureAwait(false);

                // Its turn waits (with one of its tools): the workflow waits with the step, as for any step whose child waits.
                if (result.Status == Agentivity.Infrastructure.Execution.Executable.ExecutableStatus.WaitingFor)
                    throw new WorkflowWaitException(result.WaitingForToken ?? throw new InvalidOperationException($"The agent of step '{config.Node.Id}' waits, and does not say for what."), $"Workflow waiting: the agent of step '{config.Node.Id}' waits.");
            }
            catch (Exception stop) when (stop is WorkflowWaitException or RunPausedException)
            {
                // The turn stopped where it will be taken up again: its run is saved with where it stands.
                await ChildRunLedger.SetStateAsync(_runs, runContext.RunId, stop is RunPausedException ? RunStatus.Paused : RunStatus.WaitingForInput, ct: CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                config.State.Remove(stepRunKey);
                await ChildRunLedger.SetStateAsync(_runs, runContext.RunId, RunStatus.Failed, failure.Message, CancellationToken.None).ConfigureAwait(false);
                throw;
            }
            config.State.Remove(stepRunKey);
            await ChildRunLedger.SetStateAsync(_runs, runContext.RunId, RunStatus.Completed, ct: ct).ConfigureAwait(false);

            SessionContext sessionContext = await sessionProxy.LoadAsync(ct).ConfigureAwait(false);

            // ── Completion (node outputs) ───────────────────────────────────────
            var executedToolCallsJson = System.Text.Json.JsonSerializer.Serialize(result.ExecutedToolCalls ?? [], AgentJsonSerializer.Options);
            // Guardrail matches are DATA, not a built-in action — a Warn match never does anything
            // on its own beyond appearing here; it's up to the workflow to branch on this (an
            // If/Switch downstream) and decide what "warned" should actually mean: log it, retry
            // with a different prompt, route to human review, or just continue. See EPIC-0462 P1-8.
            var guardrailWarningsJson = System.Text.Json.JsonSerializer.Serialize(result.GuardrailWarnings, AgentJsonSerializer.Options);

            var outputs = NodeResult
                .Create()
                .AddText("response", result.Response)
                .AddText("finish_reason", result.FinishReason)
                .AddNumber("iterations", result.ExecutedIterations)
                .AddText("tool_calls", executedToolCallsJson)
                .AddText("guardrail_warnings", guardrailWarningsJson)
                .AddText("session_id", sessionContext.SessionId)
                .AddText("session_scope", sessionContext.Scope)
                .AddBoolean("session_restored", sessionContext.Restored)
                .AddNumber("session_message_count", result.PersistedMessageCount);

            // What it gave is kept with its run: its workflow reads it there when it is taken up after the step on its own.
            await KeepWhatItGaveAsync(runContext.RunId, outputs, ct).ConfigureAwait(false);
            return outputs;
        }
        catch (Exception ex)
        {
            services.PublishStatus($"AI Node execution failed: {ex.Message}");
            throw;
        }
    }

    /// <summary>
    /// The turn of this step is a run of its own, under the run of its workflow, as is any run an execution makes: where the turn
    /// stands when it stops goes with it (see <see cref="RunConversation"/>), and the workflow taking the step up again finds it
    /// under the same id, kept in the workflow's state, even after a restart. One per call of the step: an iteration of a loop
    /// never takes up another's.
    /// </summary>
    private async ValueTask<(RunContext Run, string Key, NodeResult? Gave)> StepRunAsync(NodeConfig config, WorkflowRunServices services, CancellationToken ct)
    {
        var key = services.CallNumber is { } call ? $"__agent_step_run_{config.Node.Id}_{call}" : $"__agent_step_run_{config.Node.Id}";
        var runId = config.State.TryGetValue(key, out var kept) && kept is string id && !string.IsNullOrWhiteSpace(id) ? id : Guid.NewGuid().ToString("D");
        config.State[key] = runId;

        if (_runs is not null && await _runs.FindAsync(runId, ct).ConfigureAwait(false) is { Status: RunStatus.Completed } ended && WorkflowStepRun.Of(ended)?.Gave() is { } outputs)
        {
            var gave = NodeResult.Create();
            foreach (var (name, value) in outputs)
                gave[name] = value;
            return (ended, key, gave);
        }

        // Under the live run of its workflow, in its execution: a run is never made out of the ids of the telemetry, which are
        // only for the logs. A step run outside of a workflow engine has a run of its own.
        var workflowRun = services.Run ?? RunContext.StartNew(RunKind.Workflow, config.Definition.Id);
        var run = workflowRun.CreateChild(RunKind.Agent, config.Node.Id, stepId: config.Node.Id, runId: runId);
        // Its run holds its step: it can be taken up on its own, the step built again as its workflow builds it.
        run.SetPayload(WorkflowStepRun.PayloadType, new WorkflowStepRun(config.Definition.Id, config.Node.Id, services.CallNumber).ToRecord());
        await ChildRunLedger.RegisterAsync(_runs, run, ct).ConfigureAwait(false);
        await ChildRunLedger.SetStateAsync(_runs, run.RunId, RunStatus.Running, ct: ct).ConfigureAwait(false);
        return (run, key, null);
    }

    private async ValueTask KeepWhatItGaveAsync(string runId, NodeResult outputs, CancellationToken ct)
    {
        if (_runs is null || await _runs.FindAsync(runId, ct).ConfigureAwait(false) is not { } run || WorkflowStepRun.Of(run) is not { } step)
            return;
        run.SetPayload(WorkflowStepRun.PayloadType, step.Ended(outputs).ToRecord());
        await _runs.AddAsync(run, ct).ConfigureAwait(false);
    }

    /// <summary>What the step's agent says about its own life (started, completed, failed) is about the step of the workflow.</summary>
    private sealed class StepTelemetry(IAgentTelemetryEmitter inner, ExecutionCorrelationContext step) : IAgentTelemetryEmitter
    {
        public ValueTask EmitAsync<TEvent>(ExecutionCorrelationContext correlation, TEvent payload, CancellationToken cancellationToken = default)
            where TEvent : class, IAgentTelemetryEvent => inner.EmitAsync(step, payload, cancellationToken);
    }

    private static ExecutionCorrelationContext BuildAgentCorrelationContext(NodeConfig config, WorkflowRunServices services)
    {
        if (config.State.TryGetValue(AgentRuntimeKeys.AgentRunIdStateKey, out var rawAgentRunId) && rawAgentRunId is string existingAgentRunId && !string.IsNullOrWhiteSpace(existingAgentRunId))
        {
            return BuildCorrelation(config, services, existingAgentRunId);
        }

        var agentRunId = $"agent-{Guid.NewGuid():N}";
        config.State[AgentRuntimeKeys.AgentRunIdStateKey] = agentRunId;
        return BuildCorrelation(config, services, agentRunId);

        static ExecutionCorrelationContext BuildCorrelation(NodeConfig config, WorkflowRunServices services, string agentRunId)
        {
            var parent = services.CorrelationContext;
            return new ExecutionCorrelationContext(RunId: services.RunId, EntityId: parent?.EntityId ?? config.Definition.Id, TraceId: parent?.TraceId ?? services.RunId.ToString("N"), SpanId: agentRunId, ParentSpanId: parent?.SpanId, NodeRunId: agentRunId, NodeExecutionId: config.Node.Id);
        }
    }

    /// <summary>
    /// Resolves all upstream values (mode, runtime parameters, policies, guardrails, memory, prompt,
    /// context services) needed by <see cref="AgentHost.RunAgentAsync"/> from this node's <see cref="NodeConfig"/>.
    /// Wrapped as an <see cref="IAgentDefinitionResolver"/> via <see cref="DelegateAgentDefinitionResolver"/>.
    /// </summary>
    private static async ValueTask<ResolvedAgentDefinition> ResolveDefinitionAsync(ArgumentInputValues args, NodeConfig config, WorkflowRunServices services, AgentHost agentHost, ExecutionCorrelationContext agentCorrelation, CancellationToken ct)
    {
        string systemPrompt = args.GetText("system_prompt") ?? string.Empty;
        string prompt = args.RequireText("prompt");
        string agentModeInput = args.GetText("agent_mode") ?? agentHost.ModeRuntimes.First().ModeId;
        ResolvedAgenticEngineRuntime resolvedAgenticRuntime = agentHost.ResolveRuntime(agentModeInput);
        IAgenticModeRuntime resolvedModeRuntime = resolvedAgenticRuntime.ModeRuntime;

        // Runtime knobs — resolved via shared normalization (AgentRuntimeParameterResolver)
        // so workflow and standalone paths are always characterized identically.
        AgentRuntimeParameters runtimeParameters = AgentRuntimeParameterResolver.Resolve(new AgentParameterReader(args.GetText, args.GetDouble, args.GetInt, args.GetBoolean), resolvedModeRuntime.Capabilities.AllowsToolChoiceConfiguration);

        bool persistSession = args.GetBoolean("persist_session") ?? true;

        // ── Policies + guardrails ─────────────────────────────────────────────
        ResolvedAgentPolicies resolvedPolicies = new AgentPolicyResolver().Resolve(AgentPolicyLayerFactory.BuildPolicyLayers(resolvedModeRuntime, AgentPolicyResourceResolver.ResolveConnectedPolicyLayers(config)));
        IReadOnlyList<AgentGuardrailDefinition> resolvedGuardrails = new AgentGuardrailResolver().Resolve(config);

        // Mode-specific runtime arguments resolved from node config values.
        var runtimeArguments = resolvedModeRuntime.RuntimeArguments.Values.ToDictionary(
            p => p.Name,
            p =>
            {
                p.Value = config.Resolve(p.Name) ?? p.DefaultValue;
                return p;
            }
        );

        var runtimePort = new WorkflowAgentLlmProxy(config, services);

        FilesForModel attached = await ImageAttachmentResolver.ResolveAsync(config.Resolve("images"), ct).ConfigureAwait(false);
        List<ImageAttachment> images = [.. attached.Images];
        prompt = ModelFiles.WithFiles(prompt, attached);

        // ── Context services (workflow-specific delegates) ────────────────────
        var contextServices = new AgentRunServices
        {
            RunId = services.RunId,
            CorrelationContext = agentCorrelation,
            TelemetryEmitter = services.TelemetryEmitter,
            Checkpoint = innerCt => services.CheckpointAsync(innerCt),
            SetState = (key, val) => config.State[key] = val,
            GetState = key => config.State.TryGetValue(key, out var v) ? (true, v) : (false, null),
            UpdateTrace = updater => services.UpdateTrace(updater),
            PublishStatus = msg => services.PublishStatus(msg),
            LogDebug = msg => services.LogDebug(msg),
        };

        return new ResolvedAgentDefinition(resolvedModeRuntime, runtimeArguments, runtimeParameters, resolvedPolicies, resolvedGuardrails, prompt, systemPrompt, persistSession, runtimePort, contextServices, images.Count > 0 ? images : null, args.GetText("response_schema") ?? string.Empty);
    }
}
