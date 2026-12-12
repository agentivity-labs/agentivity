using System.Text.Json.Nodes;

namespace Agentivity.Infrastructure.Capabilities;

/// <summary>One thing an application can do, as its nodes declare it.</summary>
/// <param name="Key"><c>resource.operation</c>, the value the node stores.</param>
/// <param name="Reads">True when it only reads; false when it changes something in the application.</param>
public sealed record AppOperation(string Key, string Label, string Description, bool Reads, bool ForAgents);

/// <summary>What an application can start an agent, a team or a workflow with.</summary>
public sealed record AppTrigger(string Key, string Label, string Description);

/// <summary>A node of an application and what it is for it: <c>step</c>, <c>agent_tool</c> or <c>channel</c>.</summary>
public sealed record AppNode(string Type, string Role);

/// <summary>
/// An application of the platform with every node that works with it, read from what the nodes declare (the <c>app</c> of their
/// details), never from their type's name: Slack gives an agent its operations through a channel, the other applications through
/// a tool, and both are found the same way.
/// </summary>
public sealed record AppCapabilities(string Id, string Name, IReadOnlyList<AppNode> Nodes, IReadOnlyList<AppOperation> Operations, IReadOnlyList<AppTrigger> Triggers)
{
    /// <summary>The step of a workflow that calls the application, if it has one (the first, for one with several).</summary>
    public string? Step => Steps.FirstOrDefault();

    /// <summary>Every step of the application: most have one; WordPress has one for an article and one for a file.</summary>
    public IReadOnlyList<string> Steps => [.. Nodes.Where(n => n.Role == AppRoles.Step).Select(n => n.Type)];

    /// <summary>What gives an agent the application: its tool, or else its channel. Null when an agent cannot use it.</summary>
    public AppNode? ForAnAgent => Nodes.FirstOrDefault(n => n.Role == AppRoles.AgentTool) ?? Nodes.FirstOrDefault(n => n.Role == AppRoles.Channel);
}

/// <summary>The roles a node can have for an application, as the catalog writes them.</summary>
public static class AppRoles
{
    public const string Step = "step";
    public const string AgentTool = "agent_tool";
    public const string Channel = "channel";
}

/// <summary>The applications of a snapshot, by what their nodes declare.</summary>
public static class CapabilityApps
{
    /// <summary>Every application, by name. The operations and triggers are the union of those its nodes declare, each once.</summary>
    public static IReadOnlyList<AppCapabilities> Of(CapabilitySnapshot snapshot) =>
        [
            .. snapshot
                .List(CapabilityKinds.Node)
                .Select(c => (Capability: c, App: c.Details["app"] as JsonObject))
                .Where(x => x.App?["id"]?.GetValue<string>() is { Length: > 0 })
                .GroupBy(x => x.App!["id"]!.GetValue<string>(), StringComparer.OrdinalIgnoreCase)
                .Select(g => Build(g.Key, [.. g]))
                .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase),
        ];

    /// <summary>The application named by its id or its name (<c>google_sheets</c>, <c>Google Sheets</c>), or null.</summary>
    public static AppCapabilities? Find(CapabilitySnapshot snapshot, string app)
    {
        var key = Normalize(app);
        return Of(snapshot).FirstOrDefault(a => Normalize(a.Id) == key || Normalize(a.Name) == key);
    }

    private static string Normalize(string text) => new([.. text.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    private static AppCapabilities Build(string id, IReadOnlyList<(CapabilityDescriptor Capability, JsonObject? App)> nodes)
    {
        var name = nodes.Select(n => n.App!["name"]?.GetValue<string>()).FirstOrDefault(n => !string.IsNullOrWhiteSpace(n)) ?? id;
        var operations = new Dictionary<string, AppOperation>(StringComparer.OrdinalIgnoreCase);
        var triggers = new Dictionary<string, AppTrigger>(StringComparer.OrdinalIgnoreCase);
        foreach (var (_, app) in nodes)
        {
            foreach (var o in (app!["operations"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var key = o["key"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(key))
                    operations.TryAdd(key, new AppOperation(key, Text(o, "label") ?? key, Text(o, "description") ?? "", o["reads"]?.GetValue<bool>() ?? false, o["forAgents"]?.GetValue<bool>() ?? true));
            }

            foreach (var t in (app["triggers"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var key = t["key"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(key))
                    triggers.TryAdd(key, new AppTrigger(key, Text(t, "label") ?? key, Text(t, "description") ?? ""));
            }
        }

        return new AppCapabilities(
            id,
            name,
            [.. nodes.Select(n => new AppNode(n.Capability.Id, n.App!["role"]?.GetValue<string>() ?? AppRoles.Step)).OrderBy(n => n.Role, StringComparer.Ordinal).ThenBy(n => n.Type, StringComparer.Ordinal)],
            [.. operations.Values],
            [.. triggers.Values]
        );
    }

    private static string? Text(JsonObject o, string name) => o[name]?.GetValue<string>();
}
