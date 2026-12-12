using Agentivity.Infrastructure.Agentic;
using Agentivity.Infrastructure.Agentic.Team;
using Agentivity.Infrastructure.Catalogue;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Repository.Entities;
using Agentivity.Infrastructure.Workflows;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Agentivity.Host.Agentic;

/// <summary>
/// Library-level endpoints: browse, folders, and orchestrators.
/// Routes: /api/v1/library/browse and /api/v1/library/folders for agents, teams and workflows in one tree; /api/v1/agentic/browse,
/// /api/v1/agentic/folders, /api/v1/agentic/orchestrators. The folders are the same ones under both.
/// </summary>
internal static class AgenticLibraryEndpoints
{
    private const string Base = "/api/v1/agentic";

    public static IEndpointRouteBuilder MapAgenticLibraryApi(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var group = endpoints.MapV1().MapGroup("/agentic").WithTags("Agentic Library");

        MapBrowse(group);
        MapFolders(group, "Agentic", Base);
        MapOrchestrators(group);

        var library = endpoints.MapV1().MapGroup("/library").WithTags("Library");
        MapLibraryBrowse(library);
        MapFolders(library, "Library", "/api/v1/library");

        return endpoints;
    }

    // ── Browse ────────────────────────────────────────────────────────────────

    private static void MapBrowse(RouteGroupBuilder g)
    {
        g.MapGet(
                "/browse",
                async ([FromQuery] string? folderId, [FromServices] IAgenticRepository repo, CancellationToken ct) =>
                {
                    var result = await repo.BrowseAsync(folderId, ct).ConfigureAwait(false);
                    return Results.Ok(result);
                }
            )
            .WithName("BrowseAgenticLibrary")
            .WithSummary("Browse the agentic library tree");
    }

    private static void MapLibraryBrowse(RouteGroupBuilder g)
    {
        g.MapGet(
                "/browse",
                async ([FromQuery] string? folderId, [FromServices] IAgenticRepository agentic, [FromServices] IEntityRepository<WorkflowEntity> workflows, CancellationToken ct) =>
                {
                    var level = await agentic.BrowseAsync(folderId, ct).ConfigureAwait(false);
                    var flows = await workflows.BrowseAsync(folderId, ct).ConfigureAwait(false);
                    return Results.Ok(new CatalogBrowseResult(level.Current, level.Folders, [.. level.Items, .. flows.Items.Select(i => i with { Type = "workflow" })]));
                }
            )
            .WithName("BrowseLibrary")
            .WithSummary("Browse the agents, teams and workflows of the library");

        // A search looks in every folder, not only the one open: walking the tree level by level, as browsing does.
        g.MapGet(
                "/search",
                async ([FromQuery] string? q, [FromServices] IAgenticRepository agentic, [FromServices] IEntityRepository<WorkflowEntity> workflows, CancellationToken ct) =>
                {
                    var query = q?.Trim();
                    var hits = new List<LibrarySearchHit>();
                    if (string.IsNullOrEmpty(query))
                        return Results.Ok(new { items = hits });

                    var next = new Queue<(string? FolderId, string Path)>([(null, string.Empty)]);
                    var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    while (next.Count > 0 && hits.Count < MaxSearchHits)
                    {
                        var (folderId, path) = next.Dequeue();
                        var level = await agentic.BrowseAsync(folderId, ct).ConfigureAwait(false);
                        var flows = await workflows.BrowseAsync(folderId, ct).ConfigureAwait(false);
                        foreach (var item in level.Items.Concat(flows.Items.Select(i => i with { Type = "workflow" })))
                        {
                            if (Matches(item, query))
                                hits.Add(new LibrarySearchHit(item.Id, item.Name, item.Type, item.UpdatedAt, item.Role, folderId, item.Tags, path));
                        }
                        foreach (var folder in level.Folders.Where(f => seen.Add(f.Id)))
                            next.Enqueue((folder.Id, path.Length == 0 ? folder.Name : $"{path} / {folder.Name}"));
                    }

                    return Results.Ok(new { items = hits.Take(MaxSearchHits) });
                }
            )
            .WithName("SearchLibrary")
            .WithSummary("Find agents, teams and workflows by name, description or id, in every folder of the library");
    }

    private const int MaxSearchHits = 200;

    private static bool Matches(CatalogBrowseItem item, string query) =>
        item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || (item.Role?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
        || item.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
        || item.Type.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>An item a search found, with the folders it is in ("Showcase / Media Content Creator"; empty at the top).</summary>
    private sealed record LibrarySearchHit(string Id, string Name, string Type, DateTimeOffset UpdatedAt, string? Role, string? FolderId, IReadOnlyList<string>? Tags, string Path);

    // ── Folders ───────────────────────────────────────────────────────────────

    private static void MapFolders(RouteGroupBuilder g, string label, string basePath)
    {
        g.MapGet(
                "/folders",
                async ([FromQuery] string? parentFolderId, [FromServices] IAgenticRepository repo, CancellationToken ct) =>
                {
                    var folders = await repo.ListFoldersAsync(parentFolderId, ct).ConfigureAwait(false);
                    return Results.Ok(folders);
                }
            )
            .WithName($"List{label}Folders")
            .WithSummary("List folders in the agentic library");

        g.MapPost(
                "/folders",
                async (CreateFolderRequest body, [FromServices] IAgenticRepository repo, CancellationToken ct) =>
                {
                    var result = await repo.CreateFolderAsync(body.Name, body.ParentFolderId, ct).ConfigureAwait(false);
                    return result.Success ? Results.Created($"{basePath}/folders/{result.Value!.FolderId}", result.Value) : Results.Problem(result.Error, statusCode: 422);
                }
            )
            .WithName($"Create{label}Folder")
            .WithSummary("Create a folder in the agentic library");

        g.MapPost(
                "/folders/{folderId}/rename",
                async (string folderId, RenameFolderRequest body, [FromServices] IAgenticRepository repo, CancellationToken ct) =>
                {
                    var result = await repo.RenameFolderAsync(folderId, body.Name, ct).ConfigureAwait(false);
                    return result.Success ? Results.NoContent() : Results.Problem(result.Error, statusCode: 422);
                }
            )
            .WithName($"Rename{label}Folder")
            .WithSummary("Rename a folder");

        g.MapDelete(
                "/folders/{folderId}",
                async (string folderId, [FromServices] IAgenticRepository repo, CancellationToken ct) =>
                {
                    var result = await repo.DeleteFolderAsync(folderId, ct).ConfigureAwait(false);
                    return result.Success ? Results.NoContent() : Results.Problem(result.Error, statusCode: 422);
                }
            )
            .WithName($"Delete{label}Folder")
            .WithSummary("Delete a folder");

        g.MapPost(
                "/folders/{folderId}/move",
                async (string folderId, MoveFolderRequest body, [FromServices] IAgenticRepository repo, CancellationToken ct) =>
                {
                    var result = await repo.MoveFolderAsync(folderId, body.TargetParentFolderId, ct).ConfigureAwait(false);
                    return result.Success ? Results.NoContent() : Results.Problem(result.Error, statusCode: 422);
                }
            )
            .WithName($"Move{label}Folder")
            .WithSummary("Move a folder to another parent");
    }

    // ── Orchestrators ─────────────────────────────────────────────────────────

    private static void MapOrchestrators(RouteGroupBuilder g)
    {
        g.MapGet(
                "/orchestrators",
                (HttpContext ctx) =>
                {
                    var log = ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Agentic.Orchestrators");
                    log.LogInformation("GET /orchestrators — resolving the team orchestrator catalog");
                    var catalog = ctx.RequestServices.GetService<ITeamOrchestratorCatalog>();
                    log.LogInformation("GET /orchestrators — catalog resolved: {IsNull}", catalog is null ? "NULL" : "OK");
                    if (catalog is null)
                        return Results.Problem("No team engine is available.", statusCode: 503);

                    var summaries = catalog.Describe().Select(d => new OrchestratorSummaryDto(d.Id, d.DisplayName, d.Description, d.WhenToUse)).ToList();
                    log.LogInformation("GET /orchestrators — returning {Count} orchestrators", summaries.Count);
                    return Results.Ok(summaries);
                }
            )
            .WithName("ListOrchestrators")
            .WithSummary("List all registered orchestrator IDs");

        g.MapGet(
                "/orchestrators/{orchestratorId}/connection-schema",
                (string orchestratorId, HttpContext ctx) =>
                {
                    var catalog = ctx.RequestServices.GetService<ITeamOrchestratorCatalog>();
                    if (catalog is null)
                        return Results.Problem("No team engine is available.", statusCode: 503);

                    var connectionRules = catalog.GetConnectionRules(orchestratorId);
                    if (connectionRules is null)
                        return Results.NotFound(new { error = $"Orchestrator '{orchestratorId}' not found." });

                    var rules = connectionRules.Select(r => new OrchestratorConnectionRuleDto(r.Type.ToString(), r.Cardinality.ToString(), r.Origin.ToString(), r.Description)).ToList();

                    return Results.Ok(new OrchestratorConnectionSchemaDto(orchestratorId, rules));
                }
            )
            .WithName("GetOrchestratorConnectionSchema")
            .WithSummary("Get the connection rules for a given orchestrator");
    }
}
