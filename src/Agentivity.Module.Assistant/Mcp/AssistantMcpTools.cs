using System.Text;
using System.Text.Json;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Infrastructure.Agentic;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Mcp;
using Agentivity.Infrastructure.Repository.Entities;
using Agentivity.Module.Assistant.Changesets;
using Agentivity.Module.Assistant.Loop;

namespace Agentivity.Module.Assistant.Mcp;

/// <summary>
/// The assistant of the Studio over MCP: an outside assistant talks to it as a person does, in the same conversation, on the same
/// draft, and saves it when its user agrees: what is new where a place was agreed, what exists where it is.
/// </summary>
public sealed class AssistantMcpTools(IBuilderApi api, AssistantTurns turns, IEntityRepository<WorkflowEntity>? workflows = null, IEntityRepository<AgentEntity>? agents = null) : IMcpToolSource
{
    public const string Send = "assistant_send";
    public const string Read = "assistant_read";
    public const string Solutions = "assistant_solutions";
    public const string Stop = "assistant_stop";
    public const string Save = "assistant_save";

    private const int MaxIssues = 10;

    /// <summary>How long a call waits for the turn before it says the assistant is still working.</summary>
    public TimeSpan Wait { get; init; } = TimeSpan.FromSeconds(50);

    public IReadOnlyList<McpToolDescription> Tools() =>
        !SpaceScope.MayBuildIn(SpaceScope.CurrentSpaceId)
            ? []
            :
            [
                new(Send, "Ask the Agentivity assistant", "Asks the Agentivity assistant to build or change agents, teams and workflows, and answers what it asks. It works on a draft: nothing is in the workspace until it is saved with assistant_save. Say what is wanted in plain words; it knows the platform. What it asks and the plans it states are for your user: show them as they are and pass on their answer, in place of answering yourself.", JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    properties = new
                    {
                        message = new { type = "string", description = "What you say to the assistant." },
                        solution = new { type = "string", description = "The solution to go on with, as a former answer gave it. Without it, a new conversation starts." },
                        entity = new { type = "string", description = "To change something that exists: the id of its agent, team or workflow. It is opened in a new draft." },
                    },
                    required = new[] { "message" },
                })),
                new(Read, "Read the Agentivity assistant", "Reads where a solution stands: waits for the assistant when it is still working, then gives its answer, what it asks, what the draft holds and what is wrong in it.", JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    properties = new { solution = new { type = "string", description = "The solution, as a former answer gave it." } },
                    required = new[] { "solution" },
                })),
                new(Stop, "Stop the Agentivity assistant", "Stops what the assistant is doing on a solution. What it built so far stays in the draft.", JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    properties = new { solution = new { type = "string", description = "The solution, as a former answer gave it." } },
                    required = new[] { "solution" },
                })),
                new(Save, "Save a solution of the Agentivity assistant", "Saves a draft in the workspace, when your user agrees: what exists is updated where it is, what is new goes in one folder, made if it is missing. For something new, propose a folder of its own to your user first; without a folder, this saves nothing and tells what to propose.", JsonSerializer.SerializeToElement(new
                {
                    type = "object",
                    properties = new
                    {
                        solution = new { type = "string", description = "The solution, as a former answer gave it." },
                        folder = new { type = "string", description = "Where what is new goes, as folder names from the top level separated by /. A single / is the top level." },
                    },
                    required = new[] { "solution" },
                })),
                new(Solutions, "List the solutions of the Agentivity assistant", "Lists the solutions your user has in progress with the Agentivity assistant.", JsonSerializer.SerializeToElement(new { type = "object", properties = new { } })),
            ];

    public async ValueTask<McpToolAnswer> CallAsync(string name, IReadOnlyDictionary<string, string?> arguments, CancellationToken cancellationToken = default)
    {
        if (!SpaceScope.MayBuildIn(SpaceScope.CurrentSpaceId))
            return new("Your user may not build in this workspace.", IsError: true);

        return name switch
        {
            Send => await SendAsync(Text(arguments, "message"), Text(arguments, "solution"), Text(arguments, "entity"), cancellationToken).ConfigureAwait(false),
            Read => await ReadAsync(Text(arguments, "solution"), cancellationToken).ConfigureAwait(false),
            Stop => await StopAsync(Text(arguments, "solution"), cancellationToken).ConfigureAwait(false),
            Save => await SaveAsync(Text(arguments, "solution"), Text(arguments, "folder"), cancellationToken).ConfigureAwait(false),
            Solutions => await ListAsync(cancellationToken).ConfigureAwait(false),
            _ => new($"There is no tool '{name}'.", IsError: true),
        };
    }

    private static string? Text(IReadOnlyDictionary<string, string?> arguments, string key) =>
        arguments.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : null;

    private async Task<McpToolAnswer> SendAsync(string? message, string? solution, string? entity, CancellationToken ct)
    {
        if (message is null)
            return new("Say something to the assistant: message is empty.", IsError: true);

        if (solution is not null)
        {
            if (await api.GetChangesetAsync(solution, ct).ConfigureAwait(false) is null)
                return NoSolution(solution);
        }
        else if (entity is not null)
        {
            var opened = await api.OpenEntityAsync(entity, ct).ConfigureAwait(false);
            if (opened is null)
                return new($"There is no agent, team or workflow '{entity}' in the workspace.", IsError: true);
            solution = opened.Id;
        }

        var turn = turns.Start(new AssistantTurnRequest(message, solution, Remote: true));
        return turn is null
            ? new($"The assistant is still working on solution {solution}: nothing was said. Call {Read} to follow it, then say this again, or {Stop} to stop it.", IsError: true)
            : await FollowAsync(turn, solution, ct).ConfigureAwait(false);
    }

    private async Task<McpToolAnswer> ReadAsync(string? solution, CancellationToken ct)
    {
        if (solution is null)
            return new("Say which solution: solution is empty.", IsError: true);
        if (await api.GetChangesetAsync(solution, ct).ConfigureAwait(false) is null)
            return NoSolution(solution);
        return turns.Find(solution) is { } turn ? await FollowAsync(turn, solution, ct).ConfigureAwait(false) : await ReportAsync(solution, null, ct).ConfigureAwait(false);
    }

    private async Task<McpToolAnswer> StopAsync(string? solution, CancellationToken ct)
    {
        if (solution is null)
            return new("Say which solution: solution is empty.", IsError: true);
        if (await api.GetChangesetAsync(solution, ct).ConfigureAwait(false) is null)
            return NoSolution(solution);
        if (turns.Find(solution) is not { } turn)
            return new("The assistant is not working on it.");
        turn.Stop();
        return new("Stopped. What it built so far stays in the draft.");
    }

    private async Task<McpToolAnswer> SaveAsync(string? solution, string? folder, CancellationToken ct)
    {
        if (solution is null)
            return new("Say which solution: solution is empty.", IsError: true);
        var changeset = await api.GetChangesetAsync(solution, ct).ConfigureAwait(false);
        if (changeset is null)
            return NoSolution(solution);
        if (turns.IsRunning(solution))
            return new($"The assistant is still working on it: nothing was saved. Call {Read} to wait for it, or {Stop} to stop it.", IsError: true);
        if (!changeset.Entities.Any(e => e.IsChanged))
            return new("Nothing was changed: there is nothing to save.");

        var news = changeset.Entities.Where(e => e.State == EntityStates.Created).ToList();
        if (news.Count > 0 && folder is null)
            return new($"Nothing was saved. New: {string.Join(", ", news.Select(e => $"{e.Name} ({e.Kind})"))}. Propose a place to your user, a folder of its own such as \"{NameOf(changeset)}\"{await FoldersAsync(ct).ConfigureAwait(false)}, then call {Save} with the folder they agree to.");

        var path = (folder ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        await api.SetDestinationAsync(solution, null, null, ct, path).ConfigureAwait(false);
        var outcome = await api.SaveAsync(solution, null, false, ct).ConfigureAwait(false);
        if (outcome is null)
            return NoSolution(solution);
        if (!outcome.Saved)
            return new(string.Join(" ", new[] { "Nothing was saved.", outcome.Error }.Concat(outcome.Issues.Where(i => i.Severity == "error").Take(MaxIssues).Select(i => i.Message)).Concat(outcome.Conflicts.Select(c => $"{c.Name}: {c.Reason} Your user decides in the Studio, under Assistant."))), IsError: true);

        var place = news.Count == 0 ? "" : path.Length == 0 ? " What is new is at the top level." : $" What is new is in {string.Join(" / ", path)}.";
        return new($"Saved: {string.Join("; ", outcome.Entities.Select(e => $"{e.Name} ({e.Kind}, {(e.State == EntityStates.Created ? "new" : e.State == EntityStates.Deleted ? "removed" : "updated")})"))}.{place}");
    }

    /// <summary>The folders at the top of the libraries, for the person to choose among.</summary>
    private async Task<string> FoldersAsync(CancellationToken ct)
    {
        var names = new List<string>();
        if (workflows is not null)
            names.AddRange((await workflows.ListFoldersAsync(null, ct).ConfigureAwait(false)).Select(f => f.Name));
        if (agents is not null)
            names.AddRange((await agents.ListFoldersAsync(null, ct).ConfigureAwait(false)).Select(f => f.Name));
        var known = names.Distinct(StringComparer.OrdinalIgnoreCase).Take(20).ToList();
        return known.Count == 0 ? "" : $", or one of these: {string.Join(", ", known)}";
    }

    private async Task<McpToolAnswer> ListAsync(CancellationToken ct)
    {
        var all = await api.ListChangesetsAsync(ct).ConfigureAwait(false);
        var lines = all.OrderByDescending(c => c.UpdatedAt).Take(25).Select(c => $"- {NameOf(c)} (solution {c.Id}): {c.Status}, {c.Entities.Count} {(c.Entities.Count == 1 ? "item" : "items")}, {(turns.IsRunning(c.Id) ? "the assistant is working" : "the assistant has finished")}").ToList();
        return new(lines.Count == 0 ? "No solution in progress." : string.Join("\n", lines));
    }

    private async Task<McpToolAnswer> FollowAsync(AssistantTurn turn, string? solution, CancellationToken ct)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
        patience.CancelAfter(Wait);
        var seen = new Seen(patience);
        try
        {
            await turn.WatchAsync(seen, patience.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            var at = turn.ChangesetId ?? solution;
            // What the assistant asked is the caller's as soon as it is asked, and a conversation that ends on the assistant waits for an answer, whatever the turn is doing.
            var waits = seen.Asked is not null || (at is not null && (await api.GetChangesetAsync(at, ct).ConfigureAwait(false))?.Conversation.LastOrDefault()?.Role == "assistant");
            if (!waits)
                return new($"The assistant is still working{(at is null ? "" : $" on solution {at}")}{(seen.Doing is { } doing ? $" ({doing})" : "")}. It goes on without you: call {Read} to wait for it.");
        }

        return (turn.ChangesetId ?? solution) is { } id ? await ReportAsync(id, seen.Failure, ct, seen.Asked).ConfigureAwait(false) : new(seen.Failure ?? "The assistant could not start.", IsError: true);
    }

    private async Task<McpToolAnswer> ReportAsync(string id, string? failure, CancellationToken ct, Question? asked = null)
    {
        var changeset = await api.GetChangesetAsync(id, ct).ConfigureAwait(false);
        if (changeset is null)
            return new(failure ?? $"Solution {id} is gone.", IsError: true);

        var text = new StringBuilder($"Solution {NameOf(changeset)} ({changeset.Id}).\n");
        if (failure is not null)
            text.Append("The assistant stopped: ").Append(failure).Append('\n');
        else if ((changeset.Conversation.LastOrDefault(m => m.Role == "assistant") ?? (asked is null ? null : new ConversationMessage())) is { } answer)
        {
            // The plan is shown beside its question: without it, what is asked to be agreed cannot be read.
            if (changeset.Plan is { Confirmed: false } plan)
                text.Append("Its plan, to agree before anything is built: ").Append(plan.Brief).Append('\n').AppendJoin('\n', plan.Steps.Concat(plan.Removes.Select(r => "Removed or replaced: " + r)).Concat(plan.Needs.Select(n => "Needed: " + n)).Select(l => "- " + l)).Append('\n');
            text.Append("The assistant says: ").Append(asked?.Text ?? answer.Content).Append('\n');
            if ((asked?.Options ?? answer.Options) is { Count: > 0 } options)
                text.Append("Choices: ").AppendJoin("; ", options).Append('\n');
        }

        if (changeset.Entities.Count > 0)
        {
            text.Append("The draft holds: ").AppendJoin("; ", changeset.Entities.Select(e => $"{e.Name} ({e.Kind}, {Word(e)})")).Append('\n');
            var issues = (await api.ValidateAsync(id, ct).ConfigureAwait(false) ?? []).Where(i => i.Severity == "error").ToList();
            if (issues.Count > 0)
                text.Append("Wrong in it: ").AppendJoin("; ", issues.Take(MaxIssues).Select(i => i.Message)).Append(issues.Count > MaxIssues ? $"; and {issues.Count - MaxIssues} more" : "").Append('\n');
        }

        text.Append(changeset.Status == "saved" ? "It is saved in the workspace." : $"What it says and asks is for your user: show it to them as it is, and go on with {Send} and this solution with their answer. Nothing is in the workspace until it is saved: when your user agrees, call {Save}.");
        return new(text.ToString(), IsError: failure is not null);
    }

    private static string Word(ChangesetEntity entity) =>
        entity.State switch
        {
            EntityStates.Deleted => "to remove",
            EntityStates.Created => "new",
            _ => entity.IsChanged ? "changed" : "unchanged",
        };

    private static string NameOf(Changeset changeset) => string.IsNullOrWhiteSpace(changeset.Name) ? "without a name yet" : changeset.Name;

    private static McpToolAnswer NoSolution(string id) => new($"There is no solution '{id}': {Solutions} lists them.", IsError: true);

    /// <summary>What a watched turn said that the conversation does not keep.</summary>
    private sealed class Seen(CancellationTokenSource patience) : IAssistantEventSink
    {
        public string? Doing { get; private set; }

        public string? Failure { get; private set; }

        public Question? Asked { get; private set; }

        public ValueTask EmitAsync(AssistantEvent assistantEvent, CancellationToken cancellationToken = default)
        {
            if (assistantEvent is ToolStarted started)
                Doing = started.Summary;
            else if (assistantEvent is RunFailed failed)
                Failure = failed.Message;
            else if (assistantEvent is Question question)
            {
                // Nothing more comes before an answer: no need to wait for the turn to close.
                Asked = question;
                patience.Cancel();
            }

            return ValueTask.CompletedTask;
        }
    }
}
