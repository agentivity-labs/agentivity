using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Module.Assistant.Changesets;

namespace Agentivity.Module.Assistant.Operations;

/// <summary>
/// What a solution uses or is started by, made beside it: a Data Table (its columns: the rows are the person's) and, where the
/// edition has Schedules, a schedule that starts one of its agents, teams or workflows on a rhythm. Both are drafts like the rest
/// and exist in the workspace only once the person saves.
/// </summary>
public sealed partial class OperationEngine
{
    /// <summary>The column types a table offers, as the platform names them, and the words a model may use for each.</summary>
    private static readonly Dictionary<string, string> ColumnTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["text"] = "Text",
        ["string"] = "Text",
        ["date"] = "Text",
        ["datetime"] = "Text",
        ["email"] = "Text",
        ["url"] = "Text",
        ["number"] = "Number",
        ["integer"] = "Number",
        ["int"] = "Number",
        ["decimal"] = "Number",
        ["float"] = "Number",
        ["double"] = "Number",
        ["amount"] = "Number",
        ["boolean"] = "Boolean",
        ["bool"] = "Boolean",
        ["yesno"] = "Boolean",
        ["yes_no"] = "Boolean",
        ["textlist"] = "TextList",
        ["list"] = "TextList",
        ["tags"] = "TextList",
    };

    private static readonly string[] TargetKinds = [EntityKinds.Workflow, EntityKinds.Agent, EntityKinds.Team];

    private bool SchedulesOffered => schedules is { Offered: true };

    private bool WebhooksOffered => schedules is { WebhooksOffered: true };

    /// <summary>The kinds create_entity takes here: schedules and webhooks only where the edition has them.</summary>
    private IReadOnlyList<string> Kinds => [.. TargetKinds, EntityKinds.DataTable, .. SchedulesOffered ? new[] { EntityKinds.Schedule } : [], .. WebhooksOffered ? new[] { EntityKinds.Webhook } : []];

    // ── Data Tables ───────────────────────────────────────────────────────────────────────────

    private OperationOutcome CreateDataTable(int index, BuilderOperation op, Work work)
    {
        var name = Require(op, "name");
        var columns = Columns(op);
        var warnings = new List<string>();
        if (work.Entities.Any(e => e.State != EntityStates.Deleted && e.Kind == EntityKinds.DataTable && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)))
            warnings.Add($"Another table in this changeset is already named '{name}'.");

        var id = Guid.NewGuid().ToString();
        var draft = new JsonObject { ["id"] = id, ["name"] = name, ["role"] = op.Text("role") ?? op.Text("description") ?? "", ["columns"] = columns };
        work.Entities.Add(new ChangesetEntity { Id = id, Kind = EntityKinds.DataTable, Name = name, State = EntityStates.Created, Draft = draft });
        return Ok(index, op, $"Created the table '{name}' with {Described(columns)}.", new JsonObject { ["entityId"] = id, ["kind"] = EntityKinds.DataTable }, warnings);
    }

    private async Task<OperationOutcome> SetColumnsAsync(int index, BuilderOperation op, Work work, CancellationToken ct)
    {
        var entity = await ResolveAsync(op, work, ct).ConfigureAwait(false);
        if (entity.Kind != EntityKinds.DataTable)
            throw Refuse("wrong_kind", $"'set_columns' works on a table, not on the {entity.Kind} '{entity.Name}'.");
        if (entity.State != EntityStates.Created)
            throw Refuse("saved_table", $"'{entity.Name}' is a saved table: its columns are changed in the Data Tables page, where its rows are kept.");
        var columns = Columns(op);
        entity.Draft["columns"] = columns;
        return Ok(index, op, $"'{entity.Name}' has {Described(columns)}.");
    }

    /// <summary>
    /// The columns given: a list of {"name", "type", "required"}, or of texts "name" or "name:type". A table has at least one, each
    /// named once; the types are those a table offers (a date is kept as text, as the Studio keeps it).
    /// </summary>
    private static JsonArray Columns(BuilderOperation op)
    {
        if (op.Args["columns"] is not JsonArray given || given.Count == 0)
            throw Refuse("missing_argument", $"'{op.Op}' needs 'columns': the columns of the table.", "For example columns=[{\"name\":\"customer\",\"type\":\"Text\",\"required\":true},{\"name\":\"amount\",\"type\":\"Number\"}]. Types: Text, Number, Boolean, TextList.");

        var columns = new JsonArray();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in given)
        {
            string? name;
            string? type = null;
            var required = false;
            switch (item)
            {
                case JsonObject column:
                    name = column["name"] is JsonValue n && n.TryGetValue<string>(out var named) ? named : null;
                    type = column["type"] is JsonValue t && t.TryGetValue<string>(out var typed) ? typed : null;
                    required = column["required"] is JsonValue r && r.TryGetValue<bool>(out var must) && must;
                    break;
                case JsonValue value when value.TryGetValue<string>(out var text):
                    var parts = text.Split(':', 2, StringSplitOptions.TrimEntries);
                    name = parts[0];
                    type = parts.Length > 1 ? parts[1] : null;
                    break;
                default:
                    throw Refuse("invalid_value", "Each column is {\"name\": …, \"type\": …} or a text \"name:type\".");
            }

            name = name?.Trim();
            if (string.IsNullOrEmpty(name))
                throw Refuse("invalid_value", "A column has no name.");
            if (!seen.Add(name))
                throw Refuse("invalid_value", $"Two columns are named '{name}'.", "Give each column its own name.");
            if (name is "id" or "createdAt" or "updatedAt")
                throw Refuse("invalid_value", $"'{name}' is kept by the table itself: every row has it already.", "Name the column otherwise.");
            var platformType = string.IsNullOrWhiteSpace(type) ? "Text" : ColumnTypes.GetValueOrDefault(type.Trim().Replace(" ", "")) ?? throw Refuse("invalid_value", $"'{type}' is not a column type.", "Use Text, Number, Boolean or TextList (a date is a Text).", ["Text", "Number", "Boolean", "TextList"]);
            columns.Add(new JsonObject { ["name"] = name, ["type"] = platformType, ["required"] = required });
        }

        return columns;
    }

    private static string Described(JsonArray columns) =>
        $"{columns.Count} column{(columns.Count == 1 ? "" : "s")} ({string.Join(", ", columns.OfType<JsonObject>().Select(c => $"{c["name"]}: {c["type"]}"))})";

    // ── Schedules ─────────────────────────────────────────────────────────────────────────────

    private async Task<OperationOutcome> CreateScheduleAsync(int index, BuilderOperation op, Work work, CancellationToken ct)
    {
        NeedSchedules();
        var target = await TargetAsync(Require(op, "target"), work, ct).ConfigureAwait(false);
        var rhythm = Rhythm(op, required: true)!;
        var name = op.Text("name") ?? $"{target.Name} — on schedule";
        // One saved before stays in the work: it is changed there, never made a second time.
        if (Same(work, EntityKinds.Schedule, name) is { } kept)
            throw Refuse("schedule_exists", $"The schedule '{kept.Name}' is already in this work ({kept.State}).", $"Change it with set_schedule entity={kept.Id}: rhythm, input or target.");
        if (schedules is not null && (await schedules.StartingAsync([target.Id], ct).ConfigureAwait(false)).Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw Refuse("schedule_exists", $"'{target.Name}' already has a saved schedule named '{name}'.", "It is changed on the Triggers page; give a new one another name only when a second rhythm is wanted.");
        var id = Guid.NewGuid().ToString();
        var draft = new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["targetId"] = target.Id,
            ["targetKind"] = target.Kind,
            ["input"] = op.Text("input") ?? "",
            ["rhythm"] = rhythm,
            ["active"] = true,
        };
        work.Entities.Add(new ChangesetEntity { Id = id, Kind = EntityKinds.Schedule, Name = name, State = EntityStates.Created, Draft = draft });
        return Ok(index, op, $"'{target.Name}' will start {When(rhythm)}.", new JsonObject { ["entityId"] = id, ["kind"] = EntityKinds.Schedule });
    }

    private async Task<OperationOutcome> SetScheduleAsync(int index, BuilderOperation op, Work work, CancellationToken ct)
    {
        NeedSchedules();
        var entity = await ResolveAsync(op, work, ct).ConfigureAwait(false);
        if (entity.Kind != EntityKinds.Schedule)
            throw Refuse("wrong_kind", $"'set_schedule' works on a schedule, not on the {entity.Kind} '{entity.Name}'.");

        if (op.Text("target") is { } reference)
        {
            var target = await TargetAsync(reference, work, ct).ConfigureAwait(false);
            entity.Draft["targetId"] = target.Id;
            entity.Draft["targetKind"] = target.Kind;
        }

        if (Rhythm(op, required: false) is { } rhythm)
            entity.Draft["rhythm"] = rhythm;
        if (op.Has("input"))
            entity.Draft["input"] = op.Text("input") ?? "";
        return Ok(index, op, $"'{entity.Name}' starts {When(entity.Draft["rhythm"] as JsonObject)}.");
    }

    // ── Webhooks ──────────────────────────────────────────────────────────────────────────────

    /// <summary>The ways a call to a webhook is checked, as the Triggers page offers them.</summary>
    private static readonly string[] WebhookChecks = ["secret", "signature", "address"];

    private async Task<OperationOutcome> CreateWebhookAsync(int index, BuilderOperation op, Work work, CancellationToken ct)
    {
        if (!WebhooksOffered)
            throw Refuse("webhooks_unavailable", "This workspace has no webhooks: its plan has no triggers.", "Build what has to run as if started by hand, and say that something else has to start it.");
        var target = await TargetAsync(Require(op, "target"), work, ct).ConfigureAwait(false);
        var check = (op.Text("check") ?? "secret").Trim().ToLowerInvariant();
        if (!WebhookChecks.Contains(check))
            throw Refuse("invalid_value", $"'{check}' is not a way to check a call.", "secret (a header carries the secret: the default), signature (a header carries the HMAC of the body), or address (the address alone).", WebhookChecks);
        var name = op.Text("name") ?? $"{target.Name} — webhook";
        // One saved before stays in the work with its address: a second one would give a second address.
        if (Same(work, EntityKinds.Webhook, name) is { } kept)
            throw Refuse("webhook_exists", $"The webhook '{kept.Name}' is already in this work ({kept.State}).", "Keep it: its address is the one already given. What it starts or how a call is checked is changed on the Triggers page.");
        if (schedules is not null && (await schedules.KeptStartingAsync([target.Id], ct).ConfigureAwait(false)).FirstOrDefault(k => k.Kind == EntityKinds.Webhook && string.Equals(k.Name, name, StringComparison.OrdinalIgnoreCase)) is { } saved)
            throw Refuse("webhook_exists", $"'{target.Name}' already has a saved webhook named '{saved.Name}'.", "Keep it: a second one would give a second address. It is changed on the Triggers page.");
        var id = Guid.NewGuid().ToString();
        var draft = new JsonObject
        {
            ["id"] = id,
            ["name"] = name,
            ["targetId"] = target.Id,
            ["targetKind"] = target.Kind,
            ["input"] = op.Text("input") ?? "",
            ["check"] = check,
        };
        work.Entities.Add(new ChangesetEntity { Id = id, Kind = EntityKinds.Webhook, Name = name, State = EntityStates.Created, Draft = draft });
        return Ok(index, op, $"'{target.Name}' will start when its webhook is called: its address is given once the work is saved.", new JsonObject { ["entityId"] = id, ["kind"] = EntityKinds.Webhook });
    }

    private static ChangesetEntity? Same(Work work, string kind, string name) =>
        work.Entities.FirstOrDefault(e => e.Kind == kind && e.State != EntityStates.Deleted && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));

    private void NeedSchedules()
    {
        if (!SchedulesOffered)
            throw Refuse("schedules_unavailable", "This workspace does not start things at set times: its plan has no Schedules.", "Build what has to run as if started by hand, and say that something else has to start it.");
    }

    /// <summary>The rhythm given, checked as the Schedules page checks it (and against what the plan allows).</summary>
    private JsonObject? Rhythm(BuilderOperation op, bool required)
    {
        if (op.Args["rhythm"] is not JsonObject given)
        {
            if (required || op.Has("rhythm"))
                throw Refuse("missing_argument", $"'{op.Op}' needs 'rhythm': when it starts.", RhythmHint);
            return null;
        }

        var rhythm = (JsonObject)given.DeepClone();
        if (rhythm["timezone"] is { } zone && rhythm["timeZone"] is null)
        {
            rhythm.Remove("timezone");
            rhythm["timeZone"] = zone;
        }

        if (rhythm["kind"] is JsonValue k && k.TryGetValue<string>(out var kind))
            rhythm["kind"] = kind.Trim().ToLowerInvariant();
        using var document = JsonDocument.Parse(rhythm.ToJsonString());
        if (schedules!.ProblemOf(document.RootElement) is { } problem)
            throw Refuse("invalid_rhythm", problem, RhythmHint);
        return rhythm;
    }

    private const string RhythmHint =
        "rhythm={\"kind\":\"daily\",\"time\":\"08:00\",\"timeZone\":\"Europe/Paris\"}; weekly adds \"days\":[1,3] (1 is Monday, 7 Sunday); "
        + "hours is {\"kind\":\"hours\",\"everyHours\":2,\"from\":\"08:00\",\"to\":\"18:00\",\"timeZone\":…}; monthly adds \"dayOfMonth\" (0: the last day); "
        + "minutes is {\"kind\":\"minutes\",\"everyMinutes\":15,\"timeZone\":…} (\"from\"/\"to\" for part of the day); "
        + "cron is {\"kind\":\"cron\",\"cron\":\"*/15 8-18 * * 1-5\",\"timeZone\":…}; "
        + "once adds \"date\":\"yyyy-MM-dd\". The time zone is the person's (an IANA name): ask it when you do not know it.";

    /// <summary>The rhythm in a few words, for the journal: "every day at 08:00 (Europe/Paris)".</summary>
    private static string When(JsonObject? rhythm)
    {
        string? Text(string key) => rhythm?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : rhythm?[key]?.ToJsonString();
        var zone = Text("timeZone");
        var when = Text("kind") switch
        {
            "daily" => $"every day at {Text("time")}",
            "weekly" => $"on days {Text("days")} at {Text("time")}",
            "hours" => $"every {Text("everyHours")} hours from {Text("from")} to {Text("to")}",
            "minutes" => Text("from") is null ? $"every {Text("everyMinutes")} minutes" : $"every {Text("everyMinutes")} minutes from {Text("from")} to {Text("to") ?? "23:59"}",
            "cron" => $"as the cron expression \"{Text("cron")}\" says",
            "monthly" => Text("dayOfMonth") == "0" ? $"on the last day of each month at {Text("time")}" : $"on day {Text("dayOfMonth")} of each month at {Text("time")}",
            "once" => $"once, on {Text("date")} at {Text("time")}",
            _ => "on its rhythm",
        };
        return zone is null ? when : $"{when} ({zone})";
    }

    /// <summary>What a schedule starts: an agent, a team or a workflow of the work, or a saved one. A saved one is not opened.</summary>
    private async Task<(string Id, string Kind, string Name)> TargetAsync(string reference, Work work, CancellationToken ct)
    {
        List<ChangesetEntity> local = work.ById(reference) is { State: not EntityStates.Deleted } byId ? [byId] : work.Entities.Where(e => e.State != EntityStates.Deleted && string.Equals(e.Name, reference, StringComparison.OrdinalIgnoreCase)).ToList();
        local = [.. local.Where(e => TargetKinds.Contains(e.Kind))];
        if (local.Count == 1)
            return (local[0].Id, local[0].Kind, local[0].Name);
        if (local.Count > 1)
            throw Refuse("ambiguous_entity", $"Several things in this changeset are named '{reference}'.", "Use the id.", [.. local.Select(e => e.Id)]);

        IReadOnlyList<LiveEntity> live = await lookup.GetAsync(reference, ct).ConfigureAwait(false) is { } found ? [found] : await lookup.FindByNameAsync(reference, ct).ConfigureAwait(false);
        live = [.. live.Where(e => TargetKinds.Contains(e.Kind))];
        if (live.Count == 1)
            return (live[0].Id, live[0].Kind, live[0].Name);
        if (live.Count > 1)
            throw Refuse("ambiguous_entity", $"Several saved entities are named '{reference}'.", "Use the id.", [.. live.Select(e => $"{e.Kind}:{e.Id}")]);
        throw Refuse("unknown_entity", $"A schedule or a webhook starts an agent, a team or a workflow: there is none named '{reference}'.", "Give the id or the name of the one it starts.");
    }
}
