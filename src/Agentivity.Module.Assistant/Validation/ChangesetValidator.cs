using System.Text.RegularExpressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Domain.Team;
using Agentivity.Infrastructure.Agentic;
using Agentivity.Infrastructure.Agentic.Library;
using Agentivity.Infrastructure.Capabilities;
using Agentivity.Infrastructure.Core.Json;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Resources;
using Agentivity.Infrastructure.Workflows.Validation;
using Agentivity.Module.Assistant.Changesets;
using Agentivity.Module.Assistant.Operations;

namespace Agentivity.Module.Assistant.Validation;

public static class IssueSeverity
{
    public const string Error = "error";
    public const string Warning = "warning";

    /// <summary>
    /// The errors that are still to fill in rather than wrong: a required value not given yet (a connection the person adds later,
    /// the address of an e-mail). What they belong to is saved as it is and completed in the Studio, like any draft.
    /// </summary>
    public static readonly IReadOnlySet<string> ToFillIn = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "missing_required_input", MissingConnection };

    /// <summary>
    /// A connection to an account (Google, Slack, a model…) not chosen yet: the person's to choose, in the Studio or when asked, never
    /// filled by the assistant with one of theirs on its own.
    /// </summary>
    public const string MissingConnection = "missing_connection";
}

/// <summary>A thing that is wrong, or probably wrong, in a draft, with what to do about it.</summary>
public sealed record ValidationIssue(string Severity, string Code, string Message, string? EntityId = null, string? Entity = null, string? NodeId = null, string? Hint = null)
{
    /// <summary>Whether it stops a save: an error, unless it is only a value still to fill in (<see cref="IssueSeverity.ToFillIn"/>).</summary>
    public bool BlocksSave => Severity == IssueSeverity.Error && !IssueSeverity.ToFillIn.Contains(Code);
}

/// <summary>
/// Checks the drafts of a changeset against what the platform declares and against the platform's own structural rules.
/// Errors stop a save, except a value still to fill in; warnings are for the person to weigh.
/// </summary>
public sealed partial class ChangesetValidator(ICapabilityRegistry registry, IEntityLookup lookup, IEnumerable<Node> nodes, IEnumerable<Agentivity.Infrastructure.Agentic.Team.ITeamOrchestratorCatalog>? orchestrators = null)
{
    public async Task<IReadOnlyList<ValidationIssue>> ValidateAsync(Changeset changeset, CancellationToken cancellationToken = default)
    {
        var snapshot = registry.Current;
        var issues = new List<ValidationIssue>();
        var workflowValidator = new WorkflowValidator(nodes);

        foreach (var entity in changeset.Entities.Where(e => e.State != EntityStates.Deleted))
        {
            switch (entity.Kind)
            {
                case EntityKinds.Workflow:
                case EntityKinds.Agent:
                    await ValidateGraphAsync(changeset, entity, snapshot, workflowValidator, issues, cancellationToken).ConfigureAwait(false);
                    break;
                case EntityKinds.Team:
                    await ValidateTeamAsync(changeset, entity, snapshot, issues, cancellationToken).ConfigureAwait(false);
                    break;
                case EntityKinds.DataTable:
                    if ((entity.Draft["columns"] as JsonArray)?.Count is not > 0)
                        issues.Add(Error(entity, "table_without_columns", $"The table '{entity.Name}' has no column.", hint: "Give it its columns with set_columns."));
                    break;
                case EntityKinds.Schedule:
                    // What it starts may have been taken out of the work since.
                    if (entity.Draft["targetId"]?.GetValue<string>() is not { Length: > 0 } target || !await EntityExistsAsync(changeset, target, cancellationToken).ConfigureAwait(false))
                        issues.Add(Error(entity, "schedule_without_target", $"The schedule '{entity.Name}' starts something that is no longer there.", hint: "Point it at an agent, a team or a workflow with set_schedule target=…, or delete it."));
                    break;
                case EntityKinds.Webhook:
                    if (entity.Draft["targetId"]?.GetValue<string>() is not { Length: > 0 } started || !await EntityExistsAsync(changeset, started, cancellationToken).ConfigureAwait(false))
                        issues.Add(Error(entity, "webhook_without_target", $"The webhook '{entity.Name}' starts something that is no longer there.", hint: "Delete it and make it again for an agent, a team or a workflow that is there."));
                    break;
            }
        }

        return issues;
    }

    [GeneratedRegex(@"\{\{\s*([A-Za-z_][\w-]*)\.([A-Za-z_][\w.\-\[\]]*)\s*\}\}")]
    private static partial Regex StepValue();

    [GeneratedRegex(@"\{\{\s*([^\}\n\r]+?)\s*\}\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"^[A-Za-z_$][\w$-]*")]
    private static partial Regex HeadOf();

    [GeneratedRegex(@"[<>=!]=?|&&|\|\||\s(and|or|not)\s")]
    private static partial Regex Comparing();

    /// <summary>Every text in a value, however deep (the rows of conditions, the fields of a structured input).</summary>
    private static IEnumerable<string> Texts(JsonNode? value)
    {
        switch (value)
        {
            case JsonValue v when v.TryGetValue<string>(out var text):
                yield return text;
                break;
            case JsonObject o:
                foreach (var (_, child) in o)
                    foreach (var text in Texts(child))
                        yield return text;
                break;
            case JsonArray a:
                foreach (var child in a)
                    foreach (var text in Texts(child))
                        yield return text;
                break;
        }
    }

    private static JsonNode? TryParse(string text)
    {
        try
        {
            return text.TrimStart().StartsWith('{') ? JsonNode.Parse(text) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ValidationIssue Error(ChangesetEntity e, string code, string message, string? nodeId = null, string? hint = null) => new(IssueSeverity.Error, code, message, e.Id, e.Name, nodeId, hint);

    private static ValidationIssue Warning(ChangesetEntity e, string code, string message, string? nodeId = null, string? hint = null) => new(IssueSeverity.Warning, code, message, e.Id, e.Name, nodeId, hint);

    private static bool Blank(JsonNode? value) => value is null || value is JsonValue v && v.TryGetValue<string>(out var s) && string.IsNullOrWhiteSpace(s);

    /// <summary>
    /// An agent step whose way of reasoning never uses what is plugged into it as tools (its Tools, its Knowledge Bases —
    /// <see cref="AgentToolPorts"/>) while something is: it would be silently ignored.
    /// </summary>
    private void ModeIgnoresTools(ChangesetEntity entity, JsonObject graph, List<JsonObject> graphNodes, CapabilitySnapshot snapshot, List<ValidationIssue> issues)
    {
        var connections = (graph["connections"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        var typeOf = graphNodes.ToDictionary(n => n["id"]?.GetValue<string>() ?? "", n => n["nodeType"]?.GetValue<string>() ?? "", StringComparer.OrdinalIgnoreCase);
        foreach (var node in graphNodes)
        {
            var id = node["id"]?.GetValue<string>() ?? "";
            var declared = (snapshot.Get(CapabilityKinds.Node, typeOf.GetValueOrDefault(id) ?? "")?.Details["inputs"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(i => i["name"]?.GetValue<string>() == "agent_mode");
            if (declared is null)
                continue;

            var mode = (node["inputs"] as JsonObject)?["agent_mode"]?.ToString() is { Length: > 0 } chosen ? chosen : declared["defaultValue"]?.ToString();
            if (mode is null || snapshot.Get(CapabilityKinds.AgentMode, mode)?.Details["usesConnectedTools"]?.GetValue<bool>() != false)
                continue;

            var giving = connections
                .Where(c => string.Equals(c["to"]?.GetValue<string>(), id, StringComparison.OrdinalIgnoreCase))
                .Select(c => (Port: c["toPort"]?.GetValue<string>() ?? "", From: c["from"]?.GetValue<string>() ?? ""))
                .Where(c => AgentToolPorts.All.Any(p => string.Equals(p.Port, c.Port, StringComparison.OrdinalIgnoreCase)) && GivesTools(c.Port, typeOf.GetValueOrDefault(c.From)))
                .Select(c => c.From)
                .ToList();
            if (giving.Count == 0)
                continue;

            var usingTools = snapshot.List(CapabilityKinds.AgentMode).Where(m => m.Details["usesConnectedTools"]?.GetValue<bool>() == true).Select(m => m.Id).ToList();
            issues.Add(Error(entity, "mode_ignores_tools", $"'{id}' reasons in the mode '{mode}', which never uses its tools: {string.Join(", ", giving)} would be ignored.", id, $"Set its agent_mode to one that uses them ({string.Join(", ", usingTools)}), with set_input."));
        }
    }

    /// <summary>
    /// Two tools of one kind plugged into one agent with the same prefix of tool names (the one given, or the kind's own default):
    /// they give the agent two tools of the same name, and the agent stops at its first step. A kind whose prefix comes from what
    /// it works on when none is given (a Data Table tool, from its table) is left out unless it is given.
    /// </summary>
    private static void SameToolNames(ChangesetEntity entity, JsonObject graph, List<JsonObject> graphNodes, CapabilitySnapshot snapshot, List<ValidationIssue> issues)
    {
        var byId = graphNodes.ToDictionary(n => n["id"]?.GetValue<string>() ?? "", StringComparer.OrdinalIgnoreCase);
        var connections = (graph["connections"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        foreach (var agent in connections.Where(c => AgentToolPorts.All.Any(p => string.Equals(p.Port, c["toPort"]?.GetValue<string>(), StringComparison.OrdinalIgnoreCase))).GroupBy(c => c["to"]?.GetValue<string>() ?? "", StringComparer.OrdinalIgnoreCase))
        {
            var named = agent
                .Select(c => c["from"]?.GetValue<string>() ?? "")
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(from => byId.GetValueOrDefault(from) is { } node ? (Id: from, Type: node["nodeType"]?.GetValue<string>() ?? "", Prefix: Prefix(node, snapshot)) : default)
                .Where(t => t.Prefix is { Length: > 0 });
            foreach (var same in named.GroupBy(t => (t.Type, Prefix: t.Prefix!.ToLowerInvariant())).Where(g => g.Count() > 1))
            {
                var nodes = same.Select(t => t.Id).ToList();
                issues.Add(Error(entity, "same_tool_names", $"'{agent.Key}' has {nodes.Count} tools of the kind '{same.Key.Type}' with the same prefix '{same.First().Prefix}' ({string.Join(", ", nodes)}): they give it tools of the same name, and it stops at its first step.", nodes[0], "Give each one its own tool_name_prefix, with set_input (for example from what it works on)."));
            }
        }

        static string? Prefix(JsonObject node, CapabilitySnapshot snapshot)
        {
            var declared = (snapshot.Get(CapabilityKinds.Node, node["nodeType"]?.GetValue<string>() ?? "")?.Details["inputs"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(i => i["name"]?.GetValue<string>() == "tool_name_prefix");
            if (declared is null)
                return null;
            return (node["inputs"] as JsonObject)?["tool_name_prefix"]?.ToString().Trim() is { Length: > 0 } given ? given : declared["defaultValue"]?.ToString().Trim();
        }
    }

    // On the Tools port, everything is a tool; elsewhere (Knowledge), only what gives tools (a Knowledge Base).
    private bool GivesTools(string port, string? nodeType) =>
        // A channel is there for people first: an agent that cannot use tools still asks through it.
        !string.Equals(port, "channel", StringComparison.OrdinalIgnoreCase) && (AgentToolPorts.All.Any(p => string.Equals(p.Port, port, StringComparison.OrdinalIgnoreCase) && p.ResourceType == ResourcePortCategory.AIAgentTool)
        || nodes.FirstOrDefault(n => string.Equals(n.Name, nodeType, StringComparison.OrdinalIgnoreCase)) is IAgentTool);

    private async Task ValidateGraphAsync(Changeset changeset, ChangesetEntity entity, CapabilitySnapshot snapshot, WorkflowValidator workflowValidator, List<ValidationIssue> issues, CancellationToken ct)
    {
        var graph = entity.Kind == EntityKinds.Agent ? entity.Draft["graph"] as JsonObject : entity.Draft;
        if (graph is null)
        {
            issues.Add(Error(entity, "invalid_entity", $"The agent '{entity.Name}' has no graph."));
            return;
        }

        // An agent made here says what it is for: the editor shows it as its Role, and a team chooses its members by it.
        if (entity.Kind == EntityKinds.Agent && entity.State == EntityStates.Created && Blank(entity.Draft["role"]))
            issues.Add(Error(entity, "missing_role", $"The agent '{entity.Name}' has no role.", hint: "Write it with set_role: one or two sentences on what it handles and what it does not."));

        var graphNodes = (graph["nodes"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ModeIgnoresTools(entity, graph, graphNodes, snapshot, issues);
        SameToolNames(entity, graph, graphNodes, snapshot, issues);

        foreach (var node in graphNodes)
        {
            var id = node["id"]?.GetValue<string>() ?? "";
            var type = node["nodeType"]?.GetValue<string>() ?? "";
            if (!ids.Add(id))
                issues.Add(Error(entity, "duplicate_node_id", $"Two nodes share the id '{id}'.", id));

            var capability = snapshot.Get(CapabilityKinds.Node, type);
            if (capability is null)
            {
                issues.Add(Error(entity, "unknown_node_type", $"The node '{id}' is of type '{type}', which this platform does not have.", id, "Replace it with a node that exists."));
                continue;
            }

            var declared = (capability.Details["inputs"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
            var inputs = node["inputs"] as JsonObject ?? [];
            foreach (var input in declared)
            {
                var name = input["name"]!.GetValue<string>();
                if (input["required"]?.GetValue<bool>() != true)
                    continue;
                var present = inputs.TryGetPropertyValue(name, out var value) && !Blank(value);
                if (present || input["defaultValue"] is not null)
                    continue;
                if (input["credentialsTemplateId"]?.GetValue<string>() is { Length: > 0 })
                    issues.Add(Error(entity, IssueSeverity.MissingConnection, $"'{id}' ({capability.Name}) has no connection yet ('{name}'): the person chooses it.", id, "Connect one of the person's connections only if they asked for it; otherwise it is left for them to choose."));
                else
                    issues.Add(Error(entity, "missing_required_input", $"'{name}' is required on '{id}' ({capability.Name}) and has no value.", id, input["description"]?.GetValue<string>()));
            }

            var reconfigurable = declared.Any(d => d["triggersReconfigure"]?.GetValue<bool>() == true);
            foreach (var (name, _) in inputs)
            {
                if (!reconfigurable && !declared.Any(d => string.Equals(d["name"]?.GetValue<string>(), name, StringComparison.OrdinalIgnoreCase)))
                    issues.Add(Warning(entity, "unknown_input", $"'{id}' sets '{name}', which {capability.Name} does not declare.", id));
            }
        }

        var entry = graph["entryNode"]?.GetValue<string>();
        if (graphNodes.Count > 0 && (string.IsNullOrWhiteSpace(entry) || !ids.Contains(entry)))
            issues.Add(Error(entity, "missing_entry", $"'{entity.Name}' has no entry point.", hint: "Set the node that starts the work with set_entry."));

        foreach (var connection in (graph["connections"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            var from = connection["from"]?.GetValue<string>() ?? "";
            var to = connection["to"]?.GetValue<string>() ?? "";
            if (!ids.Contains(from) || !ids.Contains(to))
                issues.Add(Error(entity, "dangling_connection", $"A connection goes from '{from}' to '{to}', and one of them is not in the graph."));
        }

        // What one step takes from another: a value read from a step that does not give it arrives empty when the work runs,
        // and nothing says so then. Here it is said, with what that step does give.
        var gives = graphNodes.ToDictionary(
            n => n["id"]?.GetValue<string>() ?? "",
            n => snapshot.Get(CapabilityKinds.Node, n["nodeType"]?.GetValue<string>() ?? "")?.Details is { } d && d["dynamicOutputs"] is null
                ? (d["outputs"] as JsonArray ?? []).OfType<JsonObject>().Select(o => o["name"]?.GetValue<string>() ?? "").Where(o => o.Length > 0).ToList()
                : null,
            StringComparer.OrdinalIgnoreCase
        );
        void CheckTaken(string what, string? nodeId, string written)
        {
            foreach (Match match in StepValue().Matches(written))
            {
                var from = match.Groups[1].Value;
                var field = match.Groups[2].Value.Split('.')[0].Split('[')[0];
                if (!gives.TryGetValue(from, out var outputs) || outputs is not { Count: > 0 } || outputs.Contains(field, StringComparer.OrdinalIgnoreCase))
                    continue;
                issues.Add(
                    Error(
                        entity,
                        "unknown_step_output",
                        $"{what} takes {from}.{field}, and '{from}' gives only: {string.Join(", ", outputs)}.",
                        nodeId,
                        $"Read one of what '{from}' gives, or take the value from another step."
                    )
                );
            }
        }

        foreach (var node in graphNodes)
        {
            var reader = node["id"]?.GetValue<string>() ?? "";
            foreach (var (input, value) in node["inputs"] as JsonObject ?? [])
            {
                if (value is JsonValue text && text.TryGetValue<string>(out var written))
                    CheckTaken($"'{input}' on '{reader}'", reader, written);
                foreach (var leaf in Texts(value))
                    CheckExpressions($"'{input}' on '{reader}'", reader, leaf);
                if (string.Equals(input, "conditions", StringComparison.OrdinalIgnoreCase))
                    CheckOperators(reader, value);
            }
        }

        // {{ }} reads a value and computes nothing: "{{ read_inbox.count > 0 }}" read the count and dropped "> 0", and the If
        // took false at every run. What names a step, or compares, and is not a path, is an error.
        void CheckExpressions(string what, string nodeId, string written)
        {
            foreach (Match match in Placeholder().Matches(written))
            {
                var expression = match.Groups[1].Value.Trim();
                if (!Agentivity.Infrastructure.Arguments.ArgumentValueResolver.IsInvalidExpression(expression))
                    continue;
                var head = HeadOf().Match(expression).Value;
                if (!ids.Contains(head) && !Comparing().IsMatch(expression))
                    continue;
                issues.Add(Error(entity, "invalid_expression", $"{what} has '{match.Value}', which is not a value to read: {{{{ }}}} reads a value by its path and computes nothing.", nodeId, "Read the value alone ({{ step.field }}), and test it in a row of the If step's conditions: field, operator (greater_than, equals, is_empty…), value."));
            }
        }

        void CheckOperators(string nodeId, JsonNode? conditions)
        {
            var group = conditions is JsonValue v && v.TryGetValue<string>(out var text) ? TryParse(text) : conditions;
            foreach (var row in (group?["rows"] as JsonArray)?.OfType<JsonObject>() ?? [])
            {
                if (row["operator"]?.ToString() is { Length: > 0 } op && !Agentivity.Infrastructure.Workflows.Conditions.ConditionGroup.OperatorNames.Contains(op.Trim().ToLowerInvariant()))
                    issues.Add(Error(entity, "unknown_operator", $"A condition on '{nodeId}' has the operator '{op}', which conditions do not have: it would be read as equals.", nodeId, $"Use one of: {string.Join(", ", Agentivity.Infrastructure.Workflows.Conditions.ConditionGroup.OperatorNames)}."));
            }
        }

        // What the workflow gives to whoever calls it is read from its steps the same way, and can be as wrong.
        foreach (var declared in (graph["outputs"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (declared["value"] is JsonValue value && value.TryGetValue<string>(out var written))
                CheckTaken($"the output '{declared["name"]?.GetValue<string>()}'", null, written);
        }

        // References to other entities and to data tables.
        var kind = entity.Kind;
        foreach (var node in TemplateReferences.NodesOf(kind, entity.Draft))
        {
            foreach (var reference in TemplateReferences.In(node))
            {
                if (TemplateReferences.IsComputed(reference.Value))
                    continue;
                if (reference.AssetKind is not null)
                    continue; // data tables and Knowledge Bases are not part of a changeset yet
                if (!await EntityExistsAsync(changeset, reference.Value, ct).ConfigureAwait(false))
                    issues.Add(Error(entity, "reference_not_found", $"'{node["id"]?.GetValue<string>()}' points to '{reference.Value}', which does not exist.", node["id"]?.GetValue<string>(), "Create the entity first, or choose an existing one."));
            }
        }

        // The platform's own structural rules (orphans, loops, required resources, branches without a join…).
        try
        {
            var typed = JsonSerializer.Deserialize<WorkflowEntity>(graph.ToJsonString(), JsonDefaults.Default);
            if (typed is not null)
            {
                foreach (var issue in workflowValidator.Validate(typed).Issues.Where(i => i.Severity != ValidationSeverity.Info))
                {
                    var message = $"{issue.Title}{(string.IsNullOrWhiteSpace(issue.Description) ? "" : ": " + issue.Description)}";
                    issues.Add(new ValidationIssue(issue.Severity == ValidationSeverity.Error ? IssueSeverity.Error : IssueSeverity.Warning, issue.Code.ToLowerInvariant(), message, entity.Id, entity.Name, issue.NodeId, issue.Suggestion));
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            issues.Add(Error(entity, "invalid_entity", $"'{entity.Name}' cannot be read as a {kind}: {ex.Message}"));
        }
    }

    private async Task ValidateTeamAsync(Changeset changeset, ChangesetEntity entity, CapabilitySnapshot snapshot, List<ValidationIssue> issues, CancellationToken ct)
    {
        var orchestrator = entity.Draft["orchestratorId"]?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(orchestrator))
            issues.Add(Error(entity, "missing_orchestrator", $"'{entity.Name}' has no orchestration pattern.", hint: "Choose how the members work together with set_orchestrator."));
        else if (snapshot.Get(CapabilityKinds.Orchestrator, orchestrator) is null)
            issues.Add(Error(entity, "unknown_orchestrator", $"'{entity.Name}' uses '{orchestrator}', which this platform does not offer."));

        var members = (entity.Draft["members"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [];
        if (members.Count == 0)
            issues.Add(Error(entity, "no_members", $"'{entity.Name}' has no members."));

        var positions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var member in members)
        {
            var position = member["topologyPositionId"]?.GetValue<string>() ?? "";
            if (!positions.Add(position))
                issues.Add(Error(entity, "duplicate_member", $"Two members share the position '{position}'."));
            var memberId = member["memberEntityId"]?.GetValue<string>() ?? "";
            if (!await EntityExistsAsync(changeset, memberId, ct).ConfigureAwait(false))
                issues.Add(Error(entity, "member_not_found", $"The member '{position}' points to '{memberId}', which does not exist.", hint: "Add an existing agent, team or workflow."));
        }

        foreach (var connection in (entity.Draft["connections"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            var from = connection["fromTopologyPositionId"]?.GetValue<string>() ?? "";
            var to = connection["toTopologyPositionId"]?.GetValue<string>() ?? "";
            if (!positions.Contains(from) || !positions.Contains(to))
                issues.Add(Error(entity, "dangling_connection", $"A connection goes from '{from}' to '{to}', and one of them is not a member."));
        }

        try
        {
            var team = JsonSerializer.Deserialize<TeamEntity>(entity.Draft.ToJsonString(), JsonDefaults.Default);

            // The rules of the pattern are the pattern's own: it is asked, never restated here, so a pattern added to the
            // platform is checked like the others. What it says about building such a team goes with each refusal.
            if (team is not null && !string.IsNullOrWhiteSpace(team.OrchestratorId))
            {
                var guide = snapshot.Get(CapabilityKinds.Orchestrator, team.OrchestratorId)?.Details["howToBuild"]?.GetValue<string>();
                foreach (var catalog in orchestrators ?? [])
                {
                    var verdict = await catalog.ValidateAsync(team, ct).ConfigureAwait(false);
                    foreach (var error in verdict.Errors)
                        issues.Add(Error(entity, "orchestrator_rule", $"'{entity.Name}': {error}", hint: guide));
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            issues.Add(Error(entity, "invalid_entity", $"'{entity.Name}' cannot be read as a team: {ex.Message}"));
        }
    }

    private async Task<bool> EntityExistsAsync(Changeset changeset, string idOrName, CancellationToken ct)
    {
        if (changeset.Entities.Any(e => e.State != EntityStates.Deleted && (string.Equals(e.Id, idOrName, StringComparison.OrdinalIgnoreCase) || string.Equals(e.Name, idOrName, StringComparison.OrdinalIgnoreCase))))
            return true;
        if (changeset.Entities.Any(e => e.State == EntityStates.Deleted && string.Equals(e.Id, idOrName, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (await lookup.GetAsync(idOrName, ct).ConfigureAwait(false) is not null)
            return true;
        return (await lookup.FindByNameAsync(idOrName, ct).ConfigureAwait(false)).Count > 0;
    }
}
