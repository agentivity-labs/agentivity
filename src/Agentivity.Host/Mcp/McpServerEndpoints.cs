using Agentivity.Infrastructure.Mcp;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Agentivity.Domain.Executable;
using Agentivity.Host.Executions;
using Agentivity.Infrastructure.Agentic;
using Agentivity.Infrastructure.Agentic.Team;
using Agentivity.Infrastructure.Execution.Executable;
using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Execution.Runs;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Core.Json;
using Agentivity.Infrastructure.Interactions;
using Agentivity.Infrastructure.Interactions.Chat.Services;
using Agentivity.Infrastructure.Agentic.Agent;
using Agentivity.Domain.Run;
using Agentivity.Infrastructure.Repository;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Observability.Contracts.Events;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using ExecutionContext = Agentivity.Infrastructure.Execution.Executions.ExecutionContext;

namespace Agentivity.Host.Mcp;

/// <summary>
/// The instance as an MCP server, at <c>/mcp</c> (Streamable HTTP): an AI assistant finds there, as tools, the agents, teams and
/// workflows its caller may run, and runs them. A tool gives the answer of what it ran, and its named outputs.
/// <para>
/// A tool asks what its element needs to start: an agent its message, a team its goal, a workflow the values its steps read from
/// the start (<see cref="WorkflowStartInputs"/>) — nothing for one that asks once started. What waits for a person, or runs
/// longer than <see cref="WaitSecondsKey"/>, gives its execution, and <c>result</c> tells later how it ends (the caller's own
/// executions only). What it asks through its AI assistant channel, <c>respond</c> answers (for the same caller); what it asks a
/// person elsewhere stays theirs.
/// </para>
/// <para>
/// It follows the rights of the caller, as every route does: on an instance with sign-in, a person, or an API key with the
/// permission mcp, which sees only the Solutions it opens; never a web page. A page of another site cannot reach it from a browser (DNS rebinding).
/// When there are more elements than <see cref="ListedToolsKey"/>, the assistant gets two tools instead, to find and to run.
/// </para>
/// </summary>
public static partial class McpServerEndpoints
{
    public const string Route = "/mcp";
    public const string ListedToolsKey = "Mcp:ListedTools";
    public const int DefaultListedTools = 50;
    public const string WaitSecondsKey = "Mcp:WaitSeconds";
    public const int DefaultWaitSeconds = 50;

    // Said plainly: an assistant that read "screens a CV" asked for a CV and for leave to send it, and ran nothing.
    private const string NothingToGive = "run it without any data, none is asked of you and none is sent; once started it asks a person for what it needs, where it asks it, and result tells how it ends.";

    private const string Find = "find";
    private const string Run = "run";
    private const string Result = "result";
    private const string Respond = "respond";

    // The channel of the AI assistant (see AssistantChannelNode): the only one answered here.
    private const string AssistantChannel = "assistant";

    public static IServiceCollection AddAgentivityMcp(this IServiceCollection services)
    {
        services
            .AddMcpServer(options => options.ServerInfo = new Implementation { Name = "Agentivity", Version = typeof(McpServerEndpoints).Assembly.GetName().Version?.ToString(3) ?? "1.0.0" })
            // Each call is answered within its HTTP request, as the caller who made it: nothing is kept between two.
            .WithHttpTransport(options => options.Stateless = true)
            .WithListToolsHandler(ListToolsAsync)
            .WithCallToolHandler(CallToolAsync);
        return services;
    }

    public static WebApplication MapAgentivityMcp(this WebApplication app)
    {
        // A browser always says which page calls: one of another site is refused (an MCP client outside a browser says none).
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments(Route) && context.RequestServices.GetRequiredService<IEdition>() is var edition && !edition.Has(EditionFeatures.Mcp))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(EditionRefusals.Feature(edition, "the MCP server")).ConfigureAwait(false);
                return;
            }

            if (context.Request.Path.StartsWithSegments(Route) && context.Request.Headers.Origin.ToString() is { Length: > 0 } origin && !IsOwnOrigin(context.Request, origin))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { error = "origin_not_allowed", message = "The MCP server answers MCP clients, not the pages of other sites." }).ConfigureAwait(false);
                return;
            }

            await next(context).ConfigureAwait(false);
        });
        app.MapMcp(Route).ForApps(AppAccess.Mcp).WithSummary("The MCP server: the agents, teams and workflows the caller may run, as tools");
        return app;
    }

    // The address the browser used may be the one of a gateway in front (X-Forwarded-Host): a page of another site cannot
    // set that header without a preflight, so it does not open the door to it.
    private static bool IsOwnOrigin(HttpRequest request, string origin) =>
        string.Equals(origin.TrimEnd('/'), $"{request.Scheme}://{request.Host}", StringComparison.OrdinalIgnoreCase)
        || string.Equals(origin.TrimEnd('/'), $"https://{request.Host}", StringComparison.OrdinalIgnoreCase)
        || (request.Headers["X-Forwarded-Host"].ToString() is { Length: > 0 } forwarded
            && string.Equals(origin.TrimEnd('/'), $"https://{forwarded}", StringComparison.OrdinalIgnoreCase));

    // ── The tools ────────────────────────────────────────────────────────────

    private static async ValueTask<ListToolsResult> ListToolsAsync(RequestContext<ListToolsRequestParams> request, CancellationToken ct)
    {
        var elements = await ElementsAsync(request, ct).ConfigureAwait(false);
        var listed = request.Services!.GetRequiredService<IConfiguration>().GetValue(ListedToolsKey, DefaultListedTools);
        var modules = ModulesOf(request).SelectMany(s => s.Tools()).Select(t => new Tool { Name = t.Name, Title = t.Title, Description = t.Description, InputSchema = t.InputSchema });
        if (elements.Count > listed)
            return new ListToolsResult { Tools = [FindTool(), RunTool(), ResultTool(), RespondTool(), .. modules] };
        return new ListToolsResult { Tools = [.. elements.Select(e => ToolOf(e.Definition, e.Name)), ResultTool(), RespondTool(), .. modules] };
    }

    private static async ValueTask<CallToolResult> CallToolAsync(RequestContext<CallToolRequestParams> request, CancellationToken ct)
    {
        var name = request.Params?.Name ?? string.Empty;
        var arguments = request.Params?.Arguments ?? new Dictionary<string, JsonElement>();
        var elements = await ElementsAsync(request, ct).ConfigureAwait(false);

        if (name == Find && !elements.Any(e => e.Name == Find))
            return FindResult(elements, Text(arguments, "query"));
        if (name == Result && !elements.Any(e => e.Name == Result))
            return await ResultAsync(request, elements, Text(arguments, "execution"), ct).ConfigureAwait(false);
        if (name == Respond && !elements.Any(e => e.Name == Respond))
            return await RespondAsync(request, elements, Text(arguments, "execution"), Text(arguments, "answer"), Text(arguments, "question"), ct).ConfigureAwait(false);

        if (!elements.Any(e => e.Name == name) && ModulesOf(request).FirstOrDefault(s => s.Tools().Any(t => t.Name == name)) is { } source)
        {
            var answer = await source.CallAsync(name, arguments.ToDictionary(a => a.Key, a => Text(arguments, a.Key)), ct).ConfigureAwait(false);
            return new CallToolResult { IsError = answer.IsError, Content = [new TextContentBlock { Text = answer.Text }] };
        }

        var byId = name == Run && !elements.Any(e => e.Name == Run);
        var element = byId
            ? elements.Select(e => e.Definition).FirstOrDefault(d => string.Equals(d.Id, Text(arguments, "id"), StringComparison.OrdinalIgnoreCase))
            : elements.Where(e => e.Name == name).Select(e => e.Definition).FirstOrDefault();
        if (element is null)
            return Problem(byId ? "There is no agent, team or workflow with this id: use find to know them." : $"There is no tool '{name}'.");

        // Through run, the values are its inputs object, and its input text; through the element's own tool, its arguments.
        var given = byId
            ? (arguments.TryGetValue("inputs", out var inputs) && inputs.ValueKind == JsonValueKind.Object ? inputs.EnumerateObject().ToDictionary(p => p.Name, p => ValueOf(p.Value), StringComparer.OrdinalIgnoreCase) : new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase))
            : arguments.ToDictionary(a => a.Key, a => ValueOf(a.Value), StringComparer.OrdinalIgnoreCase);
        if (byId && Text(arguments, "input") is { } text)
            given["input"] = text;

        var needs = StartInputsOf(element);
        var missing = needs.Where(i => i.Required && (!given.TryGetValue(i.Name, out var value) || value is null || value is string { Length: 0 })).Select(i => i.Name).ToList();
        if (missing.Count > 0)
            return Problem($"The {KindOf(element).ToLowerInvariant()} \"{element.Name}\" needs {string.Join(", ", missing)} to start.");

        // What it does not read is left aside, and the caller is told: an assistant that still knows an older tool (with an input)
        // gave CV Screening its CV, which landed in its chat as a message before its welcome, and the CV was asked again anyway.
        var aside = given.Keys.Where(k => !needs.Any(i => string.Equals(i.Name, k, StringComparison.OrdinalIgnoreCase))).ToList();
        foreach (var unread in aside)
            given.Remove(unread);

        var result = await RunAsync(request, element, given, ct).ConfigureAwait(false);
        if (aside.Count > 0)
            result.Content.Insert(0, new TextContentBlock
            {
                Text = $"Not used: {string.Join(", ", aside)}. The {KindOf(element).ToLowerInvariant()} \"{element.Name}\" {(needs.Count == 0 ? "needs nothing to start: it asks what it needs once started, where it asks it" : $"reads only {string.Join(", ", needs.Select(i => i.Name))}")}.",
            });
        return result;
    }

    // What the caller may run, each with its tool name: with an API key, only the Solutions it opens.
    private static async Task<List<(IExecutableDefinition Definition, string Name)>> ElementsAsync(MessageContext request, CancellationToken ct)
    {
        var definitions = await request.Services!.GetRequiredService<IExecutableResolver>().ListAsync(null, ct).ConfigureAwait(false);
        if (HttpOf(request) is { } http && await Agentivity.Infrastructure.Identity.AppReach.OfAsync(http, ct).ConfigureAwait(false) is { } opened)
            definitions = [.. definitions.Where(d => opened.Contains(d.Id))];
        return [.. definitions.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).Select(d => (d, NameOf(d)))];
    }

    // The tools of the modules (building, the assistant): a person's, never an API key's, which builds nothing.
    private static IEnumerable<IMcpToolSource> ModulesOf(MessageContext request) =>
        HttpOf(request) is { } http && AgentivityAuthentication.AppOf(http.User) is not null ? [] : request.Services!.GetServices<IMcpToolSource>();

    private static HttpContext? HttpOf(MessageContext request) => request.Services?.GetService<IHttpContextAccessor>()?.HttpContext;

    // A tool is named after its element (letters, digits and '_', as MCP asks), with the start of its id so that two elements
    // of the same name stay two tools.
    private static string NameOf(IExecutableDefinition definition)
    {
        var words = NotAWordCharacter().Replace(definition.Name.ToLowerInvariant(), "_").Trim('_');
        if (words.Length > 48)
            words = words[..48].TrimEnd('_');
        var id = NotAWordCharacter().Replace(definition.Id.ToLowerInvariant(), string.Empty);
        return $"{(words.Length == 0 ? definition.Kind.ToString().ToLowerInvariant() : words)}_{id[..Math.Min(6, id.Length)]}";
    }

    private static Tool ToolOf(IExecutableDefinition definition, string name)
    {
        var named = definition.Outputs.Select(o => o.Name).Where(n => !string.Equals(n, NamedOutputs.Answer, StringComparison.OrdinalIgnoreCase)).ToList();
        var about = new StringBuilder($"{KindOf(definition)} \"{definition.Name}\"");
        about.Append(string.IsNullOrWhiteSpace(definition.Role) ? "." : $": {definition.Role.Trim()}");
        if (named.Count > 0)
            about.Append($" It gives its answer, and {string.Join(", ", named)}.");
        var inputs = StartInputsOf(definition);
        if (inputs.Count == 0)
            about.Append($" It needs nothing to start: {NothingToGive}");
        about.Append(" When it waits for a person or runs long, its execution is given: result tells later how it ends.");
        return new Tool
        {
            Name = name,
            Title = definition.Name,
            Description = about.ToString(),
            InputSchema = SchemaOf(inputs),
        };
    }

    // What the element needs to start: an agent its message, a team its goal, a workflow what its steps read from the start
    // (a workflow known only by its id may read a text: offered, never required).
    private static IReadOnlyList<WorkflowStartInput> StartInputsOf(IExecutableDefinition definition) =>
        definition switch
        {
            { Kind: ExecutableKind.Agent } => [new WorkflowStartInput("input", "string", true, "What to ask the agent.")],
            { Kind: ExecutableKind.Team } => [new WorkflowStartInput("input", "string", true, "The goal given to the team.")],
            WorkflowEntity workflow => WorkflowStartInputs.Of(workflow),
            _ => [new WorkflowStartInput("input", "string", false, "A text it receives at the start, when it reads one.")],
        };

    private static JsonElement SchemaOf(IReadOnlyList<WorkflowStartInput> inputs) =>
        JsonSerializer.SerializeToElement(new Dictionary<string, object>
        {
            ["type"] = "object",
            ["properties"] = inputs.ToDictionary(i => i.Name, i => (object)new { type = i.Type, description = i.Description }),
            ["required"] = inputs.Where(i => i.Required).Select(i => i.Name).ToArray(),
        });

    private static Tool FindTool() =>
        new()
        {
            Name = Find,
            Title = "Find an agent, a team or a workflow",
            Description = "Lists the agents, teams and workflows you may run whose name or description holds the words asked (all of them without words), with their id for run.",
            InputSchema = JsonSerializer.SerializeToElement(new { type = "object", properties = new { query = new { type = "string", description = "Words of what you look for." } } }),
        };

    private static Tool RunTool() =>
        new()
        {
            Name = Run,
            Title = "Run an agent, a team or a workflow",
            Description = "Runs the agent, team or workflow of this id (from find), with what it needs to start (find says it), and gives its answer and its named outputs. When it waits for a person or runs long, its execution is given: result tells later how it ends.",
            InputSchema = JsonSerializer.SerializeToElement(new
            {
                type = "object",
                properties = new
                {
                    id = new { type = "string", description = "Its id, as find gives it." },
                    input = new { type = "string", description = "The message of an agent, the goal of a team, or the input text of a workflow that reads one." },
                    inputs = new { type = "object", description = "The values a workflow starts with, by their names, as find lists them." },
                },
                required = new[] { "id" },
            }),
        };

    private static Tool ResultTool() =>
        new()
        {
            Name = Result,
            Title = "How an execution ends",
            Description = "Tells how an execution you started ends: its answer and named outputs once it is done, what it waits for while a person has to answer, or that it still runs.",
            InputSchema = JsonSerializer.SerializeToElement(new
            {
                type = "object",
                properties = new { execution = new { type = "string", description = "The execution, as a run gave it." } },
                required = new[] { "execution" },
            }),
        };

    private static Tool RespondTool() =>
        new()
        {
            Name = Respond,
            Title = "Answer what an execution asks",
            Description = "Answers a question an execution you started asks through its AI assistant channel, then tells how it goes on: its next question, or how it ends. Ask your user when you do not have the answer. What it asks a person through another channel is not answered here.",
            InputSchema = JsonSerializer.SerializeToElement(new
            {
                type = "object",
                properties = new
                {
                    execution = new { type = "string", description = "The execution, as a run gave it." },
                    answer = new { type = "string", description = "The answer, as text." },
                    question = new { type = "string", description = "The id of the question, when the execution asks several at once." },
                },
                required = new[] { "execution", "answer" },
            }),
        };

    private static CallToolResult FindResult(List<(IExecutableDefinition Definition, string Name)> elements, string? query)
    {
        var words = (query ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var found = elements
            .Where(e => words.All(w => $"{e.Definition.Name} {e.Definition.Role}".Contains(w, StringComparison.OrdinalIgnoreCase)))
            .Take(25)
            .Select(e => $"- {e.Definition.Name} ({KindOf(e.Definition).ToLowerInvariant()}), id {e.Definition.Id}{(string.IsNullOrWhiteSpace(e.Definition.Role) ? "" : $": {e.Definition.Role.Trim()}")}{Needs(e.Definition)}")
            .ToList();
        return new CallToolResult { Content = [new TextContentBlock { Text = found.Count == 0 ? "Nothing matches these words." : string.Join("\n", found) }] };
    }

    private static string Needs(IExecutableDefinition definition) =>
        StartInputsOf(definition) is { Count: > 0 } inputs
            ? $" (needs to start: {string.Join("; ", inputs.Select(i => $"{(i.Name == "input" ? "input" : $"inputs.{i.Name}")}{(i.Required ? "" : ", optional")}: {i.Description}"))})"
            : $" (needs nothing to start: {NothingToGive.TrimEnd('.')})";

    // Starts the element as the caller, the way the Studio does (the same execution, history and events), and waits for its answer
    // as long as an assistant waits for a tool.
    private static async Task<CallToolResult> RunAsync(MessageContext request, IExecutableDefinition element, Dictionary<string, object?> given, CancellationToken ct)
    {
        var services = request.Services!;
        var caller = Caller.From(request.User);
        var input = given.TryGetValue("input", out var text) && text is string said ? said : string.Empty;
        var done = new TaskCompletionSource<(ExecutorResult? Result, Exception? Error)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = await services.GetRequiredService<ExecutionService>().StartAsync(
            new StartExecutionRequest(element.Id, input, Inputs: element.Kind == ExecutableKind.Workflow ? given : null),
            services.GetRequiredService<IExecutableResolver>(),
            services.GetRequiredService<IRunEventBus>(),
            services.GetService<ITeamEngine>(),
            services.GetRequiredService<IAgenticRepository>(),
            services.GetService<WorkflowEngine>(),
            services.GetRequiredService<IRepository<ExecutionContext, ExecutionRecord>>(),
            services.GetRequiredService<ILoggerFactory>(),
            ct,
            services.GetService<IRepository<RunContext, RunRecord>>(),
            caller,
            (result, error) => done.TrySetResult((result, error))
        ).ConfigureAwait(false);

        if (started is not IStatusCodeHttpResult { StatusCode: StatusCodes.Status202Accepted })
            return Problem($"The {KindOf(element).ToLowerInvariant()} \"{element.Name}\" could not start.");
        var executionId = (started as IValueHttpResult)?.Value is { } value ? JsonSerializer.SerializeToElement(value).GetProperty("executionId").GetString() : null;

        (ExecutorResult? Result, Exception? Error) ended;
        try
        {
            ended = await done.Task.WaitAsync(TimeSpan.FromSeconds(services.GetRequiredService<IConfiguration>().GetValue(WaitSecondsKey, DefaultWaitSeconds)), ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            return Said($"The {KindOf(element).ToLowerInvariant()} \"{element.Name}\" still runs (execution {executionId}): call result with this execution later to know how it ends.");
        }

        var (answer, failure) = ended;
        if (failure is not null || answer?.Status == ExecutableStatus.Failed)
            return Problem($"The {KindOf(element).ToLowerInvariant()} \"{element.Name}\" failed: {failure?.Message ?? answer?.Content}");
        if (answer?.Status == ExecutableStatus.WaitingFor)
            return Said(Waiting(services, element, executionId));
        return Done(answer?.Content, answer?.Outputs);
    }

    // How an execution the caller started ends, asked after the run gave it back: done, waiting for a person, or still running.
    private static async Task<CallToolResult> ResultAsync(MessageContext request, List<(IExecutableDefinition Definition, string Name)> elements, string? executionId, CancellationToken ct)
    {
        var services = request.Services!;
        if (string.IsNullOrWhiteSpace(executionId))
            return Problem("Say which execution: its id, as a run gave it.");
        if (await OwnExecutionAsync(request, executionId, ct).ConfigureAwait(false) is not { } record)
            return Problem("There is no execution of yours with this id.");

        var element = elements.Select(e => e.Definition).FirstOrDefault(d => string.Equals(d.Id, record.EntityId, StringComparison.OrdinalIgnoreCase));
        var what = element is null ? $"The {record.EntityKind}" : $"The {KindOf(element).ToLowerInvariant()} \"{element.Name}\"";
        var run = await RootRunAsync(services, record, ct).ConfigureAwait(false);
        return record.State switch
        {
            "completed" => Done(AnswerOf(run, element), element is WorkflowEntity workflow && run is not null ? WorkflowResult(run, workflow).Outputs : null),
            "failed" => Problem($"{what} failed: {run?.Error ?? "no reason was kept."}"),
            "cancelled" => Said($"{what} was stopped before its end (execution {record.ExecutionId})."),
            // Its question can be there before its state says it waits.
            _ when Pending(services, record.ExecutionId).Count > 0 => Said(Waiting(services, element, record.ExecutionId)),
            "paused" => Said($"{what} is paused (execution {record.ExecutionId}): it goes on once it is taken up again."),
            _ => Said($"{what} still runs (execution {record.ExecutionId}): call result again later."),
        };
    }

    // Only one's own: an execution of someone else is as none.
    private static async Task<ExecutionRecord?> OwnExecutionAsync(MessageContext request, string executionId, CancellationToken ct)
    {
        var record = (await request.Services!.GetRequiredService<IRepository<ExecutionContext, ExecutionRecord>>().FindAsync(executionId.Trim(), ct).ConfigureAwait(false))?.ToRecord();
        return record?.StartedBy is { } startedBy && startedBy.Id == Caller.From(request.User)?.Id ? record : null;
    }

    // Answers a question of the assistant channel, then waits as a run does for what comes next: another question, or the end.
    private static async Task<CallToolResult> RespondAsync(MessageContext request, List<(IExecutableDefinition Definition, string Name)> elements, string? executionId, string? answer, string? questionId, CancellationToken ct)
    {
        var services = request.Services!;
        if (string.IsNullOrWhiteSpace(executionId))
            return Problem("Say which execution: its id, as a run gave it.");
        if (string.IsNullOrWhiteSpace(answer))
            return Problem("An answer is needed.");
        if (await OwnExecutionAsync(request, executionId, ct).ConfigureAwait(false) is not { } record)
            return Problem("There is no execution of yours with this id.");

        var pending = Pending(services, record.ExecutionId);
        var asked = pending.Where(IsForTheAssistant).ToList();
        if (asked.Count == 0)
            return Problem(pending.Count > 0 ? $"This execution waits for a person, through its {pending[0].ChannelType} channel: they answer it there." : "This execution waits for no answer.");
        var question = questionId is null ? (asked.Count == 1 ? asked[0] : null) : asked.FirstOrDefault(r => string.Equals(r.Id.ToString("D"), questionId.Trim(), StringComparison.OrdinalIgnoreCase));
        if (question is null)
            return Problem(questionId is null ? $"It asks several questions: say which, among {string.Join(", ", asked.Select(r => r.Id))}." : "This execution does not ask this question.");

        var caller = Caller.From(request.User);
        var said = await services.GetRequiredService<ChatService>().AnswerAsync(question, new ChatMessageRequest(answer, "user", caller?.Id, caller?.Name, null), ct).ConfigureAwait(false);
        if (!said.Resumed.IsSuccess)
            return Problem($"The answer could not be taken: {said.Resumed.Error}");

        var until = DateTimeOffset.UtcNow.AddSeconds(services.GetRequiredService<IConfiguration>().GetValue(WaitSecondsKey, DefaultWaitSeconds));
        var executions = services.GetRequiredService<IRepository<ExecutionContext, ExecutionRecord>>();
        while (DateTimeOffset.UtcNow < until)
        {
            var state = (await executions.FindAsync(record.ExecutionId, ct).ConfigureAwait(false))?.ToRecord().State;
            if (state is "completed" or "failed" or "cancelled" || Pending(services, record.ExecutionId).Any(r => r.Id != question.Id))
                break;
            await Task.Delay(TimeSpan.FromMilliseconds(250), ct).ConfigureAwait(false);
        }

        return await ResultAsync(request, elements, record.ExecutionId, ct).ConfigureAwait(false);
    }

    private static async Task<RunContext?> RootRunAsync(IServiceProvider services, ExecutionRecord record, CancellationToken ct)
    {
        var runs = services.GetService<IRepository<RunContext, RunRecord>>();
        var id = record.CurrentRunId ?? record.RunIds.FirstOrDefault();
        return runs is null || string.IsNullOrWhiteSpace(id) ? null : await runs.FindAsync(id, ct).ConfigureAwait(false);
    }

    // The answer of an ended run, as its kind keeps it: an agent's in its progress, a team's in its own, a workflow's from what its
    // steps gave (read again as it was read when it ended, its declared outputs included).
    private static string? AnswerOf(RunContext? run, IExecutableDefinition? element) =>
        run switch
        {
            null => null,
            { Kind: RunKind.Agent, Payload: { } payload } => AgentProgress.FromRecord(payload).Content,
            { Kind: RunKind.Team, Payload: { } payload } => TeamAnswer.Of(TeamProgress.FromRecord(payload)),
            { Kind: RunKind.Workflow } when element is WorkflowEntity workflow => WorkflowResult(run, workflow).Content,
            _ => null,
        };

    private static ExecutorResult WorkflowResult(RunContext run, WorkflowEntity workflow)
    {
        var state = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in run.Steps.Values)
        foreach (var (key, value) in step.Outputs)
            state[$"{step.Id}.{key}"] = value;
        var executed = run.Steps.Values.Where(s => s.Status == RunStatus.Completed).Select(s => s.Id).ToList();
        return ExecutorResult.FromWorkflowState(state, executed, workflow.DeclaredOutputs);
    }

    private static List<InteractionRequest> Pending(IServiceProvider services, string? executionId) =>
        string.IsNullOrWhiteSpace(executionId) || services.GetService<IInteractionRequestStore>() is not { } store
            ? []
            : [.. store.GetPendingRequests().Where(r => string.Equals(r.ExecutionId, executionId, StringComparison.OrdinalIgnoreCase) || string.Equals(r.RunId.ToString("D"), executionId, StringComparison.OrdinalIgnoreCase))];

    // What a person is asked, and where: the questions an execution waits on, with their fields, answered where they were asked.
    private static string Waiting(IServiceProvider services, IExecutableDefinition? element, string? executionId)
    {
        var text = new StringBuilder($"{(element is null ? "It" : $"The {KindOf(element).ToLowerInvariant()} \"{element.Name}\"")} waits for a person's answer (execution {executionId}).");
        var questions = Pending(services, executionId);
        foreach (var asked in questions)
        {
            // What the person reads; the title only when it is the workflow's own (not the platform's "Human interaction").
            var platformTitle = asked.Metadata.TryGetValue("human_review.internal_title", out var internalTitle) && internalTitle?.ToString() == asked.Title;
            var question = FirstSaid(WordsOfBlocks(asked), asked.Message, asked.Query, asked.Description);
            text.Append("\n- ");
            if (!platformTitle && !string.IsNullOrWhiteSpace(asked.Title) && asked.Title != question)
                text.Append($"\"{asked.Title}\"{(string.IsNullOrEmpty(question) ? "" : ": ")}");
            text.Append(question);
            if (asked.Fields.Count > 1)
                text.Append($" (fields: {string.Join(", ", asked.Fields.Select(f => $"{f.Label}{(f.Required ? "" : ", optional")}"))})");
            text.Append($" — asked through its {asked.ChannelType} channel");
            if (IsForTheAssistant(asked))
                text.Append($" (question {asked.Id})");
        }
        text.Append(questions.Any(IsForTheAssistant)
            ? "\nWhat is asked through the assistant channel is for you: get it from your user if you do not have it, and call respond with this execution and the answer."
            : "\nIt is answered where it is asked (in the Studio for a chat or a form). Call result with this execution later to know how it ends.");
        return text.ToString();
    }

    private static bool IsForTheAssistant(InteractionRequest asked) => string.Equals(asked.ChannelType, AssistantChannel, StringComparison.OrdinalIgnoreCase);

    private static string? FirstSaid(params string?[] texts) => texts.FirstOrDefault(t => !string.IsNullOrWhiteSpace(t))?.Trim();

    // What the blocks of an agent's question say: an assistant reads no widget, and a widget has no text of its own.
    private static string? WordsOfBlocks(InteractionRequest asked)
    {
        if (asked.Metadata?.GetValueOrDefault("human_review.tool_arguments_json")?.ToString() is not { Length: > 0 } arguments)
            return null;
        try
        {
            using var document = JsonDocument.Parse(arguments);
            if (!document.RootElement.TryGetProperty("content", out var content) || JsonContentBlocks.NormalizeContentArrayElement(content) is not { } blocks)
                return null;
            return string.Join(" ", blocks.EnumerateArray()
                .SelectMany(block => new[] { "text", "title", "question", "message", "description" }.Select(field => block.ValueKind == JsonValueKind.Object && block.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null))
                .Where(t => !string.IsNullOrWhiteSpace(t)));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static CallToolResult Done(string? answer, IReadOnlyDictionary<string, object?>? named)
    {
        var outputs = new Dictionary<string, object?>(named ?? new Dictionary<string, object?>(), StringComparer.OrdinalIgnoreCase) { [NamedOutputs.Answer] = answer };
        return new CallToolResult
        {
            Content = [new TextContentBlock { Text = NamedOutputs.Describe(answer ?? string.Empty, named ?? new Dictionary<string, object?>()) }],
            StructuredContent = JsonSerializer.SerializeToElement(outputs),
        };
    }

    private static CallToolResult Said(string text) => new() { Content = [new TextContentBlock { Text = text }] };

    // A value as a step reads it: text, a number, yes or no, or JSON as given.
    private static object? ValueOf(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.TryGetInt64(out var whole) ? whole : value.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            _ => value.Clone(),
        };

    private static CallToolResult Problem(string message) => new() { IsError = true, Content = [new TextContentBlock { Text = message }] };

    private static string? Text(IDictionary<string, JsonElement> arguments, string key) =>
        arguments.TryGetValue(key, out var value) ? (value.ValueKind == JsonValueKind.String ? value.GetString() : value.GetRawText()) : null;

    private static string KindOf(IExecutableDefinition definition) =>
        definition.Kind switch
        {
            ExecutableKind.Agent => "Agent",
            ExecutableKind.Team => "Team",
            _ => "Workflow",
        };

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotAWordCharacter();
}
