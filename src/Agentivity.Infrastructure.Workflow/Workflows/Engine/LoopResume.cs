namespace Agentivity.Infrastructure.Workflows;

/// <summary>
/// Where a loop is when its body waits for a person: the item (its index), the branch of the body that started from the loop, and
/// the step of that branch that waits. Kept in the run's state, so it is saved with the run and read back when it is taken up.
/// </summary>
internal static class LoopResume
{
    public static string Write(int index, int branch, string nodeId) => $"{index}|{branch}|{nodeId}";

    /// <summary>The place kept, or the start of the loop when there is none.</summary>
    public static (int Index, int Branch, string? NodeId) Read(object? kept)
    {
        var text = kept switch
        {
            string s => s,
            System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.String } e => e.GetString(),
            _ => null,
        };
        var parts = text?.Split('|', 3);
        if (parts is not { Length: 3 } || !int.TryParse(parts[0], out var index) || !int.TryParse(parts[1], out var branch) || parts[2].Length == 0)
            return (0, 0, null);
        return (index, branch, parts[2]);
    }
}
