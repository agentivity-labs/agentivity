using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Capabilities;

namespace Agentivity.Module.Assistant.Operations;

/// <summary>
/// Turns one thing a workflow does with an application, said in words ("Google Sheets, add a row"), into its step and the
/// operation chosen on it. The author writes no type and no value of a choice: both come from what the application declares, so
/// a step that calls an application is built the same way every time, and what it cannot do is refused with what it can.
/// </summary>
public static class AppSteps
{
    /// <summary>The step to add: a node of <paramref name="Type"/> with these inputs, doing <paramref name="Operation"/>.</summary>
    public sealed record Step(string Type, JsonObject Inputs, string App, string Operation);

    /// <summary>
    /// The step an entry of a workflow asks for, or the problem with it: <c>{"app": "Google Sheets", "do": "add a row",
    /// "inputs": {…}}</c>.
    /// </summary>
    public static (Step? Step, SpecProblem? Problem) Compile(JsonObject entry, CapabilitySnapshot platform, string where)
    {
        if (Text(entry, "app") is not { } named)
            return (null, new SpecProblem(where, "A step of an application is written {\"app\": its name, \"do\": what it does there}."));

        if (CapabilityApps.Find(platform, named) is not { } app)
            return (null, new SpecProblem(where, $"There is no application '{named}' on this platform.", "Use one of the applications listed, by its name.", [.. CapabilityApps.Of(platform).Select(a => a.Name)]));

        if (app.Steps is not [var type, ..])
            return (null, new SpecProblem(where, $"{app.Name} has no step a workflow can use.", app.ForAnAgent is null ? null : $"An agent can use it: give it to an agent in \"apps\"."));

        if (platform.Get(CapabilityKinds.Node, type) is not { } capability)
            return (null, new SpecProblem(where, $"The step of {app.Name} ({type}) is not in this platform."));

        if ((Text(entry, "do") ?? Text(entry, "operation")) is not { } asked)
            return (null, new SpecProblem($"{where}.do", $"Say what the step does in {app.Name}.", "For example \"add a row\" or \"send a message\".", [.. app.Operations.Select(o => o.Label)]));

        var (chosen, problem) = Choose(app.Operations, asked, where);
        if (problem is not null)
            return (null, problem);

        // The values of the choices come from what the step declares, never from the shape of a key: a step whose choices do
        // not hold the operation is said so, rather than built with a value it refuses.
        var inputs = new JsonObject();
        var declared = (capability.Details["inputs"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        foreach (var part in new[] { chosen!.Key, chosen.Key.Split('.')[0] })
        {
            if (declared.FirstOrDefault(i => Choices(i).Contains(part, StringComparer.OrdinalIgnoreCase)) is { } input && Text(input, "name") is { } name && inputs[name] is null)
                inputs[name] = part;
        }

        if (!inputs.Any(i => string.Equals(i.Value?.GetValue<string>(), chosen.Key, StringComparison.OrdinalIgnoreCase)))
            return (null, new SpecProblem(where, $"The step of {app.Name} does not offer '{chosen.Key}' as a value to choose.", "Add the step with its type and set its values yourself, reading its card first."));

        if (entry["inputs"] is JsonObject given)
        {
            foreach (var (key, value) in given)
                inputs[key] = value?.DeepClone();
        }

        return (new Step(type, inputs, app.Name, chosen.Label), null);
    }

    /// <summary>The one operation the words name, or the problem: nothing close, or several as close as each other.</summary>
    private static (AppOperation? Chosen, SpecProblem? Problem) Choose(IReadOnlyList<AppOperation> operations, string asked, string where)
    {
        var words = Words(asked);
        var scored = operations
            .Select(o => (Operation: o, Score: Words(o.Key).Count(w => words.Contains(w)) * 3 + Words(o.Label).Count(w => words.Contains(w)) * 2 + Words(o.Description).Count(w => words.Contains(w))))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Operation.Key, StringComparer.Ordinal)
            .ToList();

        var offered = operations.Select(o => $"{o.Label} ({o.Key})").ToList();
        if (scored.Count == 0)
            return (null, new SpecProblem($"{where}.do", $"Nothing it does answers \"{asked}\".", "Say it with the words of one of these.", offered));
        if (scored.Count > 1 && scored[0].Score == scored[1].Score)
            return (null, new SpecProblem($"{where}.do", $"\"{asked}\" says as much about {scored[0].Operation.Label} as about {scored[1].Operation.Label}.", "Say which one.", [.. scored.Take(4).Select(x => $"{x.Operation.Label} ({x.Operation.Key})")]));

        return (scored[0].Operation, null);
    }

    // Words every operation shares: left in, they make "delete the whole spreadsheet" look like "Share the sheet".
    private static readonly HashSet<string> Common = new(
        ["the", "and", "or", "of", "to", "in", "on", "for", "with", "that", "this", "it", "its", "from", "as", "at", "by", "be", "is", "are", "an", "all", "whole", "new", "one", "some", "any", "there", "into"],
        StringComparer.Ordinal
    );

    private static HashSet<string> Words(string? text) =>
        new(
            (text ?? "").Split([' ', '.', ',', ';', ':', '_', '-', '(', ')', '\'', '"', '/'], StringSplitOptions.RemoveEmptyEntries).Select(w => w.Trim().ToLowerInvariant().TrimEnd('s')).Where(w => w.Length > 1 && !Common.Contains(w)),
            StringComparer.Ordinal
        );

    private static IReadOnlyList<string> Choices(JsonObject input) =>
        [.. (input["choices"] as JsonArray ?? []).OfType<JsonObject>().Select(c => c["value"]?.GetValue<string>()).OfType<string>()];

    private static string? Text(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;
}
