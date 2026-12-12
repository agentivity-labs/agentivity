using System.Text.Json;
using Agentivity.Infrastructure.Core.Llm;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Workflows.Resources;

namespace Agentivity.Infrastructure.Agentic.Agent;

/// <summary>
/// Where an agent stands in its turn belongs to its run (<see cref="RunContext.Conversation"/>), whatever the agent is: a step of a
/// workflow, an agent on its own, a member of a team. When the turn stops to be taken up again (a question to a person, a durable
/// pause), its conversation and the state of the turn (what it waits for) are kept with the run, which is saved with them; taken up
/// again, the turn goes on from there, even after a restart. A session is the memory from one execution to the next, not where a
/// run stands: an in-memory one is empty after a restart, and the turn then started over and asked its question again.
/// </summary>
public static class RunConversation
{
    private static readonly JsonSerializerOptions Options = new() { PropertyNameCaseInsensitive = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private const int MessagesKept = 50;

    private sealed record Kept(List<LlmChatMessage> Messages, Dictionary<string, object?> State, int TranscriptUpToIndex);

    /// <summary>The turn of <paramref name="run"/> stops here and will be taken up again: where it stands is kept with the run.</summary>
    /// <param name="turn">What else the turn needs to go on (the tool calls it stopped on), kept with its state.</param>
    public static void Keep(RunContext run, SessionContext session, IEnumerable<LlmChatMessage> messages, IReadOnlyDictionary<string, object?>? turn = null)
    {
        // The system messages are built again at each turn, as a session leaves them out.
        var conversation = messages.Where(m => !string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase)).Select(LlmChatMessageCloner.CloneMessage).ToList();
        var state = new Dictionary<string, object?>(session.State.Metadata, StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in turn ?? new Dictionary<string, object?>())
            state[key] = value;
        var kept = new Kept(conversation, state, session.TranscriptUpToIndex);
        run.Conversation = JsonSerializer.SerializeToElement(kept, Options);
    }

    /// <summary>
    /// The turn of an agent with no session is over, and the conversation is not: the next message goes on from what was said, the
    /// last <see cref="MessagesKept"/> messages at most, as a session keeps them, cut where no tool call loses its result.
    /// </summary>
    public static void KeepForTheNextMessage(RunContext run, IEnumerable<LlmChatMessage> messages)
    {
        var conversation = messages.Where(m => !string.Equals(m.Role, "system", StringComparison.OrdinalIgnoreCase)).Select(LlmChatMessageCloner.CloneMessage).ToList();
        var start = Math.Max(0, conversation.Count - MessagesKept);
        while (start < conversation.Count && conversation[start].ToolCallId is not null)
            start++;
        run.Conversation = JsonSerializer.SerializeToElement(new Kept(conversation[start..], new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase), 0), Options);
    }

    /// <summary>The turn of <paramref name="run"/> is over: nothing is left to take up.</summary>
    public static void Forget(RunContext run) => run.Conversation = null;

    /// <summary>
    /// The session the turn of <paramref name="run"/> goes on with: as the run kept it when its turn stopped, or
    /// <paramref name="session"/> as it is when the run kept nothing (a turn that starts).
    /// </summary>
    public static SessionContext TakeUp(RunContext run, SessionContext session)
    {
        if (run.Conversation is not { } json || json.Deserialize<Kept>(Options) is not { } kept)
            return session;

        var state = new AgentSessionState(session.State.SessionId, session.State.Scope, kept.Messages, session.State.ToolState, new Dictionary<string, object?>(kept.State, StringComparer.OrdinalIgnoreCase), DateTimeOffset.UtcNow, kept.TranscriptUpToIndex);
        return session with { Restored = true, RestoredMessages = kept.Messages, State = state, TranscriptUpToIndex = kept.TranscriptUpToIndex };
    }
}
