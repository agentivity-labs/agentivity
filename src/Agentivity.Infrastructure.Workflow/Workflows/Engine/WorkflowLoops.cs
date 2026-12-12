namespace Agentivity.Infrastructure.Workflows;

/// <summary>
/// The loops of a workflow: a link that goes back to a step already passed (an If whose "change it" exit leads back to the step
/// that writes, say). A step does not wait for such a link before it first runs, and following it runs again the step it leads
/// to and everything after it — a new round (see <see cref="WorkflowGraphOrchestrator"/>).
/// </summary>
internal static class WorkflowLoops
{
    /// <summary>How many times a step that loops back can be reached in one run: past it, the run fails rather than turn forever.</summary>
    internal const int MaxRounds = 25;

    /// <summary>
    /// The links that close a loop: walking the workflow from where it starts, those that lead to a step still being walked
    /// from. Resource links are never part of the flow.
    /// </summary>
    public static HashSet<WorkflowConnection> BackLinksOf(WorkflowEntity definition)
    {
        var flow = definition.Connections.Where(IsFlow).ToList();
        var back = new HashSet<WorkflowConnection>();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var walking = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Walk(string nodeId)
        {
            walking.Add(nodeId);
            foreach (var link in flow.Where(c => string.Equals(c.From, nodeId, StringComparison.OrdinalIgnoreCase)))
            {
                if (walking.Contains(link.To))
                    back.Add(link);
                else if (!done.Contains(link.To))
                    Walk(link.To);
            }
            walking.Remove(nodeId);
            done.Add(nodeId);
        }

        // From the entry first, then from the steps nothing leads to, then from anything left: the same workflow always gives the same loops.
        var starts = new List<string>();
        if (!string.IsNullOrWhiteSpace(definition.EntryNode))
            starts.Add(definition.EntryNode);
        starts.AddRange(definition.Nodes.Select(n => n.Id).Where(id => !flow.Any(c => string.Equals(c.To, id, StringComparison.OrdinalIgnoreCase))));
        starts.AddRange(definition.Nodes.Select(n => n.Id));
        foreach (var start in starts.Where(s => definition.FindNode(s) is not null))
        {
            if (!done.Contains(start))
                Walk(start);
        }

        return back;
    }

    /// <summary>The steps a round started at <paramref name="head"/> runs again: it, and every step after it, links back left aside.</summary>
    public static HashSet<string> RoundFrom(WorkflowEntity definition, string head, IReadOnlySet<WorkflowConnection> backLinks)
    {
        var round = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { head };
        var next = new Queue<string>([head]);
        while (next.Count > 0)
        {
            var nodeId = next.Dequeue();
            foreach (var link in definition.Connections.Where(c => IsFlow(c) && !backLinks.Contains(c) && string.Equals(c.From, nodeId, StringComparison.OrdinalIgnoreCase)))
            {
                if (round.Add(link.To))
                    next.Enqueue(link.To);
            }
        }
        return round;
    }

    public static bool IsFlow(WorkflowConnection connection) =>
        !string.Equals(connection.FromPort, "resource", StringComparison.OrdinalIgnoreCase) && !string.Equals(connection.ToPort, "resource", StringComparison.OrdinalIgnoreCase);
}
