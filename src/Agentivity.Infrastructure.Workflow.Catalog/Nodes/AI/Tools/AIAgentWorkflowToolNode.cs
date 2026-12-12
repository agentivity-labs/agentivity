using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Agentivity.Domain.Executable;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Arguments;
using Agentivity.Infrastructure.Core.Llm;
using Agentivity.Infrastructure.Execution.Executable;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Infrastructure.Workflows.Interactions;
using Agentivity.Infrastructure.Workflows.Resources;
using Agentivity.Observability.Contracts.Events;
using Microsoft.Extensions.DependencyInjection;

namespace Agentivity.Infrastructure.Workflow.Catalog.Nodes.AI.Tools;

/// <summary>
/// Gives an agent one tool that runs a workflow of the library: the tool's arguments are what the workflow reads from its start
/// (or one <c>input</c> text when it reads nothing), less the values the node sets itself; its result is the workflow's answer
/// and named outputs, as the Workflow step gives them.
/// <para>
/// The workflow runs under the run of the agent's turn, in its execution: when it waits (a card shown to the person, a question),
/// the agent's turn waits with it (<see cref="WorkflowWaitException"/>, as a step that calls it), the question is the execution's, shown where the person
/// talks to it, and their answer takes the whole chain up again: the workflow, then the call of the tool, which gets the
/// workflow's result, then the agent, which goes on. The same at any depth.
/// </para>
/// </summary>
public sealed partial class AIAgentWorkflowToolNode : ResourceNode, IAgentTool
{
    public const string NodeType = LibraryCallSteps.WorkflowTool;

    /// <summary>The values the node gives the workflow itself, by their names: not asked of the agent.</summary>
    public const string InputsInput = "inputs";

    private static readonly JsonSerializerOptions SerializerOptions = new(JsonSerializerDefaults.Web);

    private readonly IServiceProvider _services;

    // Resolved lazily, as the steps that call the library do: the resolver needs the workflow engine, which needs the nodes.
    private IExecutableResolver Resolver => _services.GetRequiredService<IExecutableResolver>();

    public AIAgentWorkflowToolNode(IServiceProvider services)
        : base(NodeType)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
        ResourceNodeRegistry.Register(Name, ResourcePortCategory.AIAgentTool);

        DefineMetadata(
            "AI Agent Workflow Tool",
            "Gives the agent one tool that runs a workflow of your library and gives back what it produced.",
            "ai.tools",
            whenToUse: "When an agent must do something always the same way, for sure: for example show the person a proposal on a card and record it only once they approve. The agent calls the workflow as a tool; when the workflow waits for the person, the agent waits with it and goes on with the answer."
        );
        DefineEffects(NodeEffects.Costs | NodeEffects.Delegates);

        ClearInputPorts();
        ClearOutputPorts();
        DefineResourceOutputPort("resource", "AI Agent Workflow Tool", ResourcePortCategory.AIAgentTool, maxConnections: -1);

        DefineInput(LibraryCallSteps.EntityInput, ArgumentType.Text, "The workflow of your library the tool runs", ui: new ArgumentUiMetadata { Group = "Workflow", Order = 0 }, required: true);
        DefineInput("tool_name", ArgumentType.Text, "The name of the tool as the agent sees it (letters, digits, _). Empty: made from the name of the workflow.", ui: new ArgumentUiMetadata { Group = "Tool", Order = 10 }, required: false);
        DefineInput(
            "tool_description",
            ArgumentType.Text,
            "When the agent should call it, in a sentence or two. Empty: made from the workflow, its role and what it gives back.",
            ui: new ArgumentUiMetadata { Group = "Tool", Order = 11, Multiline = true, Rows = 3 },
            required: false
        );
        DefineInput(
            InputsInput,
            ArgumentType.Structured,
            "Values the tool gives the workflow itself, by the names of its inputs (a text, or an expression): the agent is not asked for them.",
            ui: new ArgumentUiMetadata { Group = "Inputs", Order = 20 },
            required: false
        );

        DefineIcon(NodeIcon.Embedded("workflow"));
    }

    public async ValueTask<IReadOnlyList<JsonObject>> ListToolsAsync(ResourceBinding binding, CancellationToken cancellationToken = default)
    {
        var (workflow, _) = await WorkflowOfAsync(binding, cancellationToken).ConfigureAwait(false);
        var arguments = ArgumentsOf(workflow, Fixed(binding));
        return [LlmToolDefinitionJson.Create(ToolNameOf(binding, workflow), DescriptionOf(binding, workflow, arguments), SchemaOf(arguments).ToJsonString())];
    }

    public async ValueTask<JsonObject> CallToolAsync(ResourceBinding binding, string toolName, JsonElement arguments, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(toolName);
        var (workflow, executable) = await WorkflowOfAsync(binding, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(toolName, ToolNameOf(binding, workflow), StringComparison.OrdinalIgnoreCase))
            return McpToolResultJson.CreateTextResult($"Tool '{toolName}' is not exposed by this node.", true);

        // What runs under the run the tool is used in, in its execution, as what a step calls runs under the run of its workflow.
        var run = binding.Run ?? throw new InvalidOperationException($"The workflow tool '{toolName}' is used outside of a run: it cannot run its workflow.");

        var fixedValues = Fixed(binding);
        var expected = ArgumentsOf(workflow, fixedValues);
        var given = new Dictionary<string, object?>(fixedValues, StringComparer.OrdinalIgnoreCase);
        if (arguments.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in arguments.EnumerateObject())
            {
                if (expected.Any(a => string.Equals(a.Name, property.Name, StringComparison.OrdinalIgnoreCase)))
                    given[property.Name] = NamedOutputs.Normalize(property.Value.Clone());
            }
        }

        var missing = expected.Where(a => a.Required && (!given.TryGetValue(a.Name, out var value) || value is null or string { Length: 0 })).Select(a => a.Name).ToList();
        if (missing.Count > 0)
            return McpToolResultJson.CreateTextResult($"'{toolName}' needs {string.Join(", ", missing)}: call it again with them.", true);

        // As a step that calls something (NestedCall): the run of the workflow it called and that waited is kept in the state of the
        // run, and taken up again when the call is made again.
        var key = $"__child_run_{binding.SourceNodeId}";
        var waiting = binding.State is { } state && state.TryGetValue(key, out var kept) ? kept?.ToString() : null;
        binding.State?.Remove(key);
        var child = run.CreateChild(RunKind.Workflow, workflow.Id, stepId: binding.SourceNodeId, runId: waiting, isResume: waiting is not null);
        var result = await executable.ExecuteAsync(given, child, cancellationToken).ConfigureAwait(false);

        switch (result.Status)
        {
            case ExecutableStatus.WaitingFor:
                if (string.IsNullOrWhiteSpace(result.WaitingForToken))
                    throw new InvalidOperationException($"The workflow '{workflow.Name}' waits, and does not say for what: the agent cannot wait with it.");
                if (binding.State is not null)
                    binding.State[key] = child.RunId;
                throw new WorkflowWaitException(result.WaitingForToken, $"The workflow '{workflow.Name}', run by the tool '{toolName}', waits.");

            case ExecutableStatus.Failed:
                // What went wrong is told to the agent, which tells the person or does otherwise: nothing was done for sure.
                return McpToolResultJson.CreateFailedResult($"The workflow '{workflow.Name}' failed: {result.Content}", "workflow_failed");

            default:
                return McpToolResultJson.CreateTextResult(ResultText(result), false);
        }
    }

    /// <summary>The workflow the node names, resolved: refused clearly when there is none, or when it is not a workflow.</summary>
    private async ValueTask<(WorkflowEntity Workflow, IExecutable Executable)> WorkflowOfAsync(ResourceBinding binding, CancellationToken cancellationToken)
    {
        var id = binding.GetString(LibraryCallSteps.EntityInput)?.Trim();
        if (string.IsNullOrEmpty(id))
            throw new InvalidOperationException($"No workflow is chosen for the workflow tool '{binding.SourceNodeId}'.");

        var executable = await Resolver.ResolveAsync(id, cancellationToken).ConfigureAwait(false);
        return executable.Definition is WorkflowEntity workflow
            ? (workflow, executable)
            : throw new InvalidOperationException($"'{executable.Definition.Name}' is a {executable.Definition.Kind.ToString().ToLowerInvariant()}, and the workflow tool '{binding.SourceNodeId}' runs a workflow.");
    }

    /// <summary>The values the node gives itself, by name.</summary>
    private static Dictionary<string, object?> Fixed(ResourceBinding binding)
    {
        var values = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (binding.GetStructured(InputsInput) is { ValueKind: JsonValueKind.Object } given)
        {
            foreach (var property in given.EnumerateObject())
            {
                var value = NamedOutputs.Normalize(property.Value.Clone());
                if (value is not null and not string { Length: 0 })
                    values[property.Name] = value;
            }
        }

        return values;
    }

    /// <summary>What the agent gives: what the workflow reads from its start, less what the node gives itself; one optional text when it reads nothing.</summary>
    public static IReadOnlyList<WorkflowStartInput> ArgumentsOf(WorkflowEntity workflow, IReadOnlyDictionary<string, object?> fixedValues)
    {
        var reads = WorkflowStartInputs.Of(workflow);
        if (reads.Count == 0)
            return [new WorkflowStartInput("input", "string", false, "A text the workflow receives at its start.")];
        return [.. reads.Where(i => !fixedValues.ContainsKey(i.Name))];
    }

    private static JsonObject SchemaOf(IReadOnlyList<WorkflowStartInput> arguments)
    {
        var properties = new JsonObject();
        foreach (var argument in arguments)
        {
            var property = new JsonObject { ["type"] = argument.Format == WorkflowStartInput.Files ? "array" : argument.Type, ["description"] = argument.Description };
            if (argument.Format == WorkflowStartInput.Files)
                property["items"] = new JsonObject { ["type"] = "string" };
            properties[argument.Name] = property;
        }

        return new JsonObject
        {
            ["type"] = "object",
            ["properties"] = properties,
            ["required"] = new JsonArray([.. arguments.Where(a => a.Required).Select(a => (JsonNode)JsonValue.Create(a.Name)!)]),
            ["additionalProperties"] = false,
        };
    }

    /// <summary>The name the agent calls it by: the node's, or one made from the workflow's name.</summary>
    public static string ToolNameOf(ResourceBinding binding, WorkflowEntity workflow)
    {
        var name = binding.GetString("tool_name")?.Trim();
        var made = NotAName().Replace((string.IsNullOrEmpty(name) ? workflow.Name : name).ToLowerInvariant(), "_").Trim('_');
        return made.Length == 0 ? "run_workflow" : made.Length > 64 ? made[..64].TrimEnd('_') : made;
    }

    private static string DescriptionOf(ResourceBinding binding, WorkflowEntity workflow, IReadOnlyList<WorkflowStartInput> arguments)
    {
        var about = new StringBuilder(binding.GetString("tool_description")?.Trim() is { Length: > 0 } given ? given : $"Runs the workflow \"{workflow.Name}\"{(string.IsNullOrWhiteSpace(workflow.Role) ? "." : $": {workflow.Role.Trim()}")}");
        var named = workflow.DeclaredOutputs.Select(o => o.Name).Where(n => !string.Equals(n, NamedOutputs.Answer, StringComparison.OrdinalIgnoreCase)).ToList();
        about.Append(named.Count > 0 ? $" It gives back its answer (output) and {string.Join(", ", named)}." : " It gives back what it produced (output).");
        about.Append(" When it asks the person something (a card to approve, a question), the call waits for their answer: its result comes once they have answered, and tells what they decided.");
        return about.ToString();
    }

    /// <summary>What the agent reads: the workflow's answer and its named outputs, as one JSON object.</summary>
    private static string ResultText(ExecutorResult result)
    {
        var produced = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(result.Content))
            produced[NamedOutputs.Answer] = result.Content;
        foreach (var (key, value) in result.Outputs)
            produced[key] = NamedOutputs.Normalize(value);
        return produced.Count == 0 ? "The workflow ran and gave nothing back." : JsonSerializer.Serialize(produced, SerializerOptions);
    }

    [GeneratedRegex("[^a-z0-9_]+")]
    private static partial Regex NotAName();
}
