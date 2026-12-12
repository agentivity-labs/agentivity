namespace Agentivity.Infrastructure.Agentic.Agent;

/// <param name="AnswerImages">The images a person gave in answer (a photo, the scanned pages of a document): shown to the model right after the answer, each named as the answer names it.</param>
public sealed record HumanReviewResumeState(IReadOnlyList<AgentToolExecution> ExecutedToolCalls, IReadOnlyList<AgentPendingToolCall> PendingToolCalls, string? FinalResponse, string? FinishReason, string? AssistantDraft, string? ContinuationContext, int IterationsCompleted, IReadOnlyList<Agentivity.Infrastructure.Core.Llm.ImageAttachment>? AnswerImages = null)
{
    public static HumanReviewResumeState None { get; } = new([], [], null, null, null, null, 0);
}
