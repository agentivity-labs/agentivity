using Agentivity.Domain.Executable;
using Agentivity.Domain.Team;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Agentic;
using Agentivity.Infrastructure.Repository.Entities;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Nodes;

namespace Agentivity.Host.Agentic;

/// <summary>One element of an organisation: a team with its members, a workflow with what it calls, an agent.</summary>
public sealed record TeamTreeNode(
    string Kind,
    string Id,
    string Name,
    string? PositionId = null,
    string? Role = null,
    string? Group = null,
    NodeIconDef? Icon = null,
    bool IsManager = false,
    IReadOnlyDictionary<string, string>? GroupColors = null,
    IReadOnlyList<TeamTreeNode>? Children = null
);

/// <summary>
/// A team as a whole, at every level: its sub-teams, their members, its workflows and what they call (teams, workflows, agents), in one answer. A team that holds
/// itself, which saving refuses, stops at the second time it is met.
/// </summary>
public sealed class TeamTree(IAgenticRepository agentic, IEntityRepository<WorkflowEntity> workflows)
{
    public async ValueTask<TeamTreeNode?> BuildAsync(string teamId, CancellationToken cancellationToken)
    {
        var team = await agentic.GetTeamAsync(teamId, cancellationToken).ConfigureAwait(false);
        return team.IsSuccess && team.Value is { } found ? await OfTeamAsync(found, null, new HashSet<string>(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false) : null;
    }

    /// <summary>
    /// The whole organisation: each team, workflow and agent that nothing else holds (no team has it as a member, no workflow calls
    /// it), with all it holds. What is held stands only under what holds it.
    /// </summary>
    public async ValueTask<IReadOnlyList<TeamTreeNode>> OrganizationAsync(CancellationToken cancellationToken)
    {
        var trees = new List<TeamTreeNode>();
        foreach (var team in await agentic.ListTeamsAsync(null, cancellationToken).ConfigureAwait(false))
            trees.Add(await OfTeamAsync(team, null, new HashSet<string>(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false));
        foreach (var workflow in await workflows.ListAsync(null, cancellationToken).ConfigureAwait(false))
            trees.Add(new TeamTreeNode("workflow", workflow.Id, workflow.Name, Children: await CallsOfAsync(workflow, new HashSet<string>(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false)));

        var held = new HashSet<string>(StringComparer.Ordinal);
        void Below(TeamTreeNode node)
        {
            foreach (var child in node.Children ?? [])
            {
                held.Add(child.Id);
                Below(child);
            }
        }

        foreach (var tree in trees)
            Below(tree);

        var roots = trees.Where(t => !held.Contains(t.Id)).ToList();
        foreach (var agent in await agentic.ListAgentsAsync(null, cancellationToken).ConfigureAwait(false))
        {
            if (!held.Contains(agent.Id))
                roots.Add(new TeamTreeNode("agent", agent.Id, agent.Name));
        }

        return roots;
    }

    private async ValueTask<TeamTreeNode> OfTeamAsync(TeamEntity team, TeamMemberTopologyPosition? position, HashSet<string> above, CancellationToken cancellationToken)
    {
        var path = new HashSet<string>(above, StringComparer.Ordinal) { team.Id };
        var manager = string.Equals(team.OrchestratorId, "manager-led", StringComparison.OrdinalIgnoreCase) ? team.Members.FirstOrDefault() : null;
        var children = new List<TeamTreeNode>(team.Members.Count);
        foreach (var member in team.Members)
        {
            var node = await OfMemberAsync(member, path, cancellationToken).ConfigureAwait(false);
            children.Add(member == manager ? node with { IsManager = true } : node);
        }

        return new TeamTreeNode("team", team.Id, position?.DisplayName ?? team.Name, position?.TopologyPositionId, position?.Role ?? team.Role, position?.Group, position?.Icon, GroupColors: team.GroupColors, Children: children);
    }

    private async ValueTask<TeamTreeNode> OfMemberAsync(TeamMemberTopologyPosition member, HashSet<string> above, CancellationToken cancellationToken)
    {
        var name = member.DisplayName ?? member.MemberEntityId;
        if (member.MemberType == TeamMemberType.Team && !above.Contains(member.MemberEntityId))
        {
            var team = await agentic.GetTeamAsync(member.MemberEntityId, cancellationToken).ConfigureAwait(false);
            if (team.IsSuccess && team.Value is { } found)
                return await OfTeamAsync(found, member, above, cancellationToken).ConfigureAwait(false);
        }

        if (member.MemberType == TeamMemberType.Workflow && !above.Contains(member.MemberEntityId))
        {
            var workflow = await workflows.GetAsync(member.MemberEntityId, cancellationToken).ConfigureAwait(false);
            if (workflow.IsSuccess && workflow.Value is { } found)
                return new TeamTreeNode("workflow", found.Id, name, member.TopologyPositionId, member.Role, member.Group, member.Icon, Children: await CallsOfAsync(found, above, cancellationToken).ConfigureAwait(false));
        }

        var kind = member.MemberType switch
        {
            TeamMemberType.Team => "team",
            TeamMemberType.Workflow => "workflow",
            _ => "agent",
        };
        return new TeamTreeNode(kind, member.MemberEntityId, name, member.TopologyPositionId, member.Role, member.Group, member.Icon);
    }

    // What a workflow calls, never its steps (a workflow is one element, however long): the teams, workflows and agents of the
    // library its steps call, each with what it holds in turn, and the agents of its own steps. A workflow without any has none.
    private async ValueTask<List<TeamTreeNode>> CallsOfAsync(WorkflowEntity workflow, HashSet<string> above, CancellationToken cancellationToken)
    {
        var path = new HashSet<string>(above, StringComparer.Ordinal) { workflow.Id };
        var calls = new List<TeamTreeNode>();
        foreach (var step in workflow.Nodes)
        {
            var name = Text(step, "displayName");
            if (step.NodeType == AgentStep)
            {
                calls.Add(new TeamTreeNode("agent", step.Id, name ?? step.Id, step.Id, Group: Text(step, "group")));
                continue;
            }

            if (LibraryCallSteps.KindOf(step.NodeType) is not { } kind || Input(step, LibraryCallSteps.EntityInput) is not { } called)
                continue;
            switch (kind)
            {
                case ExecutableKind.Team when !path.Contains(called):
                    var team = await agentic.GetTeamAsync(called, cancellationToken).ConfigureAwait(false);
                    if (team.IsSuccess && team.Value is { } t)
                    {
                        calls.Add(await OfTeamAsync(t, null, path, cancellationToken).ConfigureAwait(false) with { Name = name ?? t.Name, PositionId = step.Id });
                        continue;
                    }
                    break;
                case ExecutableKind.Workflow when !path.Contains(called):
                    var inner = await workflows.GetAsync(called, cancellationToken).ConfigureAwait(false);
                    if (inner.IsSuccess && inner.Value is { } w)
                    {
                        calls.Add(new TeamTreeNode("workflow", w.Id, name ?? w.Name, step.Id, Children: await CallsOfAsync(w, path, cancellationToken).ConfigureAwait(false)));
                        continue;
                    }
                    break;
                case ExecutableKind.Agent:
                    var agent = await agentic.GetAgentAsync(called, cancellationToken).ConfigureAwait(false);
                    calls.Add(new TeamTreeNode("agent", called, name ?? (agent.IsSuccess ? agent.Value?.Name : null) ?? called, step.Id));
                    continue;
            }

            // Met again on its own path (a workflow that calls itself), or not found: named, never opened again.
            calls.Add(new TeamTreeNode(kind switch { ExecutableKind.Team => "team", ExecutableKind.Workflow => "workflow", _ => "agent" }, called, name ?? await NameOfAsync(kind, called, cancellationToken).ConfigureAwait(false) ?? called, step.Id));
        }

        return calls;
    }

    private async ValueTask<string?> NameOfAsync(ExecutableKind kind, string id, CancellationToken cancellationToken)
    {
        if (kind == ExecutableKind.Team)
            return (await agentic.GetTeamAsync(id, cancellationToken).ConfigureAwait(false)) is { IsSuccess: true, Value: { } team } ? team.Name : null;
        if (kind == ExecutableKind.Workflow)
            return (await workflows.GetAsync(id, cancellationToken).ConfigureAwait(false)) is { IsSuccess: true, Value: { } workflow } ? workflow.Name : null;
        return null;
    }

    // The AI Agent step: an agent made in the workflow itself.
    private const string AgentStep = "ai.node";

    // The value of an input of a step, as written.
    private static string? Input(WorkflowNodeDefinition step, string input) =>
        step.Parameters.ValueKind == System.Text.Json.JsonValueKind.Object && step.Parameters.TryGetProperty(input, out var value) && value.ValueKind == System.Text.Json.JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    private static string? Text(WorkflowNodeDefinition node, string key) => node.Metadata.TryGetValue(key, out var value) && value?.ToString() is { Length: > 0 } text ? text : null;
}
