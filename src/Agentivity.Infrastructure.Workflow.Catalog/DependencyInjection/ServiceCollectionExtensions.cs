using Agentivity.Infrastructure.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Agentivity.Infrastructure.Workflow.Catalog.DependencyInjection;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the default built-in catalog plugin.
    /// The workflow engine itself is registered by <c>AddInfrastructureWorkflow</c>.
    /// </summary>
    public static IServiceCollection AddOrchestrationCore(this IServiceCollection services)
    {
        _ = services.AddBuiltInWorkflowPlugin<CatalogPlugin>();
        // A message posted in a Slack channel, through a Slack connection of the workspace.
        services.TryAddSingleton<Agentivity.Infrastructure.Core.Notifications.ISlackPoster, Agentivity.Infrastructure.Workflow.Catalog.Services.Communication.SlackPoster>();
        return services;
    }
}
