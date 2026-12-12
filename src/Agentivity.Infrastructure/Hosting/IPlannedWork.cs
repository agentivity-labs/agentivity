namespace Agentivity.Infrastructure.Hosting;

/// <summary>When the instance next has work planned by itself (null when none).</summary>
public interface IPlannedWork
{
    DateTimeOffset? NextAt { get; }
}
