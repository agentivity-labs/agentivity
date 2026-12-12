using System.Text.Json;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Workflows.ControlFlow;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Infrastructure.Workflows.Validation;

/// <summary>
/// Validates workflow definitions and detects common issues and anti-patterns.
/// </summary>
public sealed class WorkflowValidator
{
    private readonly IReadOnlyDictionary<string, Node> _availableNodes;

    /// <summary>
    /// Creates a new workflow validator with access to available node types.
    /// </summary>
    /// <param name="availableNodes">Dictionary of available nodes by node type</param>
    public WorkflowValidator(IEnumerable<Node> availableNodes)
    {
        _availableNodes = (availableNodes ?? throw new ArgumentNullException(nameof(availableNodes))).ToDictionary(n => n.Name, StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Validates a workflow and returns detected issues.
    /// </summary>
    public WorkflowValidationResult Validate(WorkflowEntity workflow)
    {
        var issues = new List<WorkflowValidationIssue>();

        // Run all validation checks
        issues.AddRange(ValidateMultipleBranchesWithoutJoin(workflow));
        issues.AddRange(ValidateOrphanedNodes(workflow));
        issues.AddRange(ValidateResourceConnections(workflow));
        issues.AddRange(ValidatePotentialDeadlocks(workflow));
        issues.AddRange(ValidateConditionalBranches(workflow));
        issues.AddRange(ValidateCircularDependencies(workflow));
        issues.AddRange(ValidateFirstOfValues(workflow));
        issues.AddRange(ValidateChoicesFedByAgents(workflow));
        issues.AddRange(ValidateListEntries(workflow));

        return new WorkflowValidationResult { Issues = issues };
    }

    /// <summary>
    /// Detects nodes that receive multiple inputs from conditional branches without a Join node.
    /// </summary>
    private List<WorkflowValidationIssue> ValidateMultipleBranchesWithoutJoin(WorkflowEntity workflow)
    {
        var issues = new List<WorkflowValidationIssue>();

        foreach (var node in workflow.Nodes)
        {
            // Get all incoming connections to this node
            var incomingConnections = workflow.Connections.Where(c => c.To == node.Id).ToList();

            if (incomingConnections.Count <= 1)
                continue;

            // Get source nodes
            var sourceNodes = incomingConnections.Select(c => workflow.Nodes.FirstOrDefault(n => n.Id == c.From)).Where(n => n != null).ToList();

            // Skip if this node is already a FirstOf node
            if (node.NodeType == "core.firstof")
                continue;

            // Check if the incoming branches come from DIFFERENT paths of a conditional node
            // This is the key: we need to detect if branches diverged from if/switch and reconverge
            var branchSources = new HashSet<string>();
            foreach (var conn in incomingConnections)
            {
                var conditionalAncestor = FindConditionalAncestor(workflow, conn.From, conn.FromPort);
                if (conditionalAncestor.HasValue)
                {
                    // Track the unique conditional node + port combination
                    branchSources.Add($"{conditionalAncestor.Value.NodeId}:{conditionalAncestor.Value.Port}");
                }
            }

            // Only warn if multiple DIFFERENT branches from the SAME conditional node converge
            if (branchSources.Count <= 1)
                continue;

            var nodeName = GetNodeDisplayName(node);
            var sourceNames = sourceNodes.Select(n => GetNodeDisplayName(n!)).ToList();

            issues.Add(
                new WorkflowValidationIssue
                {
                    Code = "MULTIPLE_BRANCHES_WITHOUT_JOIN",
                    Severity = ValidationSeverity.Warning,
                    NodeId = node.Id,
                    RelatedNodeIds = sourceNodes.Select(n => n!.Id).ToList(),
                    Title = "Multiple conditional branches converge without a FirstOf node",
                    Description =
                        $"Node '{nodeName}' receives inputs from {incomingConnections.Count} different branches ({string.Join(", ", sourceNames)}). "
                        + "When branches from conditional nodes (if, switch) converge on a single node, the workflow engine might wait for ALL inputs before executing, "
                        + "which can cause unexpected blocking behavior.",
                    Impact = "⚠️ The workflow may not execute as expected:\n" + "- If only one branch executes, the node will wait indefinitely for the other branches\n" + "- This can cause the workflow to appear 'stuck' or hang\n" + "- Data from only one branch will be used, others will be lost",
                    Suggestion =
                        "💡 Use a core.firstof node to properly merge the branches:\n\n"
                        + "1. Add a 'core.firstof' node between the branches and this node\n"
                        + "2. Connect all branch outputs to different inputs of the FirstOf node (input1, input2, etc.)\n"
                        + "3. Configure the FirstOf mode:\n"
                        + "   - 'passThrough': uses the first branch that executes (default)\n"
                        + "   - 'preferFirst': prefers input1, then input2, etc.\n"
                        + "   - 'preferNonNull': uses the first non-empty value\n"
                        + "4. Set 'wait_for_all' to false (default)\n"
                        + "5. Connect the FirstOf output to this node",
                    Example = "Pattern:\n" + "  storage_read ──┐\n" + "                 ├─→ [FIRST OF] → suggest_links\n" + "  save_structure ─┘\n\n" + "FirstOf configuration:\n" + "{\n" + "  \"mode\": \"preferNonNull\",\n" + "  \"wait_for_all\": false\n" + "}",
                    DocumentationUrl = "/docs/nodes/core/firstof",
                }
            );
        }

        return issues;
    }

    /// <summary>
    /// Detects nodes that are not connected to the workflow graph.
    /// </summary>
    private List<WorkflowValidationIssue> ValidateOrphanedNodes(WorkflowEntity workflow)
    {
        var issues = new List<WorkflowValidationIssue>();
        var steps = workflow.Nodes.Count(node => !IsResourceNode(node.NodeType));

        foreach (var node in workflow.Nodes)
        {
            // Skip resource nodes (they don't need incoming connections)
            if (IsResourceNode(node.NodeType))
                continue;

            // The step the workflow starts from runs, even alone; so does a step that is alone in it, whether or not it is named as the start
            if (string.Equals(node.Id, workflow.EntryNode, StringComparison.OrdinalIgnoreCase) || steps == 1)
                continue;

            var hasIncoming = workflow.Connections.Any(c => c.To == node.Id);
            var hasOutgoing = workflow.Connections.Any(c => c.From == node.Id);

            if (!hasIncoming && !hasOutgoing)
            {
                issues.Add(
                    new WorkflowValidationIssue
                    {
                        Code = "ORPHANED_NODE",
                        Severity = ValidationSeverity.Warning,
                        NodeId = node.Id,
                        Title = "Node is not connected to the workflow",
                        Description = $"Node '{GetNodeDisplayName(node)}' has no incoming or outgoing connections. " + "It will never execute and serves no purpose in the workflow.",
                        Impact = "This node will be ignored during workflow execution and wastes resources.",
                        Suggestion = "Either connect this node to the workflow or delete it if it's not needed.",
                        DocumentationUrl = "/docs/workflows/building-workflows",
                    }
                );
            }
        }

        return issues;
    }

    /// <summary>
    /// Validates that nodes requiring resources have them connected.
    /// </summary>
    private List<WorkflowValidationIssue> ValidateResourceConnections(WorkflowEntity workflow)
    {
        var issues = new List<WorkflowValidationIssue>();

        foreach (var node in workflow.Nodes)
        {
            // Check if node has resource input ports
            var resourcePorts = GetRequiredResourceInputPorts(node.NodeType);

            foreach (var portName in resourcePorts)
            {
                var hasResourceConnection = workflow.Connections.Any(c => c.To == node.Id && c.ToPort == portName);

                if (!hasResourceConnection)
                {
                    issues.Add(
                        new WorkflowValidationIssue
                        {
                            Code = "MISSING_RESOURCE_CONNECTION",
                            Severity = ValidationSeverity.Error,
                            NodeId = node.Id,
                            Title = $"Required resource '{portName}' not connected",
                            Description = $"Node '{GetNodeDisplayName(node)}' requires a '{portName}' resource connection to function properly.",
                            Impact = "❌ This node will fail to execute because it's missing a required resource.",
                            Suggestion = $"Connect a resource node (e.g., llm.model, storage.file) to the '{portName}' port.",
                            DocumentationUrl = $"/docs/nodes/{node.NodeType}",
                        }
                    );
                }
            }
        }

        return issues;
    }

    /// <summary>
    /// Detects potential deadlock situations with wait_for_all in conditional branches.
    /// </summary>
    private List<WorkflowValidationIssue> ValidatePotentialDeadlocks(WorkflowEntity workflow)
    {
        var issues = new List<WorkflowValidationIssue>();

        foreach (var node in workflow.Nodes)
        {
            if (node.NodeType != "core.firstof")
                continue;

            // Check if wait_for_all is enabled (Parameters is now JsonElement)
            var waitForAll = false;
            var waitParam = node.GetParameter("wait_for_all");
            if (waitParam.HasValue && waitParam.Value.ValueKind == JsonValueKind.True)
            {
                waitForAll = true;
            }

            if (!waitForAll)
                continue;

            // Check if inputs come from conditional branches
            var incomingConnections = workflow.Connections.Where(c => c.To == node.Id).ToList();

            var sourceNodes = incomingConnections.Select(c => workflow.Nodes.FirstOrDefault(n => n.Id == c.From)).Where(n => n != null).ToList();

            // Check if any path leads back to a conditional node
            var hasConditionalInPath = sourceNodes.Any(n => HasConditionalNodeInPath(workflow, n!.Id));

            if (hasConditionalInPath)
            {
                issues.Add(
                    new WorkflowValidationIssue
                    {
                        Code = "POTENTIAL_DEADLOCK",
                        Severity = ValidationSeverity.Warning,
                        NodeId = node.Id,
                        RelatedNodeIds = sourceNodes.Select(n => n!.Id).ToList(),
                        Title = "FirstOf node with 'wait_for_all' may cause deadlock",
                        Description = $"FirstOf node '{GetNodeDisplayName(node)}' has 'wait_for_all' enabled and receives inputs from conditional branches. " + "Since only one branch will execute, the firstof will wait forever for the other branches.",
                        Impact = "⚠️ The workflow will hang indefinitely waiting for branches that will never execute.",
                        Suggestion = "Set 'wait_for_all' to false (default) for conditional branch merging.",
                        Example = "Correct configuration:\n" + "{\n" + "  \"wait_for_all\": false  // Don't wait for all branches\n" + "}",
                        DocumentationUrl = "/docs/nodes/core/firstof",
                    }
                );
            }
        }

        return issues;
    }

    /// <summary>
    /// Validates conditional branch configurations.
    /// </summary>
    private List<WorkflowValidationIssue> ValidateConditionalBranches(WorkflowEntity workflow)
    {
        var issues = new List<WorkflowValidationIssue>();

        foreach (var node in workflow.Nodes)
        {
            if (!IsConditionalNode(node.NodeType))
                continue;

            var outgoingConnections = workflow.Connections.Where(c => c.From == node.Id).ToList();

            if (outgoingConnections.Count == 0)
            {
                issues.Add(
                    new WorkflowValidationIssue
                    {
                        Code = "CONDITIONAL_WITHOUT_BRANCHES",
                        Severity = ValidationSeverity.Info,
                        NodeId = node.Id,
                        Title = "Conditional node has no branches",
                        Description = $"{node.NodeType} node '{GetNodeDisplayName(node)}' has no outgoing connections. " + "The workflow will stop here regardless of the condition.",
                        Impact = "Workflow execution will end at this node.",
                        Suggestion = "Add at least one outgoing connection to continue the workflow based on the condition.",
                        DocumentationUrl = $"/docs/nodes/{node.NodeType}",
                    }
                );
            }
        }

        return issues;
    }

    /// <summary>
    /// Detects circular dependencies in the workflow graph.
    /// </summary>
    private List<WorkflowValidationIssue> ValidateCircularDependencies(WorkflowEntity workflow)
    {
        var issues = new List<WorkflowValidationIssue>();
        var visited = new HashSet<string>();
        var recursionStack = new HashSet<string>();

        foreach (var node in workflow.Nodes)
        {
            if (!visited.Contains(node.Id))
            {
                var cycle = DetectCycle(workflow, node.Id, visited, recursionStack, new List<string>());
                // A walk that found a cycle stops there: what it was walking from is not being walked from any more.
                recursionStack.Clear();
                // A loop that goes through an If or a Switch has a way out: it is a loop, which the engine runs round by round.
                if (cycle != null && cycle.Count > 0 && !cycle.Any(id => workflow.FindNode(id) is { } step && IsConditionalNode(step.NodeType)))
                {
                    issues.Add(
                        new WorkflowValidationIssue
                        {
                            Code = "CIRCULAR_DEPENDENCY",
                            Severity = ValidationSeverity.Error,
                            NodeId = cycle[0],
                            RelatedNodeIds = cycle,
                            Title = "Circular dependency detected",
                            Description = $"A loop with no way out was detected in the workflow: {string.Join(" → ", cycle)} → {cycle[0]}. " + "Nothing in it decides to stop.",
                            Impact = "❌ The workflow would go round until the most rounds a loop may, then fail.",
                            Suggestion = "Put an If or a Switch in the loop, with one exit that leaves it, or remove the link that goes back.",
                            DocumentationUrl = "/docs/workflows/best-practices",
                        }
                    );
                }
            }
        }

        return issues;
    }

    /// <summary>
    /// A First Of passes on only what its values say (value1 … value4): with none set, a step that reads what it gives gets
    /// nothing. Found on a workflow the assistant built: the image never reached the step that fits it.
    /// </summary>
    private static List<WorkflowValidationIssue> ValidateFirstOfValues(WorkflowEntity workflow)
    {
        var issues = new List<WorkflowValidationIssue>();
        foreach (var join in workflow.Nodes.Where(n => n.NodeType == "core.firstof"))
        {
            if (Enumerable.Range(1, 4).Any(i => join.GetParameter($"value{i}") is { ValueKind: System.Text.Json.JsonValueKind.String } value && !string.IsNullOrWhiteSpace(value.GetString())))
                continue;

            var reads = new System.Text.RegularExpressions.Regex(@"\{\{\s*" + System.Text.RegularExpressions.Regex.Escape(join.Id) + @"\.value\b");
            var readers = workflow.Nodes.Where(n => n.Id != join.Id && reads.IsMatch(n.Parameters.GetRawText())).Select(n => n.Id).ToList();
            if (readers.Count == 0)
                continue;

            issues.Add(
                new WorkflowValidationIssue
                {
                    Code = "FIRSTOF_PASSES_NOTHING",
                    Severity = ValidationSeverity.Warning,
                    NodeId = join.Id,
                    RelatedNodeIds = readers,
                    Title = "First Of passes nothing on",
                    Description = $"'{join.Id}' has no value set, yet {string.Join(", ", readers.Select(r => $"'{r}'"))} read what it gives: they will get nothing.",
                    Impact = "⚠️ The steps after it run with an empty value.",
                    Suggestion = "Set value1, value2… to what the step linked to input1, input2… gives, such as {{ draw.image }}.",
                }
            );
        }

        return issues;
    }

    /// <summary>
    /// A choice of a step (a Size, a mode…) fed by a field of an agent's answer, <c>{{ agent.response.field }}</c>: the field
    /// must be one of its values, so its format says so with an enum. Without one, the agent writes what it likes ("square,
    /// 1024x1024"); with one outside the choice, the step refuses or falls back. Found on a workflow the assistant built.
    /// </summary>
    private List<WorkflowValidationIssue> ValidateChoicesFedByAgents(WorkflowEntity workflow)
    {
        var issues = new List<WorkflowValidationIssue>();
        var byId = workflow.Nodes.ToDictionary(n => n.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var node in workflow.Nodes)
        {
            if (!_availableNodes.TryGetValue(node.NodeType, out var available) || available is not BaseNode declared)
                continue;
            foreach (var input in declared.GetInputsWithMetadata().Where(i => i.Type == nameof(Agentivity.Domain.Arguments.ArgumentType.Choice) && i.Choices is { Count: > 0 }))
            {
                if (node.GetParameter(input.Name) is not { ValueKind: JsonValueKind.String } value || AgentField.Match(value.GetString() ?? "") is not { Success: true } match)
                    continue;
                var sourceId = match.Groups["source"].Value;
                var field = match.Groups["field"].Value;
                if (!byId.TryGetValue(sourceId, out var source) || FieldOf(source.GetParameter("response_schema"), field) is not { } property)
                    continue;

                var allowed = input.Choices!.Select(c => c.Value).ToList();
                var reference = $"{{{{ {sourceId}.response.{field} }}}}";
                if (!property.TryGetProperty("enum", out var enumeration) || enumeration.ValueKind != JsonValueKind.Array)
                {
                    issues.Add(ChoiceIssue("CHOICE_FED_BY_FREE_TEXT", ValidationSeverity.Warning, node, sourceId, input.Name, allowed,
                        $"'{input.Name}' of '{node.Id}' takes one of its choices, but '{field}' of '{sourceId}' is free text: the agent may write anything.",
                        $"Give '{field}' in the response_schema of '{sourceId}' an enum of these values: {string.Join(", ", allowed)}."));
                    continue;
                }

                var outside = enumeration.EnumerateArray().Where(e => e.ValueKind != JsonValueKind.String || !allowed.Contains(e.GetString()!, StringComparer.OrdinalIgnoreCase)).Select(e => e.ToString()).ToList();
                if (outside.Count > 0)
                {
                    issues.Add(ChoiceIssue("CHOICE_FED_OUTSIDE_ITS_VALUES", ValidationSeverity.Error, node, sourceId, input.Name, allowed,
                        $"'{field}' of '{sourceId}' can be {string.Join(", ", outside.Select(o => $"'{o}'"))}, which '{input.Name}' of '{node.Id}' does not take ({reference}).",
                        $"Keep in the enum of '{field}' only values '{input.Name}' takes: {string.Join(", ", allowed)}."));
                    continue;
                }

                // Values the choice takes that the agent cannot give: an enum written from memory dropped one the step takes
                // (portrait_medium, said not to exist). A value that needs other settings of the step (custom, with a width and
                // a height) can be left out: the agent does not give those.
                var given = enumeration.EnumerateArray().Select(e => e.GetString()!).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var needOthers = declared.GetInputsWithMetadata().SelectMany(i => i.Ui?.RequiredWhen is { } when && when.TryGetValue(input.Name, out var values) ? values : []).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var missing = allowed.Where(v => !given.Contains(v) && !needOthers.Contains(v)).ToList();
                if (missing.Count > 0)
                    issues.Add(ChoiceIssue("CHOICE_FED_WITH_VALUES_MISSING", ValidationSeverity.Warning, node, sourceId, input.Name, allowed,
                        $"'{input.Name}' of '{node.Id}' also takes {string.Join(", ", missing.Select(m => $"'{m}'"))}, which the enum of '{field}' of '{sourceId}' leaves out ({reference}).",
                        $"Add {string.Join(", ", missing)} to the enum of '{field}', unless the person asked to leave them out."));
            }
        }

        return issues;
    }

    /// <summary>
    /// A list input whose entries are declared (the fields of a form, the rows of a card): each entry has the properties it
    /// cannot do without, and a choice among its values. An entry the step cannot read stops it when it runs.
    /// </summary>
    private List<WorkflowValidationIssue> ValidateListEntries(WorkflowEntity workflow)
    {
        var issues = new List<WorkflowValidationIssue>();
        foreach (var node in workflow.Nodes)
        {
            if (!_availableNodes.TryGetValue(node.NodeType, out var available) || available is not BaseNode declared)
                continue;
            foreach (var input in declared.GetInputsWithMetadata())
            {
                if (ListEntries.Of(input.Ui) is not { Count: > 0 } properties || node.GetParameter(input.Name) is not { } value)
                    continue;
                // A list given by an expression is read when the step runs.
                if (value.ValueKind == JsonValueKind.String && (value.GetString() ?? "").TrimStart().StartsWith("{{", StringComparison.Ordinal))
                    continue;

                IReadOnlyList<JsonElement> entries;
                try
                {
                    entries = ListEntries.Read(value, input.Name) ?? [];
                }
                catch (InvalidOperationException error)
                {
                    issues.Add(ListIssue(node, input.Name, error.Message, $"Give '{input.Name}' a JSON list of entries, each with: {ListEntries.Describe(properties)}."));
                    continue;
                }

                foreach (var (entry, index) in entries.Select((e, i) => (e, i + 1)))
                {
                    foreach (var property in properties)
                    {
                        var has = entry.TryGetProperty(property.Key, out var given) && given.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined) && !(given.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(given.GetString()));
                        if (!has)
                        {
                            if (property.Required)
                                issues.Add(ListIssue(node, input.Name, $"Entry {index} of '{input.Name}' of '{node.Id}' has no '{property.Key}'.", $"Give it '{property.Key}': {property.Description}"));
                            continue;
                        }

                        if (property.Choices is { Count: > 0 } choices && !(given.ValueKind == JsonValueKind.String && choices.Contains(given.GetString()!, StringComparer.OrdinalIgnoreCase)))
                            issues.Add(ListIssue(node, input.Name, $"'{property.Key}' of entry {index} of '{input.Name}' of '{node.Id}' is {given}, which is not one of its values.", $"Make it one of: {string.Join(", ", choices)}."));
                    }

                    var unknown = entry.EnumerateObject().Select(p => p.Name).Where(n => !properties.Any(p => string.Equals(p.Key, n, StringComparison.OrdinalIgnoreCase))).ToList();
                    if (unknown.Count > 0)
                        issues.Add(ListIssue(node, input.Name, $"Entry {index} of '{input.Name}' of '{node.Id}' has {string.Join(", ", unknown.Select(u => $"'{u}'"))}, which an entry does not take: it is ignored.", $"An entry takes: {ListEntries.Describe(properties)}.", ValidationSeverity.Warning));
                }
            }
        }

        return issues;
    }

    private static WorkflowValidationIssue ListIssue(WorkflowNodeDefinition node, string input, string description, string suggestion, ValidationSeverity severity = ValidationSeverity.Error) =>
        new()
        {
            Code = severity == ValidationSeverity.Error ? "LIST_ENTRY_INVALID" : "LIST_ENTRY_UNKNOWN_PROPERTY",
            Severity = severity,
            NodeId = node.Id,
            Title = $"An entry of '{input}' cannot be read as it is",
            Description = description,
            Impact = severity == ValidationSeverity.Error ? "⚠️ The step stops when it runs." : "What it says is not used.",
            Suggestion = suggestion,
        };

    private static readonly System.Text.RegularExpressions.Regex AgentField = new(@"^\s*\{\{\s*(?<source>[A-Za-z0-9_\-]+)\.(?:response\.)?(?<field>[A-Za-z0-9_]+)\s*\}\}\s*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>The property of a field in a response_schema (as text or as JSON, bare or under "schema"); null when it is not there.</summary>
    private static JsonElement? FieldOf(JsonElement? schema, string field)
    {
        if (schema is not { } given)
            return null;
        try
        {
            var root = given.ValueKind == JsonValueKind.String ? JsonDocument.Parse(given.GetString() ?? "").RootElement : given;
            if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("properties", out _) && root.TryGetProperty("schema", out var inner))
                root = inner;
            return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("properties", out var properties) && properties.ValueKind == JsonValueKind.Object && properties.TryGetProperty(field, out var property) && property.ValueKind == JsonValueKind.Object
                ? property.Clone()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static WorkflowValidationIssue ChoiceIssue(string code, ValidationSeverity severity, WorkflowNodeDefinition node, string sourceId, string input, IReadOnlyList<string> allowed, string description, string suggestion) =>
        new()
        {
            Code = code,
            Severity = severity,
            NodeId = node.Id,
            RelatedNodeIds = [sourceId],
            Title = severity == ValidationSeverity.Error ? "A choice gets values it does not take" : "A choice is fed with free text",
            Description = description,
            Impact = $"⚠️ '{input}' takes only: {string.Join(", ", allowed)}.",
            Suggestion = suggestion,
        };

    // Helper methods

    private bool IsConditionalNode(string nodeType)
    {
        return nodeType == "core.if" || nodeType == "core.switch";
    }

    private bool IsLoopNode(string nodeType)
    {
        // Check if the node is a loop/foreach control flow node
        if (_availableNodes.TryGetValue(nodeType, out var node))
        {
            return node is IControlFlowNode controlFlowNode && nodeType.Contains("foreach", StringComparison.OrdinalIgnoreCase);
        }

        // Fallback pattern matching for common loop node types
        return nodeType.Contains("foreach", StringComparison.OrdinalIgnoreCase) || nodeType.Contains("loop", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Finds the nearest conditional ancestor (if/switch) in the path.
    /// Returns the conditional node ID and the port it came from (true/false/etc).
    /// </summary>
    private (string NodeId, string Port)? FindConditionalAncestor(WorkflowEntity workflow, string nodeId, string? fromPort, HashSet<string>? visited = null)
    {
        visited ??= new HashSet<string>();

        // Avoid infinite loops
        if (visited.Contains(nodeId))
            return null;

        visited.Add(nodeId);

        var node = workflow.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node == null)
            return null;

        // If this is a conditional node, return it with the port
        if (IsConditionalNode(node.NodeType) && fromPort != null)
        {
            return (node.Id, fromPort);
        }

        // Otherwise, recurse to parent nodes (but NOT through foreach.loop - that's parallel!)
        // Follow all data flow connections, excluding resource connections
        var parentConnections = workflow.Connections.Where(c => c.To == nodeId && !IsResourcePort(node.NodeType, c.ToPort)).ToList();

        foreach (var conn in parentConnections)
        {
            // Skip connections from loop nodes - that's parallel execution, not conditional branching
            var sourceNode = workflow.Nodes.FirstOrDefault(n => n.Id == conn.From);
            if (sourceNode != null && IsLoopNode(sourceNode.NodeType))
                continue;

            var result = FindConditionalAncestor(workflow, conn.From, conn.FromPort, visited);
            if (result != null)
                return result;
        }

        return null;
    }

    private bool IsResourceNode(string nodeType)
    {
        // A resource node is a node that provides resources to other nodes
        // It has at least one Resource output port and typically no data flow inputs
        if (_availableNodes.TryGetValue(nodeType, out var node) && node is INodeMetadataProvider metadataProvider)
        {
            var hasResourceOutputs = metadataProvider.GetOutputPorts().Any(p => p.Kind == PortKind.Resource);

            return hasResourceOutputs;
        }

        // Fallback for nodes not in registry - assume it's not a resource node
        return false;
    }

    /// <summary>
    /// Checks if a specific port on a node is a resource port.
    /// </summary>
    private bool IsResourcePort(string nodeType, string portName)
    {
        if (_availableNodes.TryGetValue(nodeType, out var node) && node is INodeMetadataProvider metadataProvider)
        {
            var port = metadataProvider.GetInputPorts().FirstOrDefault(p => string.Equals(p.Name, portName, StringComparison.OrdinalIgnoreCase));

            return port?.Kind == PortKind.Resource;
        }

        // Fallback for nodes not in registry - assume it's not a resource port
        return false;
    }

    private string GetNodeDisplayName(WorkflowNodeDefinition node)
    {
        if (node.Metadata.TryGetValue("displayName", out var displayName))
            return displayName?.ToString() ?? node.Id;

        return node.Id;
    }

    private List<string> GetRequiredResourceInputPorts(string nodeType)
    {
        // Get resource ports from node metadata dynamically
        // This is now fully generic and uses the node's own metadata
        if (_availableNodes.TryGetValue(nodeType, out var node) && node is INodeMetadataProvider metadataProvider)
        {
            return metadataProvider.GetInputPorts().Where(p => p.Kind == PortKind.Resource && p.IsRequired).Select(p => p.Name).ToList();
        }

        // Node not found in registry - return empty list
        // This can happen for custom nodes or when the validator is used without DI
        return new List<string>();
    }

    private bool HasConditionalNodeInPath(WorkflowEntity workflow, string nodeId)
    {
        var visited = new HashSet<string>();
        return HasConditionalNodeInPathRecursive(workflow, nodeId, visited);
    }

    private bool HasConditionalNodeInPathRecursive(WorkflowEntity workflow, string nodeId, HashSet<string> visited)
    {
        if (visited.Contains(nodeId))
            return false;

        visited.Add(nodeId);

        var node = workflow.Nodes.FirstOrDefault(n => n.Id == nodeId);
        if (node == null)
            return false;

        if (IsConditionalNode(node.NodeType))
            return true;

        // Check incoming connections
        var incomingConnections = workflow.Connections.Where(c => c.To == nodeId).ToList();

        foreach (var conn in incomingConnections)
        {
            if (HasConditionalNodeInPathRecursive(workflow, conn.From, visited))
                return true;
        }

        return false;
    }

    private List<string>? DetectCycle(WorkflowEntity workflow, string nodeId, HashSet<string> visited, HashSet<string> recursionStack, List<string> path)
    {
        visited.Add(nodeId);
        recursionStack.Add(nodeId);
        path.Add(nodeId);

        // Get outgoing connections: the flow only — a resource a step uses is not a step that comes after it
        var outgoingConnections = workflow.Connections.Where(c => c.From == nodeId && WorkflowLoops.IsFlow(c)).ToList();

        foreach (var conn in outgoingConnections)
        {
            var nextNodeId = conn.To;

            if (!visited.Contains(nextNodeId))
            {
                var cycle = DetectCycle(workflow, nextNodeId, visited, recursionStack, new List<string>(path));
                if (cycle != null)
                    return cycle;
            }
            else if (recursionStack.Contains(nextNodeId))
            {
                // Cycle detected
                var cycleStart = path.IndexOf(nextNodeId);
                if (cycleStart >= 0)
                    return path.Skip(cycleStart).ToList();
            }
        }

        recursionStack.Remove(nodeId);
        return null;
    }
}
