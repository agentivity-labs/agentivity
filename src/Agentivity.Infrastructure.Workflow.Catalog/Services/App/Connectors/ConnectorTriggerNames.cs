using System.Collections.Concurrent;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// What an application can start an agent, a team or a workflow with, as the catalog of the steps shows it: none unless a module
/// that starts them says so as the instance starts.
/// </summary>
public static class ConnectorTriggerNames
{
    private static readonly ConcurrentDictionary<string, IReadOnlyList<(string Id, string Label, string Description)>> ByConnector = new(StringComparer.OrdinalIgnoreCase);

    public static void Use(string connectorId, IReadOnlyList<(string Id, string Label, string Description)> triggers) => ByConnector[connectorId] = triggers;

    public static IReadOnlyList<(string Id, string Label, string Description)> Of(string connectorId) => ByConnector.TryGetValue(connectorId, out var triggers) ? triggers : [];
}
