using System.Collections.Concurrent;
using System.Text.Json;
using Agentivity.Infrastructure.Core;
using Agentivity.Infrastructure.Execution.History;
using Agentivity.Infrastructure.Options;
using Agentivity.Observability.Contracts.Events;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Agentivity.Infrastructure.Interactions;

public interface IInteractionRequestStore
{
    ValueTask SaveRequestAsync(InteractionRequest request, CancellationToken cancellationToken = default);

    ValueTask SaveResponseAsync(InteractionResponse response, CancellationToken cancellationToken = default);

    ValueTask<InteractionRequest?> GetRequestAsync(Guid requestId, CancellationToken cancellationToken = default);

    ValueTask<InteractionResponse?> GetResponseAsync(Guid requestId, CancellationToken cancellationToken = default);

    bool RemoveRequest(Guid requestId);

    /// <summary>Returns all pending requests (requests without a response).</summary>
    IReadOnlyList<InteractionRequest> GetPendingRequests();

    /// <summary>Returns all pending requests for a specific run.</summary>
    IReadOnlyList<InteractionRequest> GetPendingRequestsForRun(Guid runId);
}

/// <summary>
/// In-memory store for pending interaction requests and their responses, kept in the history of the workspace (its database) so that
/// requests survive app restarts — or in files where there is no database (a test). The files kept before are taken into the database
/// the first time.
/// Generic: usable by workflows, agents, teams or any run kind.
/// </summary>
public sealed class InteractionStore : IInteractionRequestStore, IExecutionHistoryPart
{
    // A question still waiting keeps its execution, however old: nothing not finished is cleaned.
    public bool Waits(string executionId, IReadOnlyCollection<string> runIds) =>
        _requests.Values.Any(r => !_responses.ContainsKey(r.Id) && (string.Equals(r.ExecutionId, executionId, StringComparison.OrdinalIgnoreCase) || runIds.Contains(r.RunId.ToString("D"), StringComparer.OrdinalIgnoreCase)));

    public ValueTask ForgetAsync(string executionId, IReadOnlyCollection<string> runIds, CancellationToken cancellationToken = default)
    {
        foreach (var request in _requests.Values.Where(r => string.Equals(r.ExecutionId, executionId, StringComparison.OrdinalIgnoreCase) || runIds.Contains(r.RunId.ToString("D"), StringComparer.OrdinalIgnoreCase)).ToList())
        {
            _responses.TryRemove(request.Id, out _);
            _requests.TryRemove(request.Id, out _);
            if (_history is null)
                DeleteRequestFile(request.Id);
        }
        return ValueTask.CompletedTask;
    }

    private readonly ConcurrentDictionary<Guid, InteractionRequest> _requests = new();
    private readonly ConcurrentDictionary<Guid, InteractionResponse> _responses = new();
    private readonly string _interactionsPath;
    private readonly ILogger<InteractionStore> _logger;
    private readonly IRunEventBus? _eventBus;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly IHistoryStore? _history;

    public InteractionStore(IOptions<WaitingRunStorageOptions> options, ILogger<InteractionStore> logger, IRunEventBus? eventBus = null, Agentivity.Infrastructure.Identity.IQuestionAskedNotice? asked = null, IHistoryStore? history = null)
    {
        _asked = asked;
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _eventBus = eventBus;
        _history = history;
        _interactionsPath = Path.Combine(PathResolver.Resolve(options.Value.StoragePath), "waitingforinput", "interactions");

        if (history is null)
            RestoreFromDisk();
        else
            // Once, as the store is made: the requests kept in files before go into the database, then all are read from it.
            RestoreFromHistoryAsync(history).GetAwaiter().GetResult();
    }

    private async Task RestoreFromHistoryAsync(IHistoryStore history)
    {
        HistoryTakeOver.RemoveOldAside(_interactionsPath, _logger);
        if (Directory.Exists(_interactionsPath))
        {
            var rows = new List<HistoryRow>();
            var unreadable = 0;
            foreach (var file in Directory.EnumerateFiles(_interactionsPath, "*.json", SearchOption.TopDirectoryOnly))
            {
                try
                {
                    var json = await File.ReadAllTextAsync(file).ConfigureAwait(false);
                    if (JsonSerializer.Deserialize<InteractionRequest>(json, SerializerOptions) is { } request)
                        rows.Add(RowOf(request, json));
                    else
                        unreadable++;
                }
                catch (Exception ex) when (ex is JsonException or IOException)
                {
                    unreadable++;
                    _logger.LogWarning(ex, "{File} could not be read as an interaction request: left in its folder", file);
                }
            }
            var fresh = await history.SaveManyAsync(rows, onlyNew: true).ConfigureAwait(false);
            _logger.LogInformation("Interaction requests: {Files} file(s) taken into the database, {New} new, {Unreadable} unreadable", rows.Count + unreadable, fresh, unreadable);
            if (unreadable == 0)
                HistoryTakeOver.Rename(_interactionsPath, _logger);
        }

        foreach (var row in await history.ListAsync(HistoryKinds.Question).ConfigureAwait(false))
            if (JsonSerializer.Deserialize<InteractionRequest>(row.Record, SerializerOptions) is { } request)
                _requests[request.Id] = request;
        if (!_requests.IsEmpty)
            _logger.LogInformation("Restored {Count} interaction requests from the database", _requests.Count);
    }

    private static HistoryRow RowOf(InteractionRequest request, string json) =>
        new(HistoryKinds.Question, request.Id.ToString("D"), request.ExecutionId, request.RunId == Guid.Empty ? null : request.RunId.ToString("D"), null, null, new DateTimeOffset(DateTime.SpecifyKind(request.CreatedAt, DateTimeKind.Utc)), DateTimeOffset.UtcNow, json);

    public async ValueTask SaveRequestAsync(InteractionRequest request, CancellationToken cancellationToken = default)
    {
        _requests[request.Id] = request;
        await PersistRequestAsync(request, cancellationToken).ConfigureAwait(false);

        if (request.RunId != Guid.Empty && _eventBus is not null)
            PublishInteractionEvent(request.RunId, RunEventKind.interaction_created, request.Id, request.ChannelType);

        // Asked to people by name: each is told where to answer it, without holding the run.
        if (_asked is not null)
        {
            var title = string.IsNullOrWhiteSpace(request.Title) ? request.Query ?? string.Empty : request.Title;
            foreach (var respondent in request.Respondents)
            {
                _ = Agentivity.Infrastructure.Hosting.InactivityCoordinator.Current.Run("question.notice", async () =>
                {
                    try
                    {
                        await _asked.AskedAsync(respondent, request.Id, title, null, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        _logger.LogWarning(ex, "{Respondent}, asked question {RequestId}, was not told", respondent, request.Id);
                    }
                }, CancellationToken.None);
            }
        }
    }

    private readonly Agentivity.Infrastructure.Identity.IQuestionAskedNotice? _asked;

    public ValueTask SaveResponseAsync(InteractionResponse response, CancellationToken cancellationToken = default)
    {
        _responses[response.RequestId] = response;

        if (_requests.TryGetValue(response.RequestId, out var request) && request.RunId != Guid.Empty && _eventBus is not null)
            PublishInteractionEvent(request.RunId, RunEventKind.interaction_resolved, request.Id, request.ChannelType);

        return ValueTask.CompletedTask;
    }

    public ValueTask<InteractionRequest?> GetRequestAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        _requests.TryGetValue(requestId, out var request);
        return ValueTask.FromResult(request);
    }

    public ValueTask<InteractionResponse?> GetResponseAsync(Guid requestId, CancellationToken cancellationToken = default)
    {
        _responses.TryGetValue(requestId, out var response);
        return ValueTask.FromResult(response);
    }

    public IReadOnlyList<InteractionRequest> GetPendingRequests() => _requests.Values.Where(r => !_responses.ContainsKey(r.Id)).ToList();

    public IReadOnlyList<InteractionRequest> GetPendingRequestsForRun(Guid runId) => _requests.Values.Where(r => r.RunId == runId && !_responses.ContainsKey(r.Id)).ToList();

    public bool RemoveRequest(Guid requestId)
    {
        var hadResponse = _responses.TryRemove(requestId, out _);
        var removed = _requests.TryRemove(requestId, out var request);

        DeleteRequestFile(requestId);

        if (removed && request is not null && !hadResponse && request.RunId != Guid.Empty && _eventBus is not null)
            PublishInteractionEvent(request.RunId, RunEventKind.interaction_cancelled, request.Id, request.ChannelType);

        return removed;
    }

    private void PublishInteractionEvent(Guid runId, RunEventKind kind, Guid requestId, string channelType)
    {
        try
        {
            _eventBus!.Publish(
                new RunEvent(RunId: runId.ToString("D"), DefinitionId: string.Empty, RunKind: RunKind.Unknown, Kind: kind, EventName: kind.ToString(), OccurredAtUtc: DateTimeOffset.UtcNow, Payload: new Dictionary<string, object?> { ["requestId"] = requestId, ["channelType"] = channelType })
            );
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to publish interaction event {Kind} for run {RunId}", kind, runId);
        }
    }

    private async ValueTask PersistRequestAsync(InteractionRequest request, CancellationToken cancellationToken)
    {
        try
        {
            if (_history is not null)
            {
                await _history.SaveAsync(RowOf(request, JsonSerializer.Serialize(request, SerializerOptions)), cancellationToken).ConfigureAwait(false);
                return;
            }
            Directory.CreateDirectory(_interactionsPath);
            var filePath = GetRequestFilePath(request.Id);
            await using var stream = File.Create(filePath);
            await JsonSerializer.SerializeAsync(stream, request, SerializerOptions, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to persist interaction request {RequestId} to disk", request.Id);
        }
    }

    private void DeleteRequestFile(Guid requestId)
    {
        if (_history is not null)
        {
            var history = _history;
            _ = Agentivity.Infrastructure.Hosting.InactivityCoordinator.Current.Run("question.forget", async () =>
            {
                try
                {
                    await history.DeleteAsync(HistoryKinds.Question, requestId.ToString("D")).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to delete interaction request {RequestId} from the database", requestId);
                }
            }, CancellationToken.None);
            return;
        }

        var filePath = GetRequestFilePath(requestId);
        if (File.Exists(filePath))
        {
            try
            {
                File.Delete(filePath);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to delete interaction request file {RequestId}", requestId);
            }
        }
    }

    private void RestoreFromDisk()
    {
        if (!Directory.Exists(_interactionsPath))
            return;

        var files = Directory.EnumerateFiles(_interactionsPath, "*.json", SearchOption.TopDirectoryOnly);
        var restored = 0;

        foreach (var filePath in files)
        {
            try
            {
                var json = File.ReadAllText(filePath);
                var request = JsonSerializer.Deserialize<InteractionRequest>(json, SerializerOptions);
                if (request is not null)
                {
                    _requests[request.Id] = request;
                    restored++;
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to restore interaction request from {Path}", filePath);
            }
        }

        if (restored > 0)
            _logger.LogInformation("Restored {Count} interaction requests from disk", restored);
    }

    private string GetRequestFilePath(Guid requestId) => Path.Combine(_interactionsPath, $"{requestId}.json");
}
