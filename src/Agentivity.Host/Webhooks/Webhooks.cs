using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Storage.Workspace;

namespace Agentivity.Host.Webhooks;

/// <summary>What a webhook may be told: an execution that ends, or a question that waits for a person.</summary>
public static class WebhookEvents
{
    public const string ExecutionCompleted = "execution.completed";
    public const string ExecutionFailed = "execution.failed";
    public const string ExecutionCancelled = "execution.cancelled";
    public const string QuestionWaiting = "question.waiting";

    /// <summary>Sent only on asking (POST /webhooks/{id}/test), to try the address.</summary>
    public const string Ping = "ping";

    public static readonly IReadOnlyList<string> All = [ExecutionCompleted, ExecutionFailed, ExecutionCancelled, QuestionWaiting];
}

/// <summary>
/// A webhook of a space: the address told of what its executions do, the events chosen, and the secret each call is signed with
/// (kept encrypted, shown once).
/// </summary>
public sealed record OutboundWebhook(string Id, string Name, string Url, IReadOnlyList<string> Events, string Secret, bool Active, DateTimeOffset CreatedAt, string? CreatedBy)
{
    public const string ObjectType = "webhook.subscription";
}

/// <summary>
/// One event to send to one webhook, and how it went: waiting (<see cref="Pending"/>, at <see cref="NextAt"/>), sent, or given up
/// after its last try. Each try is kept: when, what the address answered, or why it could not be reached.
/// </summary>
public sealed record WebhookDelivery(string Id, string WebhookId, string Event, string Body, DateTimeOffset CreatedAt, string Status, DateTimeOffset? NextAt, IReadOnlyList<WebhookTry> Tries)
{
    public const string ObjectType = "webhook.delivery";
    public const string Pending = "pending";
    public const string Delivered = "delivered";
    public const string Failed = "failed";
}

/// <param name="Status">The HTTP status the address answered, or null when it could not be reached.</param>
public sealed record WebhookTry(DateTimeOffset At, int? Status, string? Error, int Milliseconds);

/// <summary>How a call is signed, for its receiver to check it: HMAC-SHA256 of "{t}.{body}" with the secret, in hexadecimal.</summary>
public static class WebhookSignature
{
    public const string Header = "X-Agentivity-Signature";
    public const string EventHeader = "X-Agentivity-Event";
    public const string DeliveryHeader = "X-Agentivity-Delivery";

    /// <summary>The value of <see cref="Header"/>: <c>t=&lt;unix seconds&gt;,v1=&lt;hex&gt;</c>.</summary>
    public static string Of(string secret, string body, DateTimeOffset at)
    {
        var t = at.ToUnixTimeSeconds();
        return $"t={t},v1={Hex(secret, t, body)}";
    }

    /// <summary>Whether <paramref name="header"/> signs <paramref name="body"/> with <paramref name="secret"/>.</summary>
    public static bool Checks(string secret, string body, string header)
    {
        var parts = header.Split(',').Select(p => p.Split('=', 2)).Where(p => p.Length == 2).ToDictionary(p => p[0].Trim(), p => p[1].Trim(), StringComparer.Ordinal);
        return parts.TryGetValue("t", out var t) && long.TryParse(t, out var seconds) && parts.TryGetValue("v1", out var v1)
            && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hex(secret, seconds, body)), Encoding.ASCII.GetBytes(v1));
    }

    private static string Hex(string secret, long t, string body) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"{t}.{body}")));

    /// <summary>A new secret: whsec_ and 32 random bytes.</summary>
    public static string NewSecret() => "whsec_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
}

/// <summary>
/// The webhooks and their deliveries: a domain of the workspace kept by space. A webhook is in the space whose executions it is told
/// of, its deliveries with it; a person sees the webhooks of the spaces they see, and the sender, in the background, sees them all.
/// </summary>
public sealed class WebhookStore(IWorkspaceObjectStore store)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static readonly IReadOnlyList<string> ObjectTypes = [OutboundWebhook.ObjectType, WebhookDelivery.ObjectType];

    /// <summary>How many deliveries are kept for each webhook: the last ones.</summary>
    public const int KeptDeliveries = 100;

    /// <summary>The webhooks the work being done now sees, each with its space.</summary>
    public async Task<IReadOnlyList<(OutboundWebhook Webhook, string SpaceId)>> ListAsync(CancellationToken cancellationToken = default) =>
        [
            .. (await store.ListAsync(OutboundWebhook.ObjectType, cancellationToken: cancellationToken).ConfigureAwait(false))
                .Select(e => (Webhook: JsonSerializer.Deserialize<OutboundWebhook>(e.Payload, Json), SpaceId: e.Metadata.SpaceId ?? WorkspaceSpaces.Default))
                .Where(x => x.Webhook is not null)
                .Select(x => (x.Webhook!, x.SpaceId))
                .OrderBy(x => x.Item1.CreatedAt),
        ];

    /// <summary>The webhooks of <paramref name="spaceId"/>, whatever the spaces of the work being done now.</summary>
    public async Task<IReadOnlyList<OutboundWebhook>> OfSpaceAsync(string spaceId, CancellationToken cancellationToken = default)
    {
        using (SpaceScope.Unlimited())
            return [.. (await ListAsync(cancellationToken).ConfigureAwait(false)).Where(x => x.SpaceId == spaceId).Select(x => x.Webhook)];
    }

    public async Task<(OutboundWebhook Webhook, string SpaceId)?> GetAsync(string id, CancellationToken cancellationToken = default)
    {
        var kept = await store.GetAsync(OutboundWebhook.ObjectType, id, cancellationToken).ConfigureAwait(false);
        if (!kept.Success || kept.Value is null || JsonSerializer.Deserialize<OutboundWebhook>(kept.Value.Payload, Json) is not { } webhook)
            return null;
        return (webhook, kept.Value.Metadata.SpaceId ?? WorkspaceSpaces.Default);
    }

    public async Task<OutboundWebhook?> GetAnywhereAsync(string id, CancellationToken cancellationToken = default)
    {
        using (SpaceScope.Unlimited())
            return (await GetAsync(id, cancellationToken).ConfigureAwait(false))?.Webhook;
    }

    public async Task SaveAsync(OutboundWebhook webhook, string spaceId, CancellationToken cancellationToken = default)
    {
        using (SpaceScope.Unlimited(spaceId))
        {
            var saved = await store.SaveAsync(
                WorkspaceObjectEnvelope.CreateJson(OutboundWebhook.ObjectType, webhook.Id, webhook.Name, JsonSerializer.Serialize(webhook, Json), new WorkspaceObjectMetadata(webhook.CreatedAt, DateTimeOffset.UtcNow)),
                cancellationToken
            ).ConfigureAwait(false);
            if (!saved.Success)
                throw new InvalidOperationException($"The webhook could not be kept in the workspace: {saved.Error}");
        }
    }

    /// <summary>Deletes a webhook and what was sent to it.</summary>
    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        var deleted = (await store.DeleteAsync(OutboundWebhook.ObjectType, id, cancellationToken).ConfigureAwait(false)).Success;
        if (deleted)
            using (SpaceScope.Unlimited())
                foreach (var delivery in await DeliveriesAsync(id, cancellationToken).ConfigureAwait(false))
                    await store.DeleteAsync(WebhookDelivery.ObjectType, delivery.Id, cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    /// <summary>What was sent to a webhook, the last first.</summary>
    public async Task<IReadOnlyList<WebhookDelivery>> DeliveriesAsync(string webhookId, CancellationToken cancellationToken = default)
    {
        using (SpaceScope.Unlimited())
            return [.. (await AllDeliveriesAsync(cancellationToken).ConfigureAwait(false)).Where(d => d.WebhookId == webhookId).OrderByDescending(d => d.CreatedAt)];
    }

    /// <summary>The deliveries waiting their time, the oldest first.</summary>
    public async Task<IReadOnlyList<WebhookDelivery>> PendingAsync(CancellationToken cancellationToken = default)
    {
        using (SpaceScope.Unlimited())
            return [.. (await AllDeliveriesAsync(cancellationToken).ConfigureAwait(false)).Where(d => d.Status == WebhookDelivery.Pending).OrderBy(d => d.CreatedAt)];
    }

    /// <summary>Keeps a delivery in <paramref name="spaceId"/>; once it is over, only the last <see cref="KeptDeliveries"/> of its webhook stay.</summary>
    public async Task SaveDeliveryAsync(WebhookDelivery delivery, string spaceId, CancellationToken cancellationToken = default)
    {
        using (SpaceScope.Unlimited(spaceId))
        {
            var saved = await store.SaveAsync(
                WorkspaceObjectEnvelope.CreateJson(WebhookDelivery.ObjectType, delivery.Id, delivery.Event, JsonSerializer.Serialize(delivery, Json), new WorkspaceObjectMetadata(delivery.CreatedAt, DateTimeOffset.UtcNow)),
                cancellationToken
            ).ConfigureAwait(false);
            if (!saved.Success)
                throw new InvalidOperationException($"The delivery could not be kept in the workspace: {saved.Error}");
        }

        if (delivery.Status != WebhookDelivery.Pending)
            using (SpaceScope.Unlimited())
                foreach (var old in (await DeliveriesAsync(delivery.WebhookId, cancellationToken).ConfigureAwait(false)).Where(d => d.Status != WebhookDelivery.Pending).Skip(KeptDeliveries))
                    await store.DeleteAsync(WebhookDelivery.ObjectType, old.Id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<(WebhookDelivery Delivery, string SpaceId)?> GetDeliveryAsync(string id, CancellationToken cancellationToken = default)
    {
        using (SpaceScope.Unlimited())
        {
            var kept = await store.GetAsync(WebhookDelivery.ObjectType, id, cancellationToken).ConfigureAwait(false);
            if (!kept.Success || kept.Value is null || JsonSerializer.Deserialize<WebhookDelivery>(kept.Value.Payload, Json) is not { } delivery)
                return null;
            return (delivery, kept.Value.Metadata.SpaceId ?? WorkspaceSpaces.Default);
        }
    }

    private async Task<IReadOnlyList<WebhookDelivery>> AllDeliveriesAsync(CancellationToken cancellationToken) =>
        [.. (await store.ListAsync(WebhookDelivery.ObjectType, cancellationToken: cancellationToken).ConfigureAwait(false)).Select(e => JsonSerializer.Deserialize<WebhookDelivery>(e.Payload, Json)).OfType<WebhookDelivery>()];
}
