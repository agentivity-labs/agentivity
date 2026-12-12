using Agentivity.Infrastructure.Identity;
using Agentivity.Domain.Executable;
using Agentivity.Domain.Execution;
using Agentivity.Domain.Run;
using Agentivity.Infrastructure.Agentic;
using Agentivity.Infrastructure.Agentic.Agent;
using Agentivity.Infrastructure.Agentic.Team;
using Agentivity.Infrastructure.Execution;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Registry;
using Agentivity.Infrastructure.Repository;
using Agentivity.Infrastructure.Stores;
using Microsoft.Extensions.Logging;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Observability.Contracts;
using Agentivity.Observability.Contracts.Events;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using ExecutionContext = Agentivity.Infrastructure.Execution.Executions.ExecutionContext;
using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Execution.Executable;

namespace Agentivity.Host.Executions;

/// <summary>
/// Pure orchestration logic for starting agent/team/workflow executions.
/// Called by <see cref="ExecutionsEndpoints"/> and by <see cref="IApiStub"/> implementations.
/// An execution is the user-facing concept; runs are internal implementation details.
/// </summary>
public sealed class ExecutionService(IEdition? edition = null, MonthlyRuns? monthlyRuns = null, Agentivity.Infrastructure.Storage.Workspace.IWorkspaceObjectStore? workspace = null, ExecutionLimits? limits = null, IEnumerable<Agentivity.Infrastructure.Execution.INewWorkGate>? gates = null, Agentivity.Infrastructure.Interactions.IInteractionThreadStore? threads = null, Agentivity.Infrastructure.Storage.Files.WorkspaceFiles? files = null)
{
    private Agentivity.Infrastructure.Storage.Files.WorkspaceFiles? Files => files ?? Agentivity.Infrastructure.Storage.Files.WorkspaceFiles.Current;

    private const string ExecutionStreamBase = "/api/v1/streams/executions";

    /// <summary>
    /// Starts an execution, or a turn of the one <paramref name="body"/> names. The turn is held from the first check until its run
    /// says it is at work: two messages sent at the same moment cannot both pass, and a second engine would run on the same run.
    /// </summary>
    public async Task<IResult> StartAsync(
        StartExecutionRequest body,
        IExecutableResolver resolver,
        IRunEventBus eventBus,
        ITeamEngine? teamEngine,
        IAgenticRepository catalogue,
        WorkflowEngine? workflowEngine,
        IRepository<ExecutionContext, ExecutionRecord> executionRepository,
        ILoggerFactory loggerFactory,
        CancellationToken ct,
        IRepository<RunContext, RunRecord>? runRepository = null,
        Caller? startedBy = null,
        Action<ExecutorResult?, Exception?>? finished = null,
        string? origin = null,
        System.Security.Claims.ClaimsPrincipal? reachingAs = null
    )
    {
        var going = string.IsNullOrWhiteSpace(body?.ExecutionId) ? null : await executionRepository.FindAsync(body.ExecutionId, ct).ConfigureAwait(false);
        if (going is null || !SpaceScope.Access.Sees(going.SpaceId))
            return await StartOrGoOnAsync(body!, resolver, eventBus, teamEngine, catalogue, workflowEngine, executionRepository, loggerFactory, ct, runRepository, startedBy, finished, origin, reachingAs).ConfigureAwait(false);

        if (!going.TryHoldTurn())
            return Busy(going);
        try
        {
            return await StartOrGoOnAsync(body!, resolver, eventBus, teamEngine, catalogue, workflowEngine, executionRepository, loggerFactory, ct, runRepository, startedBy, finished, origin, reachingAs).ConfigureAwait(false);
        }
        finally
        {
            going.ReleaseTurn();
        }
    }

    private async Task<IResult> StartOrGoOnAsync(
        StartExecutionRequest body,
        IExecutableResolver resolver,
        IRunEventBus eventBus,
        ITeamEngine? teamEngine,
        IAgenticRepository catalogue,
        WorkflowEngine? workflowEngine,
        IRepository<ExecutionContext, ExecutionRecord> executionRepository,
        ILoggerFactory loggerFactory,
        CancellationToken ct,
        IRepository<RunContext, RunRecord>? runRepository = null,
        Caller? startedBy = null,
        Action<ExecutorResult?, Exception?>? finished = null,
        string? origin = null,
        System.Security.Claims.ClaimsPrincipal? reachingAs = null
    )
    {
        if (string.IsNullOrWhiteSpace(body?.EntityId))
            return ValidationError("entity_id_required", "entityId is required.");

        if (runRepository is null)
            return Results.Problem("Run repository is not wired.", statusCode: 503);

        IExecutable executable;
        try
        {
            executable = await resolver.ResolveAsync(body.EntityId, ct).ConfigureAwait(false);
        }
        catch
        {
            return ApiEndpointHelpers.ApiNotFound("entity_not_found", "There is no agent, team or workflow with this id.", $"Entity '{body.EntityId}' not found.", new { entityId = body.EntityId });
        }

        // A team that cannot be launched is refused before anything starts: no execution, no run left "Running" in the history.
        if (executable.Definition.Kind == ExecutableKind.Team && teamEngine is not null && await RefuseTeamAsync(executable.Definition.Id, teamEngine, catalogue, ct).ConfigureAwait(false) is { } refusal)
            return refusal;

        // The execution named, if it exists. An execution is made by the server only: an id that names none is refused, so that no
        // one starts a conversation under an id they chose, nor takes one before it is made.
        var going = string.IsNullOrWhiteSpace(body.ExecutionId) ? null : await executionRepository.FindAsync(body.ExecutionId, ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(body.ExecutionId) && going is null)
            return NotFoundExecution(body.ExecutionId);

        // Continuing an execution of a space the caller does not see is as continuing none.
        if (going is not null && !SpaceScope.Access.Sees(going.SpaceId))
            return NotFoundExecution(body.ExecutionId!);

        // A conversation goes on only with who may reach it (who started it, someone it is shared with who may reply, the owner of
        // the instance, whoever may act on the executions of others): another one is told it does not exist, as for any they may not
        // see. One started before its author was kept goes on as before.
        if (going is not null && reachingAs is not null && !ExecutionOwnership.MayReach(reachingAs, going.StartedBy, going.SpaceId, SpaceScope.Access, going.Participants, ExecutionAct.Reply))
            return NotFoundExecution(body.ExecutionId!);

        var current = going?.CurrentRunId is { } currentRunId ? await runRepository.FindAsync(currentRunId, ct).ConfigureAwait(false) : null;
        if (going is not null && Refusal(going, current, executable.Definition.Kind) is { } conflict)
            return conflict;

        // A message that goes on after a run that ended is a new turn of the conversation.
        var goesOn = current?.HasEnded == true;
        var newWork = going is null || goesOn;

        // New work held back for a while by a module: what goes on finishes, an answer still takes one up.
        if (newWork)
            foreach (var gate in gates ?? [])
                if (gate.Refusal() is { } held)
                    return Results.Json(held.Body, statusCode: held.Status);

        // Too many running at once, or the disk full: new work waits.
        if (newWork && limits is not null && await limits.RefusalAsync(ct).ConfigureAwait(false) is { } refused)
            return Results.Json(refused, statusCode: StatusCodes.Status403Forbidden);

        // A new execution counts in the month, as far as the edition allows, its first job included. After that a job counts at its
        // finish, not here (a thank-you costs nothing), but the month must still have room for it; and a person writing on and on
        // with no job declared counts one here, see ExecutionJobs.
        if (monthlyRuns is not null && newWork)
        {
            var most = edition?.Limit(EditionLimits.MaxRunsPerMonth);
            var allowed = going is null || going.MessagesSinceJob >= ExecutionJobs.MessagesPerJob ? await monthlyRuns.TryStartAsync(most, ct).ConfigureAwait(false) : going.JobCounted || most is not { } limit || await monthlyRuns.ThisMonthAsync(ct).ConfigureAwait(false) < limit;
            if (!allowed)
                return Results.Json(EditionRefusals.Limit(edition!, "executions a month", most!.Value), statusCode: StatusCodes.Status403Forbidden);
        }

        // Resolve the execution's one live, durable identity FIRST — a continuation
        // (body.ExecutionId set) reuses it exactly as-is (StreamId/HilChannel/Telemetry/Trace
        // included); only a genuinely new execution gets a fresh one. RunContext.GetOrCreate then
        // resolves (or creates) the execution's one live run in the same step — never a candidate
        // that might not match.
        // Running something needs the right to run in its space (not only in the space chosen).
        var elementSpace = await SpaceOfAsync(executable.Definition.Kind, executable.Definition.Id, ct).ConfigureAwait(false);
        if (!SpaceScope.May(Permissions.RunsStart, elementSpace))
            return Results.Json(AgentivityAuthentication.Refusal(Permissions.RunsStart), statusCode: StatusCodes.Status403Forbidden);

        var executionCtx = await ExecutionContext.FindOrCreate(executionRepository, body.ExecutionId, ct).ConfigureAwait(false);
        // A new execution is in the space of what it runs, and so is its history.
        executionCtx.PlaceIn(elementSpace);
        executionCtx.NoteOrigin(origin);
        // The files of this turn (given by their id, images sent as they are, the file inputs of a workflow), kept as long as the
        // execution: a file that is not there, or not the caller's to give, stops it before anything runs.
        var given = await FilesOfTurnAsync(body, executable.Definition, executionCtx, startedBy, reachingAs, ct).ConfigureAwait(false);
        if (given.Refusal is { } refusedFiles)
            return refusedFiles;
        body = body with { KeptFiles = given.Files, Inputs = given.Inputs };
        if (given.Files.Count > 0)
            executionCtx.AddFiles(given.Files);
        // The values of this turn, with their types: read strictly, a value of another type is refused, never converted.
        if (body.Values is { ValueKind: not (System.Text.Json.JsonValueKind.Null or System.Text.Json.JsonValueKind.Undefined) } written)
        {
            try
            {
                body = body with { KeptValues = Agentivity.Domain.Arguments.TypedValueJson.DeserializeValues(written.GetRawText()) };
            }
            catch (Agentivity.Domain.Arguments.TypedValueException e)
            {
                return ValidationError("values_invalid", e.Message);
            }
            if (body.KeptValues.Count > 0)
                executionCtx.AddValues(body.KeptValues);
        }
        // Where the stream stands before this turn: a client of the conversation follows it from here, not from its first turn.
        var streamAfter = goesOn ? eventBus.ReplayChannel(executionCtx.StreamId, 0, 0).CurrentVersion : (long?)null;
        var runCtx = await RunContext.GetOrCreate(runRepository, ToRunKind(executable.Definition.Kind), body.EntityId, executionCtx, ct).ConfigureAwait(false);
        if (newWork)
        {
            executionCtx.NoteMessage();
            executionCtx.SetState("active");
        }
        // The first message of an agent reaches its conversation with the conversation itself; a team writes its own.
        if (goesOn && executable.Definition.Kind == ExecutableKind.Agent)
            await WriteInConversationAsync(executionCtx.ExecutionId, body.Input, ct).ConfigureAwait(false);

        // Once started, it runs as a closed box, with what it calls, in its own space, whatever the spaces of who started it.
        using var unlimited = SpaceScope.Unlimited(executionCtx.SpaceId);
        // What it runs reads its files in the files of this instance.
        using var filesOfInstance = Agentivity.Infrastructure.Storage.Files.WorkspaceFiles.Use(Files);
        // What it runs carries this along, so every call to a model is counted to this execution.
        using var usage = Agentivity.Infrastructure.Core.Llm.Usage.LlmCallScope.Begin(executionCtx.ExecutionId, executable.Definition.Kind.ToString().ToLowerInvariant(), body.EntityId, executionCtx.SpaceId, executable.Definition.Name);
        return executable.Definition.Kind switch
        {
            ExecutableKind.Agent => await StartAgentAsync(executable, body, runCtx, eventBus, executionRepository, loggerFactory, ct, runRepository, startedBy, finished, monthlyRuns, streamAfter, threads, firstTurn: !goesOn),
            ExecutableKind.Team when teamEngine is not null => await StartTeamAsync(executable, body, runCtx, teamEngine, catalogue, eventBus, executionRepository, loggerFactory, ct, startedBy, finished, monthlyRuns, streamAfter, threads, firstTurn: !goesOn),
            ExecutableKind.Team => Results.Problem("Team engine module is not loaded.", statusCode: 503),
            ExecutableKind.Workflow when workflowEngine is not null => await StartWorkflowAsync(executable, body, runCtx, eventBus, executionRepository, loggerFactory, ct, startedBy, finished, monthlyRuns),
            ExecutableKind.Workflow => Results.Problem("Workflow engine module is not loaded.", statusCode: 503),
            _ => Results.BadRequest(new { error = $"Entity kind '{executable.Definition.Kind}' is not supported." }),
        };
    }

    private sealed record TurnFiles(IReadOnlyList<Agentivity.Domain.Arguments.FileRef> Files, IReadOnlyDictionary<string, object?>? Inputs, IResult? Refusal);

    /// <summary>
    /// The files of a turn: those given by their id (<see cref="StartExecutionRequest.Files"/>), the images sent as they are (kept as
    /// files, so that each has an id the model can give back), and the values of the file inputs of a workflow (ids made files). Each
    /// is kept as long as the execution. Refused with what is wrong: a file that is not there, one that is not the caller's to give,
    /// too many at once, an image too large.
    /// </summary>
    private async Task<TurnFiles> FilesOfTurnAsync(StartExecutionRequest body, IExecutableDefinition definition, ExecutionContext execution, Caller? startedBy, System.Security.Claims.ClaimsPrincipal? reachingAs, CancellationToken ct)
    {
        var store = Files;
        var named = body.Files ?? [];
        var images = body.Images ?? [];
        var fileInputs = definition is WorkflowEntity workflow ? WorkflowStartInputs.Of(workflow).Where(i => i.IsFile && body.Inputs?.ContainsKey(i.Name) == true).ToList() : [];
        if (store is null || (named.Count == 0 && images.Count == 0 && fileInputs.Count == 0))
            return new TurnFiles([], body.Inputs, null);
        if (named.Count + images.Count > Agentivity.Infrastructure.Storage.Files.ModelFiles.MaxFiles)
            return new TurnFiles([], body.Inputs, ValidationError("files_too_many", $"{named.Count + images.Count} files were sent at once: {Agentivity.Infrastructure.Storage.Files.ModelFiles.MaxFiles} at most."));

        var by = startedBy?.Id;
        var kept = new List<Agentivity.Domain.Arguments.FileRef>();
        try
        {
            foreach (var item in named)
            {
                if (await GivenAsync(store, item, execution, reachingAs, ct).ConfigureAwait(false) is not { } file)
                    return new TurnFiles([], body.Inputs, FileNotGiven(item));
                kept.Add(await store.KeepForExecutionAsync(file, execution.ExecutionId, by, ct).ConfigureAwait(false));
            }

            var index = 0;
            foreach (var image in images)
            {
                index++;
                byte[] bytes;
                try
                {
                    bytes = Convert.FromBase64String(image.Base64Data);
                }
                catch (FormatException)
                {
                    return new TurnFiles([], body.Inputs, ValidationError("image_invalid", $"Image {index} is not base64."));
                }
                if (bytes.LongLength > store.MaxFileBytes)
                    return new TurnFiles([], body.Inputs, ValidationError("file_too_large", $"Image {index} is {bytes.LongLength / (1024.0 * 1024):0.#} MB: the limit is {store.MaxFileBytes / (1024 * 1024)} MB."));
                var type = string.IsNullOrWhiteSpace(image.MimeType) ? "image/png" : image.MimeType.Trim();
                kept.Add(await store.SaveAsync(bytes, $"photo-{index}{ExtensionOfImage(type)}", type, Agentivity.Infrastructure.Storage.Files.FileAreas.Files, execution.ExecutionId, by, ct).ConfigureAwait(false));
            }

            Dictionary<string, object?>? inputs = null;
            foreach (var input in fileInputs)
            {
                inputs ??= new Dictionary<string, object?>(body.Inputs!, StringComparer.OrdinalIgnoreCase);
                var value = inputs[input.Name];
                if (value is null || value is System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Null } || value is string { Length: 0 })
                    continue;
                var items = input.Format == WorkflowStartInput.Files ? Items(value) : [value];
                var files = new List<Agentivity.Domain.Arguments.FileRef>();
                foreach (var item in items)
                {
                    if (await GivenAsync(store, item, execution, reachingAs, ct).ConfigureAwait(false) is not { } file)
                        return new TurnFiles([], body.Inputs, FileNotGiven(item, input.Name));
                    files.Add(await store.KeepForExecutionAsync(file, execution.ExecutionId, by, ct).ConfigureAwait(false));
                }
                inputs[input.Name] = input.Format == WorkflowStartInput.Files ? files : files.FirstOrDefault();
                kept.AddRange(files);
            }

            return new TurnFiles(kept, inputs ?? body.Inputs, null);
        }
        catch (InvalidOperationException e)
        {
            return new TurnFiles([], body.Inputs, ValidationError("file_not_kept", e.Message));
        }
    }

    // The file an item names, when the caller may give it: one they uploaded, an image or a sound of the workspace, a file of this
    // execution; anything for the owner, and for what starts an execution from within the platform (a schedule).
    private static async Task<Agentivity.Domain.Arguments.FileRef?> GivenAsync(Agentivity.Infrastructure.Storage.Files.WorkspaceFiles store, object? item, ExecutionContext execution, System.Security.Claims.ClaimsPrincipal? reachingAs, CancellationToken ct)
    {
        var named = Agentivity.Domain.Arguments.FileRef.From(item);
        if (named is null || !Agentivity.Domain.Arguments.FileRef.IsFileId(named.Id) || await store.FindAsync(named.Id, ct).ConfigureAwait(false) is not { } found)
            return null;
        return reachingAs is null || Agentivity.Host.Media.FilesEndpoints.MayGive(reachingAs, found, execution.ExecutionId, execution.Files) ? found.File : null;
    }

    private static IReadOnlyList<object?> Items(object? value)
    {
        switch (value)
        {
            case System.Text.Json.JsonElement { ValueKind: System.Text.Json.JsonValueKind.Array } array:
                return [.. array.EnumerateArray().Select(e => (object?)e.Clone())];
            case string text when text.TrimStart().StartsWith('['):
                using (var document = System.Text.Json.JsonDocument.Parse(text))
                    return [.. document.RootElement.EnumerateArray().Select(e => (object?)e.Clone())];
            case System.Collections.IDictionary:
                return [value];
            case System.Collections.IEnumerable many and not string:
                return [.. many.Cast<object?>()];
            default:
                return [value];
        }
    }

    private static IResult FileNotGiven(object? item, string? input = null)
    {
        var said = Agentivity.Domain.Arguments.FileRef.From(item)?.Id ?? item?.ToString() ?? "null";
        var where = input is null ? string.Empty : $" given to '{input}'";
        return ApiEndpointHelpers.ApiNotFound("file_not_found", $"The file '{said}'{where} is not there, or it is not yours to send: upload it first (POST /api/v1/uploads).", $"No file of the workspace with the id '{said}' that the caller may give.", new { file = said, input });
    }

    private static string ExtensionOfImage(string mimeType) =>
        mimeType.ToLowerInvariant() switch
        {
            "image/jpeg" or "image/jpg" => ".jpg",
            "image/webp" => ".webp",
            "image/gif" => ".gif",
            "image/heic" => ".heic",
            _ => ".png",
        };

    // An agent with no chat has no conversation to write in.
    private async ValueTask WriteInConversationAsync(string executionId, string text, CancellationToken ct)
    {
        if (threads is null || string.IsNullOrWhiteSpace(text))
            return;
        if ((await threads.ListThreadsByExecutionAsync(executionId, ct).ConfigureAwait(false)).FirstOrDefault(t => t.IsDefault) is { } thread)
            await threads.AddMessageAsync(thread.Id, new Agentivity.Infrastructure.Interactions.ThreadMessage { Id = Guid.NewGuid(), ThreadId = thread.Id, RunId = thread.RunId, AuthorType = Agentivity.Infrastructure.Interactions.ThreadAuthorType.User, Text = text }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Keeps the turn of an agent or a team in the conversation of its execution, so that it reads again in full (the apps,
    /// the Studio): what was asked, then the answer. One with no chat has no conversation yet: its first turn makes it, with the question;
    /// the next turns' questions are written as they come. The answer is written unless it was already written there: by the agent
    /// (its chat), or, for a team, by anything that spoke after the person's last message (a member's chat channel).
    /// </summary>
    private static async Task KeepAgentTurnAsync(Agentivity.Infrastructure.Interactions.IInteractionThreadStore? threads, string executionId, string runId, string? streamId, bool firstTurn, string? input, object? content, IExecutableDefinition agent, Caller? startedBy, bool team = false)
    {
        if (threads is null || !Guid.TryParse(runId, out var run))
            return;
        try
        {
            var thread = (await threads.ListThreadsByExecutionAsync(executionId, CancellationToken.None).ConfigureAwait(false)).FirstOrDefault(t => t.IsDefault);
            if (thread is null)
            {
                thread = await threads.GetOrCreateDefaultThreadAsync(run, executionId, streamId, CancellationToken.None).ConfigureAwait(false);
                if (firstTurn && !string.IsNullOrWhiteSpace(input))
                    await threads.AddMessageAsync(thread.Id, new Agentivity.Infrastructure.Interactions.ThreadMessage
                    {
                        Id = Guid.NewGuid(), ThreadId = thread.Id, RunId = thread.RunId, AuthorType = Agentivity.Infrastructure.Interactions.ThreadAuthorType.User,
                        AuthorId = startedBy?.Id, AuthorName = startedBy?.Name, Text = input,
                    }, CancellationToken.None).ConfigureAwait(false);
            }

            var answer = content?.ToString();
            if (string.IsNullOrWhiteSpace(answer))
                return;
            var last = (await threads.ListMessagesAsync(thread.Id, CancellationToken.None).ConfigureAwait(false)).LastOrDefault();
            if (!AnswerStillToWrite(last, answer, team))
                return;
            await threads.AddMessageAsync(thread.Id, new Agentivity.Infrastructure.Interactions.ThreadMessage
            {
                // A team's answer is written as its members' chat writes theirs, so that it reads at once as the solution's reply.
                Id = Guid.NewGuid(), ThreadId = thread.Id, RunId = thread.RunId,
                AuthorType = team ? Agentivity.Infrastructure.Interactions.ThreadAuthorType.Workflow : Agentivity.Infrastructure.Interactions.ThreadAuthorType.Agent,
                AuthorId = agent.Id, AuthorName = agent.Name, Text = answer,
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The answer is kept on its run all the same: the conversation only reads less.
        }
    }

    /// <summary>
    /// Whether the answer of this turn still has to be written in the conversation, after <paramref name="last"/>, the last
    /// message there. An agent that delivered its answer through its chat has already written it — as the channel, not as the
    /// agent — so going by who wrote it alone let the very same answer be written a second time, and the person read it twice
    /// in a row, the first copy as the chat had laid it out and the second as plain text.
    /// </summary>
    internal static bool AnswerStillToWrite(Agentivity.Infrastructure.Interactions.ThreadMessage? last, string answer, bool team)
    {
        if (last is not null && string.Equals(last.Text?.Trim(), answer.Trim(), StringComparison.Ordinal))
            return false;
        return team
            ? last is null || last.AuthorType == Agentivity.Infrastructure.Interactions.ThreadAuthorType.User
            : last?.AuthorType != Agentivity.Infrastructure.Interactions.ThreadAuthorType.Agent;
    }

    /// <summary>
    /// Why a message cannot go in <paramref name="execution"/> now, or null. A closed conversation stays closed, and a workflow is
    /// never replayed: nothing starts, and the caller decides. While a turn goes on nothing else starts in it: a second engine would
    /// run on the same run.
    /// </summary>
    private static IResult? Refusal(ExecutionContext execution, RunContext? current, ExecutableKind kind)
    {
        if (string.Equals(execution.State, ExecutionContext.Closed, StringComparison.Ordinal) || (kind == ExecutableKind.Workflow && current?.HasEnded == true))
            return Ended(execution);
        // A run that waits is answered by what asked (/respond): a second engine on it would fail it.
        return current?.Status is RunStatus.Pending or RunStatus.Running or RunStatus.WaitingForInput or RunStatus.Paused ? Busy(execution, waiting: current.Status is RunStatus.WaitingForInput or RunStatus.Paused) : null;
    }

    // An execution that does not exist, or one the caller may not go on with: the same answer, so nothing tells them apart.
    private static IResult NotFoundExecution(string executionId) => Results.NotFound(new { error = $"Execution '{executionId}' not found." });

    internal static IResult Ended(ExecutionContext execution) =>
        ApiEndpointHelpers.ApiConflictError("execution_ended", "This conversation has ended.", $"Execution '{execution.ExecutionId}' has ended: start a new one to go on.", new { executionId = execution.ExecutionId, state = execution.State });

    // `waiting`: the turn waits for an answer, and only that answer takes it up; otherwise it is at work, often only finishing after
    // its reply (the team writes down what was said), and the same message is taken once it has ended.
    internal static IResult Busy(ExecutionContext execution, bool waiting = false) =>
        ApiEndpointHelpers.ApiConflictError("execution_busy", "This conversation is still working, or waits for an answer.", $"Execution '{execution.ExecutionId}' has a turn going on: send this once it has ended.", new { executionId = execution.ExecutionId, state = execution.State, waiting });

    // The space of the element run: see AppReach.SpaceOfAsync.
    private Task<string> SpaceOfAsync(ExecutableKind kind, string id, CancellationToken ct) => Agentivity.Infrastructure.Identity.AppReach.SpaceOfAsync(workspace, kind, id, ct);

    private static async Task<IResult> StartAgentAsync(IExecutable executable, StartExecutionRequest body, RunContext runCtx, IRunEventBus eventBus, IRepository<ExecutionContext, ExecutionRecord> executionRepository, ILoggerFactory loggerFactory, CancellationToken ct, IRepository<RunContext, RunRecord>? runRepository = null, Caller? startedBy = null, Action<ExecutorResult?, Exception?>? finished = null, MonthlyRuns? monthlyRuns = null, long? streamAfter = null, Agentivity.Infrastructure.Interactions.IInteractionThreadStore? threads = null, bool firstTurn = true)
    {
        // runCtx is already the execution's one live run instance — resolved once by
        // RunContext.GetOrCreate in StartAsync, before dispatching here.

        var runId = runCtx.RunId;
        var executionCtx = runCtx.Execution;
        var executionId = executionCtx.ExecutionId;
        var agentId = executable.Definition.Id;
        var createdAt = DateTimeOffset.UtcNow;

        await Agentivity.Infrastructure.Agentic.Agent.AgentProgressWriter.SetPayloadAsync(runRepository, runId, body.Input, ct: ct).ConfigureAwait(false);
        if (runRepository is not null)
        {
            var ctx = await runRepository.FindAsync(runId, ct).ConfigureAwait(false);

            ctx?.UpsertStep(agentId, step =>
            {
                step.Name = agentId;
                step.Kind = StepKind.Agent;
                step.Status = RunStatus.Running;
                step.Inputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["input"] = body.Input };
            });

            if (executable.Definition is Agentivity.Infrastructure.Agentic.AgentEntity agentEntity)
            {
                var graph = agentEntity.Graph;
                var resourceNodeIds = new HashSet<string>(graph.Connections.Where(c => c.FromPort == "resource" || c.ToPort == "resource").Select(c => c.From), StringComparer.OrdinalIgnoreCase);
                foreach (var node in graph.Nodes)
                {
                    var isResource = resourceNodeIds.Contains(node.Id);
                    ctx?.UpsertStep(node.Id, step =>
                    {
                        step.Name = node.Id;
                        step.Kind = StepKind.Node;
                        step.SubType = isResource ? "resource" : null;
                        step.Status = RunStatus.Pending;
                    });
                }
                foreach (var conn in graph.Connections)
                    ctx?.UpsertTransition(new RunStepTransitionSnapshot(FromStepId: conn.From, ToStepId: conn.To, Content: new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase), Traversed: false, Timestamp: DateTimeOffset.UtcNow, FromPort: conn.FromPort, ToPort: conn.ToPort));
            }

            if (ctx is not null)
                ctx.Control = new RunControl();
        }

        executionCtx.AttachRun(agentId, "agent", body.Input, runId, startedBy);
        await executionRepository.AddAsync(executionCtx, ct).ConfigureAwait(false);

        var args = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["input"] = body.Input };
        if (body.KeptFiles is { Count: > 0 } turnFiles)
            args["files"] = turnFiles;
        else if (body.Images is { Count: > 0 })
        {
            // No files to keep them in (an instance without them): given as they are, as before.
            args["images"] = body.Images.Select(i => new Agentivity.Infrastructure.Core.Llm.ImageAttachment(i.Base64Data, i.MimeType)).ToList();
        }
        if (body.KeptValues is { Count: > 0 } turnValues)
            args["values"] = turnValues;
        var logger = loggerFactory.CreateLogger("Executions.Agent");
        var entryNodeId = executable.Definition is Agentivity.Infrastructure.Agentic.AgentEntity ae ? ae.Graph.EntryNode : null;
        var streamId = runCtx.Execution.StreamId;

        _ = SpaceScope.RunUnlimited(async () =>
        {
            eventBus.Publish(new RunEvent(RunId: runId, DefinitionId: agentId, RunKind: RunKind.Agent, Kind: RunEventKind.run_started, EventName: "agent_run_started", OccurredAtUtc: DateTimeOffset.UtcNow, Payload: new { agentId, executionId }, ExecutionId: executionId, StreamId: streamId));

            if (runRepository is not null && entryNodeId is not null)
            {
                (await runRepository.FindAsync(runId, CancellationToken.None).ConfigureAwait(false))?.UpsertStep(entryNodeId, step => step.Status = RunStatus.Running);
                eventBus.Publish(new RunEvent(RunId: runId, DefinitionId: agentId, RunKind: RunKind.Agent, Kind: RunEventKind.node_updated, EventName: "node_updated", OccurredAtUtc: DateTimeOffset.UtcNow, ExecutionId: executionId, StreamId: streamId));
            }

            try
            {
                // A failed run fails its execution, as every caller of a child does.
                var result = (await executable.ExecuteAsync(args, runCtx, CancellationToken.None).ConfigureAwait(false)).ThrowIfFailed(executable.Definition);

                // Node/step status must be committed BEFORE the top-level run status flips to
                // Completed: the frontend poll loop stops the instant it observes the run as
                // completed, so if the node write landed after that, the node freezes on its
                // last-seen (Running/blue) color forever — see AgentTurnOutcomeReporter, which
                // owns the top-level flip below.
                if (result.Status != ExecutableStatus.WaitingFor)
                {
                    var completedCtx = runRepository is null ? null : await runRepository.FindAsync(runId, CancellationToken.None).ConfigureAwait(false);
                    completedCtx?.UpsertStep(agentId, step => { step.Status = RunStatus.Completed; step.Outputs = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["output"] = result.Content }; });
                    if (entryNodeId is not null)
                        completedCtx?.UpsertStep(entryNodeId, step => step.Status = RunStatus.Completed);
                    await Agentivity.Infrastructure.Agentic.Agent.AgentProgressWriter.SetPayloadAsync(runRepository, runId, body.Input, result.Content).ConfigureAwait(false);
                    if (entryNodeId is not null)
                        eventBus.Publish(new RunEvent(RunId: runId, DefinitionId: agentId, RunKind: RunKind.Agent, Kind: RunEventKind.node_updated, EventName: "node_updated", OccurredAtUtc: DateTimeOffset.UtcNow, ExecutionId: executionId, StreamId: streamId));
                }

                if (result.Status != ExecutableStatus.WaitingFor)
                    await KeepAgentTurnAsync(threads, executionId, runId, streamId, firstTurn, body.Input, result.Content, executable.Definition, startedBy).ConfigureAwait(false);
                var completed = await AgentTurnOutcomeReporter.ReportAsync(runRepository, eventBus, runId, agentId, executionId, result.Status, result.Content, CancellationToken.None, streamId).ConfigureAwait(false);
                if (!completed)
                {
                    executionCtx.SetState("paused");
                    await executionRepository.AddAsync(executionCtx, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    executionCtx.SetState("completed");
                    await ExecutionJobs.SettleAsync(runCtx, executionCtx, monthlyRuns, CancellationToken.None).ConfigureAwait(false);
                    await executionRepository.AddAsync(executionCtx, CancellationToken.None).ConfigureAwait(false);
                }
                finished?.Invoke(result, null);
            }
            catch (RunPausedException paused)
            {
                // Paused durably between two of its rounds: its conversation is saved, it goes on from there when taken up again.
                await SetRunStateAsync(runRepository, runId, RunStatus.Paused).ConfigureAwait(false);
                executionCtx.SetState("paused");
                await executionRepository.AddAsync(executionCtx, CancellationToken.None).ConfigureAwait(false);
                eventBus.Publish(new RunEvent(RunId: runId, DefinitionId: agentId, RunKind: RunKind.Agent, Kind: RunEventKind.run_updated, EventName: "agent_run_paused", OccurredAtUtc: DateTimeOffset.UtcNow, Payload: new { state = "paused" }, ExecutionId: executionId, StreamId: streamId));
                finished?.Invoke(null, paused);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Agent execution {ExecutionId} failed.", executionId);
                var failedAt = DateTimeOffset.UtcNow;
                await SetRunStateAsync(runRepository, runId, RunStatus.Failed, ex.Message, failedAt).ConfigureAwait(false);
                var failedCtx = runRepository is null ? null : await runRepository.FindAsync(runId, CancellationToken.None).ConfigureAwait(false);
                failedCtx?.AppendError(ex.Message);
                if (entryNodeId is not null)
                    failedCtx?.UpsertStep(entryNodeId, step => { step.Status = RunStatus.Failed; step.Error = ex.Message; });
                executionCtx.SetState("failed");
                await executionRepository.AddAsync(executionCtx, CancellationToken.None).ConfigureAwait(false);
                eventBus.Publish(new RunEvent(RunId: runId, DefinitionId: agentId, RunKind: RunKind.Agent, Kind: RunEventKind.run_failed, EventName: "agent_run_failed", OccurredAtUtc: failedAt, Payload: new { error = ex.Message }, Terminal: true, ExecutionId: executionId, StreamId: streamId));
                finished?.Invoke(null, ex);
            }
        }, CancellationToken.None, kind: "agent");

        return Results.Accepted($"/api/v1/executions/{executionId}", BuildResponse(executionId, runCtx.Execution.StreamId, runId, agentId, "agent", ExecutionContext.StateOf(runCtx.Status), createdAt, streamAfter));
    }

    private static async Task<IResult> StartTeamAsync(IExecutable executable, StartExecutionRequest body, RunContext runCtx, ITeamEngine teamEngine, IAgenticRepository catalogue, IRunEventBus eventBus, IRepository<ExecutionContext, ExecutionRecord> executionRepository, ILoggerFactory loggerFactory, CancellationToken ct, Caller? startedBy, Action<ExecutorResult?, Exception?>? finished, MonthlyRuns? monthlyRuns, long? streamAfter, Agentivity.Infrastructure.Interactions.IInteractionThreadStore? threads = null, bool firstTurn = true)
    {
        // The team was checked before the execution was created (RefuseTeamAsync).
        var args = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["input"] = body.Input };
        // Its answer reads in its conversation, as an agent's does, when no member's chat wrote it there.
        Func<ExecutorResult, Task> keep = result => result.Status == ExecutableStatus.WaitingFor
            ? Task.CompletedTask
            : KeepAgentTurnAsync(threads, runCtx.Execution.ExecutionId, runCtx.RunId, runCtx.Execution.StreamId, firstTurn, body.Input, result.Content, executable.Definition, startedBy, team: true);
        return await RunExecutableAsync(executable, body, runCtx, args, "team", eventBus, executionRepository, loggerFactory, ct, startedBy, finished, monthlyRuns, streamAfter, keep).ConfigureAwait(false);
    }

    /// <summary>
    /// Why the team cannot be launched, or null when it can. TeamExecutable.ExecuteAsync does not check it, so it is checked here —
    /// before the execution and its run are created, so that a refusal leaves nothing behind.
    /// </summary>
    private static async Task<IResult?> RefuseTeamAsync(string teamId, ITeamEngine teamEngine, IAgenticRepository catalogue, CancellationToken ct)
    {
        var teamResult = await catalogue.GetTeamAsync(teamId, ct).ConfigureAwait(false);
        if (!teamResult.IsSuccess)
            return Results.NotFound(new { error = $"Team '{teamId}' not found.", detail = teamResult.Error });

        var validation = await teamEngine.ValidateAsync(teamResult.Value!, ct).ConfigureAwait(false);
        return validation.IsValid ? null : Results.Problem(string.Join("; ", validation.Errors), statusCode: 422, title: "Team configuration is invalid");
    }

    private static async Task<IResult> StartWorkflowAsync(IExecutable executable, StartExecutionRequest body, RunContext runCtx, IRunEventBus eventBus, IRepository<ExecutionContext, ExecutionRecord> executionRepository, ILoggerFactory loggerFactory, CancellationToken ct, Caller? startedBy, Action<ExecutorResult?, Exception?>? finished, MonthlyRuns? monthlyRuns)
    {
        var args = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase) { ["input"] = body.Input };
        foreach (var (name, value) in body.Inputs ?? new Dictionary<string, object?>())
            args[name] = value;
        // The files sent with the message: under "files", and in its file input when it was not given (see WorkflowStartInputs.FillFiles).
        if (body.KeptFiles is { Count: > 0 } turnFiles)
            args["files"] = turnFiles;
        if (body.KeptValues is { Count: > 0 } turnValues)
            args["values"] = turnValues;
        return await RunExecutableAsync(executable, body, runCtx, args, "workflow", eventBus, executionRepository, loggerFactory, ct, startedBy, finished, monthlyRuns).ConfigureAwait(false);
    }

    /// <summary>
    /// Shared run/track/complete/fail path for entity kinds (team, workflow) whose
    /// <see cref="IExecutable"/> adapter needs no kind-specific post-execution handling beyond
    /// reading back <see cref="RunContext.Status"/> — unlike the agent path, which has its own
    /// node/step bookkeeping, HIL <c>WaitingFor</c> handling, and <c>AgentTurnOutcomeReporter</c>
    /// reporting and stays a separate method (<see cref="StartAgentAsync"/>) for that reason.
    /// </summary>
    private static async Task<IResult> RunExecutableAsync(IExecutable executable, StartExecutionRequest body, RunContext runCtx, IReadOnlyDictionary<string, object?> args, string entityKind, IRunEventBus eventBus, IRepository<ExecutionContext, ExecutionRecord> executionRepository, ILoggerFactory loggerFactory, CancellationToken ct, Caller? startedBy, Action<ExecutorResult?, Exception?>? finished = null, MonthlyRuns? monthlyRuns = null, long? streamAfter = null, Func<ExecutorResult, Task>? keepTurn = null)
    {
        var runId = runCtx.RunId;
        var executionCtx = runCtx.Execution;
        var executionId = executionCtx.ExecutionId;
        var entityId = executable.Definition.Id;
        var createdAt = DateTimeOffset.UtcNow;
        var logger = loggerFactory.CreateLogger($"Executions.{entityKind}");

        executionCtx.AttachRun(entityId, entityKind, body.Input, runId, startedBy);
        await executionRepository.AddAsync(executionCtx, ct).ConfigureAwait(false);

        _ = SpaceScope.RunUnlimited(async () =>
        {
            try
            {
                // A failed run fails its execution, as every caller of a child does.
                var result = (await executable.ExecuteAsync(args, runCtx, CancellationToken.None).ConfigureAwait(false)).ThrowIfFailed(executable.Definition);
                // Written before its execution says it has ended, so that whoever reads it then finds the answer.
                if (keepTurn is not null)
                    await keepTurn(result).ConfigureAwait(false);
                // A caught, structured failure (e.g. LlmCallException converted to a Failed graph
                // task) never rethrows here — it only flips RunContext.Status; and a run that asked a
                // person something returns here waiting for the answer. Reading that back rather than
                // assuming "completed" is what keeps the Execution's state consistent with its run's
                // actual outcome (see ExecutionContext.StateOf).
                executionCtx.SetState(ExecutionContext.StateOf(runCtx.Status));
                await ExecutionJobs.SettleAsync(runCtx, executionCtx, monthlyRuns, CancellationToken.None).ConfigureAwait(false);
                await executionRepository.AddAsync(executionCtx, CancellationToken.None).ConfigureAwait(false);
                finished?.Invoke(result, null);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "{EntityKind} execution {ExecutionId} failed.", entityKind, executionId);
                executionCtx.SetState("failed");
                await executionRepository.AddAsync(executionCtx, CancellationToken.None).ConfigureAwait(false);
                finished?.Invoke(null, ex);
            }
        }, CancellationToken.None, kind: entityKind);

        return Results.Accepted($"/api/v1/executions/{executionId}", BuildResponse(executionId, runCtx.Execution.StreamId, runId, entityId, entityKind, ExecutionContext.StateOf(runCtx.Status), createdAt, streamAfter));
    }

    // ── Shared helpers ────────────────────────────────────────────────────────

    /// <summary>
    /// Unified response returned by all start endpoints.
    /// <c>streamUrl</c> always points to the execution-level SSE stream.
    /// <c>runId</c> is provided for callers that need it for inspector/status polling.
    /// </summary>
    private static async ValueTask SetRunStateAsync(IRepository<RunContext, RunRecord>? runRepository, string runId, RunStatus state, string? error = null, DateTimeOffset? completedAt = null, CancellationToken ct = default)
    {
        if (runRepository is null) return;
        var ctx = await runRepository.FindAsync(runId, ct).ConfigureAwait(false);
        if (ctx is null) return;
        ctx.SetStatus(state, error, completedAt);
        await runRepository.AddAsync(ctx, ct).ConfigureAwait(false);
    }

    internal static object BuildResponse(string executionId, string streamId, string runId, string entityId, string entityKind, string state, DateTimeOffset createdAt, long? streamAfter = null) =>
        new
        {
            executionId,
            streamId,
            runId,
            entityId,
            entityKind,
            state,
            createdAt,
            streamUrl = streamAfter is { } after ? $"/api/v1/streams/{streamId}/events?after={after}" : $"/api/v1/streams/{streamId}/events",
        };

    internal static RunKind ToRunKind(ExecutableKind kind) =>
        kind switch
        {
            ExecutableKind.Team => RunKind.Team,
            ExecutableKind.Workflow => RunKind.Workflow,
            _ => RunKind.Agent,
        };

    private static IResult ValidationError(string code, string message) =>
        Results.BadRequest(new { status = "failed", code, message });
}

/// <summary>Request to start an execution of any entity (agent, team, workflow).</summary>
public sealed record StartExecutionRequest(
    /// <summary>ID of the entity to execute.</summary>
    string EntityId,
    /// <summary>Free-text input / goal.</summary>
    string Input,
    /// <summary>Optional existing execution id: the message goes on in that conversation, once its last run has ended.</summary>
    string? ExecutionId = null,
    int? MaxAgentIterations = null,
    /// <summary>
    /// Images attached to this turn (vision). Agent-kind executions only for now — see
    /// <see cref="ExecutionService.StartAgentAsync"/>. A Host-layer DTO kept distinct from the
    /// internal <see cref="Agentivity.Infrastructure.Core.Llm.ImageAttachment"/> type so the
    /// request contract doesn't couple to the LLM-layer type.
    /// </summary>
    IReadOnlyList<ImageAttachmentDto>? Images = null,
    /// <summary>Values a workflow is started with, by their names (what its steps read, see <see cref="Agentivity.Infrastructure.Workflows.WorkflowStartInputs"/>).</summary>
    IReadOnlyDictionary<string, object?>? Inputs = null,
    /// <summary>
    /// Files sent with this message, by their id (as <c>POST /api/v1/uploads</c> answers: <c>"3f2a…"</c> or <c>{"id": "3f2a…"}</c>), 20 at
    /// most: the photos of a conversation, a PDF. An agent is given them (numbered, named, with their id), every member of a team too, a
    /// workflow under <c>files</c> and in its file input.
    /// </summary>
    IReadOnlyList<object?>? Files = null,
    /// <summary>
    /// Values sent with this message, each with its type, by name (<c>{"budget": {"type": "number", "value": 1200}, "photo": {"type":
    /// "imageref", "value": {"id": "3f2a…"}}}</c>): an agent is given them as they are (a photo shown, a number a number), every member of
    /// a team too. A value of another type than the one it says is refused.
    /// </summary>
    System.Text.Json.JsonElement? Values = null
)
{
    /// <summary>The values of the turn, read with their types (set once they are checked; never read from a request).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Agentivity.Domain.Arguments.TypedValues? KeptValues { get; init; }

    /// <summary>The files of the turn, as the workspace keeps them for the execution (set once they are checked; never read from a request).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyList<Agentivity.Domain.Arguments.FileRef>? KeptFiles { get; init; }
}

/// <summary>An image attached to a chat turn, sent inline as base64 (no upload endpoint).</summary>
public sealed record ImageAttachmentDto(string Base64Data, string MimeType);
