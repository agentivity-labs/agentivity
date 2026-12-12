using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Hosting;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Interactions;
using Agentivity.Infrastructure.Repository;
using Agentivity.Infrastructure.Storage.Workspace;
using Agentivity.Infrastructure.Stores;
using Agentivity.Infrastructure.Web;
using Agentivity.Observability.Contracts.Events;

namespace Agentivity.Host.Webhooks;

/// <summary>
/// Tells the webhooks of a space what its executions do: one that ends (completed, failed, cancelled: the end of its turn, not of a
/// step or of a member of a team), a question that waits for a person. Each event is kept before it is sent, signed, and sent again
/// while the address does not answer 2xx (<see cref="Delays"/>), then given up; every try is kept for the people who read the log.
/// What is waiting to be sent again is work planned (<see cref="NextAt"/>).
/// </summary>
public sealed class WebhookSender(
    IRunEventBus events,
    WebhookStore store,
    IExecutionRecordStore executions,
    IRepository<RunContext, RunRecord> runs,
    IInteractionRequestStore questions,
    TimeProvider time,
    IConfiguration configuration,
    ILogger<WebhookSender> logger,
    ISecretCipher? cipher = null) : BackgroundService, IPlannedWork
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>How long an address has to answer.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>How long after each failed try the next one is made (Webhooks:RetryDelaySeconds): then the delivery is given up.</summary>
    public IReadOnlyList<TimeSpan> Delays { get; } =
        configuration.GetSection("Webhooks:RetryDelaySeconds").Get<int[]>() is { Length: > 0 } seconds
            ? [.. seconds.Select(s => TimeSpan.FromSeconds(s))]
            : [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(8)];

    private static readonly TimeSpan Round = TimeSpan.FromSeconds(30);
    private readonly SemaphoreSlim _wake = new(0);
    private readonly ConcurrentDictionary<string, byte> _told = new(StringComparer.Ordinal);
    private readonly HttpClient _http = new(OutboundPolicy.Handler(OutboundCall.Address)) { Timeout = Timeout };
    private DateTimeOffset? _nextAt;

    /// <summary>When a delivery next waits to be sent again.</summary>
    public DateTimeOffset? NextAt => _nextAt;

    /// <summary>Something was kept to send: it goes now, not at the next round.</summary>
    public void Wake() => _wake.Release();

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Task.WhenAll(ListenAsync(stoppingToken), SendLoopAsync(stoppingToken));

    private async Task ListenAsync(CancellationToken stoppingToken)
    {
        using var subscription = events.SubscribeAll();
        try
        {
            await foreach (var @event in subscription.Reader.ReadAllAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    // Held while it is kept: a workspace does not stop in the middle of it.
                    var told = 0;
                    await InactivityCoordinator.Current.Run("webhook.keep", async () => told = await KeepAsync(@event, stoppingToken).ConfigureAwait(false), stoppingToken).ConfigureAwait(false);
                    if (told > 0)
                        Wake();
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning(e, "What run {RunId} did could not be kept for its webhooks", @event.RunId);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Keeps <paramref name="event"/> for the webhooks of its space that chose it; how many will be told.</summary>
    public async Task<int> KeepAsync(RunEvent @event, CancellationToken cancellationToken)
    {
        var type = @event.Kind switch
        {
            RunEventKind.run_completed => WebhookEvents.ExecutionCompleted,
            RunEventKind.run_failed => WebhookEvents.ExecutionFailed,
            RunEventKind.run_cancelled => WebhookEvents.ExecutionCancelled,
            RunEventKind.interaction_created => WebhookEvents.QuestionWaiting,
            _ => null,
        };
        if (type is null)
            return 0;

        using (SpaceScope.Unlimited())
        {
            string? executionId;
            string told;
            Dictionary<string, object?> data;
            if (type == WebhookEvents.QuestionWaiting)
            {
                // Only a question: a message sent along the way waits for nobody.
                if (RequestIdOf(@event.Payload) is not { } requestId || await questions.GetRequestAsync(requestId, cancellationToken).ConfigureAwait(false) is not { Operation: HumanInteractionOperation.SendAndWait } question)
                    return 0;
                executionId = question.ExecutionId ?? (await runs.FindAsync(question.RunId.ToString("D"), cancellationToken).ConfigureAwait(false))?.Execution.ExecutionId;
                told = $"question|{requestId:D}";
                data = new() { ["runId"] = question.RunId.ToString("D"), ["requestId"] = requestId.ToString("D"), ["title"] = question.Title, ["askedTo"] = question.Respondent };
            }
            else
            {
                // The end of the turn of the execution: not that of a member of a team, or of an agent a workflow called.
                if (await runs.FindAsync(@event.RunId, cancellationToken).ConfigureAwait(false) is not { } run || run.ParentRunId is not null)
                    return 0;
                executionId = @event.ExecutionId ?? run.Execution.ExecutionId;
                told = $"{type}|{@event.RunId}";
                data = new() { ["runId"] = @event.RunId, ["state"] = type["execution.".Length..] };
                if (type == WebhookEvents.ExecutionFailed)
                    data["error"] = run.Error;
            }

            // An end or a question is told once, whoever says it (the engine, the route that cancels, the recovery).
            if (string.IsNullOrEmpty(executionId) || !_told.TryAdd(told, 0))
                return 0;
            if (_told.Count > 10_000)
                _told.Clear();

            if (await executions.GetAsync(executionId, cancellationToken).ConfigureAwait(false) is not { } execution)
                return 0;
            var chosen = (await store.OfSpaceAsync(execution.SpaceId, cancellationToken).ConfigureAwait(false)).Where(w => w.Active && w.Events.Contains(type)).ToList();
            if (chosen.Count == 0)
                return 0;

            data["executionId"] = execution.ExecutionId;
            data["entityId"] = execution.EntityId;
            data["entityKind"] = execution.EntityKind;
            foreach (var webhook in chosen)
                await QueueAsync(webhook, execution.SpaceId, type, data, cancellationToken).ConfigureAwait(false);
            return chosen.Count;
        }
    }

    /// <summary>Keeps one event to send to <paramref name="webhook"/>, now.</summary>
    public async Task<WebhookDelivery> QueueAsync(OutboundWebhook webhook, string spaceId, string type, IReadOnlyDictionary<string, object?> data, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var id = $"dlv_{Guid.NewGuid():N}";
        var body = JsonSerializer.Serialize(new { id, type, createdAt = now, spaceId, data }, Json);
        var delivery = new WebhookDelivery(id, webhook.Id, type, body, now, WebhookDelivery.Pending, now, []);
        await store.SaveDeliveryAsync(delivery, spaceId, cancellationToken).ConfigureAwait(false);
        return delivery;
    }

    private static Guid? RequestIdOf(object? payload) =>
        payload is IReadOnlyDictionary<string, object?> said && said.TryGetValue("requestId", out var value)
            ? value switch { Guid g => g, string s when Guid.TryParse(s, out var parsed) => parsed, _ => null }
            : payload is IDictionary<string, object?> dictionary && dictionary.TryGetValue("requestId", out var other)
                ? other switch { Guid g => g, string s when Guid.TryParse(s, out var parsed) => parsed, _ => null }
                : null;

    private async Task SendLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await SendDueAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                logger.LogError(e, "The webhooks waiting could not be sent; trying again shortly");
            }

            var wait = _nextAt is { } next ? next - time.GetUtcNow() : Round;
            try
            {
                await _wake.WaitAsync(wait < TimeSpan.Zero ? TimeSpan.Zero : wait > Round ? Round : wait, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>Sends once every delivery whose time has come; notes when the next one waits.</summary>
    public async Task SendDueAsync(CancellationToken cancellationToken)
    {
        DateTimeOffset? next = null;
        foreach (var delivery in await store.PendingAsync(cancellationToken).ConfigureAwait(false))
        {
            if (delivery.NextAt is { } at && at > time.GetUtcNow())
            {
                next = next is null || at < next ? at : next;
                continue;
            }
            // Held while it is sent: a workspace does not stop in the middle of a call.
            WebhookDelivery sent = delivery;
            await InactivityCoordinator.Current.Run("webhook.send", async () => sent = await SendAsync(delivery, cancellationToken).ConfigureAwait(false), cancellationToken).ConfigureAwait(false);
            if (sent.Status == WebhookDelivery.Pending && sent.NextAt is { } again)
                next = next is null || again < next ? again : next;
        }
        _nextAt = next;
    }

    /// <summary>Makes one try of <paramref name="delivery"/>, and keeps how it went.</summary>
    public async Task<WebhookDelivery> SendAsync(WebhookDelivery delivery, CancellationToken cancellationToken)
    {
        var where = await store.GetDeliveryAsync(delivery.Id, cancellationToken).ConfigureAwait(false);
        var spaceId = where?.SpaceId ?? WorkspaceSpaces.Default;
        var webhook = await store.GetAnywhereAsync(delivery.WebhookId, cancellationToken).ConfigureAwait(false);
        if (webhook is null)
        {
            var gone = delivery with { Status = WebhookDelivery.Failed, NextAt = null, Tries = [.. delivery.Tries, new WebhookTry(time.GetUtcNow(), null, "The webhook was deleted.", 0)] };
            await store.SaveDeliveryAsync(gone, spaceId, cancellationToken).ConfigureAwait(false);
            return gone;
        }

        var started = time.GetUtcNow();
        var watch = Stopwatch.StartNew();
        int? status = null;
        string? error = null;
        try
        {
            var secret = await SecretAsync(webhook.Secret, cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException("The secret of the webhook cannot be read with the key of this installation: renew it.");
            using var request = new HttpRequestMessage(HttpMethod.Post, webhook.Url) { Content = new StringContent(delivery.Body, Encoding.UTF8, "application/json") };
            request.Headers.TryAddWithoutValidation(WebhookSignature.Header, WebhookSignature.Of(secret, delivery.Body, started));
            request.Headers.TryAddWithoutValidation(WebhookSignature.EventHeader, delivery.Event);
            request.Headers.TryAddWithoutValidation(WebhookSignature.DeliveryHeader, delivery.Id);
            request.Headers.TryAddWithoutValidation("User-Agent", "Agentivity-Webhooks/1");
            using var answer = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            status = (int)answer.StatusCode;
            if (!answer.IsSuccessStatusCode)
                error = $"The address answered {status}.";
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            error = PublicNetwork.RefusalOf(e) ?? (e is TaskCanceledException ? $"The address did not answer within {Timeout.TotalSeconds:0} seconds." : e.Message);
        }

        var tries = new List<WebhookTry>(delivery.Tries) { new(started, status, error, (int)watch.ElapsedMilliseconds) };
        var done = error is null
            ? delivery with { Status = WebhookDelivery.Delivered, NextAt = null, Tries = tries }
            : tries.Count > Delays.Count
                ? delivery with { Status = WebhookDelivery.Failed, NextAt = null, Tries = tries }
                : delivery with { NextAt = time.GetUtcNow() + Delays[tries.Count - 1], Tries = tries };
        if (error is not null)
            logger.LogInformation("Webhook {WebhookId}: {Event} not delivered (try {Try}): {Error}", webhook.Id, delivery.Event, tries.Count, error);
        await store.SaveDeliveryAsync(done, spaceId, cancellationToken).ConfigureAwait(false);
        return done;
    }

    /// <summary>The secret as it is kept: encrypted with the key of the installation where it has one.</summary>
    public async Task<string> KeepSecretAsync(string plain, CancellationToken cancellationToken) =>
        cipher is null ? plain : await cipher.ProtectAsync(plain, cancellationToken).ConfigureAwait(false);

    private async Task<string?> SecretAsync(string stored, CancellationToken cancellationToken) =>
        cipher is not null && CredentialsSecrets.IsCurrent(stored) ? await cipher.UnprotectAsync(stored, cancellationToken).ConfigureAwait(false) : stored;

    public override void Dispose()
    {
        _http.Dispose();
        _wake.Dispose();
        base.Dispose();
    }
}
