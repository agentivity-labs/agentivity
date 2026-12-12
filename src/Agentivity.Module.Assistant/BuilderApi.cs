using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Capabilities;
using Agentivity.Module.Assistant.Changesets;
using Agentivity.Module.Assistant.Operations;
using Agentivity.Module.Assistant.Validation;

namespace Agentivity.Module.Assistant;

/// <summary>
/// What builds and changes entities on behalf of an author, human or model. Everything an assistant may do goes through
/// here, in terms of operations that are checked against what the platform declares; none of it writes the workspace until
/// <see cref="SaveAsync"/>, which only a person triggers, in the Studio or through their assistant over MCP.
/// </summary>
public interface IBuilderApi
{
    Task<Changeset> CreateChangesetAsync(string? name, string? folderId = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// Starts a piece of work on something that is already saved: a new changeset holding that entity and everything it
    /// holds, the entity being its main one. Null when there is no such entity.
    /// </summary>
    Task<Changeset?> OpenEntityAsync(string entityId, CancellationToken cancellationToken = default);

    /// <summary>
    /// The changeset, open: one saved before a save left the work open is opened again on what its main entity is now in the
    /// workspace, its conversation going on. Null when there is no such changeset.
    /// </summary>
    Task<Changeset?> ResumeAsync(string changesetId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Changeset>> ListChangesetsAsync(CancellationToken cancellationToken = default);

    Task<Changeset?> GetChangesetAsync(string id, CancellationToken cancellationToken = default);

    Task<BatchResult?> ApplyOperationsAsync(string changesetId, IReadOnlyList<BuilderOperation> operations, bool atomic = true, string? label = null, CancellationToken cancellationToken = default, bool stopOnRefusal = false);

    Task<IReadOnlyList<ValidationIssue>?> ValidateAsync(string changesetId, CancellationToken cancellationToken = default);

    /// <summary>Returns the changeset to how it was before <paramref name="revision"/> was applied.</summary>
    Task<Changeset?> RevertAsync(string changesetId, int revision, CancellationToken cancellationToken = default);

    Task<SaveOutcome?> SaveAsync(string changesetId, IReadOnlyCollection<string>? only = null, bool force = false, CancellationToken cancellationToken = default);

    Task<bool> DiscardAsync(string changesetId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Where what is new will be saved: a folder of the agentic library for agents and teams, a folder of the workflows for
    /// workflows. Null or empty means the root of that library.
    /// </summary>
    Task<Changeset?> SetDestinationAsync(string changesetId, string? agenticFolderId, string? workflowFolderId, CancellationToken cancellationToken = default, IReadOnlyList<string>? path = null);

    /// <summary>Chooses (or, with null, clears) the model connection the agents built in this changeset use.</summary>
    Task<Changeset?> SetAgentModelAsync(string changesetId, string? connectionId, CancellationToken cancellationToken = default);
}

public sealed class BuilderApi(IChangesetStore store, OperationEngine engine, ChangesetValidator validator, ChangesetApplier applier, ICapabilityRegistry registry, IConnectionLookup? connections = null, IEntityLookup? lookup = null, Agentivity.Infrastructure.Hosting.IScheduleBook? schedules = null) : IBuilderApi
{
    public async Task<Changeset> CreateChangesetAsync(string? name, string? folderId = null, CancellationToken cancellationToken = default)
    {
        var changeset = new Changeset { Name = name?.Trim() ?? "", FolderId = string.IsNullOrWhiteSpace(folderId) ? null : folderId, RegistryVersion = registry.Current.Version };
        await store.SaveAsync(changeset, cancellationToken).ConfigureAwait(false);
        return changeset;
    }

    public async Task<Changeset?> OpenEntityAsync(string entityId, CancellationToken cancellationToken = default)
    {
        var changeset = await CreateChangesetAsync(null, cancellationToken: cancellationToken).ConfigureAwait(false);
        var opened = await ApplyOperationsAsync(changeset.Id, [new BuilderOperation("open_entity", new JsonObject { ["entity"] = entityId })], label: "Opened from the workspace", cancellationToken: cancellationToken).ConfigureAwait(false);
        if (opened is null || !opened.Applied)
        {
            // Nothing to work on: the empty changeset is not left behind.
            _ = await DiscardAsync(changeset.Id, cancellationToken).ConfigureAwait(false);
            return null;
        }

        return await store.GetAsync(changeset.Id, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Changeset?> ResumeAsync(string changesetId, CancellationToken cancellationToken = default)
    {
        var changeset = await store.GetAsync(changesetId, cancellationToken).ConfigureAwait(false);
        if (changeset is null)
            return null;
        if (changeset.Status != "saved")
            return await CaughtUpAsync(changeset, cancellationToken).ConfigureAwait(false);

        changeset.Status = "open";
        changeset.SavedAt ??= changeset.UpdatedAt;
        await store.SaveAsync(changeset, cancellationToken).ConfigureAwait(false);
        if (changeset.Entities.Count == 0 && changeset.RootEntityId is { } root)
            _ = await ApplyOperationsAsync(changeset.Id, [new BuilderOperation("open_entity", new JsonObject { ["entity"] = root })], label: "Opened again from the workspace", cancellationToken: cancellationToken).ConfigureAwait(false);
        return await store.GetAsync(changeset.Id, cancellationToken).ConfigureAwait(false);
    }

    // What the work holds as it was saved, and that it has not changed since, follows what the workspace holds now: edited in
    // its editor after the save, it is that version the conversation goes on from, not the one the assistant last wrote.
    private async Task<Changeset> CaughtUpAsync(Changeset changeset, CancellationToken cancellationToken)
    {
        if (lookup is null || changeset.SavedAt is null)
            return changeset;
        var caughtUp = false;
        foreach (var entity in changeset.Entities.Where(e => e.State == EntityStates.Modified && !e.IsChanged))
        {
            if (await lookup.GetAsync(entity.Id, cancellationToken).ConfigureAwait(false) is not { } live || Fingerprint.Of(live.Json) == entity.BaseFingerprint)
                continue;
            entity.Name = live.Name;
            entity.Draft = (JsonObject)live.Json.DeepClone();
            entity.BaseFingerprint = Fingerprint.Of(live.Json);
            caughtUp = true;
        }

        if (await TriggersCaughtUpAsync(changeset, cancellationToken).ConfigureAwait(false))
            caughtUp = true;

        if (caughtUp)
            await store.SaveAsync(changeset, cancellationToken).ConfigureAwait(false);
        return changeset;
    }

    /// <summary>
    /// The schedules and webhooks saved for what the work holds are in it, as they are saved: a work saved before they stayed in
    /// it lost them, and Winston, seeing none, made them again or was told both that one existed and that it did not. One taken
    /// out on the Triggers page leaves the work; one not changed in the work follows what the page holds. True when it changed.
    /// </summary>
    private async Task<bool> TriggersCaughtUpAsync(Changeset changeset, CancellationToken ct)
    {
        if (schedules is null)
            return false;
        var targets = changeset.Entities.Where(e => e.State == EntityStates.Modified && !EntityKinds.IsAsset(e.Kind)).Select(e => e.Id).ToList();
        if (targets.Count == 0)
            return false;

        var kept = (await schedules.KeptStartingAsync(targets, ct).ConfigureAwait(false)).ToDictionary(k => k.Id, StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (var entity in changeset.Entities.Where(e => e.Kind is EntityKinds.Schedule or EntityKinds.Webhook && e.State == EntityStates.Modified).ToList())
        {
            if (!kept.Remove(entity.Id, out var trigger))
            {
                // Taken out of the workspace: unless it is still pointed at something of the work that is not saved yet.
                if (!entity.IsChanged && targets.Contains(entity.Draft["targetId"]?.GetValue<string>() ?? "", StringComparer.OrdinalIgnoreCase))
                {
                    changeset.Entities.Remove(entity);
                    changed = true;
                }

                continue;
            }

            if (entity.IsChanged)
                continue;
            var draft = DraftOf(trigger);
            if (Fingerprint.Of(draft) == entity.BaseFingerprint)
                continue;
            entity.Name = trigger.Name;
            entity.Draft = draft;
            entity.BaseFingerprint = Fingerprint.Of(draft);
            changed = true;
        }

        foreach (var trigger in kept.Values)
        {
            var draft = DraftOf(trigger);
            changeset.Entities.Add(new ChangesetEntity { Id = trigger.Id, Kind = trigger.Kind, Name = trigger.Name, State = EntityStates.Modified, Draft = draft, BaseFingerprint = Fingerprint.Of(draft) });
            changed = true;
        }

        return changed;
    }

    private static JsonObject DraftOf(Agentivity.Infrastructure.Hosting.KeptTrigger trigger)
    {
        var draft = new JsonObject
        {
            ["id"] = trigger.Id,
            ["name"] = trigger.Name,
            ["targetId"] = trigger.TargetId,
            ["targetKind"] = trigger.TargetKind,
            ["input"] = trigger.Input,
        };
        if (trigger.Kind == EntityKinds.Schedule)
        {
            draft["rhythm"] = trigger.Rhythm is { } rhythm ? JsonNode.Parse(rhythm.GetRawText()) : null;
            draft["active"] = trigger.Active;
        }
        else
            draft["check"] = trigger.Check ?? "secret";
        return draft;
    }

    public Task<IReadOnlyList<Changeset>> ListChangesetsAsync(CancellationToken cancellationToken = default) => store.ListAsync(cancellationToken);

    public Task<Changeset?> GetChangesetAsync(string id, CancellationToken cancellationToken = default) => store.GetAsync(id, cancellationToken);

    public async Task<BatchResult?> ApplyOperationsAsync(string changesetId, IReadOnlyList<BuilderOperation> operations, bool atomic = true, string? label = null, CancellationToken cancellationToken = default, bool stopOnRefusal = false)
    {
        var changeset = await store.GetAsync(changesetId, cancellationToken).ConfigureAwait(false);
        if (changeset is null || changeset.Status != "open")
            return null;

        var result = await engine.ApplyAsync(changeset, operations, atomic, label, cancellationToken, stopOnRefusal).ConfigureAwait(false);
        if (result.Applied)
        {
            // A workflow or an agent made in this work is laid out as the editor's Tidy layout would, each time it changes: an agent's
            // graph too (its step, and the tools, model and channel under it), never left in a row as the steps were added.
            foreach (var made in changeset.Entities.Where(e => e.State == EntityStates.Created))
            {
                if (GraphOf(made) is { } graph)
                    DraftLayout.Arrange(graph);
            }

            // One the person already has keeps the places they gave its nodes — but what was just added has no place of theirs to
            // keep, and used to land in a row of its own at the far right, resources included. Those nodes alone are placed, next
            // to the step they follow or under the step that uses them. A node the operation itself put somewhere is left there.
            foreach (var touched in changeset.Entities.Where(e => e.State != EntityStates.Created))
            {
                if (GraphOf(touched) is { } graph)
                    DraftLayout.Place(graph, NodesAdded(result, operations, touched.Id));
            }
            await store.SaveAsync(changeset, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    /// <summary>The graph of steps of an entity: a workflow's own, an agent's; a team has none.</summary>
    private static JsonObject? GraphOf(ChangesetEntity entity) => entity.Kind switch
    {
        EntityKinds.Workflow => entity.Draft,
        EntityKinds.Agent => entity.Draft["graph"] as JsonObject,
        _ => null,
    };

    /// <summary>
    /// The nodes a batch added to one entity, save for those the operation placed itself: an explicit position is an instruction,
    /// not a guess to improve on.
    /// </summary>
    private static IReadOnlyCollection<string> NodesAdded(BatchResult result, IReadOnlyList<BuilderOperation> operations, string entityId)
    {
        var ids = new List<string>();
        foreach (var outcome in result.Results.Where(r => r.Ok && r.Produced?["nodeId"] is not null))
        {
            if (!string.Equals(outcome.Produced!["entity"]?.GetValue<string>(), entityId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (outcome.Index >= 0 && outcome.Index < operations.Count && operations[outcome.Index].Args["position"] is not null)
                continue;
            if (outcome.Produced["nodeId"]?.GetValue<string>() is { Length: > 0 } id)
                ids.Add(id);
        }

        return ids;
    }

    public async Task<IReadOnlyList<ValidationIssue>?> ValidateAsync(string changesetId, CancellationToken cancellationToken = default)
    {
        var changeset = await store.GetAsync(changesetId, cancellationToken).ConfigureAwait(false);
        return changeset is null ? null : await validator.ValidateAsync(changeset, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Changeset?> RevertAsync(string changesetId, int revision, CancellationToken cancellationToken = default)
    {
        var changeset = await store.GetAsync(changesetId, cancellationToken).ConfigureAwait(false);
        if (changeset is null || changeset.Status != "open")
            return null;

        var snapshot = changeset.Revisions.FirstOrDefault(r => r.Revision == revision);
        if (snapshot is null)
            return null;

        changeset.Entities = snapshot.Entities.Select(e => e.Clone()).ToList();
        changeset.RootEntityId = snapshot.RootEntityId;
        changeset.Revisions.RemoveAll(r => r.Revision >= revision);
        changeset.Journal.RemoveAll(j => j.Revision > revision);
        changeset.Revision = revision;
        await store.SaveAsync(changeset, cancellationToken).ConfigureAwait(false);
        return changeset;
    }

    public async Task<SaveOutcome?> SaveAsync(string changesetId, IReadOnlyCollection<string>? only = null, bool force = false, CancellationToken cancellationToken = default)
    {
        var changeset = await store.GetAsync(changesetId, cancellationToken).ConfigureAwait(false);
        if (changeset is null || changeset.Status != "open")
            return null;

        var outcome = await applier.ApplyAsync(changeset, validator, only, force, cancellationToken).ConfigureAwait(false);
        if (outcome.Saved)
            await store.SaveAsync(changeset, cancellationToken).ConfigureAwait(false);
        return outcome;
    }

    public async Task<bool> DiscardAsync(string changesetId, CancellationToken cancellationToken = default)
    {
        var changeset = await store.GetAsync(changesetId, cancellationToken).ConfigureAwait(false);
        if (changeset is null)
            return false;
        return await store.DeleteAsync(changesetId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<Changeset?> SetDestinationAsync(string changesetId, string? agenticFolderId, string? workflowFolderId, CancellationToken cancellationToken = default, IReadOnlyList<string>? path = null)
    {
        var changeset = await store.GetAsync(changesetId, cancellationToken).ConfigureAwait(false);
        if (changeset is null || changeset.Status != "open")
            return null;

        changeset.FolderId = string.IsNullOrWhiteSpace(agenticFolderId) ? null : agenticFolderId.Trim();
        changeset.WorkflowFolderId = string.IsNullOrWhiteSpace(workflowFolderId) ? null : workflowFolderId.Trim();
        changeset.DestinationPath = path is null ? null : [.. path.Select(p => p?.Trim() ?? "").Where(p => p.Length > 0)];
        await store.SaveAsync(changeset, cancellationToken).ConfigureAwait(false);
        return changeset;
    }

    public async Task<Changeset?> SetAgentModelAsync(string changesetId, string? connectionId, CancellationToken cancellationToken = default)
    {
        var changeset = await store.GetAsync(changesetId, cancellationToken).ConfigureAwait(false);
        if (changeset is null || changeset.Status != "open")
            return null;

        if (string.IsNullOrWhiteSpace(connectionId))
        {
            changeset.AgentModel = null;
        }
        else
        {
            var known = connections is null ? [] : await connections.ListAsync(null, cancellationToken).ConfigureAwait(false);
            var found = known.FirstOrDefault(c => string.Equals(c.Id, connectionId, StringComparison.OrdinalIgnoreCase));
            if (found is null)
                throw new ArgumentException($"There is no connection '{connectionId}'.", nameof(connectionId));
            changeset.AgentModel = new AgentModelChoice { ConnectionId = found.Id, Kind = found.Kind, Name = found.Name };
        }

        await store.SaveAsync(changeset, cancellationToken).ConfigureAwait(false);
        return changeset;
    }

    /// <summary>A reading of a changeset for display: what is in it, without the full drafts.</summary>
    public static JsonObject Summarize(Changeset changeset) =>
        new()
        {
            ["id"] = changeset.Id,
            ["name"] = changeset.Name,
            ["status"] = changeset.Status,
            ["remote"] = changeset.Remote,
            ["revision"] = changeset.Revision,
            ["messages"] = changeset.Conversation.Count,
            ["rootEntityId"] = changeset.RootEntityId,
            ["rootKind"] = changeset.RootKind,
            ["savedAt"] = changeset.SavedAt,
            // Whether a save would write anything: what was saved and not changed since is not.
            ["changed"] = changeset.Entities.Any(e => e.IsChanged),
            ["folderId"] = changeset.FolderId,
            ["workflowFolderId"] = changeset.WorkflowFolderId,
            ["destinationPath"] = changeset.DestinationPath is { } path ? new JsonArray([.. path.Select(p => (JsonNode?)JsonValue.Create(p))]) : null,
            ["agentModel"] = changeset.AgentModel is { } m ? new JsonObject { ["connectionId"] = m.ConnectionId, ["kind"] = m.Kind, ["name"] = m.Name } : null,
            ["registryVersion"] = changeset.RegistryVersion,
            ["createdAt"] = changeset.CreatedAt,
            ["updatedAt"] = changeset.UpdatedAt,
            ["entities"] = new JsonArray([.. changeset.Entities.Select(Describe)]),
            ["revisions"] = new JsonArray([.. changeset.Revisions.Select(r => (JsonNode)new JsonObject { ["revision"] = r.Revision, ["label"] = r.Label, ["at"] = r.At })]),
        };

    private static JsonNode Describe(ChangesetEntity entity)
    {
        var graph = entity.Kind == EntityKinds.Agent ? entity.Draft["graph"] as JsonObject : entity.Draft;
        var obj = new JsonObject { ["id"] = entity.Id, ["kind"] = entity.Kind, ["name"] = entity.Name, ["state"] = entity.State, ["changed"] = entity.IsChanged };
        if (entity.State == EntityStates.Deleted)
            return obj;
        if (entity.Kind == EntityKinds.Team)
        {
            obj["orchestratorId"] = entity.Draft["orchestratorId"]?.DeepClone();
            obj["members"] = (entity.Draft["members"] as JsonArray)?.Count ?? 0;
        }
        else if (entity.Kind == EntityKinds.DataTable)
            obj["columns"] = entity.Draft["columns"]?.DeepClone();
        else if (entity.Kind == EntityKinds.Webhook)
        {
            obj["targetId"] = entity.Draft["targetId"]?.DeepClone();
            obj["targetKind"] = entity.Draft["targetKind"]?.DeepClone();
            obj["input"] = entity.Draft["input"]?.DeepClone();
            obj["check"] = entity.Draft["check"]?.DeepClone();
        }
        else if (entity.Kind == EntityKinds.Schedule)
        {
            obj["targetId"] = entity.Draft["targetId"]?.DeepClone();
            obj["targetKind"] = entity.Draft["targetKind"]?.DeepClone();
            obj["input"] = entity.Draft["input"]?.DeepClone();
            obj["rhythm"] = entity.Draft["rhythm"]?.DeepClone();
        }
        else
        {
            obj["nodes"] = (graph?["nodes"] as JsonArray)?.Count ?? 0;
            obj["connections"] = (graph?["connections"] as JsonArray)?.Count ?? 0;
        }

        return obj;
    }
}
