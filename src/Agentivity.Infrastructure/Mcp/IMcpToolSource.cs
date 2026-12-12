using System.Text.Json;

namespace Agentivity.Infrastructure.Mcp;

/// <summary>A tool a module adds to the MCP server, beside the elements of the workspace.</summary>
public sealed record McpToolDescription(string Name, string Title, string Description, JsonElement InputSchema);

/// <summary>What a tool of a module answers, as text for the assistant that called it.</summary>
public sealed record McpToolAnswer(string Text, bool IsError = false);

/// <summary>Tools of a module on the MCP server: called as the person of the key, within the request.</summary>
public interface IMcpToolSource
{
    /// <summary>The tools the caller may use, read at each listing.</summary>
    IReadOnlyList<McpToolDescription> Tools();

    ValueTask<McpToolAnswer> CallAsync(string name, IReadOnlyDictionary<string, string?> arguments, CancellationToken cancellationToken = default);
}
