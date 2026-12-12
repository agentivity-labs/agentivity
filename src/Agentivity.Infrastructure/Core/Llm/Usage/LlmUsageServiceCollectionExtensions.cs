using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Agentivity.Infrastructure.Core.Llm.Usage;

public static class LlmUsageServiceCollectionExtensions
{
    /// <summary>The calls to the models counted in <paramref name="store"/>, kept as long as the contract says. Each database module gives its own.</summary>
    public static IServiceCollection AddLlmUsage(this IServiceCollection services, Func<IServiceProvider, ILlmUsageStore> store)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(store);
        services.TryAddSingleton<ILlmUsageMeter, LlmUsageMeter>();
        services.AddHostedService<LlmUsageCleanupService>();
        services.AddHostedService<TraceSpansStartup>();
        return services;
    }
}
