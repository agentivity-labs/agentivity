namespace Agentivity.Infrastructure.Core.Notifications;

/// <param name="Kind">triggered, warning, recovered, no_data, reminder (still past its limit), new_error.</param>
/// <param name="Name">The alert, as it is named.</param>
/// <param name="Detail">What happened, in one sentence (the value, the limit, the window), or the message written for it.</param>
/// <param name="AlertId">The alert, for the link to its page.</param>
public sealed record MonitorEmail(string To, string Kind, string Name, string Detail, string? Language, string? AlertId = null);

/// <summary>Tells a person by e-mail that an alert changed state. Nothing on an instance that sends no e-mail.</summary>
public interface IMonitorMailer
{
    Task SendAsync(MonitorEmail email, CancellationToken cancellationToken);
}

/// <summary>Posts a message in a Slack channel through a Slack connection of the workspace.</summary>
public interface ISlackPoster
{
    Task PostAsync(string connectionId, string channel, string text, CancellationToken cancellationToken);
}
