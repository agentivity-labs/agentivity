using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Agentivity.Infrastructure.Hosting;

/// <summary>
/// The work the instance plans by itself may come from several places: each adds its own here, and the one
/// <see cref="IPlannedWork"/> of the instance is the earliest of them.
/// </summary>
public static class PlannedWorks
{
    public static IServiceCollection AddPlannedWork(this IServiceCollection services, Func<IServiceProvider, IPlannedWork> work)
    {
        services.AddSingleton(sp => new PlannedWorkPart(work(sp)));
        services.TryAddSingleton<IPlannedWork>(sp => new Earliest([.. sp.GetServices<PlannedWorkPart>().Select(p => p.Work)]));
        return services;
    }

    private sealed record PlannedWorkPart(IPlannedWork Work);

    private sealed class Earliest(IReadOnlyList<IPlannedWork> works) : IPlannedWork
    {
        public DateTimeOffset? NextAt => works.Select(w => w.NextAt).Where(at => at is not null).Min();
    }
}
