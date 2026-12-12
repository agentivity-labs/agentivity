using System.Text.Json;
using Agentivity.Infrastructure.Identity;

namespace Agentivity.Infrastructure.Hosting;

/// <summary>
/// A schedule as it is described outside the module that keeps them: what it starts (an agent, a team or a workflow), with what,
/// and its rhythm as the Schedules API writes it (<c>{"kind": "daily", "time": "08:00", "timeZone": "Europe/Paris"}</c>).
/// </summary>
/// <param name="TargetKind">agent, team or workflow.</param>
public sealed record ScheduleOutline(string Name, string TargetKind, string TargetId, string Input, JsonElement Rhythm, bool Active = true);

/// <summary>
/// A webhook as it is described outside the module that keeps them: an address any site or application can call, which starts an agent,
/// a team or a workflow with what the call sends.
/// </summary>
/// <param name="Check">How a call is checked: <c>address</c> (the address alone), <c>secret</c> (a header carries the secret) or
/// <c>signature</c> (a header carries the HMAC of the body).</param>
public sealed record WebhookOutline(string Name, string TargetKind, string TargetId, string Input, string Check = "secret");

/// <summary>A schedule or a webhook already saved, with its id: <c>schedule</c> with its rhythm, <c>webhook</c> with its check.</summary>
public sealed record KeptTrigger(string Id, string Kind, string Name, string TargetKind, string TargetId, string Input, JsonElement? Rhythm, string? Check, bool Active);

/// <summary>
/// Makes schedules for what is not the Schedules page: the assistant, when what it built is saved, and the Template import and
/// export. Registered by the Schedules module, which only the editions that have it load: without it nothing can start at set
/// times, and a Template carries no schedule.
/// </summary>
public interface IScheduleBook
{
    /// <summary>True when the edition (the plan of the workspace) includes schedules.</summary>
    bool Offered { get; }

    /// <summary>What is wrong with a rhythm, in a sentence (also when the plan does not start one that often), or null.</summary>
    string? ProblemOf(JsonElement rhythm);

    /// <summary>The schedules that start one of <paramref name="targetIds"/>.</summary>
    Task<IReadOnlyList<ScheduleOutline>> StartingAsync(IReadOnlyCollection<string> targetIds, CancellationToken cancellationToken = default);

    /// <summary>The schedules and webhooks saved in the spaces of the work being done now that start one of <paramref name="targetIds"/>.</summary>
    Task<IReadOnlyList<KeptTrigger>> KeptStartingAsync(IReadOnlyCollection<string> targetIds, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<KeptTrigger>>([]);

    /// <summary>Makes the schedule, in the name of <paramref name="by"/>: its id, or why it was refused.</summary>
    Task<(string? Id, string? Problem)> CreateAsync(ScheduleOutline schedule, Caller by, CancellationToken cancellationToken = default);

    /// <summary>Changes a schedule made before (what it starts, with what, its rhythm): null when done, or why it was refused.</summary>
    Task<string?> ChangeAsync(string id, ScheduleOutline schedule, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>("This workspace cannot change its schedules from here.");

    /// <summary>Removes a schedule or a webhook made here (a save or an import that did not go through).</summary>
    Task DeleteAsync(string id, CancellationToken cancellationToken = default);

    /// <summary>True when webhooks can be made: the module that keeps the triggers is there.</summary>
    bool WebhooksOffered => false;

    /// <summary>Makes the webhook, in the name of <paramref name="by"/>: its id, or why it was refused.</summary>
    Task<(string? Id, string? Problem)> CreateWebhookAsync(WebhookOutline webhook, Caller by, CancellationToken cancellationToken = default) =>
        Task.FromResult<(string?, string?)>((null, "This workspace has no webhooks."));
}
