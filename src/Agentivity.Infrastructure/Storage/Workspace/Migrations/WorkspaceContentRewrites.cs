using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Agentivity.Infrastructure.Storage.Workspace.Migrations;

/// <summary>
/// The changes of what the objects hold, in the order they were made; each engine lists them as migrations under the same number
/// (<see cref="WorkspaceContentMigration"/>).
/// </summary>
public static partial class WorkspaceContentRewrites
{
    /// <summary>
    /// 2026-10-18: steps renamed, the same steps under a new identifier — the session kept in memory, and the old "memories", now
    /// Vector Stores. What was removed then (the "AI Knowledge" steps, OpenAI Memory, Web Fetch, the LLM Memory port) has no new
    /// name: an object that used it is left as it is, to be redone.
    /// </summary>
    public const string StepRenames20261018Name = "Steps renamed on 2026-10-18 (sessions in memory, Vector Stores)";

    public static IReadOnlyList<string> StepRenames20261018Holds { get; } = ["ai.sessions.memory", "ai.memory."];

    public static string? StepRenames20261018(string content)
    {
        var renamed = SessionInMemory().Replace(content, "ai.sessions.inmemory");
        renamed = SimpleMemory().Replace(renamed, "ai.vectorstore.inmemory");
        renamed = OtherMemories().Replace(renamed, "ai.vectorstore.$1");
        return renamed;
    }

    [GeneratedRegex(@"ai\.sessions\.memory\b")]
    private static partial Regex SessionInMemory();

    [GeneratedRegex(@"ai\.memory\.simple\b")]
    private static partial Regex SimpleMemory();

    [GeneratedRegex(@"ai\.memory\.(qdrant|pinecone|pgvector)\b")]
    private static partial Regex OtherMemories();

    /// <summary>
    /// 2026-11-03: the AI Agent Email Tool is the Email Channel. Each such step becomes an Email Channel with the same settings (its
    /// sending connection, <c>outbox</c>, is the channel's <c>credentials</c>), and moves from the agent's Tools to its Channel, where
    /// the agent finds the same e-mail tools. An agent that already has a channel keeps it: its e-mail step stays on Tools, to be
    /// moved by hand.
    /// </summary>
    public const string EmailToolIntoChannel20261103Name = "The AI Agent Email Tool became the Email Channel on 2026-11-03";

    public const string OldEmailToolType = "ai.tools.communication.email";

    public const string EmailChannelType = "ai.interactions.email";

    public static IReadOnlyList<string> EmailToolIntoChannel20261103Holds { get; } = [OldEmailToolType];

    private static readonly JsonSerializerOptions Written = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static string? EmailToolIntoChannel20261103(string content)
    {
        JsonNode? root;
        try
        {
            root = JsonNode.Parse(content);
        }
        catch (JsonException)
        {
            return null;
        }

        return root is not null && MoveEmailTools(root) ? root.ToJsonString(Written) : null;
    }

    // Every graph the object holds (a workflow, an agent's graph, the versions kept of them…), wherever it is.
    private static bool MoveEmailTools(JsonNode node)
    {
        bool changed = false;
        switch (node)
        {
            case JsonObject graph:
                if (graph["nodes"] is JsonArray steps)
                {
                    changed |= MoveEmailTools(steps, graph["connections"] as JsonArray);
                }

                foreach (JsonNode? child in graph.Select(p => p.Value).ToList())
                {
                    changed |= child is not null && MoveEmailTools(child);
                }

                break;

            case JsonArray items:
                foreach (JsonNode? child in items.ToList())
                {
                    changed |= child is not null && MoveEmailTools(child);
                }

                break;
        }

        return changed;
    }

    private static bool MoveEmailTools(JsonArray steps, JsonArray? connections)
    {
        var renamed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (JsonObject step in steps.OfType<JsonObject>())
        {
            if (!string.Equals(Text(step["nodeType"]), OldEmailToolType, StringComparison.Ordinal))
            {
                continue;
            }

            step["nodeType"] = EmailChannelType;
            Rename(step["inputs"] as JsonObject, "outbox", "credentials");
            Rename(step["inputsMetadata"] as JsonObject, "outbox", "credentials");
            if (Text(step["id"]) is { } id)
            {
                _ = renamed.Add(id);
            }
        }

        if (renamed.Count == 0)
        {
            return false;
        }

        List<JsonObject> links = connections?.OfType<JsonObject>().ToList() ?? [];
        foreach (JsonObject link in links.Where(l => Text(l["from"]) is { } from && renamed.Contains(from) && string.Equals(Text(l["toPort"]), "tools", StringComparison.OrdinalIgnoreCase)))
        {
            string? agent = Text(link["to"]);
            bool hasChannel = links.Any(l => string.Equals(Text(l["to"]), agent, StringComparison.OrdinalIgnoreCase) && string.Equals(Text(l["toPort"]), "channel", StringComparison.OrdinalIgnoreCase));
            if (!hasChannel)
            {
                link["toPort"] = "channel";
            }
        }

        return true;
    }

    private static void Rename(JsonObject? values, string from, string to)
    {
        if (values is null || !values.ContainsKey(from) || values.ContainsKey(to))
        {
            return;
        }

        JsonNode? value = values[from];
        _ = values.Remove(from);
        values[to] = value;
    }

    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;
}
