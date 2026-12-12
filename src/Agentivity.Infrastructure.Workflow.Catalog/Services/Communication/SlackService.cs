using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Domain.Credentials;
using Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Agentivity.Infrastructure.Workflows.Interactions;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.Communication;

/// <summary>Slack's API, shared by the Slack step, the Slack Channel with its agent tools, and the replies coming back.</summary>
public sealed class SlackService : ConnectorService
{
    private static readonly TimeSpan SignatureValidityWindow = TimeSpan.FromMinutes(5);

    public SlackService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
        : base(SlackOperations.Definition, credentialsService, httpClientFactory, logger, configuration) { }

    public async ValueTask<SlackMessageReceipt> SendMessageAsync(string credentialsId, string channelIdOrName, string message, string? threadTimestamp = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialsId);
        ArgumentException.ThrowIfNullOrWhiteSpace(channelIdOrName);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        JsonObject body = new() { ["channel"] = channelIdOrName, ["text"] = message, ["unfurl_links"] = false, ["unfurl_media"] = false };
        if (threadTimestamp is not null)
        {
            body["thread_ts"] = threadTimestamp;
        }

        SlackMessageReceipt receipt = ReadMessageReceipt(await PostAsync(credentialsId, "chat.postMessage", body, cancellationToken).ConfigureAwait(false));
        Logger.LogInformation("Slack message sent to channel {Channel}", channelIdOrName);
        return receipt;
    }

    public async ValueTask<SlackMessageReceipt> UpdateMessageAsync(string credentialsId, string channelId, string messageTimestamp, string message, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialsId);
        ArgumentException.ThrowIfNullOrWhiteSpace(channelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(messageTimestamp);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        JsonObject body = new() { ["channel"] = channelId, ["ts"] = messageTimestamp, ["text"] = message, ["unfurl_links"] = false, ["unfurl_media"] = false };
        return ReadMessageReceipt(await PostAsync(credentialsId, "chat.update", body, cancellationToken).ConfigureAwait(false));
    }

    public async ValueTask DeleteMessageAsync(string credentialsId, string channelId, string messageTimestamp, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialsId);
        ArgumentException.ThrowIfNullOrWhiteSpace(channelId);
        ArgumentException.ThrowIfNullOrWhiteSpace(messageTimestamp);

        _ = await PostAsync(credentialsId, "chat.delete", new JsonObject { ["channel"] = channelId, ["ts"] = messageTimestamp }, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<IReadOnlyList<SlackSearchResult>> SearchMessagesAsync(string credentialsId, string query, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credentialsId);
        ArgumentException.ThrowIfNullOrWhiteSpace(query);

        ConnectorSession session = await OpenAsync(credentialsId, cancellationToken).ConfigureAwait(false);
        JsonNode? answer = await session.SendAsync(HttpMethod.Get, "search.messages", new Dictionary<string, string> { ["query"] = query }, null, retryAll: true, cancellationToken).ConfigureAwait(false);
        if (ConnectorJson.Read(answer, "messages.matches") is not JsonArray matches)
        {
            return [];
        }

        var results = new List<SlackSearchResult>();
        foreach (JsonNode? match in matches)
        {
            string? messageTimestamp = ConnectorJson.Text(match?["ts"]);
            results.Add(new SlackSearchResult(ConnectorJson.Text(ConnectorJson.Read(match, "channel.id")), messageTimestamp, ConnectorJson.Text(match?["thread_ts"]) ?? messageTimestamp, ConnectorJson.Text(match?["user"]), ConnectorJson.Text(match?["text"])));
        }

        return results;
    }

    private async Task<JsonNode?> PostAsync(string credentialsId, string method, JsonObject body, CancellationToken cancellationToken)
    {
        ConnectorSession session = await OpenAsync(credentialsId, cancellationToken).ConfigureAwait(false);
        return await session.SendAsync(HttpMethod.Post, method, null, body, retryAll: false, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask<string?> ValidateSignatureAsync(IEnumerable<string> credentialsIds, string timestamp, string signature, string rawBody, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(timestamp);
        ArgumentException.ThrowIfNullOrWhiteSpace(signature);
        ArgumentNullException.ThrowIfNull(credentialsIds);

        if (!long.TryParse(timestamp, out long unixTimestamp))
        {
            return null;
        }

        var requestInstant = DateTimeOffset.FromUnixTimeSeconds(unixTimestamp);
        if (DateTimeOffset.UtcNow - requestInstant > SignatureValidityWindow)
        {
            return null;
        }

        foreach (string? credentialsId in credentialsIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string? signingSecret = await GetSigningSecretAsync(credentialsId, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(signingSecret))
            {
                continue;
            }

            string computed = ComputeSignature(signingSecret, timestamp, rawBody);
            if (string.Equals(computed, signature, StringComparison.Ordinal))
            {
                return credentialsId;
            }
        }

        return null;
    }

    private async ValueTask<string?> GetSigningSecretAsync(string credentialsId, CancellationToken cancellationToken)
    {
        Credentials credentials = await Credentials.GetByIdAsync(credentialsId, cancellationToken).ConfigureAwait(false) ?? throw new InvalidOperationException($"Credentials '{credentialsId}' not found.");

        return credentials.GetField("signing_secret")?.Trim();
    }

    private static string ComputeSignature(string signingSecret, string timestamp, string rawBody)
    {
        string baseString = $"v0:{timestamp}:{rawBody}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(signingSecret));
        byte[] hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(baseString));
        return $"v0={Convert.ToHexString(hash).ToLowerInvariant()}";
    }

    private static SlackMessageReceipt ReadMessageReceipt(JsonNode? answer)
    {
        string messageTimestamp = ConnectorJson.Text(answer?["ts"]) ?? string.Empty;
        return new SlackMessageReceipt(ConnectorJson.Text(answer?["channel"]) ?? string.Empty, messageTimestamp, messageTimestamp);
    }

    public sealed record SlackMessageReceipt(string ChannelId, string MessageTimestamp, string ThreadTimestamp);

    public sealed record SlackSearchResult(string? ChannelId, string? MessageTimestamp, string? ThreadTimestamp, string? UserId, string? Text);

}

internal static class SlackFormatting
{
    public static bool TryExtractReferencedRequestId(string? text, out Guid requestId)
    {
        requestId = Guid.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (string token in text.Split([' ', '\r', '\n', '\t', ',', ';', '[', ']', '(', ')'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            string candidate = token.Trim();
            if (candidate.StartsWith("request:", StringComparison.OrdinalIgnoreCase))
            {
                candidate = candidate["request:".Length..];
            }

            if (Guid.TryParse(candidate, out requestId))
            {
                return true;
            }
        }

        return false;
    }

    public static string BuildInteractionMessage(InteractionRequest request, string? mentionUsers)
    {
        var builder = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(mentionUsers))
        {
            _ = builder.AppendLine(mentionUsers.Trim());
            _ = builder.AppendLine();
        }

        // Delivered, not asked: the text alone. Nothing waits for a reply, so nothing asks for one.
        if (request.Operation == HumanInteractionOperation.Send)
        {
            string text = !string.IsNullOrWhiteSpace(request.Message) ? request.Message.Trim() : !string.IsNullOrWhiteSpace(request.Description) ? request.Description.Trim() : request.Title;
            return builder.Append(text).ToString().TrimEnd();
        }

        _ = builder.Append('*').Append(request.Title).AppendLine("*");

        if (!string.IsNullOrWhiteSpace(request.Description))
        {
            _ = builder.AppendLine(request.Description.Trim());
            _ = builder.AppendLine();
        }

        if (request.Fields.Count > 0)
        {
            _ = builder.AppendLine("Expected fields:");
            foreach (InteractionField field in request.Fields)
            {
                _ = builder.Append("• ").Append(field.Label).Append(" (").Append(field.Type).Append(field.Required ? ", required" : ", optional").AppendLine(")");
            }

            _ = builder.AppendLine();
        }

        _ = builder.Append("Request ID: ").AppendLine(request.Id.ToString());

        string? usageHint = BuildUsageHint(request);
        if (!string.IsNullOrWhiteSpace(usageHint))
        {
            _ = builder.AppendLine();
            _ = builder.AppendLine(usageHint);
        }

        if (request.Timeout is not null)
        {
            _ = builder.Append("Timeout: ").AppendLine(request.Timeout.ToString());
        }

        _ = builder.AppendLine();
        _ = builder.AppendLine("Reply directly in this thread to continue the workflow.");
        return builder.ToString().TrimEnd();
    }

    public static InteractionResponse? TryParseInteractionResponse(InteractionRequest request, InteractionChannelInboundMessage inboundMessage)
    {
        string? text = inboundMessage.Text?.Trim();
        return string.IsNullOrWhiteSpace(text) || request.Kind == InteractionKind.Notification
            ? null
            : request.Kind switch
            {
                InteractionKind.Input => BuildInputResponse(request, inboundMessage, text),
                InteractionKind.Approval => BuildApprovalResponse(request, inboundMessage, text),
                _ => BuildInputResponse(request, inboundMessage, text),
            };
    }

    private static InteractionResponse BuildInputResponse(InteractionRequest request, InteractionChannelInboundMessage inboundMessage, string text)
    {
        if (TryParseJsonObject(text, out Dictionary<string, object?>? jsonData, out InteractionOutcome? jsonOutcome))
        {
            return BuildResponse(request, inboundMessage, jsonOutcome ?? InteractionOutcome.Submitted, jsonData);
        }

        Dictionary<string, object?> data = TryParseKeyValueLines(text, request.Fields);
        if (data.Count == 0)
        {
            string targetField = request.Fields.FirstOrDefault()?.Name ?? "response";
            data[targetField] = text;
        }

        return BuildResponse(request, inboundMessage, InteractionOutcome.Submitted, data);
    }

    private static InteractionResponse? BuildApprovalResponse(InteractionRequest request, InteractionChannelInboundMessage inboundMessage, string text)
    {
        if (TryParseJsonObject(text, out Dictionary<string, object?>? jsonData, out InteractionOutcome? jsonOutcome))
        {
            return BuildResponse(request, inboundMessage, jsonOutcome ?? InteractionOutcome.Submitted, jsonData);
        }

        int firstSpace = text.IndexOf(' ');
        string command = (firstSpace >= 0 ? text[..firstSpace] : text).Trim().ToLowerInvariant();
        string remainder = firstSpace >= 0 ? text[(firstSpace + 1)..].Trim() : string.Empty;

        InteractionOutcome outcome = command switch
        {
            "approve" or "approved" or "ok" or "yes" => InteractionOutcome.Approved,
            "reject" or "rejected" or "no" => InteractionOutcome.Rejected,
            "revise" or "revised" => InteractionOutcome.Revised,
            "submit" or "submitted" => InteractionOutcome.Submitted,
            _ => InteractionOutcome.Submitted,
        };

        var data = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(remainder))
        {
            if (outcome == InteractionOutcome.Revised)
            {
                if (request.Fields.Any(f => string.Equals(f.Name, "revised_content", StringComparison.OrdinalIgnoreCase)))
                {
                    data["revised_content"] = remainder;
                }
                else if (request.Fields.Any(f => string.Equals(f.Name, "revised_arguments_json", StringComparison.OrdinalIgnoreCase)))
                {
                    data["revised_arguments_json"] = remainder;
                }
                else
                {
                    data["feedback"] = remainder;
                }
            }
            else if (request.Fields.Any(f => string.Equals(f.Name, "response", StringComparison.OrdinalIgnoreCase)))
            {
                data["response"] = remainder;
            }
            else
            {
                data["feedback"] = remainder;
            }
        }

        return BuildResponse(request, inboundMessage, outcome, data);
    }

    private static InteractionResponse BuildResponse(InteractionRequest request, InteractionChannelInboundMessage inboundMessage, InteractionOutcome outcome, IReadOnlyDictionary<string, object?> data) =>
        new()
        {
            RequestId = request.Id,
            Outcome = outcome,
            Data = data,
            Channel = inboundMessage.ChannelType,
            RespondedBy = inboundMessage.ExternalUserName ?? inboundMessage.ExternalUserId,
        };

    private static bool TryParseJsonObject(string text, out Dictionary<string, object?> data, out InteractionOutcome? outcome)
    {
        data = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        outcome = null;

        try
        {
            using var document = JsonDocument.Parse(text);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (string.Equals(property.Name, "outcome", StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String && Enum.TryParse<InteractionOutcome>(property.Value.GetString(), true, out InteractionOutcome parsedOutcome))
                {
                    outcome = parsedOutcome;
                    continue;
                }

                data[property.Name] = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.True => true,
                    JsonValueKind.False => false,
                    JsonValueKind.Number when property.Value.TryGetInt64(out long longValue) => longValue,
                    JsonValueKind.Number when property.Value.TryGetDouble(out double doubleValue) => doubleValue,
                    _ => property.Value.ToString(),
                };
            }

            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static Dictionary<string, object?> TryParseKeyValueLines(string text, IReadOnlyList<InteractionField> fields)
    {
        var allowedFields = fields.Select(field => field.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var data = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);

        foreach (string line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int separatorIndex = line.IndexOf(':');
            if (separatorIndex <= 0)
            {
                continue;
            }

            string key = line[..separatorIndex].Trim();
            string value = line[(separatorIndex + 1)..].Trim();
            if (!allowedFields.Contains(key))
            {
                continue;
            }

            data[key] = value;
        }

        return data;
    }

    private static string? BuildUsageHint(InteractionRequest request) =>
        request.Kind switch
        {
            InteractionKind.Approval => "Reply with `approve`, `reject <feedback>`, or `revise <updated content>`.",
            InteractionKind.Input when request.Fields.Count == 1 => $"Reply with the value for `{request.Fields[0].Name}`.",
            InteractionKind.Input => "Reply with JSON or `field: value` lines matching the expected fields.",
            _ => null,
        };
}
