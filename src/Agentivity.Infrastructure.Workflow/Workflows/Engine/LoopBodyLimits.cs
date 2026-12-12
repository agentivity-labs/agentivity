namespace Agentivity.Infrastructure.Workflows;

/// <summary>What a loop body cannot do — said clearly, instead of as an opaque failure.</summary>
internal static class LoopBodyLimits
{
    /// <summary>A loop whose body leads back into the same loop: it would start itself again, round after round, with no end.</summary>
    internal static string CannotRunInsideItself(string nodeId) =>
        $"Loop '{nodeId}' is in its own body, so it would start itself again round after round and never end. Connect the body to the steps that handle one item, and leave the loop itself out of it.";
}
