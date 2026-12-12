using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Domain.Team;
using Agentivity.Infrastructure.Agentic;
using Agentivity.Infrastructure.Core.Json;
using Agentivity.Infrastructure.Hosting;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Templates;
using Agentivity.Infrastructure.Repository.Entities;
using Agentivity.Infrastructure.Workflows;
using Agentivity.Module.Assistant.Operations;
using Agentivity.Module.Assistant.Validation;

namespace Agentivity.Module.Assistant.Changesets;

/// <summary>Something in the workspace changed after the draft was started, so saving would overwrite someone's work.</summary>
public sealed record SaveConflict(string EntityId, string Name, string Reason);

public sealed record SavedEntity(string EntityId, string Kind, string Name, string State);

public sealed record SaveOutcome(bool Saved, IReadOnlyList<SavedEntity> Entities, IReadOnlyList<ValidationIssue> Issues, IReadOnlyList<SaveConflict> Conflicts, string? Error = null);

/// <summary>
/// Writes a changeset into the workspace. This is the one place where the saved workspace changes, and it only runs when the
/// person asks for it. Everything is checked and turned into typed entities before anything is written. The tables come first,
/// so that what reads them finds them; the schedules last, in the name of the person who saves, once what they start exists.
/// </summary>
public sealed class ChangesetApplier(
    IEntityRepository<WorkflowEntity> workflows,
    IEntityRepository<AgentEntity> agents,
    IEntityRepository<TeamEntity> teams,
    IEntityLookup lookup,
    ITemplateDataTableSink? tables = null,
    IScheduleBook? schedules = null,
    Microsoft.AspNetCore.Http.IHttpContextAccessor? http = null)
{
    private const string SolutionTag = "solution";

    private sealed record Prepared(ChangesetEntity Entity, object? Typed);

    public async Task<SaveOutcome> ApplyAsync(Changeset changeset, ChangesetValidator validator, IReadOnlyCollection<string>? only = null, bool force = false, CancellationToken cancellationToken = default)
    {
        var selected = changeset.Entities.Where(e => only is null || only.Contains(e.Id, StringComparer.OrdinalIgnoreCase)).ToList();
        if (selected.Count == 0)
            return new SaveOutcome(false, [], [], [], "There is nothing to save.");

        var issues = (await validator.ValidateAsync(changeset, cancellationToken).ConfigureAwait(false)).Where(i => i.EntityId is null || selected.Any(s => string.Equals(s.Id, i.EntityId, StringComparison.OrdinalIgnoreCase))).ToList();
        // Everything of the work is checked, so a defect in a neighbour is seen; only what this save writes can stop it. An
        // entity that was opened and never touched is not the person's work here: its own defects are said, not held against them.
        var written = selected.Where(e => e.IsChanged).Select(e => e.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // A value still to fill in (a connection added later) does not stop it: it is completed in the Studio.
        if (issues.Any(i => i.BlocksSave && (i.EntityId is null || written.Contains(i.EntityId))))
            return new SaveOutcome(false, [], issues, [], "The changeset has errors that must be fixed before it can be saved.");

        // A selection must be self-sufficient: a team saved without the agent it needs would be broken in the workspace.
        var missing = DependenciesOutside(changeset, selected);
        if (missing.Count > 0)
            return new SaveOutcome(false, [], issues, [], $"These must be saved together with the selection: {string.Join(", ", missing)}.");

        var conflicts = new List<SaveConflict>();
        foreach (var entity in selected.Where(e => e.State is EntityStates.Modified or EntityStates.Deleted))
        {
            // What was only opened cannot be in conflict: nothing of it is written. A schedule or a webhook made before is not
            // an entity of the library: the Triggers page keeps it, and says itself when it is no longer there.
            if (!entity.IsChanged || entity.Kind is EntityKinds.Schedule or EntityKinds.Webhook)
                continue;

            var live = await lookup.GetAsync(entity.Id, cancellationToken).ConfigureAwait(false);
            if (live is null)
                conflicts.Add(new SaveConflict(entity.Id, entity.Name, "It was removed from the workspace after this draft was started."));
            else if (entity.BaseFingerprint is not null && Fingerprint.Of(live.Json) != entity.BaseFingerprint)
                conflicts.Add(new SaveConflict(entity.Id, entity.Name, "It was changed in the workspace after this draft was started."));
        }

        if (conflicts.Count > 0 && !force)
            return new SaveOutcome(false, [], issues, conflicts, "The workspace changed since the draft was started. Review, or save anyway.");

        // What the edition cannot save is said before anything is written.
        if (selected.Any(e => e.Kind == EntityKinds.DataTable && e.State == EntityStates.Created) && tables is null)
            return new SaveOutcome(false, [], issues, conflicts, "This workspace has no Data Tables: the tables of this work cannot be saved. Nothing was saved.");
        if (selected.Any(e => e.Kind == EntityKinds.Schedule && e.State == EntityStates.Created) && schedules is not { Offered: true })
            return new SaveOutcome(false, [], issues, conflicts, "This workspace has no Schedules: the schedules of this work cannot be saved. Nothing was saved.");
        if (selected.Any(e => e.Kind == EntityKinds.Webhook && e.State == EntityStates.Created) && schedules is not { WebhooksOffered: true })
            return new SaveOutcome(false, [], issues, conflicts, "This workspace has no webhooks: the webhooks of this work cannot be saved. Nothing was saved.");
        if (selected.FirstOrDefault(e => e.Kind == EntityKinds.Webhook && e.State == EntityStates.Modified && e.IsChanged) is { } changedHook)
            return new SaveOutcome(false, [], issues, conflicts, $"The webhook '{changedHook.Name}' was saved before: it is changed on the Triggers page, its address staying the same. Nothing was saved.");

        // Everything becomes a typed entity before the first write.
        var prepared = new List<Prepared>();
        foreach (var entity in selected.Where(e => e.State != EntityStates.Deleted && !EntityKinds.IsAsset(e.Kind)))
        {
            // Opened and never touched: it is in the work to be read, there is nothing of it to write back.
            if (!entity.IsChanged)
                continue;

            try
            {
                prepared.Add(new Prepared(entity, ToTyped(entity, changeset)));
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException)
            {
                return new SaveOutcome(false, [], issues, conflicts, $"'{entity.Name}' cannot be saved: {ex.Message}");
            }
        }

        // Agents and teams share one folder tree, workflows have their own. One place was chosen for the whole solution: it
        // is found, or made, in each tree that receives something new, before the first entity is written.
        var agenticFolder = changeset.FolderId;
        var workflowFolder = changeset.WorkflowFolderId;
        // Nothing chosen, and the work changes a solution already saved: what is new goes into the folder where that one is.
        if (changeset.DestinationPath is null && agenticFolder is null && workflowFolder is null && (prepared.Any(p => p.Entity.State == EntityStates.Created) || selected.Any(e => e.Kind == EntityKinds.DataTable && e.State == EntityStates.Created)))
            changeset.DestinationPath = await WhereTheSolutionIsAsync(changeset, cancellationToken).ConfigureAwait(false);
        if (changeset.DestinationPath is { } path)
        {
            var news = prepared.Where(p => p.Entity.State == EntityStates.Created).ToList();
            try
            {
                agenticFolder = news.Any(p => p.Entity.Kind != EntityKinds.Workflow) ? await WorkspaceFolderPaths.FindOrCreateAsync(agents, path, cancellationToken).ConfigureAwait(false) : null;
                workflowFolder = news.Any(p => p.Entity.Kind == EntityKinds.Workflow) ? await WorkspaceFolderPaths.FindOrCreateAsync(workflows, path, cancellationToken).ConfigureAwait(false) : null;
            }
            catch (InvalidOperationException ex)
            {
                return new SaveOutcome(false, [], issues, conflicts, $"The folder \"{string.Join(" / ", path)}\" could not be prepared: {ex.Message} Nothing was saved.");
            }
        }

        var created = new List<ChangesetEntity>();
        var saved = new List<SavedEntity>();

        // The tables, before what reads them; in the place chosen for the solution, their library following the same path.
        foreach (var table in selected.Where(e => e.Kind == EntityKinds.DataTable && e.State == EntityStates.Created))
        {
            var entry = JsonDocument.Parse(table.Draft.ToJsonString()).RootElement.Clone();
            if (await tables!.CreateAsync(new TemplateDataTable(table.Id, table.Name, entry, [], changeset.DestinationPath), cancellationToken).ConfigureAwait(false) is { } error)
            {
                await RollBackAsync(created, cancellationToken).ConfigureAwait(false);
                return new SaveOutcome(false, [], issues, conflicts, $"The table '{table.Name}' could not be saved: {error} Nothing was saved.");
            }

            created.Add(table);
            saved.Add(new SavedEntity(table.Id, table.Kind, table.Name, table.State));
        }

        foreach (var item in prepared.OrderBy(p => Rank(p.Entity.Kind)))
        {
            var folder = item.Entity.State != EntityStates.Created ? null : item.Entity.Kind == EntityKinds.Workflow ? workflowFolder : agenticFolder;
            var ok = item.Typed switch
            {
                WorkflowEntity w => (await workflows.SaveAsync(w, folder, cancellationToken).ConfigureAwait(false)).IsSuccess,
                AgentEntity a => (await agents.SaveAsync(a, folder, cancellationToken).ConfigureAwait(false)).IsSuccess,
                TeamEntity t => (await teams.SaveAsync(t, folder, cancellationToken).ConfigureAwait(false)).IsSuccess,
                _ => false,
            };

            if (!ok)
            {
                await RollBackAsync(created, cancellationToken).ConfigureAwait(false);
                return new SaveOutcome(false, [], issues, conflicts, $"'{item.Entity.Name}' could not be saved; what had been created was removed again.");
            }

            if (item.Entity.State == EntityStates.Created)
                created.Add(item.Entity);
            saved.Add(new SavedEntity(item.Entity.Id, item.Entity.Kind, item.Entity.Name, item.Entity.State));
        }

        // The schedules, once what they start exists, in the name of the person who saves: they run with that person's rights.
        var by = Caller.From(http?.HttpContext?.User) ?? Caller.LocalOwner;
        foreach (var schedule in selected.Where(e => e.Kind == EntityKinds.Schedule && e.State == EntityStates.Created))
        {
            var (madeId, problem) = await schedules!.CreateAsync(OutlineOf(schedule), by, cancellationToken).ConfigureAwait(false);
            if (madeId is null)
            {
                await RollBackAsync(created, cancellationToken).ConfigureAwait(false);
                return new SaveOutcome(false, [], issues, conflicts, $"The schedule '{schedule.Name}' could not be saved: {problem} What had been created was removed again.");
            }

            // The schedule is kept under the id the Schedules page gave it: the work goes on with that one.
            created.Add(new ChangesetEntity { Id = madeId, Kind = EntityKinds.Schedule, Name = schedule.Name });
            saved.Add(new SavedEntity(madeId, schedule.Kind, schedule.Name, schedule.State));
            schedule.Id = madeId;
        }

        // A schedule made by an earlier save and changed since in the work is changed, never made again.
        foreach (var schedule in selected.Where(e => e.Kind == EntityKinds.Schedule && e.State == EntityStates.Modified && e.IsChanged))
        {
            if (await schedules!.ChangeAsync(schedule.Id, OutlineOf(schedule), cancellationToken).ConfigureAwait(false) is { } problem)
            {
                await RollBackAsync(created, cancellationToken).ConfigureAwait(false);
                return new SaveOutcome(false, [], issues, conflicts, $"The schedule '{schedule.Name}' could not be changed: {problem} What had been created was removed again.");
            }

            saved.Add(new SavedEntity(schedule.Id, schedule.Kind, schedule.Name, schedule.State));
        }

        // The webhooks the same way: their address is made when they are, and shown on the Triggers page.
        foreach (var webhook in selected.Where(e => e.Kind == EntityKinds.Webhook && e.State == EntityStates.Created))
        {
            var outline = new WebhookOutline(
                webhook.Name,
                webhook.Draft["targetKind"]?.GetValue<string>() ?? "",
                webhook.Draft["targetId"]?.GetValue<string>() ?? "",
                webhook.Draft["input"]?.GetValue<string>() ?? "",
                webhook.Draft["check"]?.GetValue<string>() ?? "secret");
            var (madeId, problem) = await schedules!.CreateWebhookAsync(outline, by, cancellationToken).ConfigureAwait(false);
            if (madeId is null)
            {
                await RollBackAsync(created, cancellationToken).ConfigureAwait(false);
                return new SaveOutcome(false, [], issues, conflicts, $"The webhook '{webhook.Name}' could not be saved: {problem} What had been created was removed again.");
            }

            created.Add(new ChangesetEntity { Id = madeId, Kind = EntityKinds.Webhook, Name = webhook.Name });
            saved.Add(new SavedEntity(madeId, webhook.Kind, webhook.Name, webhook.State));
            webhook.Id = madeId;
        }

        foreach (var entity in selected.Where(e => e.State == EntityStates.Deleted).OrderByDescending(e => Rank(e.Kind)))
        {
            var removed = entity.Kind switch
            {
                EntityKinds.Schedule or EntityKinds.Webhook => await DeleteTriggerAsync(entity.Id, cancellationToken).ConfigureAwait(false),
                EntityKinds.Workflow => (await workflows.DeleteAsync(entity.Id, cancellationToken).ConfigureAwait(false)).IsSuccess,
                EntityKinds.Agent => (await agents.DeleteAsync(entity.Id, cancellationToken).ConfigureAwait(false)).IsSuccess,
                _ => (await teams.DeleteAsync(entity.Id, cancellationToken).ConfigureAwait(false)).IsSuccess,
            };
            if (removed)
                saved.Add(new SavedEntity(entity.Id, entity.Kind, entity.Name, EntityStates.Deleted));
        }

        // What was written stays in the work, as the workspace now holds it: the conversation goes on from there, and the next
        // save writes only what changes after this one. What was removed leaves it, and so do the tables, which the work does not
        // change once they exist. The schedules and webhooks stay, under the id they were given, as they were saved: a change of
        // one is a change, and the next save never makes it again.
        foreach (var entity in selected)
        {
            if (string.Equals(changeset.RootEntityId, entity.Id, StringComparison.OrdinalIgnoreCase) && entity.State != EntityStates.Deleted)
                changeset.RootKind = entity.Kind;
            if (entity.Kind is EntityKinds.Schedule or EntityKinds.Webhook && entity.State != EntityStates.Deleted)
            {
                entity.State = EntityStates.Modified;
                entity.Draft["id"] = entity.Id;
                entity.BaseFingerprint = Fingerprint.Of(entity.Draft);
                continue;
            }

            if (entity.State == EntityStates.Deleted || EntityKinds.IsAsset(entity.Kind) || await lookup.GetAsync(entity.Id, cancellationToken).ConfigureAwait(false) is not { } live)
            {
                changeset.Entities.Remove(entity);
                continue;
            }

            entity.State = EntityStates.Modified;
            entity.Name = live.Name;
            entity.Draft = (JsonObject)live.Json.DeepClone();
            entity.BaseFingerprint = Fingerprint.Of(live.Json);
        }

        changeset.Status = "open";
        changeset.SavedAt = DateTimeOffset.UtcNow;
        return new SaveOutcome(true, saved, issues, conflicts);
    }

    /// <summary>
    /// The folder of the saved solution this work changes (its main entity, or else the first saved one of the work), as a path;
    /// null when none of it is saved yet.
    /// </summary>
    private async Task<List<string>?> WhereTheSolutionIsAsync(Changeset changeset, CancellationToken ct)
    {
        var saved = changeset.Entities.Where(e => e.State == EntityStates.Modified && e.Kind is EntityKinds.Team or EntityKinds.Workflow or EntityKinds.Agent).ToList();
        var main = saved.FirstOrDefault(e => string.Equals(e.Id, changeset.RootEntityId, StringComparison.OrdinalIgnoreCase)) ?? saved.OrderByDescending(e => Rank(e.Kind)).FirstOrDefault();
        if (main is null)
            return null;

        return main.Kind switch
        {
            EntityKinds.Workflow => await WorkspaceFolderPaths.PathOfAsync(workflows, await workflows.FolderOfAsync(main.Id, ct).ConfigureAwait(false), ct).ConfigureAwait(false),
            EntityKinds.Agent => await WorkspaceFolderPaths.PathOfAsync(agents, await agents.FolderOfAsync(main.Id, ct).ConfigureAwait(false), ct).ConfigureAwait(false),
            // Agents and teams share one folder tree: it is read, and made, through the agents' library.
            _ => await WorkspaceFolderPaths.PathOfAsync(agents, await teams.FolderOfAsync(main.Id, ct).ConfigureAwait(false), ct).ConfigureAwait(false),
        };
    }

    private static ScheduleOutline OutlineOf(ChangesetEntity schedule) =>
        new(
            schedule.Name,
            schedule.Draft["targetKind"]?.GetValue<string>() ?? "",
            schedule.Draft["targetId"]?.GetValue<string>() ?? "",
            schedule.Draft["input"]?.GetValue<string>() ?? "",
            JsonDocument.Parse((schedule.Draft["rhythm"] ?? new JsonObject()).ToJsonString()).RootElement.Clone(),
            schedule.Draft["active"] is not JsonValue a || !a.TryGetValue<bool>(out var active) || active);

    private async Task<bool> DeleteTriggerAsync(string id, CancellationToken ct)
    {
        if (schedules is null)
            return false;
        await schedules.DeleteAsync(id, ct).ConfigureAwait(false);
        return true;
    }

    private static int Rank(string kind) =>
        kind switch
        {
            EntityKinds.Workflow => 0,
            EntityKinds.Agent => 1,
            _ => 2,
        };

    private object ToTyped(ChangesetEntity entity, Changeset changeset)
    {
        var json = (JsonObject)entity.Draft.DeepClone();
        if (entity.State == EntityStates.Created)
        {
            json.Remove("createdAt");
            json.Remove("updatedAt");
            if (json["graph"] is JsonObject graph)
            {
                graph.Remove("createdAt");
                graph.Remove("updatedAt");
            }
        }

        // The main entity of a solution made here carries the solution tag: that is how the workspace recognises a solution. One that
        // was already saved keeps the tags the person gave it: taking the tag off is theirs, and a save does not put it back.
        if (entity.State == EntityStates.Created && string.Equals(changeset.RootEntityId, entity.Id, StringComparison.OrdinalIgnoreCase))
        {
            var tags = json["tags"] as JsonArray ?? [];
            if (!tags.Any(t => string.Equals(t?.GetValue<string>(), SolutionTag, StringComparison.OrdinalIgnoreCase)))
                tags.Add(SolutionTag);
            json["tags"] = tags;
        }

        var text = json.ToJsonString();
        return entity.Kind switch
        {
            EntityKinds.Workflow => JsonSerializer.Deserialize<WorkflowEntity>(text, JsonDefaults.Default) ?? throw new JsonException("empty workflow"),
            EntityKinds.Agent => JsonSerializer.Deserialize<AgentEntity>(text, JsonDefaults.Default) ?? throw new JsonException("empty agent"),
            _ => JsonSerializer.Deserialize<TeamEntity>(text, JsonDefaults.Default) ?? throw new JsonException("empty team"),
        };
    }

    /// <summary>Entities created in this changeset that a selected entity points to but that are not selected themselves.</summary>
    private static List<string> DependenciesOutside(Changeset changeset, List<ChangesetEntity> selected)
    {
        var selectedIds = selected.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var outside = changeset.Entities.Where(e => e.State == EntityStates.Created && !selectedIds.Contains(e.Id)).ToList();
        var result = new List<string>();
        foreach (var candidate in outside)
        {
            if (selected.Any(s => s.State != EntityStates.Deleted && s.Draft.ToJsonString().Contains(candidate.Id, StringComparison.OrdinalIgnoreCase)))
                result.Add(candidate.Name);
        }

        return result;
    }

    private async Task RollBackAsync(List<ChangesetEntity> created, CancellationToken ct)
    {
        foreach (var entity in Enumerable.Reverse(created))
        {
            try
            {
                switch (entity.Kind)
                {
                    case EntityKinds.DataTable:
                        if (tables is not null)
                            await tables.DeleteAsync(entity.Id, ct).ConfigureAwait(false);
                        break;
                    case EntityKinds.Schedule or EntityKinds.Webhook:
                        if (schedules is not null)
                            await schedules.DeleteAsync(entity.Id, ct).ConfigureAwait(false);
                        break;
                    case EntityKinds.Workflow:
                        await workflows.DeleteAsync(entity.Id, ct).ConfigureAwait(false);
                        break;
                    case EntityKinds.Agent:
                        await agents.DeleteAsync(entity.Id, ct).ConfigureAwait(false);
                        break;
                    default:
                        await teams.DeleteAsync(entity.Id, ct).ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception)
            {
                // Best effort: what could not be removed stays, and the error that stopped the save is the one reported.
            }
        }
    }
}
