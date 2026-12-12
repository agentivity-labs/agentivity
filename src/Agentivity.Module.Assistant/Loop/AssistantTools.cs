using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Capabilities;
using Agentivity.Infrastructure.Core.Llm;
using Agentivity.Module.Assistant.Changesets;
using Agentivity.Module.Assistant.Operations;

namespace Agentivity.Module.Assistant.Loop;

/// <summary>What a tool call gave back: the text the model reads, a plain-words account for the person, and what changed.</summary>
public sealed class ToolOutcome
{
    /// <summary>What the model reads.</summary>
    public string Content { get; init; } = "";

    /// <summary>What the person sees, in plain words.</summary>
    public string Summary { get; init; } = "";

    /// <summary>The precise reason, for whoever looks into a step that failed or found problems. Never shown to the model.</summary>
    public string? Detail { get; init; }

    /// <summary>False when the tool refused or failed; the model is told why and may try again.</summary>
    public bool Ok { get; init; } = true;

    /// <summary>Every change this call made, one line each, for the assistant to remember all it changed (the summary shows a few).</summary>
    public IReadOnlyList<string> Changes { get; init; } = [];

    /// <summary>True when the changeset changed.</summary>
    public bool ChangedChangeset { get; init; }

    /// <summary>
    /// What a search found, by id. The turn reads it to see whether a search brought anything new: a search always answers a
    /// full page, however far it is from what was asked, so nothing told the model it was going round in circles.
    /// </summary>
    public IReadOnlyList<string> Found { get; init; } = [];

    public AssistantPlan? Plan { get; init; }

    /// <summary>When set, the planner hands the turn to the builder, for this reason: the builder goes on with the same message.</summary>
    public string? HandedOver { get; init; }

    /// <summary>When set, the turn ends here and the person is asked.</summary>
    public Question? Question { get; init; }
}

/// <summary>
/// The tools the assistant may call. They are the whole of its reach: discovering what the platform offers, looking at what
/// exists, building in the changeset, checking it, stating the plan and asking the person. There is deliberately no tool that
/// saves, publishes or deletes from the workspace.
/// </summary>
public sealed class AssistantTools(ICapabilityRegistry registry, IEntityLookup lookup, IBuilderApi builder, IChangesetStore store, IConnectionLookup? connections = null, SpecBuilder? specs = null, IAssetLookup? assets = null, Agentivity.Infrastructure.Hosting.IScheduleBook? scheduleBook = null)
{
    /// <summary>
    /// When true (the default) nothing new is created until a plan has been stated and the person has answered it. This is
    /// enforced here, not left to the model's judgement of what is simple.
    /// </summary>
    public bool RequirePlanFirst { get; init; } = true;

    /// <summary>Longest result handed to the model; beyond it the result is cut and the model told to narrow its request.</summary>
    public const int MaxResultChars = 6000;

    /// <summary>
    /// Longest reading of one entity. A workflow of forty steps does not fit in <see cref="MaxResultChars"/>, and there is nothing
    /// narrower to ask for than the entity itself: its picture is given whole, or, past this size, with less said of each step, and
    /// never cut in the middle. The steps themselves are read in full with <c>nodes</c>.
    /// </summary>
    public const int MaxEntityChars = 60_000;

    internal static readonly string[] OperationReference =
    [
        "create_entity: kind (workflow|agent|team), name, [role, root]",
        "create_entity: kind=datatable, name, columns[{name, type (Text|Number|Boolean|TextList), required}], [role]  (a table the solution reads or fills: its columns; its rows are the person's)",
        "set_columns: entity, columns[]  (a table made in this work)",
        "create_entity: kind=schedule, target (the agent, team or workflow it starts), rhythm{kind, time, timeZone, …}, [input, name]  (only where the workspace has Schedules)",
        "set_schedule: entity, [target, rhythm{}, input]  (a schedule made in this work)",
        "create_entity: kind=webhook, target (the agent, team or workflow it starts), [input, check (secret|signature|address, secret by default), name]  (an address any site or application calls: what the call sends is handed to what it starts; only where the workspace has webhooks)",
        "rename_entity: entity, name",
        "set_role: entity, role  (an agent's role: its field of activity, one or two sentences of what it does there, never what it does not do nor its cases one by one; a team chooses its members by it)",
        "set_tags: entity, tags[]",
        "set_outputs: entity, outputs{name: value}  (workflow: what it gives to the step or team that calls it; each value is taken from its steps, {{ step.field }}; \"output\" is its answer)",
        "open_entity: entity (id or name of something already saved: brings it into the work with everything it holds, to change it)",
        "delete_entity: entity",
        "set_root: entity",
        "add_node: entity, type, label (what it does here, in a few words: 'Read the open orders'; never its type), [id, inputs{}, position{x,y}]  (a step of the flow: workflow or agent; never a resource)",
        "add_resource: entity, to (the step that uses it), type (a resource type), label (what it is for here: 'Claude for the replies'), [port, id, inputs{}]  (a model, Knowledge Base, session, channel or tool: it is created and connected to that step for you)",
        "set_label: entity, node, label  (names a step or a resource by what it does in this workflow; the canvas shows it in place of its type)",
        "complete_resources: entity, [node]  (gives every step the resources it requires and lacks, when there is no doubt which; reports the choices otherwise)",
        "set_input: entity, node, input, value",
        "remove_input: entity, node, input",
        "connect: entity, from, to, [fromPort, toPort]  (the flow between steps: data from an output port to an input port; for a resource use add_resource)",
        "disconnect: entity, from, to, [fromPort, toPort]",
        "move_node: entity, node, x, y",
        "tidy_layout: entity  (lays every step of a workflow out again, flow left to right and resources under the steps that use them. A workflow you make here is laid out for you, and a step you add to one the person already has is placed next to the step it follows: only use this when the person asks for their workflow to be tidied, or when they say it is a mess — it moves every node they placed, so say that you did it)",
        "remove_node: entity, node",
        "set_app: entity, app (a name of APPS), [use: read|change], [only[]], [ask_people], [inputs{}], [for]  (what an agent may do with an application: the node that gives it is added or changed for you, and what the person set on it stays)",
        "remove_app: entity, app  (takes an application away from an agent)",
        "set_entry: entity, node",
        "set_orchestrator: entity, orchestrator  (team)",
        "add_member: entity, member (id or name of an existing agent, team or workflow), group (its theme), [position, display_name, role]  (team)",
        "set_member_group: entity, position, group  (the theme a member belongs to; members that deal with the same thing share one. A position is a member's id, as add_member returns it, or its index in the team: 0 is the first member)",
        "remove_member: entity, position",
        "set_manager: entity, position",
        "set_goal: entity, goal",
        "connect_members: entity, from, to, type  (positions: a member's id or its index; type must be one the orchestrator accepts)",
        "disconnect_members: entity, from, to",
    ];

    private static JsonObject Tool(string name, string description, string schema) => LlmToolDefinitionJson.Create(name, description, schema);

    /// <summary>The tools, as the model is told about them.</summary>
    public IReadOnlyList<JsonObject> Definitions { get; } =
    [
        Tool(
            "search_capabilities",
            "Find what the platform offers for a need, in plain words: steps (nodes), visual components (widgets), ways a team works (orchestrators), ways an agent reasons (agent modes). Returns short summaries; use describe_capability for the details.",
            """{"type":"object","properties":{"query":{"type":"string","description":"What you need, in plain words, e.g. 'send an e-mail to a customer'"},"kind":{"type":"string","enum":["node","widget","orchestrator","agent_mode"]},"limit":{"type":"integer","minimum":1,"maximum":15}},"required":["query"]}"""
        ),
        Tool(
            "describe_capability",
            "Read everything about one capability: what it does, when to use it, its inputs (required ones marked), outputs, ports and effects. Always do this before using a step you have not used yet.",
            """{"type":"object","properties":{"kind":{"type":"string","enum":["node","widget","orchestrator","agent_mode"]},"id":{"type":"string"}},"required":["kind","id"]}"""
        ),
        Tool(
            "list_capabilities",
            "Browse capabilities of one kind, optionally one family (category), as short summaries.",
            """{"type":"object","properties":{"kind":{"type":"string","enum":["node","widget","orchestrator","agent_mode"]},"category":{"type":"string"}},"required":["kind"]}"""
        ),
        Tool(
            "list_workspace",
            "List what already exists in the saved workspace (agents, teams, workflows), optionally of one kind and matching a word in the name or tags.",
            """{"type":"object","properties":{"kind":{"type":"string","enum":["workflow","agent","team"]},"query":{"type":"string"}}}"""
        ),
        Tool(
            "list_connections",
            "List the accounts and connections the person already has (model providers, mailboxes, sites…): id, name and kind. Use one of these ids for a step input that takes a connection or credential instead of asking the person; secrets are never shown. Optionally filter by kind; kind \"model\" gives every connection a language model can run on, of all providers.",
            """{"type":"object","properties":{"kind":{"type":"string","description":"e.g. model, smtp"}}}"""
        ),
        Tool(
            "list_assets",
            "List the assets of the workspace a step input can point at: an input written \"(AssetRef: <kind>)\" in a capability card, such as the table a Data Table tool reads (kind \"datatable\"). Gives each one's id, name, folder and what it holds (a table's columns). Use the id as the input's value, for the one the person means; optionally filter by a word of its name or folder.",
            """{"type":"object","properties":{"kind":{"type":"string","description":"The asset kind of the input, e.g. datatable"},"query":{"type":"string","description":"A word of its name or folder"}}}"""
        ),
        Tool(
            "get_entity",
            "Read one entity of the changeset or of the workspace: every step and connection (workflow, agent) or its members and pattern (team), whatever its size, with long values shortened. One call is enough for the whole picture. To read every value of some steps, give their ids in 'nodes'; full=true alone gives the whole document when it is not too long.",
            """{"type":"object","properties":{"entity":{"type":"string","description":"id or name"},"nodes":{"type":"array","items":{"type":"string"},"description":"Ids of the steps or resources to read in full, with their connections"},"full":{"type":"boolean"}},"required":["entity"]}"""
        ),
        Tool(
            "build_from_spec",
            "Build whole workflows, agents or teams from a light description written with the catalog's type identifiers: {\"workflow\"|\"agent\"|\"team\": name, \"role\": its field of activity, in what it does there (every agent has one), \"steps\": [{id, type, inputs} or, for a step that calls an application, {id, \"app\": a name of APPS, \"do\": what it does there, inputs}], \"resources\": [{id, type}], \"connections\": [[from, to] | {resource, for}]}. An agent is said by what it does instead: {\"agent\": name, \"role\", \"instructions\", \"apps\": [{\"app\": a name of APPS, \"use\": \"read\" | \"change\", \"only\": [..], \"ask_people\": true}], \"resources\": [{id, type, \"for\": \"agent\"}]}: its step and its model are made for you. A team is {\"team\": name, \"works\": how the members work together in your own words (or the id of a pattern), \"members\": [{\"agent\": a name that exists or that this description builds, \"role\": what it handles here}]}. For several things: {\"solution\": {\"kind\", \"name\"}, \"entities\": [..]}, where \"solution\" names the one the person runs and which contains the others (a team with its agents: the team). The platform completes it (ports, ids, positions, missing resources) and checks it; you get every problem at once and nothing is built unless it is sound.",
            """{"type":"object","properties":{"spec":{"type":"object","description":"The description"}},"required":["spec"]}"""
        ),
        Tool(
            "apply_operations",
            "Change the work in progress. Write the operations in 'commands', one per line: the operation name, then key=value pairs. A value is a bare word, a \"double-quoted text\", or JSON for an object or list. Example line: add_node entity=\"Shop assistant\" type=ai.node inputs={\"prompt\":\"Answer politely\"}. (A JSON list in 'operations', each {\"op\": name, ...arguments}, is also accepted.) Operations are applied in order; at the first one refused it stops: the ones before it are kept, the ones after are not run, and you get the reason and the valid options. Send only the refused one, corrected, and the rest. Set atomic=true for all-or-nothing. Operations: " + string.Join("; ", OperationReference),
            """{"type":"object","properties":{"commands":{"type":"string","description":"One operation per line: name key=value key=value"},"operations":{"type":"array","items":{"type":"object","properties":{"op":{"type":"string"}},"required":["op"]}},"atomic":{"type":"boolean"},"label":{"type":"string","description":"A few words on what this batch does"}}}"""
        ),
        Tool(
            "validate",
            "Check the whole work in progress against the platform's rules. Returns errors (to fix) and warnings (to weigh). Call it after building and fix every error.",
            """{"type":"object","properties":{}}"""
        ),
        Tool(
            "set_plan",
            "State or revise the plan for the person: the goal, what will be built (in business words), and what only they can provide. It shows the plan, asks the person to confirm (question and options, written in their language) and ENDS your turn: call it before building anything new or any big change, and build only after they answer.",
            """{"type":"object","properties":{"brief":{"type":"string"},"name":{"type":"string","description":"A name for the solution"},"steps":{"type":"array","items":{"type":"string"}},"needs":{"type":"array","items":{"type":"string"}},"removes":{"type":"array","items":{"type":"string"},"description":"Each thing that exists and this plan removes or replaces (a step, a branch, an agent), one line each, with what takes its place if anything: e.g. 'Remove the OpenAI branch', 'Replace the step Review by a Card'. Empty when nothing existing goes"},"builds":{"type":"array","description":"Everything that will exist when the plan is done, one entry each: the team itself as well as each of its agents, and the tables and schedules made for it","items":{"type":"object","properties":{"kind":{"type":"string","enum":["workflow","agent","team","datatable","schedule","webhook"]},"name":{"type":"string"},"tools":{"type":"array","items":{"type":"string"},"description":"For an agent: each tool it gets and why, in a few words of the person's language, e.g. 'Date & Time: to count the 30 days of the returns policy'"}},"required":["kind","name"]}},"question":{"type":"string","description":"The confirmation question, in the person's language"},"options":{"type":"array","items":{"type":"string"},"description":"The answers offered, in the person's language. The first one is the go-ahead, the others ask for a change: e.g. go ahead / change something"}},"required":["brief","steps","builds"]}"""
        ),
        Tool(
            "ask_connection",
            "Ask the person to choose one of their connections. You give the question and the kind; the platform lists every connection of that kind itself and shows them as a choice, so you never write the options. kind \"model\" is the model the agents run on (every provider). The turn ends; their next message names the connection chosen and its id.",
            """{"type":"object","properties":{"question":{"type":"string","description":"In the person's language"},"kind":{"type":"string","description":"model, or a kind of connection such as smtp"}},"required":["question","kind"]}"""
        ),
        Tool(
            "set_folder",
            "Say the folder what is new will be saved in, as the person chose it: its names from the top level down, e.g. [\"Connections demo\"]. A folder that does not exist is made when the work is saved, in each library it adds to. The person sees it in the save window and can change it. An empty list is the top level.",
            """{"type":"object","properties":{"path":{"type":"array","items":{"type":"string"},"description":"Folder names, from the top level down"}},"required":["path"]}"""
        ),
        Tool(
            "ask_user",
            "Ask the person a question you cannot decide yourself. The turn ends and they answer in their next message. Offer choices when you can.",
            """{"type":"object","properties":{"question":{"type":"string"},"options":{"type":"array","items":{"type":"string"}}},"required":["question"]}"""
        ),
    ];

    /// <summary>The design, as the planner states it: the plan with every requirement and the areas of work, each with its one owner.</summary>
    private const string DesignSchema = """
        {"type":"object","properties":{
          "brief":{"type":"string","description":"The goal, in business terms"},
          "name":{"type":"string","description":"A name for the solution"},
          "requirements":{"type":"array","description":"Every requirement of the request, in the person's words, each with how it is met","items":{"type":"object","properties":{"line":{"type":"string"},"answer":{"type":"string","description":"How it is met; when it is not: why, and what would meet it"},"met":{"type":"boolean"},"area":{"type":"string","description":"The area that meets it"}},"required":["line","answer"]}},
          "starts":{"type":"array","items":{"type":"string"},"description":"What starts the work, one line each"},
          "areas":{"type":"array","description":"Each area of work and its one owner","items":{"type":"object","properties":{"area":{"type":"string"},"owner":{"type":"string","description":"The name of the agent, team or workflow that owns it"},"kind":{"type":"string","enum":["agent","team","workflow","manager"]},"responsibility":{"type":"string","description":"Its field of activity: what it does there, from start to end; never its cases one by one, never what it does not do"},"asks":{"type":"string","description":"The person it asks, and through which channel"},"reads":{"type":"array","items":{"type":"string"}},"changes":{"type":"array","items":{"type":"string"}},"edge":{"type":"string","description":"What it receives, what it produces and for whom, what is done elsewhere and by whom"},"team":{"type":"string","description":"The team it is a member of"},"why":{"type":"string","description":"For a workflow: why it is one, and why it is large when it is"}},"required":["area","owner","kind","responsibility"]}},
          "steps":{"type":"array","items":{"type":"string"},"description":"What will be built, in business words"},
          "builds":{"type":"array","description":"Everything that will exist: the team itself and each of its agents, the workflows, and the tables, schedules and webhooks made for it","items":{"type":"object","properties":{"kind":{"type":"string","enum":["workflow","agent","team","datatable","schedule","webhook"]},"name":{"type":"string"}},"required":["kind","name"]}},
          "needs":{"type":"array","items":{"type":"string"},"description":"What only the person provides"},
          "removes":{"type":"array","items":{"type":"string"},"description":"What exists and goes, with what takes its place"},
          "question":{"type":"string","description":"The confirmation question, in the person's language"},
          "options":{"type":"array","items":{"type":"string"},"description":"The answers offered; the first is the go-ahead"}
        },"required":["brief","requirements","areas","steps","builds"]}
        """;

    private static readonly HashSet<string> PlannerTools = new(StringComparer.Ordinal) { "list_workspace", "list_assets", "list_connections", "ask_user", "ask_connection", "set_folder" };

    /// <summary>
    /// The planner's tools: what exists (by name and what it does), the person's questions, the design and the hand-over to the
    /// builder. Nothing of the catalog of steps, nothing that builds.
    /// </summary>
    public IReadOnlyList<JsonObject> PlannerDefinitions =>
        _plannerDefinitions ??= [
            .. Definitions.Where(d => PlannerTools.Contains(ToolName(d))),
            Tool("set_design", "Show the person the design: every requirement with how it is met, what starts the work, and each area of work with its one owner. It is shown as a picture and asks the person to confirm; it ENDS your turn. Nothing is built before they agree.", DesignSchema),
            Tool("hand_over", "Hand this message to the builder, which goes on with it now: the design is agreed and is to be built or continued, or it is a small change to what exists, a question on how something is built, or a fix.", """{"type":"object","properties":{"reason":{"type":"string","description":"What the builder is to do, in a few words"}},"required":["reason"]}"""),
        ];

    /// <summary>The builder's tools when a planner designs: the same, without stating a plan, which is the planner's.</summary>
    public IReadOnlyList<JsonObject> BuilderDefinitions => _builderDefinitions ??= [.. Definitions.Where(d => ToolName(d) != "set_plan")];

    private IReadOnlyList<JsonObject>? _plannerDefinitions;
    private IReadOnlyList<JsonObject>? _builderDefinitions;

    private static string ToolName(JsonObject definition) => definition["function"]?["name"]?.GetValue<string>() ?? definition["name"]?.GetValue<string>() ?? "";

    private static ToolOutcome HandOver(JsonObject args) =>
        new()
        {
            Content = JsonText(new JsonObject { ["ok"] = true, ["note"] = "Handed to the builder." }),
            Summary = "Handing it to the builder",
            HandedOver = Text(args, "reason") ?? "",
        };

    public async Task<ToolOutcome> ExecuteAsync(string changesetId, string tool, JsonObject args, CancellationToken cancellationToken = default)
    {
        try
        {
            // A list or an object written as parameter tags instead of JSON is read as what it stands for, before any tool sees it.
            args = ToolArguments.Read(args);
            return tool switch
            {
                "search_capabilities" => await SearchAsync(args, cancellationToken).ConfigureAwait(false),
                "describe_capability" => Describe(args),
                "list_capabilities" => List(args),
                "list_workspace" => await ListWorkspaceAsync(args, cancellationToken).ConfigureAwait(false),
                "list_connections" => await ListConnectionsAsync(args, cancellationToken).ConfigureAwait(false),
                "list_assets" => await ListAssetsAsync(changesetId, args, cancellationToken).ConfigureAwait(false),
                "get_entity" => await GetEntityAsync(changesetId, args, cancellationToken).ConfigureAwait(false),
                "apply_operations" => await ApplyAsync(changesetId, args, cancellationToken).ConfigureAwait(false),
                "build_from_spec" => await BuildFromSpecAsync(changesetId, args, cancellationToken).ConfigureAwait(false),
                "validate" => await ValidateAsync(changesetId, cancellationToken).ConfigureAwait(false),
                "set_plan" => await SetPlanAsync(changesetId, args, cancellationToken).ConfigureAwait(false),
                "set_design" => await SetPlanAsync(changesetId, args, cancellationToken, designing: true).ConfigureAwait(false),
                "hand_over" => HandOver(args),
                "ask_user" => Ask(args),
                "set_folder" => await SetFolderAsync(changesetId, args, cancellationToken).ConfigureAwait(false),
                "ask_connection" => await AskConnectionAsync(changesetId, args, cancellationToken).ConfigureAwait(false),
                _ => Failure($"There is no tool named '{tool}'.", $"There is no tool named “{tool}”."),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Failure($"The tool failed: {ex.Message}", $"Something went wrong: {StepDetail.Short(ex.Message)}", StepDetail.Of(ex));
        }
    }

    private static ToolOutcome Failure(string forModel, string forPerson, string? detail = null) => new() { Ok = false, Content = Cap(JsonText(new JsonObject { ["ok"] = false, ["error"] = forModel })), Summary = forPerson, Detail = detail ?? forModel };

    private static string JsonText(JsonNode node) => node.ToJsonString(new JsonSerializerOptions { WriteIndented = false });

    private static string Cap(string text) =>
        text.Length <= MaxResultChars ? text : text[..MaxResultChars] + $"… [cut: {text.Length - MaxResultChars} more characters; ask for something narrower]";

    /// <summary>
    /// A result that is a list, kept readable: when it is too long, the last items are left out and the result says how many, so
    /// that what the model reads is always a whole answer, never JSON cut in the middle.
    /// </summary>
    private static string CapList(JsonObject result, string list)
    {
        var text = JsonText(result);
        if (text.Length <= MaxResultChars || result[list] is not JsonArray items)
            return text;

        var total = items.Count;
        // What an item weighs on average tells how many to leave out; the loop finds the place.
        while (items.Count > 0 && text.Length > MaxResultChars)
        {
            var drop = Math.Max(1, (text.Length - MaxResultChars) / Math.Max(1, text.Length / items.Count));
            for (var i = 0; i < drop && items.Count > 0; i++)
                items.RemoveAt(items.Count - 1);
            result["left_out"] = $"{total - items.Count} of the {total} are not listed here: ask for something narrower to see them.";
            text = JsonText(result);
        }

        return text;
    }

    private static string? Text(JsonObject args, string name) => args[name] is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s) ? s.Trim() : null;

    /// <summary>
    /// What the person reads, as the model meant it: a model sometimes writes its line breaks as the two characters backslash
    /// and n inside a tool's argument, which then showed as "questions:\n1. …" in the conversation; and its quotes as
    /// backslash and quote ("other than \"Closed\" as open").
    /// </summary>
    private static string Lines(string text) => text.Replace(@"\r\n", "\n", StringComparison.Ordinal).Replace(@"\n", "\n", StringComparison.Ordinal).Replace("\\\"", "\"", StringComparison.Ordinal);

    // ── Discovery ─────────────────────────────────────────────────────────────────────────────

    private async Task<ToolOutcome> SearchAsync(JsonObject args, CancellationToken cancellationToken)
    {
        var query = Text(args, "query");
        if (query is null)
            return Failure("'query' is required.", "I was given nothing to look for.");

        var limit = args["limit"] is JsonValue l && l.TryGetValue<int>(out var n) ? Math.Clamp(n, 1, 15) : 8;
        var found = await registry.SearchAsync(query, Text(args, "kind"), limit, cancellationToken: cancellationToken).ConfigureAwait(false);
        var hits = found.Hits;
        var result = new JsonObject
        {
            ["hits"] = new JsonArray(
                [
                    .. hits.Select(h =>
                        (JsonNode)new JsonObject
                        {
                            ["kind"] = h.Capability.Kind,
                            ["id"] = h.Capability.Id,
                            ["name"] = h.Capability.Name,
                            ["summary"] = CapabilitySnapshot.Summary(h.Capability),
                            ["category"] = h.Capability.Category,
                        }
                    ),
                ]
            ),
        };
        // A webhook is not a step: a search for one found only the applications' own triggers, and the model said there was none.
        if (scheduleBook is { WebhooksOffered: true } && query.Contains("webhook", StringComparison.OrdinalIgnoreCase))
            result["webhook"] = "A webhook that any site or application calls is not a step: make it with apply_operations create_entity kind=webhook target=\"<what it starts>\" (see STARTING WHEN ANOTHER SITE OR APPLICATION CALLS). The hits below are the triggers of particular applications.";
        if (hits.Count == 0)
            result["note"] = "Nothing matched. Try other words, or browse with list_capabilities.";
        else if (NoneIsNamedLikeThat(query, hits))
        {
            // A search answers a full page even when the platform has nothing of the sort: said plainly, the model stops
            // looking for a thing that does not exist and tells the person, instead of trying other words for ever.
            result["note"] =
                $"Nothing here is called anything like that. These are only the nearest by meaning, and may well not fit: "
                + "if what the person asked for is not among them, this platform does not have it — say so to them now rather than searching again.";
        }

        return new ToolOutcome
        {
            Content = Cap(JsonText(result)),
            Summary = $"Looking for “{query}” — {hits.Count} possibilit{(hits.Count == 1 ? "y" : "ies")}",
            Found = [.. hits.Select(h => h.Capability.Id)],
        };
    }

    /// <summary>
    /// Whether no hit carries any of the query's own words. The words are what the person and the model wrote ("cockpit",
    /// "publish"); a hit that shares none of them was found only by meaning, which may be a good find or nothing at all.
    /// </summary>
    internal static bool NoneIsNamedLikeThat(string query, IReadOnlyList<CapabilityHit> hits)
    {
        var words = query.Split([' ', ',', '.', ';', ':', '-', '_', '/', '"', '\''], StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Trim().ToLowerInvariant())
            .Where(w => w.Length > 3)
            .ToList();
        if (words.Count == 0)
            return false;

        foreach (var hit in hits)
        {
            var text = (hit.Capability.Id + " " + hit.Capability.Name + " " + hit.Capability.Description + " " + hit.Capability.WhenToUse + " " + string.Join(" ", hit.Capability.Keywords)).ToLowerInvariant();
            if (words.Any(w => text.Contains(w, StringComparison.Ordinal)))
                return false;
        }

        return true;
    }

    private ToolOutcome Describe(JsonObject args)
    {
        var kind = Text(args, "kind");
        var id = Text(args, "id");
        if (kind is null || id is null)
            return Failure("'kind' and 'id' are required.", "I was not told which capability to read about.");

        var item = registry.Current.Get(kind, id);
        // A webhook is not a capability of the catalog, so describing one found nothing and the model concluded there was none.
        if (item is null && scheduleBook is { WebhooksOffered: true } && id.Contains("webhook", StringComparison.OrdinalIgnoreCase))
            return new ToolOutcome { Content = JsonText(new JsonObject { ["webhook"] = "Not a step of the catalog: make it with apply_operations create_entity kind=webhook target=\"<the agent, team or workflow it starts>\" [input=\"an instruction\"] [check=secret|signature|address] [name]. What a call sends always reaches what the webhook starts, with nothing to set: an agent or a team gets a message saying an event arrived at the webhook, then the webhook's input (an instruction, may be empty), then the body as it was sent (JSON); a workflow gets the body's fields by name, the whole body as \"event\" and the input as \"instruction\". One already saved is in the work (state modified): keep it, never make it again." }), Summary = "Reading about webhooks" };
        if (item is null)
        {
            var near = registry.Current.Search(id.Replace('.', ' '), kind, 4).Select(h => h.Capability.Id);
            return Failure($"There is no {kind} named '{id}'. Closest: {string.Join(", ", near)}.", $"“{id}” does not exist on this platform.");
        }

        return new ToolOutcome { Content = Cap(CapabilitySnapshot.CardOf(item)), Summary = $"Reading about “{item.Name}”" };
    }

    private ToolOutcome List(JsonObject args)
    {
        var kind = Text(args, "kind");
        if (kind is null)
            return Failure("'kind' is required.", "I was not told what kind of capability to browse.");

        var items = registry.Current.List(kind, Text(args, "category"));
        var result = new JsonObject
        {
            ["count"] = items.Count,
            ["items"] = new JsonArray([.. items.Select(i => (JsonNode)new JsonObject { ["id"] = i.Id, ["name"] = i.Name, ["summary"] = CapabilitySnapshot.Summary(i), ["category"] = i.Category })]),
        };
        return new ToolOutcome { Content = CapList(result, "items"), Summary = $"Browsing {items.Count} {kind.Replace('_', ' ')}(s)" };
    }

    private async Task<ToolOutcome> ListWorkspaceAsync(JsonObject args, CancellationToken ct)
    {
        var refs = await lookup.ListAsync(Text(args, "kind"), Text(args, "query"), 40, ct).ConfigureAwait(false);
        var result = new JsonObject
        {
            ["count"] = refs.Count,
            ["entities"] = new JsonArray(
                [
                    .. refs.Select(e =>
                    {
                        var item = new JsonObject { ["kind"] = e.Kind, ["id"] = e.Id, ["name"] = e.Name, ["tags"] = new JsonArray([.. e.Tags.Select(t => (JsonNode)JsonValue.Create(t)!)]) };
                        // What it handles: how one is chosen to be a member of a team, since a name alone says nothing.
                        if (!string.IsNullOrWhiteSpace(e.Does))
                            item["does"] = e.Does;
                        // What a step that calls it reads: {{ step.output }}, and {{ step.<name> }} for each of these.
                        if (e.Outputs is { Count: > 0 } outputs)
                            item["gives"] = new JsonArray([.. outputs.Select(o => (JsonNode)JsonValue.Create(o)!)]);
                        return (JsonNode)item;
                    }),
                ]
            ),
        };
        return new ToolOutcome { Content = CapList(result, "entities"), Summary = refs.Count == 0 ? "Checking what already exists — nothing yet" : $"Checking what already exists — {refs.Count} found" };
    }

    private async Task<ToolOutcome> ListConnectionsAsync(JsonObject args, CancellationToken ct)
    {
        // Asking for the connections of one model provider is asking which model to use: the answer is every model connection
        // the person has, whatever its provider. Which providers there are is the platform's knowledge, not the model's: a
        // filter on "openai" would hide the person's Anthropic connection from the choice they are offered.
        var kind = Text(args, "kind");
        var modelKinds = ModelConnections.KindsWithAModelStep(registry.Current);
        var aboutModels = kind is not null && (modelKinds.ContainsKey(kind) || kind.ToLowerInvariant() is "model" or "models" or "llm");
        var found = connections is null ? [] : await connections.ListAsync(aboutModels ? null : kind, ct).ConfigureAwait(false);
        if (aboutModels)
            found = [.. found.Where(c => modelKinds.ContainsKey(c.Kind))];

        var result = new JsonObject
        {
            ["count"] = found.Count,
            ["connections"] = new JsonArray(
                [
                    .. found.Select(c =>
                    {
                        var item = new JsonObject { ["id"] = c.Id, ["name"] = c.Name, ["kind"] = c.Kind, ["description"] = c.Description };
                        if (modelKinds.TryGetValue(c.Kind, out var modelStep))
                            item["modelStep"] = modelStep;
                        return (JsonNode)item;
                    }),
                ]
            ),
        };
        if (aboutModels && found.Count > 0)
            result["note"] = "These are all the model connections the person has, of every provider. When you ask which one to use, offer every one of them by name; \"modelStep\" is the type of the model step that goes with each.";
        if (found.Count == 0)
            result["note"] = "The person has none of this kind yet. Do not stop there and do not send them away: call ask_connection with this kind, they can create one from the conversation, or set it up later; then carry on.";
        return new ToolOutcome { Content = CapList(result, "connections"), Summary = found.Count == 0 ? "Checking your connections — none yet" : $"Checking your connections — {found.Count} found" };
    }

    private async Task<ToolOutcome> ListAssetsAsync(string changesetId, JsonObject args, CancellationToken ct)
    {
        var kind = Text(args, "kind");
        var query = Text(args, "query");
        var found = assets is null ? [] : await assets.ListAsync(kind, ct).ConfigureAwait(false);

        // The tables made in this work are pointed at like the saved ones: by their id, which they keep once saved.
        if (kind is null || string.Equals(kind, EntityKinds.DataTable, StringComparison.OrdinalIgnoreCase))
        {
            var changeset = await store.GetAsync(changesetId, ct).ConfigureAwait(false);
            var drafts = changeset?.Entities.Where(e => e.Kind == EntityKinds.DataTable && e.State == EntityStates.Created)
                .Select(e => new AssetRef(EntityKinds.DataTable, e.Id, e.Name, null, "New in this work, not saved yet. Columns: " + string.Join(", ", (e.Draft["columns"] as JsonArray ?? []).OfType<JsonObject>().Select(c => $"{c["name"]} ({c["type"]})"))))
                .ToList() ?? [];
            found = [.. drafts, .. found];
        }
        if (query is not null)
            found = [.. found.Where(a => a.Name.Contains(query, StringComparison.OrdinalIgnoreCase) || (a.Folder?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))];

        var result = new JsonObject
        {
            ["count"] = found.Count,
            ["assets"] = new JsonArray([.. found.Select(a => (JsonNode)new JsonObject { ["kind"] = a.Kind, ["id"] = a.Id, ["name"] = a.Name, ["folder"] = a.Folder, ["holds"] = a.Description })]),
        };
        var sameName = found.GroupBy(a => (a.Kind, a.Name.Trim().ToLowerInvariant())).Where(g => g.Count() > 1).Select(g => g.First().Name).ToList();
        if (sameName.Count > 0)
            result["note"] = $"Several have the same name ({string.Join(", ", sameName)}): unless the person said which, ask the person which one (by its folder) with ask_user.";
        if (found.Count == 0)
            result["note"] = "None found. Do not leave the input empty without saying so, and never invent an id: tell the person and list it under what they need to provide.";
        return new ToolOutcome { Content = CapList(result, "assets"), Summary = found.Count == 0 ? "Looking at your data — nothing found" : $"Looking at your data — {found.Count} found" };
    }

    private async Task<ToolOutcome> GetEntityAsync(string changesetId, JsonObject args, CancellationToken ct)
    {
        var reference = Text(args, "entity");
        if (reference is null)
            return Failure("'entity' is required.", "I was not told which entity to read.");

        var changeset = await store.GetAsync(changesetId, ct).ConfigureAwait(false);
        var local = changeset?.Entities.FirstOrDefault(e => e.State != EntityStates.Deleted && (string.Equals(e.Id, reference, StringComparison.OrdinalIgnoreCase) || string.Equals(e.Name, reference, StringComparison.OrdinalIgnoreCase)));
        string kind;
        string name;
        string state;
        JsonObject draft;
        if (local is not null)
        {
            (kind, name, state, draft) = (local.Kind, local.Name, local.State, local.Draft);
        }
        else
        {
            var live = await lookup.GetAsync(reference, ct).ConfigureAwait(false) ?? (await lookup.FindByNameAsync(reference, ct).ConfigureAwait(false)).FirstOrDefault();
            if (live is null)
                return Failure($"There is no entity '{reference}' in the changeset or in the workspace.", $"I could not find “{reference}”.");
            (kind, name, state, draft) = (live.Kind, live.Name, "saved", live.Json);
        }

        var wanted = Identifiers(args["nodes"] ?? args["node"]);
        if (wanted.Count > 0)
            return ReadNodes(kind, name, draft, wanted);

        var full = args["full"] is JsonValue f && f.TryGetValue<bool>(out var wantFull) && wantFull;
        if (full)
        {
            var document = JsonText(draft);
            if (document.Length <= MaxEntityChars)
                return new ToolOutcome { Content = document, Summary = $"Reading “{name}”" };
        }

        var view = Summarise(kind, name, state, draft, registry.Current);
        if (JsonText(view).Length > MaxEntityChars)
            view = Summarise(kind, name, state, draft, registry.Current, valueLength: 0);
        if (full)
            view["note"] = "This is too long to read whole. Read the steps you need in full with 'nodes'.";

        return new ToolOutcome { Content = JsonText(view), Summary = $"Reading “{name}”" };
    }

    private static List<string> Identifiers(JsonNode? node) =>
        node switch
        {
            JsonArray list => [.. list.Select(n => n?.ToString() ?? "").Where(s => s.Length > 0)],
            JsonValue value when value.TryGetValue<string>(out var one) && !string.IsNullOrWhiteSpace(one) => [one.Trim()],
            _ => [],
        };

    /// <summary>
    /// Some steps of a workflow or an agent, every value of each, with their connections. What does not fit in one answer is named,
    /// to be asked for next, and no step is ever cut.
    /// </summary>
    private static ToolOutcome ReadNodes(string kind, string name, JsonObject draft, List<string> wanted)
    {
        if (kind != EntityKinds.Workflow && kind != EntityKinds.Agent)
            return Failure($"'{name}' is a {kind}: it has no steps to read. Read it without 'nodes'.", $"“{name}” has no steps to read.");

        var graph = kind == EntityKinds.Agent ? draft["graph"] as JsonObject ?? [] : draft;
        var nodes = (graph["nodes"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var connections = (graph["connections"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        var found = new JsonArray();
        var missing = new List<string>();
        var left = new List<string>();
        var length = 0;
        foreach (var id in wanted)
        {
            var node = nodes.FirstOrDefault(n => string.Equals(n["id"]?.GetValue<string>(), id, StringComparison.OrdinalIgnoreCase));
            if (node is null)
            {
                missing.Add(id);
                continue;
            }

            var text = JsonText(node);
            if (found.Count > 0 && length + text.Length > MaxEntityChars)
            {
                left.Add(id);
                continue;
            }

            length += text.Length;
            var item = (JsonObject)node.DeepClone();
            item["connections"] = new JsonArray([.. connections.Where(c => string.Equals(c["from"]?.ToString(), id, StringComparison.OrdinalIgnoreCase) || string.Equals(c["to"]?.ToString(), id, StringComparison.OrdinalIgnoreCase)).Select(c => (JsonNode)$"{c["from"]}.{c["fromPort"]} -> {c["to"]}.{c["toPort"]}")]);
            found.Add(item);
        }

        var result = new JsonObject { ["nodes"] = found };
        if (missing.Count > 0)
            result["not_found"] = new JsonArray([.. missing.Select(m => (JsonNode)JsonValue.Create(m)!)]);
        if (left.Count > 0)
            result["not_read_yet"] = new JsonArray([.. left.Select(m => (JsonNode)JsonValue.Create(m)!)]);

        if (found.Count == 0)
            return new ToolOutcome { Ok = false, Content = JsonText(result), Summary = $"I could not find {string.Join(", ", missing.Select(m => $"“{m}”"))} in “{name}”." };
        return new ToolOutcome { Content = JsonText(result), Summary = $"Reading “{name}”: {string.Join(", ", wanted.Take(4))}{(wanted.Count > 4 ? $" and {wanted.Count - 4} more" : "")}" };
    }

    private static JsonObject Summarise(string kind, string name, string state, JsonObject draft, CapabilitySnapshot platform, int valueLength = 160)
    {
        var view = new JsonObject { ["kind"] = kind, ["name"] = name, ["state"] = state, ["id"] = draft["id"]?.DeepClone() };
        if (EntityKinds.IsAsset(kind))
        {
            foreach (var key in new[] { "role", "columns", "targetId", "targetKind", "input", "rhythm" })
            {
                if (draft[key] is { } value)
                    view[key] = value.DeepClone();
            }

            return view;
        }

        view["gives"] = Gives(kind, draft);
        if (kind == EntityKinds.Team)
        {
            view["orchestrator"] = draft["orchestratorId"]?.DeepClone();
            view["goal"] = draft["goal"]?.DeepClone();
            // The manager of a manager-led team is the member at the top of the topology — the first one.
            view["manager"] = string.Equals(draft["orchestratorId"]?.GetValue<string>(), "manager-led", StringComparison.OrdinalIgnoreCase) ? (draft["members"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault()?["topologyPositionId"]?.DeepClone() : null;
            view["members"] = new JsonArray([.. (draft["members"] as JsonArray ?? []).OfType<JsonObject>().Select(m => (JsonNode)new JsonObject { ["position"] = m["topologyPositionId"]?.DeepClone(), ["entity"] = m["memberEntityId"]?.DeepClone(), ["type"] = m["memberType"]?.DeepClone(), ["name"] = m["displayName"]?.DeepClone() })]);
            view["connections"] = new JsonArray([.. (draft["connections"] as JsonArray ?? []).OfType<JsonObject>().Select(c => (JsonNode)$"{c["fromTopologyPositionId"]} -> {c["toTopologyPositionId"]} ({string.Join(",", (c["types"] as JsonArray ?? []).Select(t => t?.ToString()))})")]);
            return view;
        }

        var graph = kind == EntityKinds.Agent ? draft["graph"] as JsonObject ?? [] : draft;
        view["entry"] = graph["entryNode"]?.DeepClone();

        // What it does with each application, in the words it is changed with (set_app), instead of its switches one by one.
        var apps = new JsonArray([.. (graph["nodes"] as JsonArray ?? []).OfType<JsonObject>().Select(n => AppUse(n, platform)).OfType<JsonNode>()]);
        if (apps.Count > 0)
            view["apps"] = apps;
        view["nodes"] = new JsonArray(
            [
                .. (graph["nodes"] as JsonArray ?? [])
                    .OfType<JsonObject>()
                    .Select(n =>
                    {
                        var inputs = new JsonObject();
                        foreach (var (key, value) in n["inputs"] as JsonObject ?? [])
                        {
                            var text = value?.ToJsonString() ?? "null";
                            inputs[key] = text.Length > valueLength ? text[..valueLength] + "…" : value?.DeepClone();
                        }

                        return (JsonNode)new JsonObject { ["id"] = n["id"]?.DeepClone(), ["type"] = n["nodeType"]?.DeepClone(), ["inputs"] = inputs };
                    }),
            ]
        );
        view["connections"] = new JsonArray([.. (graph["connections"] as JsonArray ?? []).OfType<JsonObject>().Select(c => (JsonNode)$"{c["from"]}.{c["fromPort"]} -> {c["to"]}.{c["toPort"]}")]);
        return view;
    }

    /// <summary>
    /// What a node lets its step do with an application, read from the switches that are on: the application by its name and
    /// what it may do there, as set_app says it. Null for a node that belongs to no application.
    /// </summary>
    private static JsonObject? AppUse(JsonObject node, CapabilitySnapshot platform)
    {
        if (platform.Get(CapabilityKinds.Node, node["nodeType"]?.GetValue<string>() ?? "")?.Details["app"] is not JsonObject app || app["role"]?.GetValue<string>() == AppRoles.Step)
            return null;

        var inputs = node["inputs"] as JsonObject ?? [];
        var allowed = new List<string>();
        var changes = false;
        foreach (var operation in (app["operations"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var name = operation["switch"]?.GetValue<string>();
            if (name is null || inputs[name]?.GetValue<bool>() != true)
                continue;
            allowed.Add(operation["key"]?.GetValue<string>() ?? "");
            changes |= operation["reads"]?.GetValue<bool>() != true;
        }

        return new JsonObject
        {
            ["node"] = node["id"]?.DeepClone(),
            ["app"] = app["name"]?.DeepClone(),
            ["use"] = changes ? "change" : "read",
            ["may"] = new JsonArray([.. allowed.Where(a => a.Length > 0).Select(a => (JsonNode)JsonValue.Create(a)!)]),
            ["asks_people"] = app["role"]?.GetValue<string>() == AppRoles.Channel,
        };
    }

    /// <summary>
    /// What it gives to the step or the team that calls it: its answer, read as {{ step.output }}, and its named outputs, each
    /// read as {{ step.name }}.
    /// </summary>
    private static JsonNode Gives(string kind, JsonObject draft)
    {
        IEnumerable<string> named = kind switch
        {
            EntityKinds.Workflow => (draft["outputs"] as JsonArray ?? []).OfType<JsonObject>().Select(o => o["name"]?.GetValue<string>()).OfType<string>().Where(n => !string.Equals(n, "output", StringComparison.OrdinalIgnoreCase)),
            EntityKinds.Agent => ((draft["graph"] as JsonObject)?["nodes"] as JsonArray ?? [])
                .OfType<JsonObject>()
                .Where(n => string.Equals(n["nodeType"]?.GetValue<string>(), "ai.node", StringComparison.OrdinalIgnoreCase))
                .SelectMany(n => Agentivity.Infrastructure.Execution.Executable.NamedOutputs.FromSchema((n["inputs"] as JsonObject)?["response_schema"] is JsonNode schema ? (schema is JsonValue sv && sv.TryGetValue<string>(out var s) ? s : schema.ToJsonString()) : null))
                .Select(p => p.Name),
            _ => [],
        };
        var gives = new JsonObject { ["answer"] = "{{ step.output }}", ["outputs"] = new JsonArray([.. named.Select(n => (JsonNode)JsonValue.Create(n)!)]) };
        if (kind == EntityKinds.Team)
            gives["note"] = "A team gives the named outputs of the member who concludes.";
        return gives;
    }

    // ── Work ──────────────────────────────────────────────────────────────────────────────────

    private async Task<ToolOutcome> BuildFromSpecAsync(string changesetId, JsonObject args, CancellationToken ct)
    {
        if (specs is null)
            return Failure("Building from a description is not available here.", "Building from a description is not available here.");

        // The description arrives as an object, or as text holding one.
        var spec = args["spec"];
        if (spec is JsonValue v && v.TryGetValue<string>(out var text))
        {
            try
            {
                spec = JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                return Failure("'spec' must be a JSON object.", "The description I sent was not valid JSON.");
            }
        }

        if (await PlanGateAsync(changesetId, ct).ConfigureAwait(false) is { } gate)
            return gate;

        var result = await specs.BuildAsync(changesetId, spec, ct).ConfigureAwait(false);
        if (result is null)
            return Failure("This changeset is not open any more.", "The work in progress is closed.");

        var payload = new JsonObject { ["built"] = result.Built };
        if (result.Problems.Count > 0)
        {
            payload["problems"] = new JsonArray([.. result.Problems.Select(p => (JsonNode)new JsonObject { ["where"] = p.Where, ["problem"] = p.Message, ["hint"] = p.Hint, ["options"] = p.Options is null ? null : new JsonArray([.. p.Options.Select(o => (JsonNode)JsonValue.Create(o)!)]) })]);
            payload["note"] = "Nothing was built. Correct every listed problem and send the whole description again.";
        }

        if (result.Notes.Count > 0)
            payload["notes"] = new JsonArray([.. result.Notes.Take(12).Select(n => (JsonNode)JsonValue.Create(n)!)]);
        if (result.Built)
        {
            payload["solution"] = result.Solution?.DeepClone();
            payload["created"] = new JsonArray([.. result.Created]);
            var errors = result.Issues.Where(i => i.Severity == "error").ToList();
            var warnings = result.Issues.Count(i => i.Severity == "warning");
            payload["validation"] = new JsonObject
            {
                ["errors"] = errors.Count,
                ["warnings"] = warnings,
                ["issues"] = JsonSerializer.SerializeToNode(result.Issues.Take(12).Select(i => new { i.Severity, i.Code, i.Message, entity = i.Entity, node = i.NodeId, i.Hint })),
            };
            if (errors.Count > 0)
                payload["note"] = "It is built. What the validation lists still has to be filled in or corrected (set_input, add_resource…).";
        }

        var steps = result.Created.Sum(c => c["steps"]?.GetValue<int>() ?? 0);
        var summary = result.Built
            ? $"Built {string.Join(", ", result.Created.Select(c => $"“{c["name"]}”"))} ({steps} step{(steps == 1 ? "" : "s")})"
            : $"That could not be built: {result.Problems.Count} problem{(result.Problems.Count == 1 ? "" : "s")} — {result.Problems.FirstOrDefault()?.Message}";
        var detail = result.Built ? null : string.Join("\n", result.Problems.Select(p => $"{p.Where}: {p.Message}{(p.Hint is null ? "" : $" Hint: {p.Hint}")}{(p.Options is { Count: > 0 } ? $" Options: {string.Join(", ", p.Options.Take(8))}" : "")}"));
        return new ToolOutcome { Ok = result.Built, Content = Cap(JsonText(payload)), Summary = summary, Detail = detail, ChangedChangeset = result.Built, Changes = result.Built ? [summary] : [] };
    }

    private async Task<ToolOutcome> ApplyAsync(string changesetId, JsonObject args, CancellationToken ct)
    {
        List<BuilderOperation> operations;
        if (Text(args, "commands") is { } commands)
        {
            var (parsed, error) = CommandParser.Parse(commands);
            if (error is not null)
                return Failure($"Could not read the commands. {error} Write one operation per line: name key=value key=value. Nothing was applied.", $"The operations I sent could not be read: {error} (They began: {(commands.Length > 160 ? commands[..160] + "…" : commands).ReplaceLineEndings(" ⏎ ")})");
            operations = parsed;
        }
        else if (args["operations"] is JsonArray { Count: > 0 } array)
        {
            operations = [.. array.OfType<JsonObject>().Select(BuilderOperation.From)];
            if (operations.Count != array.Count)
                return Failure("Every operation must be an object with an 'op'.", "An operation I sent had no name ('op').");
        }
        else
        {
            var shape = args.ToJsonString();
            return Failure("Send 'commands' (one operation per line, as one text) or a non-empty 'operations' list.", $"I sent no operation to apply. (It arrived as: {(shape.Length > 200 ? shape[..200] + "…" : shape)})");
        }

        // Unless the model asks for all-or-nothing, what is right is kept and the batch stops at the first refusal: a model that
        // had a whole batch thrown away for one wrong word tends to rebuild everything and lose track of what exists.
        if (operations.Any(o => string.Equals(o.Op, "create_entity", StringComparison.OrdinalIgnoreCase)) && await PlanGateAsync(changesetId, ct).ConfigureAwait(false) is { } gate)
            return gate;

        var atomic = args["atomic"] is JsonValue a && a.TryGetValue<bool>(out var flag) && flag;
        var result = await builder.ApplyOperationsAsync(changesetId, operations, atomic, Text(args, "label"), ct, stopOnRefusal: !atomic).ConfigureAwait(false);
        if (result is null)
            return Failure("This changeset is not open any more.", "The work in progress is closed.");

        var payload = new JsonObject
        {
            ["applied"] = result.Applied,
            ["results"] = new JsonArray(
                [
                    .. result.Results.Select(r =>
                    {
                        var item = new JsonObject { ["op"] = r.Op, ["ok"] = r.Ok, ["message"] = r.Message };
                        if (r.Produced is not null)
                            item["produced"] = r.Produced.DeepClone();
                        if (r.Warnings.Count > 0)
                            item["warnings"] = new JsonArray([.. r.Warnings.Select(w => (JsonNode)JsonValue.Create(w)!)]);
                        if (r.Error is not null)
                            item["error"] = JsonSerializer.SerializeToNode(r.Error);
                        return (JsonNode)item;
                    }),
                ]
            ),
        };
        var refusedAny = result.Results.Any(r => !r.Ok);
        if (!result.Applied && result.Atomic)
            payload["note"] = "Nothing was changed. Correct the refused operation and send the batch again.";
        else if (refusedAny && result.Applied)
            payload["note"] = "The operations before the refused one were applied and are kept. Send only the refused one (corrected) and what came after it; do not repeat what was applied.";
        else if (refusedAny)
            payload["note"] = "Nothing was changed. Correct the refused operation and send it again.";

        var done = result.Results.Where(r => r.Ok).Select(r => r.Message).ToList();
        var refused = result.Results.FirstOrDefault(r => !r.Ok);
        var summary = result.Applied
            ? string.Join(" ", done.Take(4)) + (done.Count > 4 ? $" (and {done.Count - 4} more)" : "")
            : $"That could not be done: {refused?.Message}";
        if (result.Applied && refusedAny)
            summary = string.Join(" ", done.Take(3)) + $" Then it stopped: {refused?.Message}";
        return new ToolOutcome { Ok = result.Applied && !refusedAny, Content = Cap(JsonText(payload)), Summary = summary, Detail = refusedAny ? WhatApplyDid(result.Applied, done, result.Results) : null, ChangedChangeset = result.Applied, Changes = result.Applied ? done : [] };
    }

    /// <summary>What a batch that stopped did, which operation was refused, and why.</summary>
    private static string WhatApplyDid(bool applied, List<string> done, IReadOnlyList<OperationOutcome> results)
    {
        var text = new StringBuilder();
        if (applied && done.Count > 0)
        {
            text.AppendLine($"Done and kept ({done.Count}):");
            foreach (var line in done)
                text.Append("  ").AppendLine(line);
        }
        else
        {
            text.AppendLine("Nothing was changed.");
        }

        // The first one refused says why; what came after it was only not run.
        foreach (var (refused, position) in results.Select((r, i) => (r, i + 1)).Where(x => !x.r.Ok).Take(1))
        {
            text.AppendLine($"Refused: operation {position} of {results.Count}, {refused.Op}.");
            text.AppendLine($"Why: {refused.Message}{(refused.Error is { } error ? $" ({error.Code})" : "")}");
            if (refused.Error?.Hint is { Length: > 0 } hint)
                text.AppendLine($"Hint: {hint}");
            if (refused.Error?.Options is { Count: > 0 } options)
                text.AppendLine($"Options: {string.Join(", ", options.Take(8))}");
        }

        if (results.Count(r => !r.Ok) is > 1 and var refusals)
            text.AppendLine($"Not run after it: {refusals - 1}.");

        return text.ToString().TrimEnd();
    }

    private async Task<ToolOutcome> ValidateAsync(string changesetId, CancellationToken ct)
    {
        var issues = await builder.ValidateAsync(changesetId, ct).ConfigureAwait(false);
        if (issues is null)
            return Failure("This changeset is not open any more.", "The work in progress is closed.");

        var errors = issues.Count(i => i.Severity == "error");
        var warnings = issues.Count(i => i.Severity == "warning");
        var payload = new JsonObject
        {
            ["valid"] = errors == 0,
            ["errors"] = errors,
            ["warnings"] = warnings,
            // The errors first: when the list is too long, what is left out is what weighs least.
            ["issues"] = JsonSerializer.SerializeToNode(issues.OrderBy(i => i.Severity == "error" ? 0 : 1).Select(i => new { i.Severity, i.Code, i.Message, entity = i.Entity, node = i.NodeId, i.Hint })),
        };
        var summary = errors == 0 && warnings == 0 ? "Checked: no problem found" : $"Checked: {errors} problem(s) to fix, {warnings} to weigh";
        var detail = issues.Count == 0 ? null : string.Join("\n", issues.OrderBy(i => i.Severity == "error" ? 0 : 1).Select(i => $"[{i.Severity}] {i.Code}: {i.Message}{(i.Entity is null ? "" : $" — {i.Entity}")}{(i.NodeId is null ? "" : $", step {i.NodeId}")}{(string.IsNullOrWhiteSpace(i.Hint) ? "" : $" Hint: {i.Hint}")}"));
        return new ToolOutcome { Content = CapList(payload, "issues"), Summary = summary, Detail = detail };
    }

    /// <summary>Null when building may go ahead; otherwise the refusal that tells the model what to do first.</summary>
    private async Task<ToolOutcome?> PlanGateAsync(string changesetId, CancellationToken ct)
    {
        if (!RequirePlanFirst)
            return null;

        var changeset = await store.GetAsync(changesetId, ct).ConfigureAwait(false);
        if (changeset is null)
            return null;

        // What already exists in the changeset is a continuation of work the person has seen: only a first creation needs the plan.
        if (changeset.Plan is { Confirmed: true })
            return null;

        var why = changeset.Plan is null
            ? "No plan has been stated yet."
            : "The plan has not been confirmed by the person yet: they have not answered it.";
        return Failure(
            $"Nothing new is built before the person has read a plan and answered it. {why} Call set_plan now (a few short lines: the goal, what will be built in business words, the choices you made, what you will need from them): it shows the plan, asks the person to confirm and ends your turn. Build only after they have answered.",
            "I need to show you the plan before building."
        );
    }

    /// <summary>
    /// Whether <paramref name="stated"/> is the plan the person agreed to, said again: the same things to build (whatever the
    /// wording around them), or, for a plan that names none, the same goal.
    /// </summary>
    private static bool SamePlan(AssistantPlan agreed, AssistantPlan stated)
    {
        static HashSet<string> Keys(AssistantPlan plan) => plan.Builds.Select(b => $"{b.Kind}:{b.Name.Trim()}").ToHashSet(StringComparer.OrdinalIgnoreCase);

        var before = Keys(agreed);
        if (!before.SetEquals(Keys(stated)))
            return false;
        return before.Count > 0 || string.Equals(agreed.Brief.Trim(), stated.Brief.Trim(), StringComparison.OrdinalIgnoreCase);
    }

    // What a model sent for a field, shortly: enough for it to see why it was not read.
    private static string Received(JsonNode? node) =>
        node switch
        {
            null => "nothing",
            JsonArray a when a.Count == 0 => "an empty list",
            JsonArray a => $"a list of {a.Count} item(s) with no kind and name it could read: {StepDetail.Short(a.ToJsonString())}",
            _ => StepDetail.Short(node.ToJsonString()),
        };

    /// <summary>What a design stated by the planner lacks, in words for the model; null when it is whole.</summary>
    internal static string? DesignGaps(AssistantPlan plan, Func<string, bool>? existing = null)
    {
        var gaps = new List<string>();
        if (plan.Requirements.Count == 0)
            gaps.Add("'requirements': every requirement of the request as a line in the person's words, each with how it is met ({\"line\", \"answer\", \"met\", \"area\"})");
        if (plan.Areas.Count == 0)
            gaps.Add("'areas': each area of work with its one owner ({\"area\", \"owner\", \"kind\", \"responsibility\", \"asks\", \"reads\", \"changes\", \"edge\"})");
        foreach (var area in plan.Areas.Where(a => a.Owner.Length == 0 || a.Responsibility.Length == 0))
            gaps.Add($"the area '{(area.Name.Length > 0 ? area.Name : area.Owner)}' needs its owner and its responsibility");
        var owners = plan.Areas.Where(a => a.Name.Length > 0).GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Select(a => a.Owner).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1).Select(g => g.Key).ToList();
        if (owners.Count > 0)
            gaps.Add($"one owner per area: {string.Join(", ", owners)} {(owners.Count == 1 ? "has" : "have")} several");
        // Every owner is built, or is one that exists already: a design whose manager is in no "builds" was built without one.
        var built = plan.Builds.Select(b => b.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var unbuilt = plan.Areas.Where(a => a.Owner.Length > 0 && !built.Contains(a.Owner) && !(existing?.Invoke(a.Owner) ?? false)).Select(a => $"'{a.Owner}' ({(a.Kind == "manager" ? "agent" : a.Kind)})").Distinct().ToList();
        if (unbuilt.Count > 0)
            gaps.Add($"in 'builds', every owner that does not exist yet, under its own name: {string.Join(", ", unbuilt)} {(unbuilt.Count == 1 ? "is" : "are")} missing (a manager is an agent of its own)");
        var teams = plan.Areas.Select(a => a.Team).Where(t => t is { Length: > 0 }).Distinct(StringComparer.OrdinalIgnoreCase).Where(t => !built.Contains(t!) && !(existing?.Invoke(t!) ?? false)).ToList();
        if (teams.Count > 0)
            gaps.Add($"in 'builds', the team{(teams.Count == 1 ? "" : "s")} {string.Join(", ", teams.Select(t => $"'{t}'"))} itself (kind team)");
        return gaps.Count == 0 ? null : "The design lacks " + string.Join("; ", gaps) + ". Call set_design again with the whole design.";
    }

    private async Task<ToolOutcome> SetPlanAsync(string changesetId, JsonObject args, CancellationToken ct, bool designing = false)
    {
        var brief = Text(args, "brief");
        if (brief is null)
            return Failure("'brief' is required.", "The plan I stated had no goal.");

        // A list can arrive as text holding it ("[\"…\"]"), or as plain lines: it is read either way, never refused for its form.
        static JsonArray? List(JsonNode? node)
        {
            if (node is JsonArray array)
                return array;
            if (node is not JsonValue value || !value.TryGetValue<string>(out var text) || string.IsNullOrWhiteSpace(text))
                return null;
            var trimmed = text.Trim();
            if (trimmed.StartsWith('['))
            {
                try
                {
                    return JsonNode.Parse(trimmed) as JsonArray;
                }
                catch (JsonException)
                {
                }
            }

            return new JsonArray([.. trimmed.Split('\n').Select(l => l.Trim().TrimStart('-', '*', '•').Trim()).Where(l => l.Length > 0).Select(l => (JsonNode)JsonValue.Create(l)!)]);
        }

        static List<string> Strings(JsonNode? node) => List(node)?.Select(n => n?.ToString() ?? "").Where(s => !string.IsNullOrWhiteSpace(s)).ToList() ?? [];

        var builds = List(args["builds"])?.OfType<JsonObject>()
            .Select(b => new PlannedEntity { Kind = (Text(b, "kind") ?? "").ToLowerInvariant(), Name = Text(b, "name") ?? "", Tools = Strings(b["tools"]) })
            .Where(b => b.Kind is EntityKinds.Workflow or EntityKinds.Agent or EntityKinds.Team or EntityKinds.DataTable or EntityKinds.Schedule or EntityKinds.Webhook)
            .ToList() ?? [];
        var plan = new AssistantPlan { Brief = brief, Name = Text(args, "name"), Steps = Strings(args["steps"]), Needs = Strings(args["needs"]), Removes = Strings(args["removes"]), Builds = builds };
        plan.Requirements = List(args["requirements"])?.OfType<JsonObject>()
            .Select(r => new PlanRequirement { Line = Text(r, "line") ?? "", Answer = Text(r, "answer") ?? "", Met = r["met"] is not JsonValue m || !m.TryGetValue<bool>(out var met) || met, Area = Text(r, "area") })
            .Where(r => r.Line.Length > 0)
            .ToList() ?? [];
        plan.Areas = List(args["areas"])?.OfType<JsonObject>()
            .Select(a => new PlanArea
            {
                Name = Text(a, "area") ?? Text(a, "name") ?? "",
                Owner = Text(a, "owner") ?? "",
                Kind = (Text(a, "kind") ?? "agent").ToLowerInvariant(),
                Responsibility = Text(a, "responsibility") ?? "",
                Asks = Text(a, "asks"),
                Reads = Strings(a["reads"]),
                Changes = Strings(a["changes"]),
                Edge = Text(a, "edge"),
                Team = Text(a, "team"),
                Why = Text(a, "why"),
            })
            .Where(a => a.Name.Length > 0 || a.Owner.Length > 0)
            .ToList() ?? [];
        plan.Starts = Strings(args["starts"]);
        // The planner designs before anything is built: a design says what is required and who owns what, or it is not one.
        // What exists in the workspace already is reused, not built again (P15): it is an owner without being in "builds".
        var saved = designing ? (await lookup.ListAsync(limit: 100_000, cancellationToken: ct).ConfigureAwait(false)).Select(e => e.Name).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        if (designing && DesignGaps(plan, name => saved!.Contains(name)) is { } gaps)
            return Failure(gaps, "My design was not complete.");
        var changeset = await store.GetAsync(changesetId, ct).ConfigureAwait(false);
        if (changeset is null)
            return Failure("This changeset does not exist.", "The work in progress is missing.");

        // The person said go ahead and nothing is built yet: whatever the plan stated now says, they are not asked a second
        // time. A model that states its plan again instead of building would otherwise keep them answering the same question.
        if (changeset.Plan is { Confirmed: true, GoAhead: true } && !changeset.Entities.Any(e => e.State != EntityStates.Deleted))
        {
            return new ToolOutcome
            {
                Content = JsonText(new JsonObject { ["ok"] = true, ["alreadyConfirmed"] = true, ["note"] = designing ? "The person has just agreed to the design: it was not shown again and nothing was asked. Call hand_over now: the builder builds it." : "The person has just agreed to the plan: it was not shown again and nothing was asked. Do not call set_plan again. Build what was agreed now (build_from_spec), and keep going until it is done. If something truly prevents it, say what with ask_user." }),
                Summary = "The plan is already agreed",
            };
        }

        // A plan is what the person reads before anything is built, and what the work is checked against afterwards: a goal
        // alone is neither.
        if (plan.Steps.Count == 0 || plan.Builds.Count == 0)
        {
            // Say what was missing and what arrived: told only that a plan needs both, a model sent the same thing ten times.
            var missing = string.Join(" and ", new[] { plan.Steps.Count == 0 ? $"'steps' (received: {Received(args["steps"])})" : null, plan.Builds.Count == 0 ? $"'builds' (received: {Received(args["builds"])})" : null }.Where(m => m is not null));
            return Failure(
                $"The plan lacks {missing}. 'steps' is a list of texts: [\"Read the open deals\", \"Post a summary\"]. 'builds' is a list of objects, one per thing that will exist, each with its kind (workflow, agent, team, datatable or schedule) and its name: [{{\"kind\": \"agent\", \"name\": \"Sales Assistant\"}}]. Call set_plan again with both as lists.",
                "My plan did not say what it builds."
            );
        }

        // The person has already said yes to this plan: stating it again, in other words, would ask them the same question
        // twice. It is not shown and not asked again; the model is told to get on with it.
        if (changeset.Plan is { Confirmed: true } agreed && SamePlan(agreed, plan))
        {
            return new ToolOutcome
            {
                Content = JsonText(new JsonObject { ["ok"] = true, ["alreadyConfirmed"] = true, ["note"] = designing ? "The person has already agreed to this design: it was not shown again and nothing was asked. Call hand_over now: the builder builds it." : "The person has already read this plan and agreed to it: it was not shown again and nothing was asked. Do not state it again. Build it now, and keep going until it is done." }),
                Summary = "The plan is already agreed",
            };
        }

        changeset.Plan = plan;
        if (string.IsNullOrWhiteSpace(changeset.Name) && plan.Name is { } name)
            changeset.Name = name;
        await store.SaveAsync(changeset, ct).ConfigureAwait(false);
        // The plan is put to the person together with its confirmation, and the turn ends there: they read it before anything
        // is built. The wording of the question is the model's (in the person's language); the choices default to two.
        var question = Lines(Text(args, "question") ?? "Shall I go ahead with this plan?");
        var options = (args["options"] as JsonArray)?.Select(o => o?.ToString() ?? "").Where(o => !string.IsNullOrWhiteSpace(o)).Take(4).ToList() is { Count: > 0 } given ? given : ["Go ahead", "Change something"];
        plan.Options = [.. options];
        await store.SaveAsync(changeset, ct).ConfigureAwait(false);
        return new ToolOutcome
        {
            Content = JsonText(new JsonObject { ["ok"] = true, ["note"] = "The plan was shown to the person, who is now asked to confirm. The turn ends here." }),
            Summary = "Drafting the plan",
            Plan = plan,
            Question = new Question(question, options),
        };
    }

    /// <summary>
    /// A question whose answer is one of the person's connections. The model says what it needs; what there is to choose
    /// among is read from the platform, so no connection can be forgotten, renamed or made up on the way.
    /// </summary>
    private async Task<ToolOutcome> AskConnectionAsync(string changesetId, JsonObject args, CancellationToken ct)
    {
        var question = Text(args, "question") is { } asked ? Lines(asked) : null;
        var kind = Text(args, "kind");
        if (question is null || kind is null)
            return Failure("'question' and 'kind' are required.", "The request for a connection had no question or no kind.");

        // Asked already, and answered without one ("not now, build without it"): not asked again. The model, told so in words,
        // still asked once more at the end of the build.
        if (await store.GetAsync(changesetId, ct).ConfigureAwait(false) is { } changeset && AnsweredWithoutOne(changeset, kind))
        {
            return new ToolOutcome
            {
                Content = JsonText(new JsonObject { ["ok"] = true, ["asked"] = false, ["note"] = $"The person was already asked for a '{kind}' connection and answered without one: they will add it later. Do not ask again. Leave that input empty, go on, and say at the end, plainly, what is left to connect." }),
                Summary = "Connection left for later",
            };
        }

        var modelKinds = ModelConnections.KindsWithAModelStep(registry.Current);
        var aboutModels = modelKinds.ContainsKey(kind) || kind.ToLowerInvariant() is "model" or "models" or "llm";
        var found = connections is null ? [] : await connections.ListAsync(aboutModels ? null : kind, ct).ConfigureAwait(false);
        if (aboutModels)
            found = [.. found.Where(c => modelKinds.ContainsKey(c.Kind))];

        // What the person can create on the spot when they have none, or want another: the kinds that answer the question.
        var kinds = connections?.ListKinds() ?? [];
        List<ConnectionKindOption> creatable =
        [
            .. kinds
                .Where(k => aboutModels ? modelKinds.ContainsKey(k.Id) : string.Equals(k.Id, kind, StringComparison.OrdinalIgnoreCase))
                .Select(k => new ConnectionKindOption { Id = k.Id, Name = k.Name }),
        ];

        // Nothing to choose among and nothing that can be created is not a question: the model tells the person.
        if (found.Count == 0 && creatable.Count == 0)
            return new ToolOutcome { Content = JsonText(new JsonObject { ["ok"] = true, ["count"] = 0, ["note"] = "The person has no connection of this kind and the platform does not know how to create one: nothing was asked. Say what they will need, and go on with what does not depend on it." }), Summary = "Checking your connections — none yet" };

        var pick = new ConnectionChoice
        {
            Kind = aboutModels ? "model" : kind,
            Purpose = aboutModels ? "agent_model" : "connection",
            Connections = [.. found.Select(c => new ConnectionOption { Id = c.Id, Name = c.Name, Kind = c.Kind, Description = c.Description })],
            Creatable = creatable,
        };
        return new ToolOutcome
        {
            Content = JsonText(new JsonObject { ["ok"] = true, ["count"] = found.Count, ["note"] = found.Count == 0 ? "The person has none yet: they are offered to create one now, or to set it up later. The turn ends here; their answer names the connection to use and its id, or says they will add it later: then build without it (leave that input empty), never ask for it again in this piece of work, and say at the end, plainly, what is left to connect." : "The person is shown their connections and asked to choose (they can also create a new one). The turn ends here." }),
            Summary = question,
            Question = new Question(question, [.. found.Select(c => c.Name)], pick),
        };
    }

    // Whether the person's answer to the last question for a connection of this kind named none (a connection is named with its id).
    private static bool AnsweredWithoutOne(Changesets.Changeset changeset, string kind)
    {
        var messages = changeset.Conversation;
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (messages[i].Role != "assistant" || messages[i].Pick is not { } pick || !string.Equals(pick.Kind, kind, StringComparison.OrdinalIgnoreCase))
                continue;
            var answer = messages.Skip(i + 1).FirstOrDefault(m => m.Role == "user");
            return answer is not null && !answer.Content.Contains("(id ", StringComparison.Ordinal) && !answer.Content.Contains("for the agents", StringComparison.Ordinal);
        }
        return false;
    }

    // The folder the save opens on: made then where it is missing. The person confirms it, or chooses another, as they save.
    private async Task<ToolOutcome> SetFolderAsync(string changesetId, JsonObject args, CancellationToken ct)
    {
        if (args["path"] is not JsonArray given)
            return Failure("'path' is required: folder names from the top level down, [] for the top level.", "I did not say which folder.");
        var path = given.Select(p => p?.ToString().Trim() ?? "").Where(p => p.Length > 0).ToList();
        if (await builder.SetDestinationAsync(changesetId, null, null, ct, path) is null)
            return Failure("The work is not open: no folder can be set.", "The folder could not be set.");
        var shown = path.Count == 0 ? "the top level" : string.Join(" / ", path);
        return new ToolOutcome
        {
            Content = JsonText(new JsonObject { ["ok"] = true, ["folder"] = shown, ["note"] = "Made at the save where it does not exist; the person sees it in the save window." }),
            Summary = $"Saving it in {shown}",
            Changes = [$"Set the folder: {shown}."],
        };
    }

    private static ToolOutcome Ask(JsonObject args)
    {
        if (Text(args, "question") is not { } asked)
            return Failure("'question' is required.", "The question I tried to ask was empty.");
        var question = Lines(asked);

        var options = (args["options"] as JsonArray)?.Select(o => Lines(o?.ToString() ?? "")).Where(o => o.Length > 0).ToList() ?? [];
        return new ToolOutcome { Content = JsonText(new JsonObject { ["ok"] = true }), Summary = question, Question = new Question(question, options) };
    }
}
