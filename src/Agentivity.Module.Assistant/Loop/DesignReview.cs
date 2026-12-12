using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Module.Assistant.Changesets;

namespace Agentivity.Module.Assistant.Loop;

/// <summary>A gap the reviewer found between what was asked, the design and what was built, with the rule it breaks.</summary>
/// <param name="Design">True when only the design can close it (the person must choose); false when the builder fixes it.</param>
public sealed record ReviewGap(string Rule, string Where, string What, bool Design);

/// <summary>
/// Winston's reviewer: once the builder says it is done, what was built is read again by a model that saw none of the building,
/// against what the person asked and the design they agreed to, with the planner's rules as its checklist. A builder that checks
/// itself confirms its own choices; this one starts from nothing but the request, the design and the result.
/// </summary>
public static class DesignReview
{
    private const int MaxEntityChars = 6000;

    public static string Instructions => """
        You review what Winston built for a person. You did not build it and you did not see it being built. You are given what
        the person asked (their messages), the design they agreed to, and what was built (each agent with its role, instructions,
        tools, applications and what it may change; each team with its members; each workflow with its steps; the tables,
        schedules and webhooks). Find every gap between them, and nothing else: no opinion on taste, no new idea.

        The design was agreed to by the person: its choices are theirs and are never a gap (a guarantee or none, the shape of the
        team, who asks whom). You check what was built against it.

        A gap is one of:
        - a question asked in work no person starts by hand (a schedule, a webhook) whose channel names no respondent: it falls
          to everyone in the space (F8). Report it as a point to weigh ("design": true), not as an error;
        - a requirement of the person, or a line of the design, that what was built does not meet, or meets only in part;
        - a part of what was built that breaks one of the rules below;
        - something the design says and was not built, or was built otherwise (an owner that asks the person in the design and
          has no channel to do it, an owner without the change right on what its area records).

        THE RULES (by id)
        """ + PlannerPrompt.Rules + """

        HOW YOU ANSWER
        Only JSON, nothing before or after it:
        {"gaps": [{"rule": "P6", "where": "the agent, team, workflow or requirement concerned", "what": "the gap, in one sentence", "design": false}]}
        "design" is true when only a change of the design can close the gap (the person has to choose: a requirement the design
        cannot meet, two areas to merge, an edge to ask about), false when the builder can fix it in what it built. When nothing
        is wrong: {"gaps": []}. At most eight gaps, the most serious first.
        """;

    /// <summary>The reviewer's instructions for a design, before it is shown to the person: nothing is built yet.</summary>
    public static string DesignInstructions => """
        You review a design Winston's planner is about to show a person, before anything is built. You did not make it. You are
        given what the person asked (their messages, in order), what can start work on this platform, and the design: its
        requirement lines, what starts the work, and each area with its owner. Find every gap, and nothing else: no opinion on
        taste, no new idea.

        A gap is one of:
        - a requirement of the person that the design leaves out, narrows or softens, or marks as met when it is not;
        - a part of the design that breaks one of the rules below: two owners for one thing, an owner that does not do its area
          end to end, a person asked by someone else than the owner that needs them, a manager that asks for approvals or changes
          something, a guarantee workflow the person never chose (P10: they must have been asked), a start that is not one of
          those offered here (a table, a threshold or an agent "watching" is not a start: P13), a responsibility that lists cases
          or says what the owner does not do (P4b);
        - something the person was asked and answered that the design does otherwise.

        Report only a clear breach of a rule or a clear gap with what the person said. When in doubt, do not report it: a gap
        reported wrongly costs the person another round of questions.

        THE RULES (by id)
        """ + PlannerPrompt.Rules + """

        HOW YOU ANSWER
        Only JSON, nothing before or after it:
        {"gaps": [{"rule": "P13", "where": "the area, owner or requirement concerned", "what": "the gap, in one sentence", "design": true}]}
        When nothing is wrong: {"gaps": []}. At most eight gaps, the most serious first.
        """;

    /// <summary>What the reviewer of a design is given: the person's messages, what can start work here, and the design.</summary>
    public static string DesignMaterial(Changeset changeset, AssistantPlan design, bool schedules, bool webhooks, IReadOnlyList<string>? applications = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("WHAT THE PERSON ASKED AND ANSWERED (their messages, in order)");
        foreach (var said in changeset.Conversation.Where(m => m.Role == "user").TakeLast(12))
            sb.Append("- ").AppendLine(said.Content.Trim());
        sb.AppendLine().AppendLine("WHAT CAN START WORK ON THIS PLATFORM");
        sb.AppendLine("- By hand, the chat (people write to an agent or a team in the app's conversation), a channel of an agent, an application's own event.");
        sb.AppendLine(schedules ? "- Schedules: a rhythm (every few minutes, every day…, a cron expression)." : "- NO schedules here: nothing starts at set times or checks a table on its own.");
        sb.AppendLine(webhooks ? "- Webhooks: an address another site or application calls." : "- NO webhooks here.");
        if (applications is { Count: > 0 })
        {
            sb.AppendLine().AppendLine("THE APPLICATIONS AN OWNER CAN USE HERE (to read, change or send: an e-mail to a supplier goes through one of them)");
            sb.AppendLine(string.Join("; ", applications));
        }

        sb.AppendLine().AppendLine("THE DESIGN");
        sb.Append(PlannerPrompt.DesignText(design));
        return sb.ToString();
    }

    /// <summary>
    /// The instructions of the second look at what the review of a design found: each point is checked against what the person
    /// said and the rules, and only the ones that hold are kept. A point reported wrongly sends the planner asking the person
    /// again, or changing a design that was right.
    /// </summary>
    public static string VerifyInstructions => """
        You check the points a reviewer found in a design, before they are sent back to the one who made it. For each point,
        decide whether it holds: the person's own words, or the text of the rule it names, show plainly that the design is wrong
        there. A point does not hold when the person said otherwise, when the rule does not say that, when it asks for something
        the person did not ask, or when it is a matter of taste. When in doubt, it does not hold.

        A point against what the rules say is right (the chat as a start, P13; the manager handing new requests over, P9; the
        owner asking before it records, P10; an application of the list that sends, P11) does not hold, nor does a point against
        how the platform runs (F1 to F8: several Chat Channels in one execution are one conversation).

        THE RULES (by id)
        """ + PlannerPrompt.Rules + """

        HOW YOU ANSWER
        Only JSON, nothing before or after it: {"hold": [the numbers of the points that hold]}. Example: {"hold": [1, 3]}.
        """;

    /// <summary>What the second look is given: the material of the review, and its points, numbered.</summary>
    public static string VerifyMaterial(string material, IReadOnlyList<ReviewGap> gaps)
    {
        var sb = new StringBuilder(material);
        sb.AppendLine().AppendLine("THE POINTS THE REVIEWER FOUND");
        for (var i = 0; i < gaps.Count; i++)
            sb.Append(i + 1).Append(". [").Append(gaps[i].Rule).Append("] ").Append(gaps[i].Where).Append(": ").AppendLine(gaps[i].What);
        return sb.ToString();
    }

    /// <summary>The points that hold, as the second look answers; all of them when its answer cannot be read.</summary>
    public static IReadOnlyList<ReviewGap> Holding(IReadOnlyList<ReviewGap> gaps, string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer))
            return gaps;
        var start = answer.IndexOf('{');
        var end = answer.LastIndexOf('}');
        if (start < 0 || end <= start)
            return gaps;
        try
        {
            if (JsonNode.Parse(answer[start..(end + 1)])?["hold"] is not JsonArray hold)
                return gaps;
            var kept = hold.Select(n => n is JsonValue v && v.TryGetValue<int>(out var i) ? i : 0).Where(i => i >= 1 && i <= gaps.Count).Distinct().ToHashSet();
            return [.. gaps.Where((_, i) => kept.Contains(i + 1))];
        }
        catch (JsonException)
        {
            return gaps;
        }
    }

    /// <summary>The gaps of a design in words for the planner: it corrects the design, or asks the person, before showing it.</summary>
    public static string ForThePlanner(IReadOnlyList<ReviewGap> gaps) =>
        "The design was NOT shown to the person: a review found what follows. Correct the design and call set_design again, or ask the person (ask_user) what only they can decide. Correct it by the rules: never by taking from an owner the creating and updating of the data of its area (P6), never by narrowing a requirement (P16), never by asking again what the person already answered: "
        + string.Join(" ", gaps.Select(g => $"[{g.Rule}] {g.Where}: {g.What}"));

    /// <summary>What the reviewer is given: the person's messages, the design and what was built, read as the builder reads it.</summary>
    public static async Task<string> MaterialAsync(Changeset changeset, AssistantTools tools, CancellationToken ct)
    {
        var sb = new StringBuilder();
        sb.AppendLine("WHAT THE PERSON ASKED (their messages, in order)");
        foreach (var said in changeset.Conversation.Where(m => m.Role == "user").TakeLast(12))
            sb.Append("- ").AppendLine(said.Content.Trim());

        sb.AppendLine().AppendLine("THE DESIGN THEY AGREED TO");
        sb.Append(changeset.Plan is { } plan ? PlannerPrompt.DesignText(plan) : "  (none)\n");

        sb.AppendLine().AppendLine("WHAT WAS BUILT");
        foreach (var entity in changeset.Entities.Where(e => e.State != EntityStates.Deleted))
        {
            sb.Append("## ").Append(entity.Kind).Append(" '").Append(entity.Name).AppendLine("'");
            if (EntityKinds.IsAsset(entity.Kind))
            {
                sb.AppendLine(Short(entity.Draft.ToJsonString(), 1500));
                continue;
            }

            var read = await tools.ExecuteAsync(changeset.Id, "get_entity", new JsonObject { ["entity"] = entity.Id }, ct).ConfigureAwait(false);
            sb.AppendLine(Short(read.Content, MaxEntityChars));
        }

        return sb.ToString();
    }

    /// <summary>The gaps the reviewer's answer lists; none when it cannot be read (a review that fails stops nothing).</summary>
    public static IReadOnlyList<ReviewGap> Read(string? answer)
    {
        if (string.IsNullOrWhiteSpace(answer))
            return [];
        var start = answer.IndexOf('{');
        var end = answer.LastIndexOf('}');
        if (start < 0 || end <= start)
            return [];
        try
        {
            if (JsonNode.Parse(answer[start..(end + 1)])?["gaps"] is not JsonArray gaps)
                return [];
            return [.. gaps.OfType<JsonObject>()
                .Select(g => new ReviewGap(Text(g, "rule"), Text(g, "where"), Text(g, "what"), g["design"] is JsonValue d && d.TryGetValue<bool>(out var design) && design))
                .Where(g => g.What.Length > 0)
                .Take(8)];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    /// <summary>The gaps in words for the builder.</summary>
    public static string ForTheBuilder(IReadOnlyList<ReviewGap> gaps)
    {
        var sb = new StringBuilder();
        var toFix = gaps.Where(g => !g.Design).ToList();
        var toAsk = gaps.Where(g => g.Design).ToList();
        if (toFix.Count > 0)
        {
            sb.Append("The review of what you built, against the request and the design, found what follows. Fix each one now, and in your last message say every change of this turn, those made before this review and these: ");
            sb.Append(string.Join(" ", toFix.Select(g => $"[{g.Rule}] {g.Where}: {g.What}")));
            sb.Append(' ');
        }

        if (toAsk.Count > 0)
        {
            sb.Append("These can only be settled by the person, through the design: say each one plainly in your last message, as a choice for them, and build nothing for it: ");
            sb.Append(string.Join(" ", toAsk.Select(g => $"[{g.Rule}] {g.Where}: {g.What}")));
        }

        return sb.ToString().Trim();
    }

    /// <summary>The gaps in a few words for the person, under the step of the review.</summary>
    public static string ForThePerson(IReadOnlyList<ReviewGap> gaps) =>
        string.Join("\n", gaps.Select(g => $"{g.Where}: {g.What}"));

    private static string Text(JsonObject o, string key) => o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";

    private static string Short(string text, int max) => text.Length <= max ? text : text[..max] + " …";
}
