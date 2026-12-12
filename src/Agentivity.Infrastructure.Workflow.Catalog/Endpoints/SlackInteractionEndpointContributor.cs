using Agentivity.Infrastructure.Interactions;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Plugins;
using Agentivity.Infrastructure.Workflow.Catalog.Services.Communication;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Agentivity.Infrastructure.Workflows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Endpoints;

public sealed class SlackInteractionEndpointContributor : IEndpointContributor
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        _ = endpoints
            .MapV1()
            .MapPost(
                "/interactions/slack/events",
                async (HttpRequest httpRequest, InteractionStore store, CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILoggerFactory loggerFactory, [FromServices] DurableRunService durable, CancellationToken ct) =>
                {
                    using var reader = new StreamReader(httpRequest.Body);
                    string rawBody = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(rawBody))
                    {
                        return Results.BadRequest(new { status = "failed", error = "Slack request body is empty." });
                    }

                    var processor = new SlackInteractionWebhookProcessor(store, credentialsService, httpClientFactory, loggerFactory.CreateLogger<SlackInteractionWebhookProcessor>());

                    SlackWebhookProcessResult result = await processor.ProcessAsync(httpRequest.Headers["X-Slack-Request-Timestamp"].ToString(), httpRequest.Headers["X-Slack-Signature"].ToString(), rawBody, ct).ConfigureAwait(false);

                    return result.Outcome switch
                    {
                        SlackWebhookProcessOutcome.Challenge => Results.Text(result.ChallengeText ?? string.Empty, "text/plain"),
                        SlackWebhookProcessOutcome.Unauthorized => Results.Unauthorized(),
                        SlackWebhookProcessOutcome.Ignored => Results.Ok(new { status = "ignored", reason = result.Reason }),
                        SlackWebhookProcessOutcome.Failed => Results.BadRequest(new { status = "failed", error = result.Error }),
                        SlackWebhookProcessOutcome.Resumable when result.Response is not null => await ResumeSlackInteractionAsync(result, durable, ct).ConfigureAwait(false),
                        _ => Results.BadRequest(new { status = "failed", error = "Slack interaction could not be processed." }),
                    };
                }
            )
            .WithSummary("Receive a Slack reply and resume the waiting run")
            // Slack calls it, not a person: each call is signed with the signing secret of a Slack connection, and checked.
            .PublicRoute("Called by Slack: each call carries Slack's signature, checked against the signing secret of a Slack connection.");
    }

    // The one door of every run taken up again: its execution says where it stands, and it counts, as after any other answer.
    private static async Task<IResult> ResumeSlackInteractionAsync(SlackWebhookProcessResult result, DurableRunService durable, CancellationToken ct)
    {
        RunResumeOutcome outcome = await durable.ResumeAsync(result.RunId!.Value, result.Response!, ct).ConfigureAwait(false);
        return outcome.Success
            ? Results.Ok(new { status = "resumed", runId = result.RunId, requestId = result.RequestId })
            : Results.BadRequest(new { status = "failed", error = outcome.Error });
    }
}
