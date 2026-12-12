using Agentivity.Infrastructure.Identity;
using Agentivity.Domain.Execution;
using Agentivity.Host.Executions;
using Agentivity.Host.Runs;
using Agentivity.Infrastructure.Agentic;
using Agentivity.Infrastructure.Agentic.Agent;
using Agentivity.Infrastructure.Agentic.Team;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Interactions;
using Agentivity.Infrastructure.Interactions.Chat.Services;
using Agentivity.Infrastructure.Registry;
using Agentivity.Infrastructure.Repository;
using Agentivity.Infrastructure.Stores;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Observability.Contracts;
using Agentivity.Observability.Contracts.Events;
using ExecutionContext = Agentivity.Infrastructure.Execution.Executions.ExecutionContext;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Logging;
using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Execution.Executable;

namespace Agentivity.Host.Agentic;

/// <summary>
/// Session-scoped endpoints. A session groups one or more nested runs (workflow → team → agent)
/// under a single <see cref="RunContext.ExecutionId"/>.
/// <para>
/// Routes:
///   GET  /api/v1/executions?entityId={id}             — list executions for an entity (EPIC-execution-centric-api, Story 2).
///   GET  /api/v1/executions/{executionId}             — execution detail.
///   POST /api/v1/executions/{executionId}/respond     — deliver a HIL response to any pending request within a session.
///   GET  /api/v1/executions/{executionId}/hil/pending — list all pending HIL requests for a session.
/// </para>
/// <para>
/// For standalone agents, <c>RunId == ExecutionId</c> (since Story 1), so a multiturn
/// conversation collapses into a single execution entry. For team/workflow entities a run is
/// still 1:1 with an execution. Per-run technical detail (streaming, cancel, resume) remains on
/// <c>/api/v1/runs/{runId}/...</c>.
/// </para>
/// </summary>
/// <summary>The questions waiting for the caller (see <see cref="ExecutionsEndpoints.QuestionsOfCallerAsync"/>), for what lists them elsewhere.</summary>
internal sealed class CallerQuestions(IInteractionRequestStore interactions, IRepository<ExecutionContext, ExecutionRecord> executions, IRepository<RunContext, RunRecord> runs) : Agentivity.Infrastructure.Execution.ICallerQuestions
{
    public async Task<IReadOnlyList<string>> WaitingExecutionIdsAsync(HttpContext http, CancellationToken cancellationToken) =>
        [.. (await ExecutionsEndpoints.QuestionsOfCallerAsync(http, interactions, executions, runs, cancellationToken).ConfigureAwait(false)).Select(q => q.Execution.ExecutionId)];
}

internal static class ExecutionsEndpoints
{
    public static IEndpointRouteBuilder MapExecutionsApi(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var v1 = endpoints.MapV1();

        // GET /api/v1/executions?entityId={entityId}          — execution history for one entity.
        // GET /api/v1/executions?state=active&state=paused... — unscoped, by lifecycle state; backs
        //   the home page's "active & needs attention" panel. Reads real ExecutionRecords (the
        //   generic, kind-agnostic "one thing the user asked to run" concept) instead of RunRecords
        //   — unlike the entityId-scoped branch below, it never surfaces a team's internal
        //   member-agent child runs, and collapses a paused-then-resumed execution into one entry.
        v1.MapGet(
                "/executions",
                async ([FromQuery] string? entityId, [FromQuery] string[]? state, [FromQuery] string? entity, [FromQuery] string? userId, [FromQuery] string? keyId, [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] int? skip, [FromQuery] int? take, [FromServices] IRunRecordStore runRecordStore, [FromServices] IExecutionRecordStore executionStore, [FromServices] IExecutableResolver resolver, [FromServices] IInteractionRequestStore interactionStore, HttpContext http, CancellationToken ct) =>
                {
                    if (string.IsNullOrWhiteSpace(entityId))
                    {
                        var names = await EntityNamesAsync(resolver, ct).ConfigureAwait(false);
                        var states = state ?? [];
                        var reach = await Agentivity.Infrastructure.Identity.AppReach.OfAsync(http, ct).ConfigureAwait(false);
                        // Those of the spaces seen, and of them those the caller may reach: their own, unless they see the others'.
                        if (skip is < 0 || take is < 0)
                            return Results.BadRequest(new { error = "invalid_paging", message = "skip and take are 0 or more." });
                        // The state and the dates are looked for in the database; who started it, and who may see it, on what it gives.
                        var reached = (await executionStore.ListAsync(new ExecutionQuery(states, from, to), ct).ConfigureAwait(false))
                            .Where(r => SpaceScope.Shows(r.SpaceId) && ExecutionOwnership.MayReach(http.User, r.StartedBy, r.SpaceId, SpaceScope.AccessOf(http), r.Participants) && ShownByApp(reach, r.EntityId))
                            .Where(r => string.IsNullOrWhiteSpace(entity) || string.Equals(r.EntityId, entity.Trim(), StringComparison.Ordinal))
                            .Where(r => StartedByUser(r.StartedBy, userId, keyId))
                            .OrderByDescending(r => r.UpdatedAt)
                            .ToList();
                        // One page of them, newest first: all of them when no take is given.
                        var records = reached.Skip(skip ?? 0).Take(take ?? int.MaxValue).ToList();

                        // What tells two executions of the same thing apart: the question one waits on, why one failed.
                        var pending = interactionStore.GetPendingRequests();
                        var questions = new Dictionary<string, (string? Said, int Count)>(StringComparer.Ordinal);
                        var errors = new Dictionary<string, string?>(StringComparer.Ordinal);
                        foreach (var r in records)
                        {
                            if (r.State == "paused")
                            {
                                var runIds = new HashSet<string>(r.RunIds, StringComparer.OrdinalIgnoreCase);
                                if (r.CurrentRunId is { } current)
                                    runIds.Add(current);
                                var waiting = pending
                                    .Where(q => string.Equals(q.ExecutionId, r.ExecutionId, StringComparison.Ordinal) || runIds.Contains(q.RunId.ToString("D")))
                                    .OrderByDescending(q => q.CreatedAt)
                                    .ToList();
                                if (waiting.Count > 0)
                                {
                                    var latest = waiting[0];
                                    questions[r.ExecutionId] = (ExecutionSubject.Cut(new[] { latest.Query, latest.Message, latest.Description, latest.Title }.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t)), 140), waiting.Count);
                                }
                            }
                            else if (r.State == "failed" && r.CurrentRunId is { } failedRun)
                            {
                                errors[r.ExecutionId] = ExecutionSubject.Cut((await runRecordStore.GetAsync(failedRun, ct).ConfigureAwait(false))?.Error, 140);
                            }
                        }

                        return Results.Ok(
                            new
                            {
                                total = reached.Count,
                                skip = skip ?? 0,
                                take,
                                executions = records
                                    .Select(r => new
                                    {
                                        executionId = r.ExecutionId,
                                        entityId = r.EntityId,
                                        // The name of what runs, as it is now: null once it is deleted.
                                        entityName = r.EntityId is { } id ? names.GetValueOrDefault(id) : null,
                                        entityKind = r.EntityKind,
                                        state = r.State,
                                        createdAt = r.CreatedAt,
                                        updatedAt = r.UpdatedAt,
                                        spaceId = r.SpaceId,
                                        // What started it when it was not a person (a schedule: schedule:<id>).
                                        origin = r.Origin,
                                        startedBy = r.StartedBy?.Name,
                                        // Who started it: a person, a key, or a user of a key (then its key and its id in the app, as the app gave it).
                                        startedById = r.StartedBy?.Id,
                                        startedByKind = r.StartedBy is { } starter ? StarterKind(starter) : null,
                                        keyId = AppUserOf(r.StartedBy)?.KeyId,
                                        userId = AppUserOf(r.StartedBy)?.UserId,
                                        // "started" (theirs), "reply" or "read" (shared with them), or null (seen with a right to see others').
                                        participation = ParticipationOf(http, r.StartedBy, r.Participants),
                                        // What it is about, from what started it; the question it waits on (and how many); why it failed.
                                        // Its run now: where it is opened, on what it waits for.
                                        runId = r.CurrentRunId,
                                        // Its conversations, by channel (chat: its thread): where a message is posted into it.
                                        channels = r.Channels,
                                        subject = ExecutionSubject.Of(r.Input),
                                        question = questions.TryGetValue(r.ExecutionId, out var asked) ? asked.Said : null,
                                        questions = questions.TryGetValue(r.ExecutionId, out var counted) ? counted.Count : 0,
                                        error = errors.GetValueOrDefault(r.ExecutionId),
                                    }),
                            }
                        );
                    }

                    // Case-insensitive: EntityKind is stored as an enum's ToString() (e.g. "Workflow",
                    // "Agent", "Team" — see RunRecord.EntityKind), not the lowercase literal used
                    // here — a plain `==` against "agent"/"team"/"workflow" never matched anything,
                    // so this endpoint always fell through to the empty `entityKind: null` response
                    // regardless of how many runs actually existed for the entity.
                    var ownerRuns = await Agentivity.Infrastructure.Identity.AppReach.OpensAsync(http, entityId, ct).ConfigureAwait(false) ? await RunsSeenAsync(await runRecordStore.ListByOwnerAsync(entityId, ct).ConfigureAwait(false), executionStore, ct, http).ConfigureAwait(false) : [];
                    var agentRuns = ownerRuns.Where(r => string.Equals(r.EntityKind, "agent", StringComparison.OrdinalIgnoreCase)).ToList();
                    if (agentRuns.Count > 0)
                    {
                        return Results.Ok(
                            new
                            {
                                entityId,
                                entityKind = "agent",
                                total = agentRuns.Count,
                                executions = ExecutionsOf(agentRuns),
                            }
                        );
                    }

                    var teamRuns = ownerRuns.Where(r => string.Equals(r.EntityKind, "team", StringComparison.OrdinalIgnoreCase)).ToList();
                    if (teamRuns.Count > 0)
                    {
                        return Results.Ok(
                            new
                            {
                                entityId,
                                entityKind = "team",
                                total = teamRuns.Count,
                                executions = ExecutionsOf(teamRuns),
                            }
                        );
                    }

                    var workflowRuns = ownerRuns.Where(r => string.Equals(r.EntityKind, "workflow", StringComparison.OrdinalIgnoreCase)).ToList();
                    if (workflowRuns.Count > 0)
                    {
                        return Results.Ok(
                            new
                            {
                                entityId,
                                entityKind = "workflow",
                                total = workflowRuns.Count,
                                executions = ExecutionsOf(workflowRuns),
                            }
                        );
                    }

                    return Results.Ok(
                        new
                        {
                            entityId,
                            entityKind = (string?)null,
                            total = 0,
                            executions = Array.Empty<object>(),
                        }
                    );
                }
            )
            .WithName("ListExecutionsByEntity")
            .WithExamples(response: """{"entityId":"b7c1d2e3-0000-4a5b-8c9d-0e1f2a3b4c5d","entityKind":"workflow","total":1,"executions":[{"executionId":"2841a6a9-c029-4d4a-a890-1aa4173d5e52","runId":"e55d3490-74f6-4e14-8d0f-f8ab80ee4301","state":"completed","createdAt":"2026-11-23T10:45:28.16+00:00","updatedAt":"2026-11-23T10:45:40.80+00:00","completedAt":"2026-11-23T10:45:40.80+00:00","error":null}]}""")
            .WithSummary("List execution history for any entity (agent, team, workflow)")
            .ForApps(Agentivity.Infrastructure.Identity.AppAccess.TheirList)
            .WithTags("Executions");

        // GET /api/v1/executions/{executionId}
        v1.MapGet(
                "/executions/{executionId}",
                async (string executionId, [FromServices] IExecutionRecordStore executionStore, [FromServices] IRepository<RunContext, RunRecord> runRepository, CancellationToken ct) =>
                {
                    // Try ExecutionStore first (new — includes channel info).
                    var execution = await executionStore.GetAsync(executionId, ct).ConfigureAwait(false);
                    if (execution is not null)
                    {
                        return Results.Ok(
                            new
                            {
                                executionId = execution.ExecutionId,
                                entityId = execution.EntityId,
                                entityKind = execution.EntityKind,
                                state = execution.State,
                                channels = execution.Channels,
                                // Its stream (/api/v1/streams/{streamId}/events): a conversation opened again follows it from there.
                                streamId = execution.StreamId,
                                currentRunId = execution.CurrentRunId,
                                runIds = execution.RunIds,
                                createdAt = execution.CreatedAt,
                                updatedAt = execution.UpdatedAt,
                            }
                        );
                    }

                    // Fall through to legacy lookup (by runId).
                    var legacyFound = await runRepository.FindAsync(executionId, ct).ConfigureAwait(false);
                    var agent = legacyFound;
                    if (agent is not null && agent.Kind.ToString().ToLowerInvariant() == "agent")
                    {
                        var agentProgress = agent.Payload is { } agentPayload ? AgentProgress.FromRecord(agentPayload) : null;
                        return Results.Ok(
                            new
                            {
                                executionId = agent.RunId,
                                entityKind = "agent",
                                state = agent.Status.ToString().ToLowerInvariant(),
                                createdAt = agent.CreatedAt,
                                completedAt = agent.CompletedAt,
                                content = agentProgress?.Content,
                                error = agent.Error,
                            }
                        );
                    }

                    var team = legacyFound;
                    if (team is not null && team.Kind.ToString().ToLowerInvariant() == "team")
                    {
                        var teamProgress = team.Payload is { } teamPayload ? TeamProgress.FromRecord(teamPayload) : null;
                        return Results.Ok(
                            new
                            {
                                executionId = team.RunId,
                                entityKind = "team",
                                state = team.Status.ToString().ToLowerInvariant(),
                                createdAt = team.CreatedAt,
                                completedAt = team.CompletedAt,
                                content = teamProgress is null ? null : Agentivity.Infrastructure.Agentic.Team.TeamAnswer.Of(teamProgress),
                                error = team.Error,
                            }
                        );
                    }

                    var workflow = legacyFound;
                    if (workflow is not null && workflow.Kind.ToString().ToLowerInvariant() == "workflow")
                    {
                        return Results.Ok(
                            new
                            {
                                executionId,
                                entityKind = "workflow",
                                state = workflow.Status.ToString().ToLowerInvariant(),
                                createdAt = workflow.CreatedAt,
                                completedAt = workflow.CompletedAt,
                                content = (string?)null,
                                error = workflow.Error,
                            }
                        );
                    }

                    return Results.NotFound(new { error = $"Execution '{executionId}' not found." });
                }
            )
            .WithName("GetExecution")
            .WithExamples(response: """{"executionId":"2841a6a9-c029-4d4a-a890-1aa4173d5e52","entityId":"b7c1d2e3-0000-4a5b-8c9d-0e1f2a3b4c5d","entityKind":"workflow","state":"paused","channels":{},"streamId":"6180124f-3a83-42c8-8ea3-4ebed5bd592b","currentRunId":"e55d3490-74f6-4e14-8d0f-f8ab80ee4301","runIds":["e55d3490-74f6-4e14-8d0f-f8ab80ee4301"],"createdAt":"2026-11-23T10:45:28.15+00:00","updatedAt":"2026-11-23T10:45:28.69+00:00"}""")
            .WithSummary("Get execution detail for any entity kind (agent, team, workflow)")
            .ForApps(Agentivity.Infrastructure.Identity.AppAccess.ItsExecution)
            .WithTags("Executions");

        // POST /api/v1/executions/{executionId}/respond
        // The one way to answer a question of an execution, whatever the channel it was asked through: the answer names
        // its question (several can wait at once), and the backend finds the run that asked it. No runId is needed.
        v1.MapPost(
                "/executions/{executionId}/respond",
                async (string executionId, SessionHilRespondRequest body, [FromServices] IInteractionRequestStore interactionStore, [FromServices] ChatService chatService, [FromServices] IRepository<ExecutionContext, ExecutionRecord>? executions, [FromServices] Agentivity.Infrastructure.Identity.MonthlyRuns? monthlyRuns, HttpContext http, CancellationToken ct) =>
                {
                    // The values of the answer, each with its type: read strictly, a value of another type is refused, never converted.
                    Agentivity.Domain.Arguments.TypedValues? values = null;
                    if (body?.Values is { ValueKind: not (System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined) } written)
                    {
                        try
                        {
                            values = Agentivity.Domain.Arguments.TypedValueJson.DeserializeValues(written.GetRawText());
                        }
                        catch (Agentivity.Domain.Arguments.TypedValueException e)
                        {
                            return ApiEndpointHelpers.ApiValidationError(code: "values_invalid", userMessage: e.Message, detail: "Each value is written {\"type\": …, \"value\": …}, by name.");
                        }
                    }

                    if (string.IsNullOrWhiteSpace(body?.Response) && values is not { Count: > 0 })
                        return ApiEndpointHelpers.ApiValidationError(code: "response_required", userMessage: "A response is required.", detail: "The 'response' field, or the 'values' of the answer, must be given.");

                    if (body.RequestId is not Guid requestId)
                        return ApiEndpointHelpers.ApiValidationError(code: "request_id_required", userMessage: "Say which question this answers: a requestId is required.", detail: "The 'requestId' field must name a question of the execution (see /executions/{executionId}/hil/pending).");

                    var question = await interactionStore.GetRequestAsync(requestId, ct).ConfigureAwait(false);
                    if (question is null || !BelongsTo(question, executionId))
                        return ApiEndpointHelpers.ApiNotFound(code: "question_not_found", userMessage: "This question was not found in this execution.", detail: $"Request '{requestId}' is not a question of execution '{executionId}'.");

                    // The first answer wins: who answered after is told who it was, and when.
                    if (await interactionStore.GetResponseAsync(requestId, ct).ConfigureAwait(false) is { } first)
                    {
                        var by = string.IsNullOrWhiteSpace(first.RespondedBy) ? "someone" : first.RespondedBy;
                        return ApiEndpointHelpers.ApiConflictError(code: "already_answered", userMessage: $"This question has already been answered by {by} at {first.RespondedAt:HH:mm} (UTC).", detail: $"Request '{requestId}' already has a response.", context: new { answeredBy = first.RespondedBy, answeredAt = first.RespondedAt });
                    }

                    var execution = executions is null ? null : await executions.FindAsync(executionId, ct).ConfigureAwait(false);
                    // A question asked to a person is theirs to answer only; another, who may reply in the conversation.
                    var (mayAnswer, askedTo) = await MayAnswerAsync(http, question, execution, ct).ConfigureAwait(false);
                    if (!mayAnswer)
                    {
                        return askedTo.Count > 0 && ExecutionOwnership.MayReach(http.User, execution?.StartedBy, execution?.SpaceId, SpaceScope.AccessOf(http), execution?.Participants)
                            ? Results.Json(new { error = "asked_to_another", message = $"This question is asked to {string.Join(", ", askedTo.Select(a => a.Name))}: only they answer it." }, statusCode: StatusCodes.Status403Forbidden)
                            : ApiEndpointHelpers.ApiNotFound(code: "question_not_found", userMessage: "This question was not found in this execution.", detail: $"Request '{requestId}' is not a question of execution '{executionId}'.");
                    }

                    // The values answer what the question asks: its fields, of their types, the required ones given.
                    if (values is { Count: > 0 } && Agentivity.Infrastructure.Interactions.InteractionAnswers.WhyNot(question, values) is { } wrong)
                        return ApiEndpointHelpers.ApiValidationError(code: "answer_type_mismatch", userMessage: wrong, detail: "Each value is one of the fields of the question, of the type that field asks for.");

                    // Its execution is over (completed, failed, stopped or closed): nothing would take the answer up.
                    if (execution is not null && !ExecutionContext.MayWait(execution.State))
                        return ExecutionService.Ended(execution);

                    var (authorId, authorName) = AuthorOf(Agentivity.Infrastructure.Identity.Caller.From(http.User), body.AuthorName);
                    // The values given are the conversation's: every member of a team is given them as they are (the photo asked for by
                    // one is seen by the one who inspects it).
                    if (values is { Count: > 0 } && execution is not null)
                        execution.AddValues(values);

                    var said = string.IsNullOrWhiteSpace(body!.Response) ? Agentivity.Infrastructure.Interactions.InteractionAnswers.TextOf(values!, question.Fields) : body.Response;
                    var answer = new ChatMessageRequest(Text: said, Values: values, AuthorType: "user", AuthorId: authorId, AuthorName: authorName, Metadata: string.Equals(body.Source, "widget", StringComparison.OrdinalIgnoreCase) ? new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["interaction.source"] = "widget" } : null, Outcome: body.Outcome);
                    var result = await chatService.AnswerAsync(question, answer, ct).ConfigureAwait(false);

                    if (!result.Resumed.IsSuccess)
                        return Results.Problem(result.Resumed.Error, statusCode: 422);

                    if (execution is not null)
                        await ExecutionJobs.NoteAnswerAsync(execution, monthlyRuns, ct).ConfigureAwait(false);

                    return Results.Ok(
                        new
                        {
                            executionId,
                            runId = question.RunId,
                            requestId = question.Id,
                            threadId = result.Thread.Id,
                            messageId = result.Message.Id,
                            state = "resumed",
                        }
                    );
                }
            )
            .WithName("RespondToExecutionHil")
            .WithExamples(request: """{"requestId":"82247023-da44-4042-91d9-879502ac7286","response":"Approved, go on"}""", response: """{"executionId":"2841a6a9-c029-4d4a-a890-1aa4173d5e52","runId":"e55d3490-74f6-4e14-8d0f-f8ab80ee4301","requestId":"82247023-da44-4042-91d9-879502ac7286","threadId":"6c37b698-ea75-490a-8684-c2a0c621688d","messageId":"c2df070b-2dd0-4012-b5fa-f30e389817ee","state":"resumed"}""")
            .Fails(400, "response_required", "Neither a response nor values are given.")
            .Fails(400, "values_invalid", "A value is not written {\"type\": …, \"value\": …}, or its value is not of its type.")
            .Fails(400, "answer_type_mismatch", "A value is not a field of the question, is not of the type its field asks for, or a required field is missing.")
            .Fails(400, "request_id_required", "No requestId says which question this answers (see the pending questions).")
            .Fails(403, "asked_to_another", "The question is asked to someone else: only they answer it.")
            .Fails(404, "question_not_found", "The question is not one of this execution.")
            .Fails(409, "already_answered", "The question has already been answered.")
            .Fails(409, "execution_ended", "The execution is closed.")
            .WithSummary("Deliver a human-in-the-loop response to any pending request within an execution")
            .ForApps(Agentivity.Infrastructure.Identity.AppAccess.ItsExecution)
            .AnsweredByOthers()
            .WithTags("Executions");

        // GET /api/v1/executions/{executionId}/hil/pending
        v1.MapGet(
                "/executions/{executionId}/hil/pending",
                async (string executionId, [FromServices] IInteractionRequestStore interactionStore, [FromServices] IRepository<ExecutionContext, ExecutionRecord>? executions, HttpContext http, CancellationToken ct) =>
                {
                    var execution = executions is null ? null : await executions.FindAsync(executionId, ct).ConfigureAwait(false);
                    // An execution that is over waits for no answer, whatever its questions still say.
                    List<InteractionRequest> pending = execution is not null && !ExecutionContext.MayWait(execution.State) ? []
                        : interactionStore.GetPendingRequests().Where(r => string.Equals(r.ExecutionId, executionId, StringComparison.OrdinalIgnoreCase) || string.Equals(r.RunId.ToString("D"), executionId, StringComparison.OrdinalIgnoreCase)).ToList();
                    var requests = new List<object>();
                    foreach (var r in pending)
                    {
                        var (mayAnswer, askedTo) = await MayAnswerAsync(http, r, execution, ct).ConfigureAwait(false);
                        requests.Add(new
                        {
                            requestId = r.Id,
                            runId = r.RunId,
                            agentId = r.NodeId,
                            title = r.Title,
                            description = r.Description,
                            question = r.Query,
                            fields = r.Fields,
                            createdAt = r.CreatedAt,
                            // Who answers it when it is asked to people of the instance (the first of them, and all of them), and whether
                            // the caller may.
                            askedTo = askedTo.Count == 0 ? null : new { personId = askedTo[0].Id, name = askedTo[0].Name },
                            assignees = askedTo.Select(a => new { personId = a.Id, name = a.Name }),
                            toEveryone = askedTo.Count == 0 && execution is not null && ExecutionOwnership.NobodyBehind(execution.StartedBy, execution.Origin),
                            mayAnswer,
                        });
                    }
                    return Results.Ok(new { executionId, count = requests.Count, requests });
                }
            )
            .WithName("GetPendingExecutionHil")
            .WithExamples(response: """{"executionId":"2841a6a9-c029-4d4a-a890-1aa4173d5e52","count":1,"requests":[{"requestId":"82247023-da44-4042-91d9-879502ac7286","runId":"e55d3490-74f6-4e14-8d0f-f8ab80ee4301","agentId":"ask_step_1","title":"Approve the payment of 1,200 EUR?","description":null,"question":null,"fields":[],"createdAt":"2026-11-23T10:45:28.65Z","askedTo":null,"mayAnswer":true}]}""")
            .WithSummary("List all pending HIL requests for an execution")
            .ForApps(Agentivity.Infrastructure.Identity.AppAccess.ItsExecution)
            .WithTags("Executions");

        // GET /api/v1/executions/{executionId}/threads
        v1.MapGet(
                "/executions/{executionId}/threads",
                async (string executionId, [FromServices] ChatService interactionThreadService, CancellationToken ct) =>
                {
                    var threads = await interactionThreadService.ListThreadsByExecutionAsync(executionId, ct).ConfigureAwait(false);
                    return Results.Ok(
                        threads.Select(t => new
                        {
                            threadId = t.Id,
                            runId = t.RunId,
                            executionId = t.ExecutionId,
                            title = t.Title,
                            isDefault = t.IsDefault,
                            status = t.Status.ToString(),
                            createdAt = t.CreatedAt,
                            updatedAt = t.UpdatedAt,
                        })
                    );
                }
            )
            .WithName("ListExecutionThreads")
            .WithExamples(response: """[{"threadId":"6c37b698-ea75-490a-8684-c2a0c621688d","runId":"e55d3490-74f6-4e14-8d0f-f8ab80ee4301","executionId":"2841a6a9-c029-4d4a-a890-1aa4173d5e52","title":"Main","isDefault":true,"status":"Open","createdAt":"2026-11-23T10:45:28.42+00:00","updatedAt":"2026-11-23T10:45:28.65+00:00"}]""")
            .WithSummary("List all interaction threads across all runs in an execution (session)")
            .ForApps(Agentivity.Infrastructure.Identity.AppAccess.ItsExecution)
            .WithTags("Executions");

        // GET /api/v1/executions/{executionId}/threads/{threadId}/messages
        v1.MapGet(
                "/executions/{executionId}/threads/{threadId:guid}/messages",
                async (string executionId, Guid threadId, [FromServices] ChatService interactionThreadService, CancellationToken ct) =>
                {
                    try
                    {
                        var messages = await interactionThreadService.ListMessagesByExecutionThreadAsync(executionId, threadId, ct).ConfigureAwait(false);
                        return Results.Ok(
                            messages.Select(m => new
                            {
                                messageId = m.Id,
                                threadId = m.ThreadId,
                                runId = m.RunId,
                                authorType = m.AuthorType.ToString(),
                                authorId = m.AuthorId,
                                authorName = m.AuthorName,
                                text = m.Text,
                                createdAt = m.CreatedAt,
                                updatedAt = m.UpdatedAt,
                                metadata = m.Metadata,
                            })
                        );
                    }
                    catch (KeyNotFoundException ex)
                    {
                        return Results.NotFound(new { error = ex.Message });
                    }
                }
            )
            .WithName("ListExecutionThreadMessages")
            .WithExamples(response: """[{"messageId":"c2df070b-2dd0-4012-b5fa-f30e389817ee","threadId":"6c37b698-ea75-490a-8684-c2a0c621688d","runId":"e55d3490-74f6-4e14-8d0f-f8ab80ee4301","authorType":"User","authorId":null,"authorName":null,"text":"Hello","createdAt":"2026-11-23T10:45:28.44+00:00","updatedAt":null,"metadata":{}}]""")
            .WithSummary("List messages in a thread, validated to belong to the execution")
            .ForApps(Agentivity.Infrastructure.Identity.AppAccess.ItsExecution)
            .WithTags("Executions");

        // POST /api/v1/executions/{executionId}/threads/{threadId}/messages
        // A person writes in the conversation of an execution. To answer a question, /respond names it.
        v1.MapPost(
                "/executions/{executionId}/threads/{threadId:guid}/messages",
                async (string executionId, Guid threadId, ExecutionMessageRequest body, [FromServices] ChatService chatService, [FromServices] IRepository<ExecutionContext, ExecutionRecord>? executions, [FromServices] IRepository<RunContext, RunRecord>? runRepository, HttpContext http, CancellationToken ct) =>
                {
                    if (string.IsNullOrWhiteSpace(body?.Text))
                        return ApiEndpointHelpers.ApiValidationError(code: "text_required", userMessage: "A message is required.", detail: "The 'text' field must not be empty.");

                    // Nothing reads a message written while a turn goes on, or in a closed conversation: it is refused, not lost.
                    if (executions is not null && await executions.FindAsync(executionId, ct).ConfigureAwait(false) is { } execution)
                    {
                        if (execution.State == ExecutionContext.Closed)
                            return ExecutionService.Ended(execution);
                        if (execution.CurrentRunId is { } runId && runRepository is not null && await runRepository.FindAsync(runId, ct).ConfigureAwait(false) is { Status: Agentivity.Domain.Run.RunStatus.Pending or Agentivity.Domain.Run.RunStatus.Running })
                            return ExecutionService.Busy(execution);
                    }

                    var thread = await chatService.GetThreadAsync(threadId, ct).ConfigureAwait(false);
                    if (thread is null || !string.Equals(thread.ExecutionId, executionId, StringComparison.OrdinalIgnoreCase))
                        return ApiEndpointHelpers.ApiNotFound(code: "thread_not_found", userMessage: "This conversation was not found in this execution.", detail: $"Thread '{threadId}' is not a conversation of execution '{executionId}'.");

                    // The last run has ended and the conversation has not: the message goes on in a new turn, as through POST /executions.
                    if (executions is not null && await executions.FindAsync(executionId, ct).ConfigureAwait(false) is { CurrentRunId: { } lastRunId } going && runRepository is not null && await runRepository.FindAsync(lastRunId, ct).ConfigureAwait(false) is { HasEnded: true })
                        return await GoOnAsync(http, going, body.Text, executions, runRepository, ct).ConfigureAwait(false);

                    var (authorId, authorName) = AuthorOf(Agentivity.Infrastructure.Identity.Caller.From(http.User), body.AuthorName);
                    var result = await chatService.PostMessageAsync(threadId, new ChatMessageRequest(Text: body.Text, AuthorType: "user", AuthorId: authorId, AuthorName: authorName, Metadata: null), ct).ConfigureAwait(false);
                    return Results.Ok(
                        new
                        {
                            executionId,
                            threadId = result.Thread.Id,
                            messageId = result.Message.Id,
                            interactionRequestId = result.Interaction?.RequestId,
                        }
                    );
                }
            )
            .WithName("PostExecutionThreadMessage")
            .WithExamples(request: """{"text":"And the invoices of November?"}""", response: """{"executionId":"2841a6a9-c029-4d4a-a890-1aa4173d5e52","threadId":"6c37b698-ea75-490a-8684-c2a0c621688d","messageId":"c2df070b-2dd0-4012-b5fa-f30e389817ee","interactionRequestId":"82247023-da44-4042-91d9-879502ac7286"}""")
            .Fails(409, "execution_ended", "The execution is closed.")
            .WithSummary("Write a message in a conversation of an execution")
            .ForApps(Agentivity.Infrastructure.Identity.AppAccess.ItsExecution)
            .ForParticipants(ExecutionAct.Reply)
            .WithTags("Executions");

        // ── POST /api/v1/executions ──────────────────────────────────────────
        // Primary entry point: start a new execution (creates a run internally).
        v1.MapPost(
                "/executions",
                async (
                    StartExecutionRequest body,
                    [FromServices] Agentivity.Host.Executions.ExecutionService executionService,
                    [FromServices] IExecutableResolver resolver,
                    [FromServices] IRunEventBus eventBus,
                    [FromServices] ITeamEngine? teamEngine,
                    [FromServices] IAgenticRepository catalogue,
                    [FromServices] WorkflowEngine? workflowEngine,
                    [FromServices] IRepository<ExecutionContext, ExecutionRecord> executionRepository,
                    [FromServices] ILoggerFactory loggerFactory,
                    [FromServices] IRepository<RunContext, RunRecord>? runRepository,
                    HttpContext http,
                    CancellationToken ct
                ) => await AppStartRefusalAsync(http, body, executionRepository, ct) ?? await GateRefusalAsync(http, body, ct) ?? await executionService.StartAsync(body, resolver, eventBus, teamEngine, catalogue, workflowEngine, executionRepository, loggerFactory, ct, runRepository, Agentivity.Infrastructure.Identity.Caller.From(http.User), reachingAs: http.User)
            )
            .WithName("StartExecution")
            .WithExamples(request: """{"entityId":"b7c1d2e3-0000-4a5b-8c9d-0e1f2a3b4c5d","input":"Check the invoices of October","inputs":{"month":"2026-10"}}""", response: """{"executionId":"2841a6a9-c029-4d4a-a890-1aa4173d5e52","streamId":"6180124f-3a83-42c8-8ea3-4ebed5bd592b","runId":"e55d3490-74f6-4e14-8d0f-f8ab80ee4301","entityId":"b7c1d2e3-0000-4a5b-8c9d-0e1f2a3b4c5d","entityKind":"workflow","state":"active","createdAt":"2026-11-23T10:45:28.17+00:00","streamUrl":"/api/v1/streams/6180124f-3a83-42c8-8ea3-4ebed5bd592b/events"}""", status: 202)
            .Fails(400, "entity_id_required", "No entityId was given.")
            .Fails(404, "entity_not_found", "There is no agent, team or workflow with this id, or the caller may not start it.")
            .Fails(409, "execution_busy", "The execution named (executionId) still runs: send the next message once its run has ended.")
            .Fails(409, "execution_ended", "The execution named (executionId) is closed.")
            .Fails(403, "key_solution", "The key does not open this agent, team or workflow.")
            .Fails(429, "too_many_starts", "The user of a key started too many conversations this minute (Retry-After says when to try again).")
            .Fails(429, "demo_day_full", "A demo started all the conversations it may today.")
            .WithSummary("Start a new execution (workflow, agent, or team)")
            .ForApps(Agentivity.Infrastructure.Identity.AppAccess.StartsWhatItOpens)
            .WithTags("Executions");

        // ── POST /api/v1/executions/{executionId}/close ──────────────────────
        // A conversation ends only on purpose: from here a message answers 409 execution_ended.
        v1.MapPost(
                "/executions/{executionId}/close",
                async (string executionId, HttpContext http, [FromServices] IRepository<ExecutionContext, ExecutionRecord> executions, [FromServices] IRepository<RunContext, RunRecord> runRepository, CancellationToken ct) =>
                {
                    var execution = await executions.FindAsync(executionId, ct).ConfigureAwait(false);
                    if (execution is null)
                        return Results.NotFound(new { error = $"Execution '{executionId}' not found." });
                    if (execution.CurrentRunId is { } runId && await runRepository.FindAsync(runId, ct).ConfigureAwait(false) is { Status: Agentivity.Domain.Run.RunStatus.Pending or Agentivity.Domain.Run.RunStatus.Running })
                        return ExecutionService.Busy(execution);
                    execution.SetState(ExecutionContext.Closed);
                    await executions.AddAsync(execution, ct).ConfigureAwait(false);
                    http.RequestServices.GetService<Agentivity.Infrastructure.Execution.IConversationChanges>()?.Changed();
                    return Results.Ok(new { executionId, state = execution.State });
                }
            )
            .WithName("CloseExecution")
            .WithExamples(response: """{"executionId":"2841a6a9-c029-4d4a-a890-1aa4173d5e52","state":"closed"}""")
            .Fails(409, "execution_busy", "Its run still works: cancel it, or wait for its end.")
            .WithSummary("Close a conversation: nothing goes on in it any more")
            .ForApps(Agentivity.Infrastructure.Identity.AppAccess.ItsExecution)
            .WithTags("Executions");

        // ── POST /api/v1/executions/{executionId}/cancel ─────────────────────
        v1.MapPost(
                "/executions/{executionId}/cancel",
                async (string executionId, [FromServices] Agentivity.Host.Executions.ExecutionClosing closing, CancellationToken ct) =>
                {
                    // Every run of it, every question it waits on (its members' too), and its state in memory as on disk: written to the
                    // record alone, it said "cancelled" while the execution in memory still waited, and its questions stayed listed.
                    var cancel = await closing.CancelAsync(executionId, ct).ConfigureAwait(false);
                    return cancel.Outcome switch
                    {
                        Agentivity.Host.Executions.ExecutionCancelOutcome.NotFound => Results.NotFound(new { error = $"Execution '{executionId}' not found." }),
                        Agentivity.Host.Executions.ExecutionCancelOutcome.AlreadyEnded => StateConflict(executionId, "cancelled", cancel.State),
                        _ => Results.Ok(new { executionId, state = "cancelled" }),
                    };
                }
            )
            .WithName("CancelExecution")
            .WithExamples(response: """{"executionId":"2841a6a9-c029-4d4a-a890-1aa4173d5e52","state":"cancelled"}""")
            .Fails(409, StateConflictCode, "Its runs have all ended already: nothing was changed, and the answer says its state.")
            .WithSummary("Cancel the active run of an execution")
            .ForApps(Agentivity.Infrastructure.Identity.AppAccess.ItsExecution)
            .WithTags("Executions");

        // ── POST /api/v1/executions/{executionId}/pause ──────────────────────
        v1.MapPost(
                "/executions/{executionId}/pause",
                async (string executionId, [FromServices] IExecutionRecordStore executionStore, [FromServices] IRepository<RunContext, RunRecord> runRepository, [FromServices] ITeamEngine? teamEngine, [FromServices] Agentivity.Infrastructure.Interactions.DurableRunService? durable, CancellationToken ct) =>
                {
                    var execution = await executionStore.GetAsync(executionId, ct).ConfigureAwait(false);
                    if (execution is null)
                        return Results.NotFound(new { error = $"Execution '{executionId}' not found." });
                    // "paused" is written only when its run paused, or, with no run known, while it still goes on: an execution
                    // whose run had ended said "paused" for ever, and the cleanup never took it.
                    var ctx = string.IsNullOrEmpty(execution.CurrentRunId) ? null : await runRepository.FindAsync(execution.CurrentRunId, ct).ConfigureAwait(false);
                    if (ctx is not null ? !await Agentivity.Host.Runs.RunPausing.PauseAsync(ctx, durable, runRepository, teamEngine, ct).ConfigureAwait(false) : !ExecutionContext.MayWait(execution.State))
                        return StateConflict(executionId, "paused", ctx is null ? execution.State : ExecutionContext.StateOf(ctx.Status));
                    await executionStore.SaveAsync(execution with { State = "paused", UpdatedAt = DateTimeOffset.UtcNow }, ct).ConfigureAwait(false);
                    return Results.Ok(new { executionId, state = "paused" });
                }
            )
            .WithName("PauseExecution")
            .Fails(409, StateConflictCode, "Its run cannot pause in its state (ended, already paused…): nothing was changed, and the answer says its state.")
            .WithSummary("Pause the active run of an execution")
            .WithTags("Executions");

        // ── POST /api/v1/executions/{executionId}/unpause ────────────────────
        v1.MapPost(
                "/executions/{executionId}/unpause",
                async (string executionId, [FromServices] IExecutionRecordStore executionStore, [FromServices] IRepository<RunContext, RunRecord> runRepository, [FromServices] ITeamEngine? teamEngine, [FromServices] Agentivity.Infrastructure.Interactions.DurableRunService? durable, CancellationToken ct) =>
                {
                    var execution = await executionStore.GetAsync(executionId, ct).ConfigureAwait(false);
                    if (execution is null)
                        return Results.NotFound(new { error = $"Execution '{executionId}' not found." });
                    var ctx = string.IsNullOrEmpty(execution.CurrentRunId) ? null : await runRepository.FindAsync(execution.CurrentRunId, ct).ConfigureAwait(false);
                    if (ctx is not null ? !await Agentivity.Host.Runs.RunPausing.UnpauseAsync(ctx, durable, runRepository, teamEngine, ct).ConfigureAwait(false) : !ExecutionContext.MayWait(execution.State))
                        return StateConflict(executionId, "taken up", ctx is null ? execution.State : ExecutionContext.StateOf(ctx.Status));
                    await executionStore.SaveAsync(execution with { State = "active", UpdatedAt = DateTimeOffset.UtcNow }, ct).ConfigureAwait(false);
                    return Results.Ok(new { executionId, state = "running" });
                }
            )
            .WithName("UnpauseExecution")
            .Fails(409, StateConflictCode, "Its run is not paused (ended, going on…): nothing was changed, and the answer says its state.")
            .WithSummary("Unpause the active run of an execution")
            .WithTags("Executions");

        // ── GET /api/v1/executions/{executionId}/status ──────────────────────
        v1.MapGet(
                "/executions/{executionId}/status",
                async (string executionId, [FromServices] IExecutionRecordStore executionStore, [FromServices] IRepository<RunContext, RunRecord> runRepository, CancellationToken ct) =>
                {
                    var execution = await executionStore.GetAsync(executionId, ct).ConfigureAwait(false);
                    if (execution is null)
                        return Results.NotFound(new { error = $"Execution '{executionId}' not found." });
                    var entry = string.IsNullOrEmpty(execution.CurrentRunId) ? null : await runRepository.FindAsync(execution.CurrentRunId, ct).ConfigureAwait(false);
                    if (entry is not null)
                    {
                        return Results.Ok(
                            new
                            {
                                executionId,
                                runId = execution.CurrentRunId,
                                entityKind = execution.EntityKind,
                                state = entry.Status.ToString().ToLowerInvariant(),
                                nodeStatuses = Agentivity.Host.Workflows.WorkflowsEndpoints.MapNodeStatusesFromRegistry(entry),
                                connectionStatuses = Agentivity.Host.Workflows.WorkflowsEndpoints.MapConnectionStatusesFromRegistry(entry),
                            }
                        );
                    }
                    return Results.Ok(
                        new
                        {
                            executionId,
                            state = execution.State,
                            nodeStatuses = Array.Empty<object>(),
                            connectionStatuses = Array.Empty<object>(),
                        }
                    );
                }
            )
            .WithName("GetExecutionStatus")
            .WithExamples(response: """{"executionId":"2841a6a9-c029-4d4a-a890-1aa4173d5e52","runId":"e55d3490-74f6-4e14-8d0f-f8ab80ee4301","entityKind":"workflow","state":"waitingforinput","nodeStatuses":[{"nodeId":"ask_step_1","state":"waitingforinput","error":null,"inputs":{"message":"Approve the payment?"},"outputs":null,"logs":[]}],"connectionStatuses":[{"from":"intro","to":"ask_step_1","traversed":true,"error":null}]}""")
            .WithSummary("Get live node/connection statuses for an execution")
            .ForApps(Agentivity.Infrastructure.Identity.AppAccess.ItsExecution)
            .WithTags("Executions");

        // ── GET /api/v1/executions/{executionId}/inspector ───────────────────
        v1.MapGet(
                "/executions/{executionId}/inspector",
                async (string executionId, [FromServices] IExecutionRecordStore executionStore, [FromServices] IRepository<RunContext, RunRecord> runRepository, CancellationToken ct) =>
                {
                    var execution = await executionStore.GetAsync(executionId, ct).ConfigureAwait(false);
                    if (execution is null)
                        return Results.NotFound(new { error = $"Execution '{executionId}' not found." });
                    if (string.IsNullOrEmpty(execution.CurrentRunId))
                        return Results.NotFound(new { error = $"Execution '{executionId}' has no active run." });
                    var snapshot = (await runRepository.FindAsync(execution.CurrentRunId, ct).ConfigureAwait(false))?.ToInspectorSnapshot();
                    if (snapshot is null)
                        return Results.NotFound(new { error = $"No inspector data for execution '{executionId}'." });
                    return Results.Ok(snapshot);
                }
            )
            .WithName("GetExecutionInspector")
            .WithSummary("Debug/inspection snapshot for an execution")
            .WithTags("Executions");

        // ── GET /api/v1/executions/{executionId}/progress ────────────────────
        // What a customer may read of an execution: the inspector is for whoever debugs it, never for a web page.
        v1.MapGet(
                "/executions/{executionId}/progress",
                async (string executionId, [FromServices] IExecutionRecordStore executionStore, [FromServices] IRepository<RunContext, RunRecord> runRepository, [FromServices] IAgenticRepository catalogue, CancellationToken ct) =>
                {
                    var execution = await executionStore.GetAsync(executionId, ct).ConfigureAwait(false);
                    if (execution is null)
                        return Results.NotFound(new { error = $"Execution '{executionId}' not found." });
                    var snapshot = string.IsNullOrEmpty(execution.CurrentRunId) ? null : (await runRepository.FindAsync(execution.CurrentRunId, ct).ConfigureAwait(false))?.ToInspectorSnapshot();
                    if (snapshot is null)
                        return Results.NotFound(new { error = $"No progress for execution '{executionId}'." });
                    var team = string.Equals(execution.EntityKind, "team", StringComparison.OrdinalIgnoreCase) && execution.EntityId is { } teamId ? (await catalogue.GetTeamAsync(teamId, ct).ConfigureAwait(false)).Value : null;
                    return Results.Ok(ExecutionProgress.Of(snapshot, team, execution.CreatedAt, execution.State, snapshot.JobFinished));
                }
            )
            .WithName("GetExecutionProgress")
            .WithExamples(response: """{"status":"WaitingForInput","startedAt":"2026-11-23T10:45:28.15+00:00","jobFinished":false,"closed":false,"steps":[{"id":"ask_step_1","name":"Approval","agentTopologyPositionId":null,"isManager":false,"status":"WaitingForInput","activity":null,"summary":null,"outputs":null}],"callSequence":[]}""")
            .WithSummary("What a customer may read of an execution: who works and how far it is")
            .ForApps(Agentivity.Infrastructure.Identity.AppAccess.ItsExecution)
            .WithTags("Executions");

        // GET /api/v1/questions
        // What waits for the caller's answer, across the executions: the questions asked to them, and those of the conversations
        // they started or may reply in (not every question an administrator could answer). Backs the "to answer" list.
        v1.MapGet(
                "/questions",
                async ([FromServices] IInteractionRequestStore interactionStore, [FromServices] IRepository<ExecutionContext, ExecutionRecord> executions, [FromServices] IRepository<RunContext, RunRecord> runs, [FromServices] IExecutableResolver resolver, HttpContext http, CancellationToken ct) =>
                {
                    var names = await EntityNamesAsync(resolver, ct).ConfigureAwait(false);
                    var questions = new List<object>();
                    foreach (var (question, execution, askedToYou, assignees) in await QuestionsOfCallerAsync(http, interactionStore, executions, runs, ct).ConfigureAwait(false))
                    {
                        questions.Add(new
                        {
                            requestId = question.Id,
                            executionId = execution.ExecutionId,
                            runId = question.RunId,
                            entityId = execution.EntityId,
                            entityName = names.GetValueOrDefault(execution.EntityId),
                            entityKind = execution.EntityKind,
                            kind = question.Kind,
                            title = question.Title,
                            description = question.Description,
                            question = question.Query,
                            fields = question.Fields,
                            createdAt = question.CreatedAt,
                            startedBy = execution.StartedBy?.Name,
                            // Asked to them by name, rather than waiting in a conversation of theirs; with who else it is asked to
                            // (the first answer wins), or that it is asked to everyone of the space (no one is behind its execution).
                            askedToYou,
                            assignees,
                            toEveryone = assignees.Count == 0 && ExecutionOwnership.NobodyBehind(execution.StartedBy, execution.Origin),
                            // The files shown with it (the photos, the PDF to approve): to be seen before it is answered.
                            files = Agentivity.Infrastructure.Interactions.InteractionFiles.Of(question).Select(f => new { id = f.Id, name = f.Name, mimeType = f.MimeType, sizeBytes = f.SizeBytes }),
                        });
                    }
                    return Results.Ok(new { total = questions.Count, questions });
                }
            )
            .WithName("ListMyQuestions")
            .WithSummary("The questions and approvals waiting for the caller's answer")
            .Requires(Permissions.RunsRead)
            .WithTags("Executions");

        return endpoints;
    }

    /// <summary>A question waiting for the caller's answer, its execution, whether it is asked to them by name, and who it is asked to.</summary>
    internal sealed record CallerQuestion(InteractionRequest Question, ExecutionContext Execution, bool AskedToYou, IReadOnlyList<string> Assignees);

    /// <summary>
    /// What waits for the caller's answer, newest first: the questions asked to them, and those of the conversations they started or
    /// may reply in (not every question an administrator could answer).
    /// </summary>
    /// <summary>The code of the answer when an execution cannot be cancelled, paused or taken up in the state it is in.</summary>
    internal const string StateConflictCode = "execution_state_conflict";

    /// <summary>409: the execution cannot be <paramref name="what"/> in <paramref name="state"/>; nothing was changed.</summary>
    private static IResult StateConflict(string executionId, string what, string? state) =>
        ApiEndpointHelpers.ApiConflictError(
            code: StateConflictCode,
            userMessage: $"This execution cannot be {what}: it is {state ?? "ended"}.",
            detail: $"Execution '{executionId}' cannot be {what} in state '{state}'.",
            context: new { executionId, state }
        );

    internal static async Task<IReadOnlyList<CallerQuestion>> QuestionsOfCallerAsync(HttpContext http, IInteractionRequestStore interactionStore, IRepository<ExecutionContext, ExecutionRecord> executions, IRepository<RunContext, RunRecord> runs, CancellationToken ct)
    {
        var me = Agentivity.Infrastructure.Identity.Caller.From(http.User);
        var questions = new List<CallerQuestion>();
        foreach (var question in interactionStore.GetPendingRequests().OrderByDescending(q => q.CreatedAt))
        {
            var execution = await ExecutionOfAsync(question, executions, runs, ct).ConfigureAwait(false);
            if (execution is null || !SpaceScope.Shows(execution.SpaceId))
                continue;
            // A question whose run is over (stopped, failed, finished, or cut by a restart) waits for no one: nothing would take the
            // answer up. Nor does one of a conversation closed.
            if (!ExecutionContext.MayWait(execution.State) || await runs.FindAsync(question.RunId.ToString("D"), ct).ConfigureAwait(false) is { Status: Agentivity.Domain.Run.RunStatus.Completed or Agentivity.Domain.Run.RunStatus.Failed or Agentivity.Domain.Run.RunStatus.Cancelled or Agentivity.Domain.Run.RunStatus.Interrupted })
                continue;
            var (mayAnswer, askedTo) = await MayAnswerAsync(http, question, execution, ct).ConfigureAwait(false);
            // Asked to them by name; asked to everyone of the space (no one named, no one behind it); or waiting in a conversation of theirs.
            var mine = askedTo.Count > 0
                || ExecutionOwnership.NobodyBehind(execution.StartedBy, execution.Origin)
                || (me is not null && execution.StartedBy is { } startedBy ? startedBy.IsSameAs(me) || ExecutionOwnership.IsParticipant(me, execution.Participants, ExecutionAct.Reply) : CallerPermissions.IsOwner(http.User));
            if (mayAnswer && mine)
                questions.Add(new CallerQuestion(question, execution, askedTo.Count > 0, [.. askedTo.Select(a => a.Name)]));
        }
        return questions;
    }

    /// <summary>
    /// Who may answer a question:
    /// <list type="bullet">
    /// <item>the people it is asked to, when it names people of the instance (by their email or id), and no one else;</item>
    /// <item>when it names no one, in an execution no one is behind (a schedule, a webhook started it): everyone of its space;</item>
    /// <item>otherwise whoever may reply in its execution (who started it, someone it is shared with who may reply...).</item>
    /// </list>
    /// The first answer wins (see the respond route).
    /// </summary>
    internal static async Task<(bool May, IReadOnlyList<PersonInfo> AskedTo)> MayAnswerAsync(HttpContext http, InteractionRequest question, ExecutionContext? execution, CancellationToken ct)
    {
        var askedTo = await Agentivity.Host.Identity.ExecutionStarters.AskedToAsync(question, http.RequestServices.GetService<IPeople>(), ct).ConfigureAwait(false);
        var caller = Agentivity.Infrastructure.Identity.Caller.From(http.User);
        if (askedTo.Count > 0)
            return (caller is { Kind: CallerKind.User } && askedTo.Any(a => a.Id == caller.Id) && AgentivityAuthentication.AppOf(http.User) is null, askedTo);

        if (execution is not null && ExecutionOwnership.NobodyBehind(execution.StartedBy, execution.Origin))
        {
            var space = string.IsNullOrEmpty(execution.SpaceId) ? Agentivity.Infrastructure.Storage.Workspace.WorkspaceSpaces.Default : execution.SpaceId;
            var everyone = AgentivityAuthentication.AppOf(http.User) is null
                && (caller is { Kind: CallerKind.LocalOwner } || CallerPermissions.IsOwner(http.User) || (caller is { Kind: CallerKind.User } && SpaceScope.AccessOf(http).Sees(space)));
            return (everyone, askedTo);
        }

        return (ExecutionOwnership.MayReach(http.User, execution?.StartedBy, execution?.SpaceId, SpaceScope.AccessOf(http), execution?.Participants, ExecutionAct.Reply), askedTo);
    }

    internal static string? ParticipationOf(HttpContext http, Caller? startedBy, IReadOnlyList<ExecutionParticipant>? participants) =>
        Agentivity.Infrastructure.Execution.ExecutionListing.ParticipationOf(http.User, startedBy, participants);

    // The execution a question was asked in: the one it names, that of its run (a member of a team), or its run's for a standalone agent.
    private static async Task<ExecutionContext?> ExecutionOfAsync(InteractionRequest question, IRepository<ExecutionContext, ExecutionRecord> executions, IRepository<RunContext, RunRecord> runs, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(question.ExecutionId) && await executions.FindAsync(question.ExecutionId, ct).ConfigureAwait(false) is { } named)
            return named;
        var runId = question.RunId.ToString("D");
        return await executions.FindAsync(runId, ct).ConfigureAwait(false)
            ?? (await runs.FindAsync(runId, ct).ConfigureAwait(false) is { } run ? await executions.FindAsync(run.Execution.ExecutionId, ct).ConfigureAwait(false) : null);
    }

    /// <summary>
    /// An entity's execution history, one entry per EXECUTION: the id every other execution endpoint (threads, messages, inspector,
    /// resume…) takes. A run is not an execution — a team's or a workflow's run has its own RunId, and an execution that was resumed
    /// or continued has several runs — so the entries are grouped by the runs' <c>ExecutionId</c>, with the state of the latest run
    /// (a run record without one is its own execution). The run's own id is returned too, as <c>runId</c>.
    /// </summary>
    internal static object[] ExecutionsOf(IEnumerable<RunRecord> runs) =>
        runs
            .GroupBy(r => string.IsNullOrWhiteSpace(r.ExecutionId) ? r.RunId : r.ExecutionId!)
            .Select(g =>
            {
                var latest = g.OrderByDescending(r => r.CreatedAt).First();
                return (Latest: latest, Entry: (object)new
                {
                    executionId = g.Key,
                    runId = latest.RunId,
                    state = latest.Status.ToString().ToLowerInvariant(),
                    createdAt = g.Min(r => r.CreatedAt),
                    updatedAt = latest.CompletedAt ?? latest.CreatedAt,
                    completedAt = latest.CompletedAt,
                    error = latest.Error,
                });
            })
            .OrderByDescending(x => x.Latest.CreatedAt)
            .Select(x => x.Entry)
            .ToArray();

    private static Task<IResult> GoOnAsync(HttpContext http, ExecutionContext execution, string text, IRepository<ExecutionContext, ExecutionRecord> executions, IRepository<RunContext, RunRecord> runs, CancellationToken ct)
    {
        var services = http.RequestServices;
        return services.GetRequiredService<Agentivity.Host.Executions.ExecutionService>().StartAsync(
            new StartExecutionRequest(execution.EntityId, text, execution.ExecutionId),
            services.GetRequiredService<IExecutableResolver>(),
            services.GetRequiredService<IRunEventBus>(),
            services.GetService<ITeamEngine>(),
            services.GetRequiredService<IAgenticRepository>(),
            services.GetService<WorkflowEngine>(),
            executions,
            services.GetRequiredService<ILoggerFactory>(),
            ct,
            runs,
            Agentivity.Infrastructure.Identity.Caller.From(http.User),
            reachingAs: http.User
        );
    }

    /// <summary>
    /// Who wrote a message, from who is calling and never from what the message says: the person, signed in or through a key of
    /// theirs, or a user of an App. A key of a person may still name the user of its program, as nothing else says it.
    /// </summary>
    internal static (string? Id, string? Name) AuthorOf(Agentivity.Infrastructure.Identity.Caller? caller, string? givenName)
    {
        if (caller is null)
            return (null, givenName);
        return caller.Kind is Agentivity.Infrastructure.Identity.CallerKind.User or Agentivity.Infrastructure.Identity.CallerKind.LocalOwner
            ? (caller.Id, caller.Name)
            : (caller.Id, string.IsNullOrWhiteSpace(givenName) ? caller.Name : givenName);
    }

    /// <summary>
    /// A question is one of an execution when it was asked in it (a standalone agent's run has the id of its execution). A
    /// question that does not say its execution is taken as one of it, as it always was.
    /// </summary>
    private static bool BelongsTo(InteractionRequest question, string executionId) =>
        string.IsNullOrWhiteSpace(question.ExecutionId)
        || string.Equals(question.ExecutionId, executionId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(question.RunId.ToString("D"), executionId, StringComparison.OrdinalIgnoreCase);

    // Through an App, the conversations listed are those with what it opens (reach, see AppReach): a person of the workspace has
    // others, of the Studio. Without an App (reach null), all.
    internal static bool ShownByApp(IReadOnlySet<string>? reach, string? entityId) => Agentivity.Infrastructure.Execution.ExecutionListing.ShownByApp(reach, entityId);

    // A user of a key, from who started an execution: its key and its id in the app (Caller.AppUserId: app:<key>:<user>).
    internal static (string KeyId, string UserId)? AppUserOf(Caller? starter)
    {
        if (starter is not { Kind: CallerKind.AppUser } || !starter.Id.StartsWith("app:", StringComparison.Ordinal))
            return null;
        var rest = starter.Id["app:".Length..];
        var colon = rest.IndexOf(':', StringComparison.Ordinal);
        return colon <= 0 || colon == rest.Length - 1 ? null : (rest[..colon], rest[(colon + 1)..]);
    }

    internal static string StarterKind(Caller starter) => starter.Kind switch
    {
        CallerKind.AppUser => "appUser",
        CallerKind.ApiKey => "key",
        _ => "person",
    };

    // The executions of one user of a key: by their id in the app, of that key when one is given; no user asked, all.
    internal static bool StartedByUser(Caller? starter, string? userId, string? keyId)
    {
        if (string.IsNullOrWhiteSpace(userId) && string.IsNullOrWhiteSpace(keyId))
            return true;
        if (AppUserOf(starter) is not { } user)
            return false;
        return (string.IsNullOrWhiteSpace(userId) || string.Equals(user.UserId, userId.Trim(), StringComparison.Ordinal))
            && (string.IsNullOrWhiteSpace(keyId) || string.Equals(user.KeyId, keyId.Trim(), StringComparison.Ordinal));
    }

    // What a module refuses to start (a new execution only; going on with one already started is not concerned).
    private static async Task<IResult?> GateRefusalAsync(HttpContext http, StartExecutionRequest body, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(body?.ExecutionId))
            return null;
        foreach (var gate in http.RequestServices.GetServices<Agentivity.Infrastructure.Execution.IExecutionStartGate>())
            if (await gate.RefusalAsync(http.User, body?.EntityId, ct).ConfigureAwait(false) is { } refused)
                return Results.Json(new { error = refused.Error, message = refused.Message }, statusCode: StatusCodes.Status403Forbidden);
        return null;
    }

    // A user of an App starts only what the App opens, no more a minute than it allows each of its users (going on with what they
    // started only: ExecutionOwnership). Anyone else is not concerned.
    private static async Task<IResult?> AppStartRefusalAsync(HttpContext http, StartExecutionRequest body, IRepository<ExecutionContext, ExecutionRecord> executions, CancellationToken ct)
    {
        if (Agentivity.Infrastructure.Identity.AgentivityAuthentication.AppOf(http.User) is { } app && Agentivity.Infrastructure.Identity.Caller.From(http.User) is { } user)
        {
            if (!await Agentivity.Infrastructure.Identity.AppReach.OpensAsync(http, body?.EntityId, ct).ConfigureAwait(false))
                return Results.Json(new { error = "key_solution", message = "This API key does not open this Solution. In the Studio, add it to the Solutions the key opens." }, statusCode: StatusCodes.Status403Forbidden);
            // A minute for each user; a demo also counts the day, for each visitor and for all of them together.
            var limits = new List<(string, int, TimeSpan)> { ($"{app}|{user.Id}", Agentivity.Infrastructure.Identity.AgentivityAuthentication.PerMinuteOf(http.User), TimeSpan.FromMinutes(1)) };
            var demo = Agentivity.Infrastructure.Identity.AgentivityAuthentication.DemoLimitsOf(http.User);
            if (demo is { } day)
            {
                limits.Add(($"{app}|{user.Id}", day.VisitorPerDay, TimeSpan.FromDays(1)));
                limits.Add((app, day.PerDay, TimeSpan.FromDays(1)));
            }
            if (http.RequestServices.GetRequiredService<Agentivity.Infrastructure.Identity.AppStarts>().TryStart(limits) is { } appWait)
            {
                http.Response.Headers.RetryAfter = ((int)Math.Ceiling(appWait.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Results.Json(
                    appWait > TimeSpan.FromMinutes(1)
                        ? new { error = "demo_day_full", message = "This demo has started all the conversations it may today: come back tomorrow." }
                        : new { error = "too_many_starts", message = "Too many new conversations. Try again in a minute." },
                    statusCode: StatusCodes.Status429TooManyRequests);
            }

            return null;
        }

        return null;
    }

    /// <summary>
    /// The runs whose execution a list shows (<see cref="SpaceScope.Shows"/>: in a space the caller sees, and the one looked at when
    /// one is chosen); a run without an execution is in General.
    /// </summary>
    /// <remarks>
    /// With <paramref name="http"/>, only the runs of executions the caller may reach (<see cref="ExecutionOwnership"/>): their own,
    /// unless they see the executions of others.
    /// </remarks>
    internal static async Task<IReadOnlyList<RunRecord>> RunsSeenAsync(IReadOnlyList<RunRecord> runs, IExecutionRecordStore executions, CancellationToken ct, HttpContext? http = null)
    {
        var byOwner = http is not null && Agentivity.Infrastructure.Identity.Caller.From(http.User) is not null;
        if (!byOwner && !SpaceScope.IsLimited && SpaceScope.ViewSpaceId is null)
            return runs;
        const string General = Agentivity.Infrastructure.Storage.Workspace.WorkspaceSpaces.Default;
        var records = new Dictionary<string, ExecutionRecord?>(StringComparer.Ordinal);
        foreach (var executionId in runs.Select(r => r.ExecutionId).OfType<string>().Distinct())
            records[executionId] = await executions.GetAsync(executionId, ct).ConfigureAwait(false);
        return
        [
            .. runs.Where(r =>
            {
                var execution = r.ExecutionId is { } id ? records.GetValueOrDefault(id) : null;
                var space = execution?.SpaceId ?? General;
                return SpaceScope.Shows(space) && (!byOwner || ExecutionOwnership.MayReach(http!.User, execution?.StartedBy, space, SpaceScope.AccessOf(http), execution?.Participants));
            }),
        ];
    }

    internal static Task<IReadOnlyDictionary<string, string>> EntityNamesAsync(IExecutableResolver resolver, CancellationToken ct) =>
        Agentivity.Infrastructure.Execution.ExecutionListing.EntityNamesAsync(resolver, ct);
}


/// <summary>The answer to one question of an execution. <paramref name="RequestId"/> names the question; the backend finds the run that asked it.</summary>
/// <param name="Source"><c>"widget"</c> when the answer was given through a widget (it shows the answer itself, so the conversation does not show it again).</param>
/// <param name="Outcome">For an approval: <c>"approved"</c>, <c>"rejected"</c>, <c>"revised"</c>…</param>
/// <param name="Values">
/// The values of the answer, each with its type, by name: <c>{"photo": {"type": "imageref", "value": {…}}, "budget": {"type": "number", "value": 1200}}</c>.
/// For a question with fields, each is one of its fields, of the type it asks for. <paramref name="Response"/> then only says them, and may be left out.
/// </param>
public sealed record SessionHilRespondRequest(string? Response, [property: System.Text.Json.Serialization.JsonConverter(typeof(LenientGuidConverter))] Guid? RequestId = null, string? Source = null, string? Outcome = null, string? AuthorId = null, string? AuthorName = null, System.Text.Json.JsonElement? Values = null);

/// <summary>A message written in a conversation of an execution.</summary>
public sealed record ExecutionMessageRequest(string Text, string? AuthorId = null, string? AuthorName = null);
