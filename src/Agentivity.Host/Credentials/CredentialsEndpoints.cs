using Agentivity.Domain.Credentials;
using Agentivity.Infrastructure.Core.Llm;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using static Agentivity.Infrastructure.Http.ApiEndpointHelpers;
using CredentialModel = Agentivity.Domain.Credentials.Credentials;

namespace Agentivity.Host.Credentials;

/// <summary>
/// Credentials CRUD endpoints and template discovery.
/// Routes: /api/v1/credentials, /api/v1/credentials/templates
/// <para>
/// The credentials are the instance's, each available in the spaces an administrator says (<see cref="SpaceAvailability"/>, set by
/// /api/v1/spaces/availability). The list gives what may be used in the space worked in — what a step may take —, or, for whom
/// manages them and asks it (<c>everywhere=true</c>), all of them; whoever manages them finds one credential, to test, change or
/// delete it, wherever it is available.
/// </para>
/// </summary>
public static class CredentialsEndpoints
{
    public static IEndpointRouteBuilder MapCredentialsApi(this IEndpointRouteBuilder routes)
    {
        var v1 = routes.MapV1();

        v1.MapGet(
            "/credentials/templates",
            () =>
            {
                var templates = CredentialsTemplateRegistry.GetAll();
                var result = templates.Select(t => new
                {
                    id = t.Id,
                    displayName = t.DisplayName,
                    description = t.Description,
                    category = t.Category,
                    icon = t.Icon,
                    iconColor = t.IconColor,
                    fields = t.Fields.Select(f => new
                    {
                        key = f.Key,
                        type = f.Type.ToString().ToLowerInvariant(),
                        required = f.Required,
                        label = f.Label,
                        placeholder = f.Placeholder,
                        helpText = f.HelpText,
                        defaultValue = f.DefaultValue,
                        setByServer = f.SetByServer,
                    }),
                    guide = t.Guide,
                    testedOnSave = t.TestedOnSave,
                    // Made by signing in there (Connect with Google…), never by typing its tokens.
                    oauthProvider = t.OAuthProvider,
                });
                return Results.Ok(result);
            }
        )
            .WithSummary("List the available credential templates");

        v1.MapGet(
            "/credentials",
            async (string? templateId, bool? everywhere, HttpContext context, CredentialsService service, CancellationToken ct) =>
            {
                using var all = everywhere == true ? Managing(context) : null;
                var credentials = templateId is not null ? await service.GetByTemplateAsync(templateId, ct) : await service.GetAllAsync(ct);
                return Results.Ok(credentials.Select(ToDto));
            }
        )
            .WithSummary("List the saved credentials");

        v1.MapGet(
            "/credentials/{id}",
            async (string id, HttpContext context, CredentialsService service, CancellationToken ct) =>
            {
                using var all = Managing(context);
                var credentials = await service.GetByIdAsync(id, ct);
                return credentials is not null ? Results.Ok(ToDto(credentials)) : ApiNotFound(code: "credentials_not_found", userMessage: "These credentials could not be found.", detail: $"Credentials '{id}' not found.", context: new { id });
            }
        )
            .WithSummary("Get one credential with its secrets masked");

        v1.MapPost(
            "/credentials",
            async (CreateCredentialsRequest request, CredentialsService service, CancellationToken ct) =>
            {
                if (CredentialsTemplateRegistry.Get(request.TemplateId) is { OAuthProvider: { } provider } kind)
                    return ApiValidationError(code: "oauth_connect_required", userMessage: $"A {kind.DisplayName} connection is made by signing in: click Connect with {kind.DisplayName}.", detail: $"Template '{request.TemplateId}' is made through /api/v1/credentials/oauth/start ({provider}).", context: new { templateId = request.TemplateId });

                var fields = request.Fields.Select(f => new CredentialsField { Key = f.Key, Value = f.Value }).ToList();
                if (CredentialsService.CheckFields(request.TemplateId, fields) is { } problem)
                    return ApiValidationError(code: problem.Code, userMessage: problem.Message, detail: problem.Message, context: new { templateId = request.TemplateId });

                var credentials = await service.CreateAsync(request.Name, request.TemplateId, request.Description, fields, ct);
                // A model connected with its key: a step of the journey (the provider only, never the key).
                if (LlmCredentialTester.LanguageModelTemplates.Contains(credentials.TemplateId, StringComparer.OrdinalIgnoreCase))
                    Agentivity.Infrastructure.Experience.Journey.Note(Agentivity.Infrastructure.Experience.JourneyNames.ModelConnected, new Dictionary<string, object?> { ["provider"] = credentials.TemplateId.ToLowerInvariant(), ["via"] = "key" });
                return Results.Created($"/api/v1/credentials/{credentials.Id}", ToDto(credentials));
            }
        )
            .WithSummary("Create a credential");

        // The models a connection being typed can use: what was typed (a key left as the mask is the stored one), tried with the
        // provider's "list the models" call, from the server — the key never reaches the browser, and nothing is saved.
        v1.MapPost(
            "/credentials/models",
            async (ModelsOfConnectionRequest request, HttpContext context, CredentialsService service, LlmCredentialTester tester, ConnectorServices connectors, CancellationToken ct) =>
            {
                using var all = Managing(context);
                var fields = (request.Fields ?? []).Select(f => new CredentialsField { Key = f.Key, Value = f.Value }).ToList();
                var draft = await service.ComposeAsync(request.Id, request.TemplateId, fields, ct);
                if (draft is null)
                {
                    return ApiNotFound(code: "credentials_not_found", userMessage: "These credentials could not be found.", detail: $"Credentials '{request.Id}' not found.", context: new { id = request.Id });
                }

                if (ConnectorCatalog.ForTemplate(draft.TemplateId) is { } connector)
                {
                    var tried = await connectors.For(connector).TestAsync(draft, ct);
                    return Results.Ok(new { status = tried.Status, message = tried.Message, models = Array.Empty<string>() });
                }

                var result = await tester.TestAsync(draft, ct);
                return Results.Ok(new { status = result.Status, message = result.Message, models = result.Models });
            }
        )
            .WithSummary("List the models a connection being typed can use");

        // What a field offers while a step is configured: channels, databases... Read from the server with the saved connection.
        v1.MapPost(
            "/connectors/{connectorId}/lists/{listId}",
            async (string connectorId, string listId, ConnectorListRequest request, ConnectorServices connectors, CredentialsService service, LlmCredentialTester tester, CancellationToken ct) =>
            {
                // The models a language-model connection can use, as its test lists them: chosen rather than typed.
                if (connectorId == ConnectionModelsList.Connector && listId == ConnectionModelsList.List)
                {
                    var credentials = await service.GetByIdAsync(request.CredentialsId, ct);
                    if (credentials is null)
                        return Results.Ok(new { items = Array.Empty<object>(), hasMore = false, message = (string?)"This connection could not be found." });
                    var tested = await tester.TestAsync(credentials, ct);
                    var models = tested.Models.Where(m => string.IsNullOrWhiteSpace(request.Search) || m.Contains(request.Search.Trim(), StringComparison.OrdinalIgnoreCase));
                    return Results.Ok(new
                    {
                        items = models.Select(m => new { value = m, label = m }),
                        hasMore = false,
                        message = tested.Status == LlmCredentialTestStatus.Valid ? null : (string?)tested.Message,
                    });
                }

                var connector = ConnectorCatalog.ById(connectorId);
                var list = connector?.Lists.FirstOrDefault(l => l.Id == listId);
                if (connector is null || list is null)
                {
                    return ApiNotFound(code: "connector_list_not_found", userMessage: "This list does not exist.", detail: $"List '{connectorId}/{listId}' not found.", context: new { connectorId, listId });
                }

                try
                {
                    var result = await connectors.For(connector).ListAsync(list, request.CredentialsId, request.DependsOn, request.Search, ct);
                    return Results.Ok(new { items = result.Items.Select(i => new { value = i.Value, label = i.Label }), hasMore = result.HasMore, message = (string?)null });
                }
                catch (ConnectorException ex)
                {
                    return Results.Ok(new { items = Array.Empty<object>(), hasMore = false, message = (string?)ex.Message });
                }
            }
        )
            .Requires(Permissions.CredentialsRead)
            .WithSummary("List what a connector field can offer");

        // A Recraft style made from images while a step is configured: its id fills the field. Recraft charges it.
        v1.MapPost(
            "/connectors/recraft/styles",
            async (RecraftStyleRequest request, ConnectorServices connectors, CancellationToken ct) =>
            {
                try
                {
                    var service = (RecraftService)connectors.For(RecraftOperations.Definition);
                    var images = (request.Images ?? []).Select(i => new RecraftStyleImage(i.Name, i.DataUrl)).ToList();
                    var made = await service.CreateStyleAsync(request.CredentialsId, request.Model, request.Style, request.Match, images, ct);
                    return Results.Ok(new { id = made.Id, style = made.Style, model = made.Model, message = (string?)null });
                }
                catch (ConnectorException ex)
                {
                    return Results.Ok(new { id = (string?)null, style = (string?)null, model = request.Model, message = (string?)ex.Message });
                }
            }
        )
            .Requires(Permissions.CredentialsRead)
            .WithSummary("Make a Recraft style from images");

        // Checks a language-model credential without spending a token (the provider's "list the models" call), from the server:
        // the key never reaches the browser. Always 200 with a status, unless the credential does not exist.
        v1.MapPost(
            "/credentials/{id}/test",
            async (string id, HttpContext context, CredentialsService service, LlmCredentialTester tester, CancellationToken ct) =>
            {
                using var all = Managing(context);
                var credentials = await service.GetByIdAsync(id, ct);
                if (credentials is null)
                {
                    return ApiNotFound(code: "credentials_not_found", userMessage: "These credentials could not be found.", detail: $"Credentials '{id}' not found.", context: new { id });
                }

                var result = await tester.TestAsync(credentials, ct);
                // A model connection that does not answer: why, in a word of the tester (invalid_key, rate_limited…).
                if (result.Status is not ("valid" or "not_testable"))
                    Agentivity.Infrastructure.Experience.Journey.Note(Agentivity.Infrastructure.Experience.JourneyNames.ModelTestFailed, new Dictionary<string, object?> { ["provider"] = credentials.TemplateId.ToLowerInvariant(), ["status"] = result.Status });
                return Results.Ok(new { status = result.Status, message = result.Message, models = result.Models, configuredModel = result.ConfiguredModel, configuredModelAvailable = result.ConfiguredModelAvailable });
            }
        )
            .WithSummary("Test a model credential against its provider");

        v1.MapPut(
            "/credentials/{id}",
            async (string id, UpdateCredentialsRequest request, HttpContext context, CredentialsService service, CancellationToken ct) =>
            {
                using var all = Managing(context);
                var fields = request.Fields.Select(f => new CredentialsField { Key = f.Key, Value = f.Value }).ToList();
                if (await service.GetByIdAsync(id, ct) is { } stored && CredentialsService.CheckFields(stored.TemplateId, fields, stored) is { } problem)
                    return ApiValidationError(code: problem.Code, userMessage: problem.Message, detail: problem.Message, context: new { id });

                var credentials = await service.UpdateAsync(id, request.Name, request.Description, fields, ct);
                return credentials is not null ? Results.Ok(ToDto(credentials)) : ApiNotFound(code: "credentials_not_found", userMessage: "These credentials could not be found.", detail: $"Credentials '{id}' not found.", context: new { id });
            }
        )
            .WithSummary("Update a credential");

        v1.MapDelete(
            "/credentials/{id}",
            async (string id, CredentialsService service, Agentivity.Infrastructure.Workflow.Services.CredentialsManagement.OAuth.OAuthConnections oauth, CancellationToken ct) =>
            {
                // A connection made by signing in gives its access back to the provider first; deleted all the same if it cannot be told.
                if (await service.GetByIdAsync(id, ct) is { } stored && Agentivity.Infrastructure.Workflow.Services.CredentialsManagement.OAuth.OAuthConnections.ProviderOf(stored) is not null)
                    await oauth.RevokeAsync(stored, ct);

                var deleted = await service.DeleteAsync(id, ct);
                return deleted ? Results.NoContent() : ApiNotFound(code: "credentials_not_found", userMessage: "These credentials could not be found.", detail: $"Credentials '{id}' not found.", context: new { id });
            }
        )
            .WithSummary("Delete a credential");

        return routes;
    }

    // Whoever manages the credentials finds each wherever it is available (null for others: only what may be used here).
    private static IDisposable? Managing(HttpContext context) => CallerPermissions.Has(context.User, Permissions.CredentialsManage) ? SpaceAvailability.Everywhere() : null;

    // Every credentials answer goes through here, and a secret never leaves the server: it comes out as a mask (see CredentialsMasking).
    private static object ToDto(CredentialModel c)
    {
        var masked = CredentialsMasking.Mask(c);
        return new
        {
            id = masked.Id,
            name = masked.Name,
            templateId = masked.TemplateId,
            description = masked.Description,
            fields = masked.Fields.Select(f => new { key = f.Key, value = f.Value }),
            createdAt = masked.CreatedAt,
            // The spaces it may be used in; none: all of them.
            spaces = masked.Spaces ?? [],
        };
    }
}

internal sealed record CreateCredentialsRequest(string Name, string TemplateId, string? Description, List<CredentialsFieldDto> Fields);

internal sealed record UpdateCredentialsRequest(string Name, string? Description, List<CredentialsFieldDto> Fields);

internal sealed record CredentialsFieldDto(string Key, string Value);

/// <summary>A connection being typed: the stored one it changes (<see cref="Id"/>, when it is not new), its kind, and what was typed.</summary>
internal sealed record ModelsOfConnectionRequest(string? Id, string TemplateId, List<CredentialsFieldDto>? Fields);

internal sealed record ConnectorListRequest(string CredentialsId, string? DependsOn, string? Search);

/// <summary>A Recraft style to make: the connection, the model it is for, its base style and match (Recraft's defaults when empty), its images.</summary>
internal sealed record RecraftStyleRequest(string CredentialsId, string Model, string? Style, string? Match, List<RecraftStyleImageDto>? Images);

internal sealed record RecraftStyleImageDto(string Name, string DataUrl);
