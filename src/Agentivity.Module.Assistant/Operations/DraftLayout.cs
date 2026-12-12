using System.Text.Json.Nodes;
using Agentivity.Domain.Workflow;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Workflows.Layout;
using Agentivity.Infrastructure.Workflows.Nodes;
using Agentivity.Infrastructure.Workflows.Resources;

namespace Agentivity.Module.Assistant.Operations;

/// <summary>
/// Places the nodes of a workflow the Assistant makes, as the editor's Tidy layout button would: the flow left to right, the resources
/// under the nodes that use them (<see cref="WorkflowLayoutEngine"/>).
/// <para>
/// <see cref="Arrange"/> lays a whole workflow out, and is for one made in this work. A workflow that was already saved keeps the
/// places the person gave its nodes: there, only what was just added is placed, by <see cref="Place"/> — to the right of the step it
/// follows, or under the step that uses it — so a step added to a workflow built weeks ago does not land alone at the far right of
/// a row. The person can still ask for the whole thing to be tidied, which runs <see cref="Arrange"/> on it.
/// </para>
/// </summary>
public static class DraftLayout
{
    // The sizes the Studio draws the nodes with (graph_data_builder.dart): a node, a display node, a node with many resource ports.
    private const double NodeWidth = 168;
    private const double NodeHeight = 160;
    private const double DisplayWidth = 280;
    private const double DisplayHeight = 200;
    private const int WideBottomPorts = 6;

    // Where the drawing starts, as the editor's button does.
    private const double Start = 120;

    // The same spacing as the editor's button, so a step placed beside the person's own keeps the look of the rest.
    private static readonly WorkflowLayoutSettings Gaps = new();

    /// <summary>Gives every node of <paramref name="workflow"/> (a workflow's draft) its place. False when it has no node.</summary>
    public static bool Arrange(JsonObject workflow)
    {
        if (workflow["nodes"] is not JsonArray nodes || nodes.Count == 0)
            return false;

        var items = new List<WorkflowLayoutItem>();
        foreach (var node in nodes.OfType<JsonObject>())
        {
            if (node["id"]?.GetValue<string>() is not { Length: > 0 } id)
                continue;
            var type = node["nodeType"]?.GetValue<string>();
            var kind = ResourceNodeRegistry.GetNodeClass(type);
            var (width, height) = SizeOf(node, type, kind);
            items.Add(new WorkflowLayoutItem(id, width, height, kind == "resource"));
        }

        var types = nodes.OfType<JsonObject>()
            .Where(n => n["id"]?.GetValue<string>() is { Length: > 0 })
            .GroupBy(n => n["id"]!.GetValue<string>(), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First()["nodeType"]?.GetValue<string>(), StringComparer.Ordinal);
        var links = (workflow["connections"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .Select(c => (From: c["from"]?.GetValue<string>(), To: c["to"]?.GetValue<string>(), Port: c["toPort"]?.GetValue<string>()))
            .Where(c => c.From is not null && c.To is not null)
            .Select(c => new WorkflowLayoutLink(c.From!, c.To!, SlotOf(types.GetValueOrDefault(c.To!), c.Port)))
            .ToList();
        var entry = workflow["entryNode"]?.GetValue<string>();

        var placed = WorkflowLayoutEngine.Arrange(items, links, string.IsNullOrEmpty(entry) ? null : entry);
        foreach (var node in nodes.OfType<JsonObject>())
        {
            if (node["id"]?.GetValue<string>() is { } id && placed.TryGetValue(id, out var at))
                node["position"] = new JsonObject { ["x"] = Math.Round(Start + at.X), ["y"] = Math.Round(Start + at.Y) };
        }

        return true;
    }

    /// <summary>
    /// Places only <paramref name="added"/>, leaving every other node of <paramref name="workflow"/> exactly where it is: on a
    /// workflow the person already has, their layout is theirs. A step goes one column to the right of the last step that feeds it
    /// (or one column left of the one it feeds, when it was put in front), a resource goes under the step that uses it, and a node
    /// with no neighbour placed yet goes after the rightmost one. A place already taken pushes the node down a row, so nothing
    /// lands on top of anything. False when there was nothing to place.
    /// </summary>
    public static bool Place(JsonObject workflow, IReadOnlyCollection<string> added)
    {
        if (added.Count == 0 || workflow["nodes"] is not JsonArray nodes || nodes.Count == 0)
            return false;

        var boxes = new Dictionary<string, Box>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var node in nodes.OfType<JsonObject>())
        {
            if (node["id"]?.GetValue<string>() is not { Length: > 0 } id)
                continue;
            var type = node["nodeType"]?.GetValue<string>();
            var kind = ResourceNodeRegistry.GetNodeClass(type);
            var (width, height) = SizeOf(node, type, kind);
            boxes[id] = new Box(node, width, height, kind == "resource", Coordinate(node, "x"), Coordinate(node, "y"));
            order.Add(id);
        }

        var toPlace = order.Where(added.Contains).ToList();
        if (toPlace.Count == 0)
            return false;

        // A node whose place is about to be decided counts as not being anywhere yet: one added step feeding another is placed
        // first, and the second then sits to its right rather than beside wherever the batch happened to drop it.
        foreach (var id in toPlace)
            boxes[id] = boxes[id] with { X = null, Y = null };

        var links = (workflow["connections"] as JsonArray ?? []).OfType<JsonObject>()
            .Select(c => (From: c["from"]?.GetValue<string>(), To: c["to"]?.GetValue<string>()))
            .Where(c => c.From is not null && c.To is not null && boxes.ContainsKey(c.From) && boxes.ContainsKey(c.To))
            .Select(c => (From: c.From!, To: c.To!))
            .ToList();

        // Each pass places what has a neighbour with a place; a round that places nothing takes the next one as it comes, so a
        // node whose only neighbours are new too still ends up somewhere sensible.
        var waiting = new List<string>(toPlace);
        while (waiting.Count > 0)
        {
            var moved = false;
            foreach (var id in waiting.ToList())
            {
                if (Anchor(boxes, links, id) is not { } at)
                    continue;
                Settle(boxes, id, at.X, at.Y);
                waiting.Remove(id);
                moved = true;
            }

            if (moved)
                continue;

            var placed = boxes.Values.Where(b => b.Placed).ToList();
            Settle(boxes, waiting[0], placed.Count == 0 ? Start : placed.Max(b => b.X!.Value + b.Width) + Gaps.ColumnGap, placed.Count == 0 ? Start : placed.Min(b => b.Y!.Value));
            waiting.RemoveAt(0);
        }

        return true;
    }

    /// <summary>Where a node wants to go, read from the neighbours that already have a place; null while it has none.</summary>
    private static (double X, double Y)? Anchor(Dictionary<string, Box> boxes, List<(string From, string To)> links, string id)
    {
        var self = boxes[id];
        if (self.IsResource)
        {
            // A resource says "that step uses me" with the link leaving it: it goes under that step, as phase 2 of the engine does.
            var user = links.Where(l => l.From == id).Select(l => boxes[l.To]).FirstOrDefault(b => b.Placed);
            return user is null ? null : (user.X!.Value + (user.Width - self.Width) / 2, user.Y!.Value + user.Height + Gaps.ResourceGap);
        }

        var feeders = links.Where(l => l.To == id && !boxes[l.From].IsResource).Select(l => boxes[l.From]).Where(b => b.Placed).ToList();
        if (feeders.Count > 0)
        {
            var last = feeders.OrderByDescending(b => b.X!.Value + b.Width).First();
            return (last.X!.Value + last.Width + Gaps.ColumnGap, last.Y!.Value);
        }

        var fed = links.Where(l => l.From == id && !boxes[l.To].IsResource).Select(l => boxes[l.To]).Where(b => b.Placed).ToList();
        if (fed.Count == 0)
            return null;
        var first = fed.OrderBy(b => b.X!.Value).First();
        return (Math.Max(Start, first.X!.Value - self.Width - Gaps.ColumnGap), first.Y!.Value);
    }

    /// <summary>Writes a place on a node, a row lower for as long as something is already there.</summary>
    private static void Settle(Dictionary<string, Box> boxes, string id, double x, double y)
    {
        var self = boxes[id];
        var others = boxes.Where(b => b.Key != id && b.Value.Placed).Select(b => b.Value).ToList();
        for (var guard = 0; guard < 40 && others.Any(o => Overlaps(x, y, self.Width, self.Height, o)); guard++)
            y += self.Height + Gaps.RowGap;

        boxes[id] = self with { X = x, Y = y };
        self.Node["position"] = new JsonObject { ["x"] = Math.Round(x), ["y"] = Math.Round(y) };
    }

    private static bool Overlaps(double x, double y, double width, double height, Box other) =>
        x < other.X!.Value + other.Width && other.X!.Value < x + width && y < other.Y!.Value + other.Height && other.Y!.Value < y + height;

    private static double? Coordinate(JsonObject node, string name) =>
        node["position"]?[name] is JsonValue value && double.TryParse(value.ToJsonString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)
            ? number
            : null;

    /// <summary>A node as this placement sees it: its box, whether it is a resource, and where it is — nowhere, while that is being decided.</summary>
    private sealed record Box(JsonObject Node, double Width, double Height, bool IsResource, double? X, double? Y)
    {
        public bool Placed => X is not null && Y is not null;
    }

    /// <summary>
    /// Where a link arrives on the node it goes to, as the Studio draws its ports: the place of that port among the node's resource
    /// ports, left to right. The resources under a node are set in that order, so their links do not cross. Null for any other port.
    /// </summary>
    private static double? SlotOf(string? type, string? port)
    {
        if (type is null || string.IsNullOrEmpty(port) || NodeInstanceRegistry.GetPrototype(type) is not BaseNode prototype)
            return null;
        var index = prototype.GetInputPorts().Where(p => p.Kind == PortKind.Resource).Select(p => p.Name).ToList().FindIndex(name => string.Equals(name, port, StringComparison.OrdinalIgnoreCase));
        return index < 0 ? null : index;
    }

        private static (double Width, double Height) SizeOf(JsonObject node, string? type, string kind)
    {
        if (kind == "display")
        {
            var size = node["metadata"]?["displaySize"];
            return size?["width"]?.GetValue<double>() is { } w && size["height"]?.GetValue<double>() is { } h ? (w, h) : (DisplayWidth, DisplayHeight);
        }

        if (kind == "resource" || type is null)
            return (NodeWidth, NodeHeight);
        var resourcePorts = (NodeInstanceRegistry.GetPrototype(type) as BaseNode)?.GetInputPorts().Count(p => p.Kind == PortKind.Resource) ?? 0;
        return (resourcePorts > WideBottomPorts ? NodeWidth * 2 : NodeWidth, NodeHeight);
    }
}
