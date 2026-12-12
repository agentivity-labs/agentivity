using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Capabilities;

namespace Agentivity.Module.Assistant.Operations;

/// <summary>
/// Turns what an agent must do with an application, said in words ("HubSpot, to read"; "Slack, to post and to ask people"), into
/// the node that gives it to the agent and the operations allowed on it. The author never names a type nor a switch: the
/// application is found by what its nodes declare (<see cref="CapabilityApps"/>), so Slack, given by its channel, is reached as
/// surely as an application given by a tool. What cannot be done is refused with what can, never guessed.
/// </summary>
public static class AgentApps
{
    /// <summary>What to add to the agent: a resource of <paramref name="Type"/>, called <paramref name="Id"/>, with these inputs.</summary>
    public sealed record Access(string Type, string Id, JsonObject Inputs, string App, IReadOnlyList<string> Allowed);

    /// <summary>The name of the tool on the canvas: the application and what the agent may do in it ("Linear: read, create").</summary>
    public static string LabelOf(Access access) => access.Allowed.Count == 0 ? access.App : $"{access.App}: {string.Join(", ", access.Allowed)}";

    // How an author says what the agent does with the application: only read it, or also change things in it.
    private static readonly string[] ReadWords = ["read", "reads", "reading", "read_only", "look", "lookup"];
    private static readonly string[] ChangeWords = ["change", "changes", "write", "writes", "read_and_change", "read_write", "full", "post", "send", "update", "create"];

    /// <summary>
    /// The access an entry of an agent's "apps" asks for, or the problem with it. <paramref name="wanted"/> is
    /// <c>{"app": "HubSpot", "use": "read" | "change", "only": ["deal", "contact.search"], "ask_people": true, "inputs": {…}}</c>;
    /// a bare text is the application to read.
    /// </summary>
    public static (Access? Access, SpecProblem? Problem) Compile(JsonNode? wanted, CapabilitySnapshot platform, string where)
    {
        var entry = wanted switch
        {
            JsonObject o => o,
            JsonValue v when v.TryGetValue<string>(out var name) => new JsonObject { ["app"] = name },
            _ => null,
        };
        if (entry is null || Text(entry, "app") is not { } named)
            return (null, new SpecProblem(where, "An application is written {\"app\": its name, \"use\": \"read\" or \"change\"}.", Options: Names(platform)));

        if (CapabilityApps.Find(platform, named) is not { } app)
            return (null, new SpecProblem(where, $"There is no application '{named}' on this platform.", "Use one of the applications listed, by its name, or say plainly to the person that it is not available.", Names(platform)));

        if (app.ForAnAgent is not { } node)
        {
            var steps = app.Steps.Count > 0 ? $" In a workflow, the step {string.Join(" or ", app.Steps)} uses it." : "";
            return (null, new SpecProblem(where, $"An agent cannot use {app.Name} on this platform.{steps}", "Say so to the person, or build a workflow for that part."));
        }

        var askPeople = entry["ask_people"] is JsonValue ask && ask.TryGetValue<bool>(out var asks) && asks;
        if (askPeople && node.Role != AppRoles.Channel)
        {
            var channels = CapabilityApps.Of(platform).Where(a => a.ForAnAgent?.Role == AppRoles.Channel).Select(a => a.Name).ToList();
            return (null, new SpecProblem(where, $"An agent cannot ask people through {app.Name}: it can only use it.", "To ask people, give the agent one of the applications listed, or the chat it is used in.", channels));
        }

        if (platform.Get(CapabilityKinds.Node, node.Type) is not { } capability || capability.Details["app"]?["operations"] is not JsonArray declared)
            return (null, new SpecProblem(where, $"The node that gives {app.Name} to an agent ({node.Type}) does not say what it can do.", "This is a fault of the platform: tell the person that this application cannot be given to an agent for now."));

        // Only what an agent can do: an operation that only a step can do (Slack's send and wait for a reply) is never allowed here.
        var operations = declared
            .OfType<JsonObject>()
            .Where(o => o["forAgents"]?.GetValue<bool>() != false)
            .Select(o => (Key: Text(o, "key") ?? "", Reads: o["reads"]?.GetValue<bool>() ?? false, Switch: Text(o, "switch") ?? ""))
            .Where(o => o.Key.Length > 0)
            .ToList();
        if (operations.Count == 0)
            return (null, new SpecProblem(where, $"An agent cannot do anything in {app.Name}: what it offers is only for the steps of a workflow.", "Build a workflow for that part, or say so to the person."));

        // Each switch must be an input of the node: a declaration that names another one is the platform's fault, said as such.
        var inputs = (capability.Details["inputs"] as JsonArray ?? []).OfType<JsonObject>().Select(i => Text(i, "name")).Where(n => n is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (operations.FirstOrDefault(o => !inputs.Contains(o.Switch)) is { Key.Length: > 0 } broken)
            return (null, new SpecProblem(where, $"{node.Type} declares that '{broken.Switch}' allows '{broken.Key}', and it has no such input.", "This is a fault of the platform: tell the person that this application cannot be given to an agent for now."));

        var use = (Text(entry, "use") ?? "read").ToLowerInvariant().Replace(' ', '_').Replace('-', '_');
        var changes = ChangeWords.Contains(use);
        if (!changes && !ReadWords.Contains(use))
            return (null, new SpecProblem($"{where}.use", $"'{use}' is not a way to use {app.Name}.", "\"read\": the agent only reads it; \"change\": it may also create, change or send.", ["read", "change"]));

        // "only" narrows to some of what the application holds (a resource: deal) or does (an operation: deal.search).
        var chosen = operations;
        if (entry["only"] is JsonArray only && only.Count > 0)
        {
            var asked = only.Select(o => o is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "").Where(s => s.Length > 0).ToList();
            var unknown = asked.Where(a => !operations.Any(o => Matches(o.Key, a))).ToList();
            if (unknown.Count > 0)
            {
                var offered = operations.Select(o => o.Key.Split('.')[0]).Distinct(StringComparer.OrdinalIgnoreCase).Concat(operations.Select(o => o.Key)).ToList();
                return (null, new SpecProblem($"{where}.only", $"{app.Name} has nothing called {string.Join(", ", unknown.Select(u => $"'{u}'"))}.", "Name what it holds (the first word) or what it does, as listed.", offered));
            }

            chosen = [.. operations.Where(o => asked.Any(a => Matches(o.Key, a)))];
        }

        var allowed = chosen.Where(o => changes || o.Reads).Select(o => o.Key).ToList();
        if (allowed.Count == 0)
            return (null, new SpecProblem(where, $"With \"use\": \"{use}\", nothing of {app.Name} is left for the agent to do.", "Say \"change\" when the agent must create, change or send."));

        // Every switch of the node is said, on or off: what the agent may do is what the intention says, not what a default was.
        var values = new JsonObject();
        foreach (var o in operations)
            values[o.Switch] = (values[o.Switch]?.GetValue<bool>() ?? false) || allowed.Contains(o.Key);

        if (entry["inputs"] is JsonObject given)
        {
            foreach (var (key, value) in given)
                values[key] = value?.DeepClone();
        }

        return (new Access(node.Type, app.Id, values, app.Name, allowed), null);
    }

    /// <summary>The applications an agent can use, by name, for the list of a refusal.</summary>
    private static IReadOnlyList<string> Names(CapabilitySnapshot platform) => [.. CapabilityApps.Of(platform).Where(a => a.ForAnAgent is not null).Select(a => a.Name)];

    private static bool Matches(string key, string asked) =>
        string.Equals(key, asked, StringComparison.OrdinalIgnoreCase) || string.Equals(key.Split('.')[0], asked.TrimEnd('s'), StringComparison.OrdinalIgnoreCase) || string.Equals(key.Split('.')[0], asked, StringComparison.OrdinalIgnoreCase);

    private static string? Text(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
}
