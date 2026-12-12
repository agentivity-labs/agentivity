using Agentivity.Domain.Executable;
using Agentivity.Infrastructure.Execution.Executable;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Repository.Entities;
using Agentivity.Infrastructure.Storage.Workspace;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Agentivity.Infrastructure.Identity;

/// <summary>
/// What the API key of a request opens, never anything but Solutions (an agent, a team or a workflow tagged "solution") of its
/// space: those chosen one by one, or every Solution of it (marked later too). Found once per request.
/// </summary>
public static class AppReach
{
    private const string ItemKey = "agentivity:app-reach";

    /// <summary>The ids of what the key of the request opens; null when the request does not come through a key.</summary>
    public static async Task<IReadOnlySet<string>?> OfAsync(HttpContext http, CancellationToken ct)
    {
        if (AgentivityAuthentication.AppOf(http.User) is null)
            return null;
        if (http.Items[ItemKey] is IReadOnlySet<string> found)
            return found;

        var chosen = AgentivityAuthentication.AppElementsOf(http.User).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var space = AgentivityAuthentication.AppSpacesOf(http.User).FirstOrDefault() ?? WorkspaceSpaces.Default;
        var solutions = AgentivityAuthentication.AppOpensSolutions(http.User);
        var reached = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (http.RequestServices.GetService<IExecutableResolver>() is { } resolver)
        {
            var workspace = http.RequestServices.GetService<IWorkspaceObjectStore>();
            // Only Solutions: what is not one stays inside the workspace, never seen from outside.
            foreach (var element in await resolver.ListAsync(null, ct).ConfigureAwait(false))
            {
                if (!element.Tags.Contains(EntityTags.Solution, StringComparer.OrdinalIgnoreCase))
                    continue;
                if ((solutions || chosen.Contains(element.Id)) && await SpaceOfAsync(workspace, element.Kind, element.Id, ct).ConfigureAwait(false) == space)
                    reached.Add(element.Id);
            }
        }
        http.Items[ItemKey] = reached;
        return reached;
    }

    /// <summary>Whether the request may reach <paramref name="entityId"/>: always, unless it comes through a key that does not open it.</summary>
    public static async Task<bool> OpensAsync(HttpContext http, string? entityId, CancellationToken ct) =>
        await OfAsync(http, ct).ConfigureAwait(false) is not { } reached || reached.Contains(entityId ?? string.Empty);

    /// <summary>
    /// The space of an agent or a team (the agentic library) or a workflow (the workflows); General when the workspace does not say,
    /// as for an element of an edition without spaces.
    /// </summary>
    public static async Task<string> SpaceOfAsync(IWorkspaceObjectStore? workspace, ExecutableKind kind, string id, CancellationToken ct)
    {
        var type = kind switch
        {
            ExecutableKind.Agent => "agent",
            ExecutableKind.Team => "team",
            ExecutableKind.Workflow => "workflow.definition",
            _ => null,
        };
        if (workspace is null || type is null)
            return WorkspaceSpaces.Default;
        var found = await workspace.GetAsync(type, id, ct).ConfigureAwait(false);
        return found.Success ? found.Value?.Metadata.SpaceId ?? WorkspaceSpaces.Default : WorkspaceSpaces.Default;
    }
}
