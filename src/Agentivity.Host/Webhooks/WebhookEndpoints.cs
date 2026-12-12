using Agentivity.Infrastructure.Core;
using Agentivity.Infrastructure.Hosting;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Storage.Workspace;

namespace Agentivity.Host.Webhooks;

/// <summary>What makes a webhook: its name, its address, the events it is told of, and whether it is on.</summary>
public sealed record WebhookRequest(string? Name, string? Url, IReadOnlyList<string>? Events, bool? Active = null);

/// <summary>
/// The webhooks of the spaces: /api/v1/webhooks. A person who may manage them (<see cref="Permissions.WebhooksManage"/>) makes them in
/// the space they work in, and reads what was sent. A key does not: a webhook is told of every execution of its space, more than a
/// key reaches (only what it started).
/// </summary>
public static class WebhookEndpoints
{
    private const string About =
        "A webhook is told, by a signed POST, when an execution of its space ends (`execution.completed`, `execution.failed`, `execution.cancelled`) or when a question waits for a person (`question.waiting`). " +
        "Each call carries `X-Agentivity-Event`, `X-Agentivity-Delivery` and `X-Agentivity-Signature: t=<unix seconds>,v1=<hex>`, where v1 is the HMAC-SHA256 of `<t>.<body>` with the secret of the webhook. " +
        "An answer other than 2xx, or none within 10 seconds, is tried again after 1 min, 5 min, 30 min, 2 h and 8 h, then given up. The body: " +
        """{"id":"dlv_…","type":"execution.completed","createdAt":"…","spaceId":"default","data":{"executionId":"…","runId":"…","entityId":"…","entityKind":"workflow","state":"completed"}}.""";

    private const string Webhook = """{"id":"wh_3b0c5a9e1f2d4c6b","name":"ERP","url":"https://erp.example.com/agentivity","events":["execution.completed","execution.failed"],"active":true,"createdAt":"2026-11-23T12:00:00+00:00","spaceId":"default"}""";
    private const string Made = """{"webhook":""" + Webhook + ""","secret":"whsec_…"}""";
    private const string Asked = """{"name":"ERP","url":"https://erp.example.com/agentivity","events":["execution.completed","execution.failed"]}""";

    public static IServiceCollection AddOutboundWebhooks(this IServiceCollection services, IConfiguration configuration)
    {
        var root = Path.ChangeExtension(PathResolver.Resolve(configuration["Webhooks:StoragePath"] is { Length: > 0 } path ? path : "_data/webhooks"), null);
        services.AddSingleton<IWorkspaceStoreContribution>(sp =>
            new WorkspaceStoreContribution(WebhookStore.ObjectTypes, sp.GetRequiredService<IWorkspaceProvisioner>().CreateStore(root, new WorkspaceDomainTypes(WebhookStore.ObjectTypes, SpaceScoped: true))));
        services.AddSingleton(sp => new WebhookStore(sp.GetRequiredService<IWorkspaceObjectStore>()));
        services.AddSingleton<WebhookSender>();
        services.AddHostedService(sp => sp.GetRequiredService<WebhookSender>());
        // A delivery to try again is work planned at its time.
        services.AddPlannedWork(sp => sp.GetRequiredService<WebhookSender>());
        return services;
    }

    public static IEndpointRouteBuilder MapOutboundWebhooksApi(this IEndpointRouteBuilder routes)
    {
        var webhooks = routes.MapV1().MapGroup("/webhooks");

        webhooks.MapGet("", async (WebhookStore store, CancellationToken ct) => Results.Ok((await store.ListAsync(ct)).Select(x => Describe(x.Webhook, x.SpaceId))))
            .WithSummary("The webhooks of the spaces you see, without their secrets")
            .WithName("ListWebhooks")
            .WithExamples(response: "[" + Webhook + "]")
            .Publicly();

        webhooks.MapPost("", async (WebhookRequest request, HttpContext context, WebhookSender sender, WebhookStore store, TimeProvider time, CancellationToken ct) =>
            {
                if (WhyNot(request, creating: true) is { } wrong)
                    return Invalid(wrong);
                var secret = WebhookSignature.NewSecret();
                var webhook = new OutboundWebhook($"wh_{Guid.NewGuid():N}"[..19], request.Name!.Trim(), request.Url!.Trim(), [.. request.Events!.Distinct(StringComparer.Ordinal)], await sender.KeepSecretAsync(secret, ct), request.Active ?? true, time.GetUtcNow(), Caller.From(context.User)?.Id);
                var space = SpaceScope.CurrentSpaceOf(context);
                await store.SaveAsync(webhook, space, ct);
                return Results.Created($"/api/v1/webhooks/{webhook.Id}", new { webhook = Describe(webhook, space), secret });
            })
            .WithSummary("Make a webhook in the space you work in; its secret is shown this once")
            .WithName("CreateWebhook")
            .WithExamples(request: Asked, response: Made, status: 201)
            .Fails(400, "webhook_invalid", "No name, an address that is not http(s), or an event that is not one of execution.completed, execution.failed, execution.cancelled, question.waiting.")
            .Publicly();

        webhooks.MapPut("/{id}", async (string id, WebhookRequest request, WebhookStore store, CancellationToken ct) =>
            {
                if (await store.GetAsync(id, ct) is not { } found)
                    return NotFound(id);
                if (WhyNot(request, creating: false) is { } wrong)
                    return Invalid(wrong);
                var changed = found.Webhook with
                {
                    Name = request.Name?.Trim() is { Length: > 0 } name ? name : found.Webhook.Name,
                    Url = request.Url?.Trim() is { Length: > 0 } url ? url : found.Webhook.Url,
                    Events = request.Events is { Count: > 0 } chosen ? [.. chosen.Distinct(StringComparer.Ordinal)] : found.Webhook.Events,
                    Active = request.Active ?? found.Webhook.Active,
                };
                await store.SaveAsync(changed, found.SpaceId, ct);
                return Results.Ok(Describe(changed, found.SpaceId));
            })
            .WithSummary("Change a webhook: its name, its address, its events, on or off; what is not given stays")
            .WithName("UpdateWebhook")
            .WithExamples(request: """{"active":false}""", response: Webhook.Replace("\"active\":true", "\"active\":false", StringComparison.Ordinal))
            .Fails(400, "webhook_invalid", "An address that is not http(s), or an event that is not one of the webhooks.")
            .Fails(404, "webhook_not_found", "There is no such webhook in the spaces you see.")
            .Publicly();

        webhooks.MapPost("/{id}/secret", async (string id, WebhookSender sender, WebhookStore store, CancellationToken ct) =>
            {
                if (await store.GetAsync(id, ct) is not { } found)
                    return NotFound(id);
                var secret = WebhookSignature.NewSecret();
                var renewed = found.Webhook with { Secret = await sender.KeepSecretAsync(secret, ct) };
                await store.SaveAsync(renewed, found.SpaceId, ct);
                return Results.Ok(new { webhook = Describe(renewed, found.SpaceId), secret });
            })
            .WithSummary("Give a webhook a new secret, shown this once: the calls are signed with it from now on")
            .WithName("RenewWebhookSecret")
            .WithExamples(response: Made)
            .Fails(404, "webhook_not_found", "There is no such webhook in the spaces you see.")
            .Publicly();

        webhooks.MapDelete("/{id}", async (string id, WebhookStore store, CancellationToken ct) =>
                await store.GetAsync(id, ct) is null ? NotFound(id) : await store.DeleteAsync(id, ct) ? Results.NoContent() : NotFound(id))
            .WithSummary("Delete a webhook and what was sent to it")
            .WithName("DeleteWebhook")
            .Produces(StatusCodes.Status204NoContent)
            .Fails(404, "webhook_not_found", "There is no such webhook in the spaces you see.")
            .Publicly();

        webhooks.MapPost("/{id}/test", async (string id, WebhookSender sender, WebhookStore store, CancellationToken ct) =>
            {
                if (await store.GetAsync(id, ct) is not { } found)
                    return NotFound(id);
                var delivery = await sender.QueueAsync(found.Webhook, found.SpaceId, WebhookEvents.Ping, new Dictionary<string, object?> { ["webhookId"] = id }, ct);
                sender.Wake();
                return Results.Accepted($"/api/v1/webhooks/{id}/deliveries", new { deliveryId = delivery.Id });
            })
            .WithSummary("Send a ping event to a webhook now, signed as the others, to try its address")
            .WithName("TestWebhook")
            .WithExamples(response: """{"deliveryId":"dlv_8f1e2d3c4b5a69788796a5b4c3d2e1f0"}""", status: 202)
            .Fails(404, "webhook_not_found", "There is no such webhook in the spaces you see.")
            .Publicly();

        webhooks.MapGet("/{id}/deliveries", async (string id, WebhookStore store, CancellationToken ct) =>
                await store.GetAsync(id, ct) is null
                    ? NotFound(id)
                    : Results.Ok((await store.DeliveriesAsync(id, ct)).Select(d => new { d.Id, d.Event, d.Status, d.CreatedAt, d.NextAt, attempts = d.Tries.Count, tries = d.Tries })))
            .WithSummary("What was sent to a webhook, the last first: each event, whether it was delivered, and every try")
            .WithName("ListWebhookDeliveries")
            .WithExamples(response: """[{"id":"dlv_8f1e2d3c4b5a69788796a5b4c3d2e1f0","event":"execution.completed","status":"pending","createdAt":"2026-11-23T12:01:00+00:00","nextAt":"2026-11-23T12:06:00+00:00","attempts":2,"tries":[{"at":"2026-11-23T12:01:00+00:00","status":503,"error":"The address answered 503.","milliseconds":41},{"at":"2026-11-23T12:02:00+00:00","status":null,"error":"The address did not answer within 10 seconds.","milliseconds":10003}]}]""")
            .Fails(404, "webhook_not_found", "There is no such webhook in the spaces you see.")
            .Publicly();

        return routes;
    }

    // Each route: for a person who may manage the webhooks, in the API document under its tag.
    private static RouteHandlerBuilder Publicly(this RouteHandlerBuilder route) =>
        route.WithTags("Webhooks").WithDescription(About).InPublicApi().PeopleOnly().Requires(Permissions.WebhooksManage);

    private static object Describe(OutboundWebhook webhook, string spaceId) =>
        new { webhook.Id, webhook.Name, webhook.Url, webhook.Events, webhook.Active, webhook.CreatedAt, spaceId };

    private static string? WhyNot(WebhookRequest request, bool creating)
    {
        if (creating && string.IsNullOrWhiteSpace(request.Name))
            return "Give the webhook a name.";
        if ((creating || request.Url is not null) && !(Uri.TryCreate(request.Url?.Trim(), UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttps || url.Scheme == Uri.UriSchemeHttp)))
            return "Give the full address it is called at, starting with https://.";
        if (creating && request.Events is not { Count: > 0 })
            return $"Choose the events it is told of: {string.Join(", ", WebhookEvents.All)}.";
        if (request.Events?.FirstOrDefault(e => !WebhookEvents.All.Contains(e)) is { } unknown)
            return $"'{unknown}' is not an event of the webhooks: {string.Join(", ", WebhookEvents.All)}.";
        return null;
    }

    private static IResult Invalid(string why) => ApiEndpointHelpers.ApiValidationError("webhook_invalid", why, why);

    private static IResult NotFound(string id) => ApiEndpointHelpers.ApiNotFound("webhook_not_found", "There is no such webhook.", $"Webhook '{id}' not found.", new { id });
}
