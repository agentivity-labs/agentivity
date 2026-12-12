using Agentivity.Infrastructure.Core.Notifications;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.Communication;

/// <summary><see cref="ISlackPoster"/> through the Slack connector.</summary>
public sealed class SlackPoster(CredentialsService credentials, IHttpClientFactory httpClients, ILoggerFactory logs, IConfiguration configuration) : ISlackPoster
{
    public async Task PostAsync(string connectionId, string channel, string text, CancellationToken cancellationToken) =>
        _ = await new SlackService(credentials, httpClients, logs.CreateLogger<SlackService>(), configuration).SendMessageAsync(connectionId, channel, text, cancellationToken: cancellationToken).ConfigureAwait(false);
}
