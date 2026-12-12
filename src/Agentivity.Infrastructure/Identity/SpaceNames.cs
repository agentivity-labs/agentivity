namespace Agentivity.Infrastructure.Identity;

/// <summary>
/// The names of the spaces of the instance, by their id, the archived ones too: what a screen shows where an id is kept (a chart of
/// the monitoring by space). Given where spaces are kept; where there is none, a screen shows the ids.
/// </summary>
public interface ISpaceNames
{
    Task<IReadOnlyDictionary<string, string>> NamesAsync(CancellationToken cancellationToken = default);
}
