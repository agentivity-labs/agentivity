namespace Agentivity.Infrastructure.Workflows.Layout;

/// <summary>A node to place: its size, and whether it is a resource node (a model, a tool, a store... plugged under the node that uses it).</summary>
public sealed record WorkflowLayoutItem(string Id, double Width, double Height, bool IsResource = false);

/// <summary>
/// A connection, from the node that gives to the node that receives. A link that leaves a resource node is a resource link: it says
/// "this node is used by that one", it is not a step of the flow. <paramref name="Slot"/> is where the link arrives on the node that
/// receives it, from left to right (the place of its port): the resources under a node are set in the order of the ports they plug
/// into, so their links do not cross.
/// </summary>
public sealed record WorkflowLayoutLink(string From, string To, double? Slot = null);

public sealed record WorkflowLayoutSettings
{
    /// <summary>Between two columns of the flow.</summary>
    public double ColumnGap { get; init; } = 96;

    /// <summary>Between two rows of the flow (the space the resources under a node take is added to it).</summary>
    public double RowGap { get; init; } = 48;

    /// <summary>Between a node and the resources plugged under it, and between two levels of resources.</summary>
    public double ResourceGap { get; init; } = 176;

    /// <summary>Between two resources side by side.</summary>
    public double ResourceSpacing { get; init; } = 28;

    /// <summary>Between two independent flows of the same workflow.</summary>
    public double ComponentGap { get; init; } = 120;

    /// <summary>Between the lowest node a shared resource serves and the resource itself.</summary>
    public double SharedGap { get; init; } = 320;
}

/// <summary>
/// Lays a workflow out, in two phases: the same engine as the editor's Tidy layout button (the Studio's
/// <c>workflow_layout_engine.dart</c>), so a workflow made by the Assistant looks as the person would have tidied it.
/// <para>
/// <b>Phase 1, the flow.</b> Only the standard nodes. The start node (or the nodes nothing flows into) go first, then each node sits
/// one column to the right of the last node it depends on. Branches are spread vertically, ordered to cross as few links as
/// possible, and each node is pulled toward the middle of the nodes that feed it so a link stays short and straight. A loop back
/// never moves a node to the left of where it came from. Independent flows are stacked, one under the other.
/// </para>
/// <para>
/// <b>Phase 2, the resources.</b> Each resource node goes right under the node that uses it, several side by side, and a resource
/// used by a resource goes one level lower. A resource used by several nodes goes in the middle of them, below the lowest. The room
/// they need is reserved in phase 1, so they never cover another node; a resource nothing uses goes in a row at the bottom.
/// </para>
/// Returns the top-left corner of every node, the top-left of the whole drawing being (0, 0). Pure and deterministic.
/// </summary>
public static class WorkflowLayoutEngine
{
    public static IReadOnlyDictionary<string, (double X, double Y)> Arrange(
        IReadOnlyList<WorkflowLayoutItem> items, IReadOnlyList<WorkflowLayoutLink> links, string? entryId = null, WorkflowLayoutSettings? settings = null) =>
        new Layout(items, links, entryId, settings ?? new WorkflowLayoutSettings()).Run();

    private readonly record struct Rect(double Left, double Top, double Width, double Height)
    {
        public double Right => Left + Width;
        public double Bottom => Top + Height;
        public Rect Inflate(double d) => new(Left - d, Top - d, Width + 2 * d, Height + 2 * d);
        public bool Overlaps(Rect o) => Left < o.Right && o.Left < Right && Top < o.Bottom && o.Top < Bottom;
    }

    private sealed class Layout
    {
        private readonly string? _entryId;
        private readonly WorkflowLayoutSettings _s;
        private readonly Dictionary<string, WorkflowLayoutItem> _byId = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _order = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _flowOut = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _flowIn = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _consumers = new(StringComparer.Ordinal);
        // Where the link of a resource arrives on the node that uses it.
        private readonly Dictionary<(string Resource, string User), double> _slots = [];
        private readonly List<string> _standard;
        private readonly List<string> _resources;

        // Phase 1 results.
        private readonly Dictionary<string, int> _layer = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _dagIn = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _dagOut = new(StringComparer.Ordinal);

        // Phase 2 structure: who each resource hangs under.
        private readonly Dictionary<string, List<string>> _children = new(StringComparer.Ordinal);
        private readonly List<string> _orphans = [];
        private readonly List<string> _sharedResources = [];
        private readonly Dictionary<string, double> _footW = new(StringComparer.Ordinal);
        private readonly Dictionary<string, double> _footH = new(StringComparer.Ordinal);

        public Layout(IReadOnlyList<WorkflowLayoutItem> items, IReadOnlyList<WorkflowLayoutLink> links, string? entryId, WorkflowLayoutSettings settings)
        {
            _entryId = entryId;
            _s = settings;
            for (var i = 0; i < items.Count; i++)
            {
                if (_byId.TryAdd(items[i].Id, items[i]))
                    _order[items[i].Id] = i;
            }

            foreach (var link in links)
            {
                if (!_byId.TryGetValue(link.From, out var from) || !_byId.TryGetValue(link.To, out var to) || link.From == link.To)
                    continue;
                if (from.IsResource)
                {
                    var users = Get(_consumers, from.Id);
                    if (!users.Contains(to.Id))
                        users.Add(to.Id);
                    if (link.Slot is { } slot && (!_slots.TryGetValue((from.Id, to.Id), out var kept) || slot < kept))
                        _slots[(from.Id, to.Id)] = slot;
                }
                else if (!to.IsResource)
                {
                    var outs = Get(_flowOut, from.Id);
                    if (!outs.Contains(to.Id))
                    {
                        outs.Add(to.Id);
                        Get(_flowIn, to.Id).Add(from.Id);
                    }
                }
            }

            _standard = [.. _byId.Values.OrderBy(i => _order[i.Id]).Where(i => !i.IsResource).Select(i => i.Id)];
            _resources = [.. _byId.Values.OrderBy(i => _order[i.Id]).Where(i => i.IsResource).Select(i => i.Id)];
        }

        private static List<string> Get(Dictionary<string, List<string>> map, string key) =>
            map.TryGetValue(key, out var list) ? list : map[key] = [];

        private static IReadOnlyList<string> Of(Dictionary<string, List<string>> map, string key) =>
            map.TryGetValue(key, out var list) ? list : [];

        private (double W, double H) Size(string id) => (_byId[id].Width, _byId[id].Height);

        public IReadOnlyDictionary<string, (double X, double Y)> Run()
        {
            if (_byId.Count == 0)
                return new Dictionary<string, (double, double)>();
            var layouts = Components().Select(Layer).ToList();
            HangResources();

            var positions = new Dictionary<string, (double X, double Y)>(StringComparer.Ordinal);
            var top = 0.0;
            foreach (var columns in layouts)
            {
                var placed = Place(columns);
                if (placed.Count == 0)
                    continue;
                var minY = double.PositiveInfinity;
                var maxY = double.NegativeInfinity;
                foreach (var (id, at) in placed)
                {
                    minY = Math.Min(minY, at.Y);
                    maxY = Math.Max(maxY, at.Y + _footH[id]);
                }

                foreach (var (id, at) in placed)
                    positions[id] = (at.X, at.Y - minY + top);
                top += maxY - minY + _s.ComponentGap;
            }

            PlaceResources(positions);
            PlaceOrphans(positions);
            return Normalized(positions);
        }

        // ── Phase 1: the flow ────────────────────────────────────────────────

        // The groups of standard nodes that are linked to each other, the group of the start node first.
        private List<List<string>> Components()
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var groups = new List<List<string>>();
            var starts = new List<string>();
            if (_entryId is not null && _byId.TryGetValue(_entryId, out var entry) && !entry.IsResource)
                starts.Add(_entryId);
            starts.AddRange(_standard);
            foreach (var start in starts)
            {
                if (!seen.Add(start))
                    continue;
                var group = new List<string>();
                var stack = new Stack<string>([start]);
                while (stack.Count > 0)
                {
                    var id = stack.Pop();
                    group.Add(id);
                    foreach (var next in Of(_flowOut, id).Concat(Of(_flowIn, id)))
                    {
                        if (seen.Add(next))
                            stack.Push(next);
                    }
                }

                group.Sort((a, b) => _order[a].CompareTo(_order[b]));
                groups.Add(group);
            }

            return groups;
        }

        // Gives each node of a group its column and its place in the column.
        private List<List<string>> Layer(List<string> group)
        {
            var inGroup = new HashSet<string>(group, StringComparer.Ordinal);
            var roots = new List<string>();
            if (_entryId is not null && inGroup.Contains(_entryId))
                roots.Add(_entryId);
            roots.AddRange(group.Where(id => id != _entryId && Of(_flowIn, id).Count == 0));
            if (roots.Count == 0)
                roots.Add(group[0]);

            // Depth-first walk: the order the nodes are discovered in is the order of the branches, and an edge that comes back to a
            // node still being walked is a loop: it is left out of the layering.
            var state = new Dictionary<string, int>(StringComparer.Ordinal);
            var discovery = new Dictionary<string, int>(StringComparer.Ordinal);
            var postorder = new List<string>();
            var back = new HashSet<string>(StringComparer.Ordinal);

            void Walk(string id)
            {
                state[id] = 1;
                discovery[id] = discovery.Count;
                foreach (var next in Of(_flowOut, id))
                {
                    if (!inGroup.Contains(next))
                        continue;
                    var seenState = state.GetValueOrDefault(next);
                    if (seenState == 1)
                        back.Add($"{id}>{next}");
                    else if (seenState == 0)
                        Walk(next);
                }

                state[id] = 2;
                postorder.Add(id);
            }

            foreach (var root in roots.Concat(group))
            {
                if (state.GetValueOrDefault(root) == 0)
                    Walk(root);
            }

            foreach (var id in group)
            {
                _dagIn[id] = [.. Of(_flowIn, id).Where(p => inGroup.Contains(p) && !back.Contains($"{p}>{id}"))];
                _dagOut[id] = [.. Of(_flowOut, id).Where(n => inGroup.Contains(n) && !back.Contains($"{id}>{n}"))];
            }

            // A reverse post-order lists every node after the nodes it depends on.
            for (var i = postorder.Count - 1; i >= 0; i--)
            {
                var id = postorder[i];
                var l = 0;
                foreach (var parent in _dagIn[id])
                    l = Math.Max(l, _layer[parent] + 1);
                _layer[id] = l;
            }

            var columns = new List<List<string>>();
            foreach (var id in group)
            {
                while (columns.Count <= _layer[id])
                    columns.Add([]);
                columns[_layer[id]].Add(id);
            }

            foreach (var column in columns)
                column.Sort((a, b) => discovery[a].CompareTo(discovery[b]));
            ReduceCrossings(columns);
            return columns;
        }

        // Reorders each column by the average place of the nodes it is linked to in the neighbouring columns, back and forth.
        private void ReduceCrossings(List<List<string>> columns)
        {
            static double Mean(IReadOnlyList<string> neighbours, Dictionary<string, int> index)
            {
                var known = neighbours.Where(index.ContainsKey).Select(n => (double)index[n]).ToList();
                return known.Count == 0 ? double.NaN : known.Average();
            }

            void Sweep(int l, Func<string, IReadOnlyList<string>> neighbours)
            {
                var index = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var column in columns)
                {
                    for (var i = 0; i < column.Count; i++)
                        index[column[i]] = i;
                }

                var current = columns[l];
                var keys = current.ToDictionary(id => id, id => Mean(neighbours(id), index), StringComparer.Ordinal);
                // Nodes with no neighbour on that side keep their place; the others move to their average.
                var fixedAt = new Dictionary<int, string>();
                var movable = new List<string>();
                for (var i = 0; i < current.Count; i++)
                {
                    if (double.IsNaN(keys[current[i]]))
                        fixedAt[i] = current[i];
                    else
                        movable.Add(current[i]);
                }

                movable.Sort((a, b) =>
                {
                    var c = keys[a].CompareTo(keys[b]);
                    return c != 0 ? c : current.IndexOf(a).CompareTo(current.IndexOf(b));
                });
                var result = new List<string>();
                var next = 0;
                for (var i = 0; i < current.Count; i++)
                    result.Add(fixedAt.TryGetValue(i, out var kept) ? kept : movable[next++]);
                columns[l] = result;
            }

            for (var round = 0; round < 6; round++)
            {
                for (var l = 1; l < columns.Count; l++)
                    Sweep(l, id => _dagIn[id]);
                for (var l = columns.Count - 2; l >= 0; l--)
                    Sweep(l, id => _dagOut[id]);
            }
        }

        // The coordinates of one group: columns left to right, rows pulled toward the nodes they are linked to.
        private Dictionary<string, (double X, double Y)> Place(List<List<string>> columns)
        {
            var x = new Dictionary<string, double>(StringComparer.Ordinal);
            var left = 0.0;
            foreach (var column in columns)
            {
                if (column.Count == 0)
                    continue;
                var width = column.Max(id => _footW[id]);
                foreach (var id in column)
                    x[id] = left + (width - Size(id).W) / 2;
                left += width + _s.ColumnGap;
            }

            var y = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var column in columns)
            {
                var top = 0.0;
                foreach (var id in column)
                {
                    y[id] = top;
                    top += _footH[id] + _s.RowGap;
                }
            }

            double CenterOf(string id) => y[id] + Size(id).H / 2;

            // Moves the nodes of a column to the places they want (desired, the top of each) while keeping them apart: the closest
            // positions to what they want, in a least-squares sense. Nodes that want the same place share the difference around it,
            // so a parent stays centred between its children.
            void Settle(List<string> column, Dictionary<string, double> desired)
            {
                var n = column.Count;
                var offsets = new double[n];
                for (var i = 1; i < n; i++)
                    offsets[i] = offsets[i - 1] + _footH[column[i - 1]] + _s.RowGap;
                // With each node's cumulative spacing taken off, the tops must only be in increasing order: pool adjacent violators.
                var sums = new List<double>();
                var counts = new List<int>();
                for (var i = 0; i < n; i++)
                {
                    sums.Add(desired[column[i]] - offsets[i]);
                    counts.Add(1);
                    while (sums.Count > 1 && sums[^2] / counts[^2] > sums[^1] / counts[^1])
                    {
                        var sum = sums[^1];
                        var count = counts[^1];
                        sums.RemoveAt(sums.Count - 1);
                        counts.RemoveAt(counts.Count - 1);
                        sums[^1] += sum;
                        counts[^1] += count;
                    }
                }

                var index = 0;
                for (var block = 0; block < sums.Count; block++)
                {
                    var level = sums[block] / counts[block];
                    for (var k = 0; k < counts[block]; k++, index++)
                        y[column[index]] = level + offsets[index];
                }
            }

            void Pull(List<string> column, Func<string, IReadOnlyList<string>> neighbours)
            {
                var desired = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (var id in column)
                {
                    var near = neighbours(id);
                    desired[id] = near.Count == 0 ? y[id] : near.Average(CenterOf) - Size(id).H / 2;
                }

                Settle(column, desired);
            }

            for (var pass = 0; pass < 8; pass++)
            {
                for (var l = 1; l < columns.Count; l++)
                    Pull(columns[l], id => _dagIn[id]);
                for (var l = columns.Count - 2; l >= 0; l--)
                    Pull(columns[l], id => _dagOut[id]);
            }

            // Ends on the way forward, so a node lines up with what feeds it.
            for (var l = 1; l < columns.Count; l++)
                Pull(columns[l], id => _dagIn[id]);

            return x.Keys.ToDictionary(id => id, id => (x[id], y[id]), StringComparer.Ordinal);
        }

        // ── Phase 2: the resources ───────────────────────────────────────────

        // Decides which node each resource hangs under, and how much room each node needs for what hangs under it.
        private void HangResources()
        {
            // A resource used by one node hangs right under it. A resource used by several (a model, a chat channel shared by a whole
            // flow) belongs to none of them: it goes below the lowest of them, in the middle of them.
            foreach (var resource in _resources)
            {
                var users = Of(_consumers, resource);
                if (users.Count == 0)
                    _orphans.Add(resource);
                else if (users.Count == 1)
                    Get(_children, users[0]).Add(resource);
                else
                    _sharedResources.Add(resource);
            }

            // Under a node, in the order of the ports they plug into (left to right), so no two of their links cross; then as listed.
            foreach (var (user, list) in _children)
            {
                double SlotOf(string id) => _slots.TryGetValue((id, user), out var slot) ? slot : double.PositiveInfinity;
                list.Sort((a, b) => SlotOf(a).CompareTo(SlotOf(b)) is var bySlot && bySlot != 0 ? bySlot : _order[a].CompareTo(_order[b]));
            }

            double Width(string id)
            {
                if (_footW.TryGetValue(id, out var cached))
                    return cached;
                var kids = Of(_children, id);
                var spread = kids.Count == 0 ? 0.0 : kids.Sum(Width) + _s.ResourceSpacing * (kids.Count - 1);
                return _footW[id] = Math.Max(Size(id).W, spread);
            }

            double Height(string id)
            {
                if (_footH.TryGetValue(id, out var cached))
                    return cached;
                var kids = Of(_children, id);
                var below = kids.Count == 0 ? 0.0 : _s.ResourceGap + kids.Max(Height);
                return _footH[id] = Size(id).H + below;
            }

            foreach (var id in _byId.Keys)
            {
                Width(id);
                Height(id);
            }
        }

        private void PlaceResources(Dictionary<string, (double X, double Y)> positions)
        {
            void Hang(string id)
            {
                var kids = Of(_children, id);
                if (kids.Count == 0)
                    return;
                var at = positions[id];
                var size = Size(id);
                var total = kids.Sum(k => _footW[k]) + _s.ResourceSpacing * (kids.Count - 1);
                var left = at.X + size.W / 2 - total / 2;
                var top = at.Y + size.H + _s.ResourceGap;
                foreach (var kid in kids)
                {
                    positions[kid] = (left + (_footW[kid] - Size(kid).W) / 2, top);
                    left += _footW[kid] + _s.ResourceSpacing;
                    Hang(kid);
                }
            }

            foreach (var id in _standard)
                Hang(id);
            Separate(positions);
            PlaceShared(positions, Hang);
        }

        // A resource used by several nodes goes in the middle of them, a fixed distance below the lowest of them (and of what hangs
        // under it), and slides right or down when something is already there.
        private void PlaceShared(Dictionary<string, (double X, double Y)> positions, Action<string> hang)
        {
            var pending = _sharedResources.OrderBy(id => _order[id]).ToList();
            var footprints = new Dictionary<string, Rect>(StringComparer.Ordinal);
            Rect Footprint(string id)
            {
                var at = positions[id];
                var w = _footW[id];
                return new Rect(at.X + Size(id).W / 2 - w / 2, at.Y, w, _footH[id]);
            }

            foreach (var id in positions.Keys)
                footprints[id] = Footprint(id);

            // A shared resource can serve another one: place the ones whose users are all in place first.
            var guard = pending.Count + 1;
            while (pending.Count > 0 && guard-- > 0)
            {
                var ready = pending.Where(id => Of(_consumers, id).All(positions.ContainsKey)).ToList();
                var batch = ready.Count == 0 ? [pending[0]] : ready;
                // Left to right, so the ones that serve the left of the flow keep to the left.
                var desired = batch.ToDictionary(id => id, id =>
                {
                    var placedUsers = _consumers[id].Where(positions.ContainsKey).ToList();
                    return placedUsers.Sum(u => positions[u].X + Size(u).W / 2) / Math.Max(1, placedUsers.Count);
                }, StringComparer.Ordinal);
                batch.Sort((a, b) => desired[a].CompareTo(desired[b]));
                foreach (var id in batch)
                {
                    pending.Remove(id);
                    var users = _consumers[id].Where(positions.ContainsKey).ToList();
                    var w = _footW[id];
                    var h = _footH[id];
                    var centerX = desired[id];
                    var top = users.Count == 0 ? 0.0 : users.Max(u => footprints[u].Bottom) + _s.SharedGap;
                    for (var attempt = 0; attempt < 80; attempt++)
                    {
                        var candidate = new Rect(centerX - w / 2, top, w, h).Inflate(_s.ResourceSpacing / 2);
                        var hit = footprints.Where(e => e.Value.Overlaps(candidate)).ToList();
                        if (hit.Count == 0)
                            break;
                        var blocker = hit[0];
                        if (_sharedResources.Contains(blocker.Key))
                            centerX = blocker.Value.Right + _s.ResourceSpacing + w / 2;
                        else
                            top = blocker.Value.Bottom + _s.ResourceGap;
                    }

                    positions[id] = (centerX - Size(id).W / 2, top);
                    footprints[id] = Footprint(id);
                    hang(id);
                    foreach (var kid in Descendants(id))
                        footprints[kid] = Footprint(kid);
                }
            }

            // Nothing it serves has a place: treat it like a resource nobody uses.
            _orphans.AddRange(pending);
        }

        // A last guard: if a resource still lands on another node (a wide resource under a narrow neighbour), it slides right, then down.
        private void Separate(Dictionary<string, (double X, double Y)> positions)
        {
            Rect RectOf(string id) => new Rect(positions[id].X, positions[id].Y, Size(id).W, Size(id).H).Inflate(_s.ResourceSpacing / 4);
            var placed = new List<string>(_standard);
            var queue = _standard.SelectMany(Descendants).ToList();
            foreach (var id in queue)
            {
                var guard = 0;
                while (guard++ < 40 && placed.Any(other => RectOf(other).Overlaps(RectOf(id))))
                {
                    var at = positions[id];
                    positions[id] = guard < 20 ? (at.X + Size(id).W + _s.ResourceSpacing, at.Y) : (at.X, at.Y + Size(id).H + _s.ResourceGap);
                }

                placed.Add(id);
            }
        }

        private List<string> Descendants(string id) => [.. Of(_children, id).SelectMany(kid => new[] { kid }.Concat(Descendants(kid)))];

        private void PlaceOrphans(Dictionary<string, (double X, double Y)> positions)
        {
            if (_orphans.Count == 0)
                return;
            var bottom = positions.Count == 0 ? 0.0 : positions.Max(e => e.Value.Y + Size(e.Key).H);
            var left = 0.0;
            var top = positions.Count == 0 ? 0.0 : bottom + _s.ComponentGap;
            foreach (var id in _orphans)
            {
                positions[id] = (left, top);
                left += Size(id).W + _s.ResourceSpacing;
            }
        }

        private static Dictionary<string, (double X, double Y)> Normalized(Dictionary<string, (double X, double Y)> positions)
        {
            var minX = positions.Values.Min(p => p.X);
            var minY = positions.Values.Min(p => p.Y);
            return positions.ToDictionary(e => e.Key, e => (e.Value.X - minX, e.Value.Y - minY), StringComparer.Ordinal);
        }
    }
}
