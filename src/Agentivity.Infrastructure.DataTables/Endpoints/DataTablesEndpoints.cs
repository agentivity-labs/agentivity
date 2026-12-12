using Agentivity.Domain.DataTables;
using Agentivity.Infrastructure.DataTables.Domain;
using Agentivity.Infrastructure.DataTables.Runtime;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Repository.Entities;
using Agentivity.Infrastructure.Storage.Workspace;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace Agentivity.Infrastructure.DataTables.Endpoints;

/// <summary>
/// CRUD, browse/folders, versions and row endpoints for shared Data Table assets.
/// Routes: /api/v1/datatables, /api/v1/datatables/{id}/rows. Owned by this project
/// (not Agentivity.Host) so the DataTables vertical stays self-contained — Host only
/// calls <see cref="MapDataTablesApi"/>, it never references <see cref="DataTableEntity"/>
/// or <see cref="DataTableRowStore"/> directly.
/// </summary>
public static class DataTablesEndpoints
{
    public static IEndpointRouteBuilder MapDataTablesApi(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        MapCrud(endpoints);
        MapBrowseAndFolders(endpoints);
        MapVersions(endpoints);
        MapRows(endpoints);

        return endpoints;
    }

    // ── CRUD (schema) ─────────────────────────────────────────────────────────

    private static void MapCrud(IEndpointRouteBuilder endpoints)
    {
        var v1 = endpoints.MapV1();

        v1.MapGet(
            "/datatables",
            async ([FromQuery] string? folderId, [FromServices] IEntityRepository<DataTableEntity> repo, CancellationToken ct) =>
            {
                var items = await repo.ListAsync(folderId, ct).ConfigureAwait(false);
                return Results.Ok(items);
            }
        )
            .WithSummary("List the Data Tables of a folder")
            .WithName("ListDataTables")
            .WithTags("Data Tables")
            .WithExamples(response: """[{"id":"5b3c1f0e-8a2d-4c6e-9f10-2a7d4e8b9c01","name":"Orders","role":null,"tags":[],"columns":[{"name":"customer","type":"text","required":true,"default":null},{"name":"amount","type":"number","required":false,"default":null},{"name":"paid","type":"boolean","required":false,"default":false}],"createdAt":"2026-11-23T10:45:58.08+00:00","updatedAt":"2026-11-23T10:45:58.08+00:00"}]""")
            .ForApps(AppAccess.Assets);

        v1.MapGet(
            "/datatables/{id}",
            async (string id, [FromServices] IEntityRepository<DataTableEntity> repo, CancellationToken ct) =>
            {
                var result = await repo.GetAsync(id, ct).ConfigureAwait(false);
                return result.IsSuccess && result.Value is not null ? Results.Ok(result.Value) : ApiEndpointHelpers.ApiNotFound(code: "datatable_not_found", userMessage: "This Data Table could not be found.", detail: result.Error ?? $"Data Table '{id}' not found.", context: new { id });
            }
        )
            .WithSummary("Get the definition of a Data Table")
            .WithName("GetDataTable")
            .WithTags("Data Tables")
            .WithExamples(response: """{"id":"5b3c1f0e-8a2d-4c6e-9f10-2a7d4e8b9c01","name":"Orders","role":null,"tags":[],"columns":[{"name":"customer","type":"text","required":true,"default":null},{"name":"amount","type":"number","required":false,"default":null},{"name":"paid","type":"boolean","required":false,"default":false}],"createdAt":"2026-11-23T10:45:58.08+00:00","updatedAt":"2026-11-23T10:45:58.08+00:00"}""")
            .Fails(404, "datatable_not_found", "There is no Data Table with this id in the space.")
            .ForApps(AppAccess.Assets);

        // Create or update a Data Table's schema (columns). Row data is managed separately below.
        v1.MapPut(
            "/datatables/{id}",
            async (string id, DataTableEntity entity, [FromQuery] string? folderId, [FromServices] IEntityRepository<DataTableEntity> repo, [FromServices] DataTableRowStore rowStore, CancellationToken ct) =>
            {
                if (string.IsNullOrWhiteSpace(id))
                {
                    return ApiEndpointHelpers.ApiValidationError(code: "datatable_id_required", userMessage: "A Data Table identifier is required.", detail: "Data Table id is required.");
                }

                var effective = string.Equals(entity.Id, id, StringComparison.Ordinal)
                    ? entity
                    : new DataTableEntity(id, entity.Name) { Columns = entity.Columns, Role = entity.Role, Tags = entity.Tags };

                // A column whose default is not of its type is said at once, naming it.
                if (WhyColumnsAreWrong(effective.Columns) is { } wrong)
                {
                    return ApiEndpointHelpers.ApiValidationError(code: "datatable_column_invalid", userMessage: wrong, detail: wrong, context: new { id });
                }

                // The rows of a table already there must fit the new schema, or they would no longer be readable: such a schema is refused.
                if ((await repo.GetAsync(id, ct).ConfigureAwait(false)).IsSuccess && await rowStore.WhyRowsDoNotFitAsync(id, effective.Columns, ct).ConfigureAwait(false) is { } misfit)
                {
                    return ApiEndpointHelpers.ApiConflictError(code: "datatable_rows_do_not_fit", userMessage: $"These columns do not fit the rows already in the table: {misfit}", detail: misfit, context: new { id });
                }

                var result = await repo.SaveAsync(effective, folderId, ct).ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    // The table takes the new schema now, with its rows.
                    await rowStore.RefreshSchemaAsync(id, ct).ConfigureAwait(false);
                }

                return result.IsSuccess && result.Value is not null ? Results.Ok(result.Value) : ApiEndpointHelpers.ApiValidationError(code: "datatable_save_failed", userMessage: "The Data Table could not be saved.", detail: result.Error ?? "The Data Table could not be saved.", context: new { id });
            }
        )
            .WithSummary("Create or update the columns of a Data Table");

        v1.MapDelete(
            "/datatables/{id}",
            async (string id, [FromServices] IEntityRepository<DataTableEntity> repo, [FromServices] DataTableRowStore rowStore, CancellationToken ct) =>
            {
                var result = await repo.DeleteAsync(id, ct).ConfigureAwait(false);
                if (result.IsSuccess)
                {
                    // The rows go with the table.
                    await rowStore.DeleteAsync(id, ct).ConfigureAwait(false);
                }

                return result.IsSuccess ? Results.Ok(new { status = "deleted" }) : ApiEndpointHelpers.ApiValidationError(code: "datatable_delete_failed", userMessage: "The Data Table could not be deleted.", detail: result.Error ?? "The Data Table could not be deleted.", context: new { id });
            }
        )
            .WithSummary("Delete a Data Table and its rows");
    }

    // ── Browse / folders ──────────────────────────────────────────────────────

    private static void MapBrowseAndFolders(IEndpointRouteBuilder endpoints)
    {
        var v1 = endpoints.MapV1();

        v1.MapGet(
            "/datatables/browse",
            async ([FromQuery] string? folderId, [FromServices] IEntityRepository<DataTableEntity> repo, CancellationToken ct) =>
            {
                var result = await repo.BrowseAsync(folderId, ct).ConfigureAwait(false);
                return Results.Ok(result);
            }
        )
            .WithSummary("Browse the Data Table folders and tables");

        v1.MapGet(
            "/datatables/folders",
            async ([FromQuery] string? parentFolderId, [FromServices] IEntityRepository<DataTableEntity> repo, CancellationToken ct) =>
            {
                var folders = await repo.ListFoldersAsync(parentFolderId, ct).ConfigureAwait(false);
                return Results.Ok(folders);
            }
        )
            .WithSummary("List the Data Table folders");

        v1.MapPost(
            "/datatables/folders",
            async (CreateFolderRequest body, [FromServices] IEntityRepository<DataTableEntity> repo, CancellationToken ct) =>
            {
                var result = await repo.CreateFolderAsync(body.Name, body.ParentFolderId, ct).ConfigureAwait(false);
                return result.Success && result.Value is not null ? Results.Ok(result.Value) : Results.BadRequest(new { error = result.Error });
            }
        )
            .WithSummary("Create a Data Table folder");

        v1.MapPut(
            "/datatables/folders/{folderId}",
            async (string folderId, RenameFolderRequest body, [FromServices] IEntityRepository<DataTableEntity> repo, CancellationToken ct) =>
            {
                var result = await repo.RenameFolderAsync(folderId, body.Name, ct).ConfigureAwait(false);
                return result.Success ? Results.Ok() : Results.BadRequest(new { error = result.Error });
            }
        )
            .WithSummary("Rename a Data Table folder");

        v1.MapDelete(
            "/datatables/folders/{folderId}",
            async (string folderId, [FromServices] IEntityRepository<DataTableEntity> repo, CancellationToken ct) =>
            {
                var result = await repo.DeleteFolderAsync(folderId, ct).ConfigureAwait(false);
                return result.Success ? Results.Ok() : Results.BadRequest(new { error = result.Error });
            }
        )
            .WithSummary("Delete a Data Table folder");

        v1.MapPost(
            "/datatables/folders/{folderId}/move",
            async (string folderId, MoveFolderRequest body, [FromServices] IEntityRepository<DataTableEntity> repo, CancellationToken ct) =>
            {
                var result = await repo.MoveFolderAsync(folderId, body.TargetParentFolderId, ct).ConfigureAwait(false);
                return result.Success ? Results.Ok() : Results.BadRequest(new { error = result.Error });
            }
        )
            .WithSummary("Move a Data Table folder");

        v1.MapPost(
            "/datatables/{id}/move",
            async (string id, MoveItemRequest body, [FromServices] IEntityRepository<DataTableEntity> repo, CancellationToken ct) =>
            {
                var result = await repo.MoveAsync(id, body.TargetFolderId, ct).ConfigureAwait(false);
                return result.Success ? Results.Ok() : Results.BadRequest(new { error = result.Error });
            }
        )
            .WithSummary("Move a Data Table to another folder");
    }

    // ── Versioning ────────────────────────────────────────────────────────────

    private static void MapVersions(IEndpointRouteBuilder endpoints)
    {
        var v1 = endpoints.MapV1();

        v1.MapGet(
            "/datatables/{id}/versions",
            async (string id, [FromServices] IWorkspaceObjectVersionStore? versionStore, CancellationToken ct) =>
            {
                if (versionStore is null || !versionStore.VersioningCapabilities.Enabled)
                    return Results.NotFound();

                var versions = await versionStore.ListVersionsAsync(DataTableEntity.ObjectType, id, ct).ConfigureAwait(false);
                return Results.Ok(versions);
            }
        )
            .WithSummary("List the saved versions of a Data Table");

        v1.MapPost(
            "/datatables/{id}/versions",
            async (string id, CreateVersionRequest body, [FromServices] IWorkspaceObjectVersionStore? versionStore, CancellationToken ct) =>
            {
                if (versionStore is null || !versionStore.VersioningCapabilities.Enabled)
                    return Results.NotFound();

                var result = await versionStore.CreateVersionAsync(DataTableEntity.ObjectType, id, new WorkspaceObjectVersionCreateRequest(body.Label, body.CreatedBy), ct).ConfigureAwait(false);
                return result.Success && result.Value is not null ? Results.Ok(result.Value) : Results.BadRequest(new { error = result.Error });
            }
        )
            .WithSummary("Save a new version of a Data Table");

        v1.MapGet(
            "/datatables/{id}/versions/{versionId}",
            async (string id, string versionId, [FromServices] IWorkspaceObjectVersionStore? versionStore, CancellationToken ct) =>
            {
                if (versionStore is null || !versionStore.VersioningCapabilities.Enabled)
                    return Results.NotFound();

                var result = await versionStore.GetVersionAsync(DataTableEntity.ObjectType, id, versionId, ct).ConfigureAwait(false);
                return result.Success && result.Value is not null ? Results.Ok(result.Value) : Results.NotFound(new { error = result.Error });
            }
        )
            .WithSummary("Get one saved version of a Data Table");

        v1.MapPost(
            "/datatables/{id}/versions/{versionId}/restore",
            async (string id, string versionId, RestoreVersionRequest body, [FromServices] IWorkspaceObjectVersionStore? versionStore, [FromServices] DataTableRowStore rowStore, CancellationToken ct) =>
            {
                if (versionStore is null || !versionStore.VersioningCapabilities.Enabled)
                    return Results.NotFound();

                // What the table holds is never lost by going back to an earlier definition: such a version is not restored.
                var version = await versionStore.GetVersionAsync(DataTableEntity.ObjectType, id, versionId, ct).ConfigureAwait(false);
                if (!version.Success || version.Value is null)
                    return Results.NotFound(new { error = version.Error });

                DataTableEntity? restored;
                try
                {
                    restored = EntityPayload.Read<DataTableEntity>(version.Value.Payload, DataTableEntity.ObjectType);
                }
                catch (System.Text.Json.JsonException ex)
                {
                    return ApiEndpointHelpers.ApiValidationError(code: "datatable_version_unreadable", userMessage: "This version of the Data Table cannot be read, so it was not restored.", detail: ex.Message, context: new { id, versionId });
                }

                if (restored is not null && await rowStore.WhyRestoreLosesValuesAsync(id, restored.Columns, ct).ConfigureAwait(false) is { } loss)
                {
                    return ApiEndpointHelpers.ApiConflictError(code: "datatable_restore_loses_values", userMessage: loss, detail: loss, context: new { id, versionId });
                }

                var result = await versionStore.RestoreVersionAsync(DataTableEntity.ObjectType, id, versionId, new WorkspaceObjectVersionRestoreRequest(body.Label, body.RestoredBy), ct).ConfigureAwait(false);
                if (!result.Success || result.Value is null)
                    return Results.BadRequest(new { error = result.Error });

                // The table takes the restored definition now, with its rows.
                await rowStore.RefreshSchemaAsync(id, ct).ConfigureAwait(false);
                return Results.Ok(result.Value);
            }
        )
            .WithSummary("Restore an earlier version of a Data Table");
    }

    // ── Rows (runtime data, separate from the versioned schema entity) ───────

    private static string? WhyColumnsAreWrong(IReadOnlyList<DataTableColumn>? columns)
    {
        var reasons = new List<string>();
        foreach (var column in columns ?? [])
        {
            if (string.IsNullOrWhiteSpace(column.Name))
            {
                reasons.Add("A column has no name.");
            }
            else if (column.Default is not null && column.WhyNotValid(column.Default) is { } why)
            {
                reasons.Add($"Its default does not fit: {why}");
            }
        }

        return reasons.Count == 0 ? null : string.Join(" ", reasons);
    }

    // The fields every row has, whatever its table: its other fields are its columns.
    private static readonly string[] RowFields = ["id", "createdAt", "updatedAt"];

    private const string RowBody =
        "The body is a JSON object with one value per column, named as the column is: {\"customer\": \"Acme\", \"amount\": 120.5, \"paid\": true, \"tags\": [\"urgent\", \"b2b\"]}. " +
        "Send it with Content-Type: application/json. A Text column takes text, a Number column a number, a Boolean column true or false, a TextList column a list of texts. " +
        "A column the table does not have is refused (400 datatable_row_invalid), as is a value that is not of its column's type; id, createdAt and updatedAt are set by the table.";

    // The row a request sends, or why it cannot be read: told in words, never a bare 400 or 415.
    private static async Task<(Dictionary<string, object?>? Row, IResult? Refused)> ReadRowAsync(HttpRequest request, CancellationToken ct)
    {
        if (!request.HasJsonContentType())
        {
            var given = string.IsNullOrWhiteSpace(request.ContentType) ? "no Content-Type" : $"Content-Type '{request.ContentType}'";
            return (null, ApiEndpointHelpers.ApiError(StatusCodes.Status415UnsupportedMediaType, "datatable_row_not_json", $"A row is sent as JSON, with Content-Type: application/json (this request has {given}).", $"Expected application/json, got {given}."));
        }

        System.Text.Json.JsonDocument document;
        try
        {
            document = await System.Text.Json.JsonDocument.ParseAsync(request.Body, cancellationToken: ct).ConfigureAwait(false);
        }
        catch (System.Text.Json.JsonException ex)
        {
            var where = ex.LineNumber is { } line ? $" (line {line + 1}, position {(ex.BytePositionInLine ?? 0) + 1})" : string.Empty;
            return (null, ApiEndpointHelpers.ApiValidationError("datatable_row_bad_json", $"The body is not valid JSON{where}. A row is a JSON object, such as {{\"customer\": \"Acme\", \"amount\": 120}}.", ex.Message));
        }

        using (document)
        {
            if (document.RootElement.ValueKind != System.Text.Json.JsonValueKind.Object)
            {
                return (null, ApiEndpointHelpers.ApiValidationError("datatable_row_bad_json", $"A row is a JSON object, one value per column, such as {{\"customer\": \"Acme\", \"amount\": 120}}; this body is {Describe(document.RootElement.ValueKind)}.", $"Expected a JSON object, got {document.RootElement.ValueKind}."));
            }

            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in document.RootElement.EnumerateObject())
            {
                row[property.Name] = DataTableColumn.Plain(property.Value.Clone());
            }

            return (row, null);
        }
    }

    private static string Describe(System.Text.Json.JsonValueKind kind) => kind switch
    {
        System.Text.Json.JsonValueKind.Array => "a list",
        System.Text.Json.JsonValueKind.String => "a text",
        System.Text.Json.JsonValueKind.Number => "a number",
        System.Text.Json.JsonValueKind.Null => "null",
        _ => "true or false",
    };

    private static void MapRows(IEndpointRouteBuilder endpoints)
    {
        var v1 = endpoints.MapV1();

        // A search, as the agent's tool and the workflow node do it: where (JSON conditions), orderBy ("amount desc, customer"),
        // limit and offset — every row when none is given. The body is the list of rows, as always; the total found is in X-Total-Count.
        v1.MapGet(
            "/datatables/{id}/rows",
            async (
                string id,
                [FromQuery] string? where,
                [FromQuery] string? whereColumn,
                [FromQuery] string? whereValue,
                [FromQuery] string? orderBy,
                [FromQuery] int? limit,
                [FromQuery] int? offset,
                HttpResponse response,
                [FromServices] DataTableRowStore rowStore,
                CancellationToken ct
            ) =>
            {
                var table = await rowStore.OpenAsync(id, ct).ConfigureAwait(false);
                DataTableSearchResult found;
                try
                {
                    var conditions = new List<DataTableFilter>(DataTableQueryJson.ParseWhere(where));
                    if (!string.IsNullOrWhiteSpace(whereColumn))
                    {
                        conditions.Add(new DataTableCondition(whereColumn, DataTableOperator.Equals, whereValue));
                    }

                    // Done by the database: one page at most, and the total in X-Total-Count.
                    found = await table.SearchAsync(new DataTableQuery(conditions, DataTableQueryJson.ParseOrderBy(orderBy), limit, offset ?? 0), ct).ConfigureAwait(false);
                }
                catch (DataTableQueryException ex)
                {
                    return ApiEndpointHelpers.ApiValidationError(code: "datatable_query_invalid", userMessage: ex.Message, detail: ex.Message, context: new { id });
                }

                response.Headers["X-Total-Count"] = found.Total.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return Results.Ok(found.Rows.Select(r => r.ToDictionary()));
            }
        )
            .WithSummary("Search the rows of a Data Table")
            .WithName("SearchDataTableRows")
            .WithTags("Data Tables")
            .WithExamples(response: """[{"id":1,"createdAt":"2026-11-23T10:45:58.16Z","updatedAt":"2026-11-23T10:45:58.16Z","customer":"Acme","amount":120,"paid":false}]""", open: RowFields)
            .Fails(400, "datatable_query_invalid", "The filter or the order cannot be read.")
            .Fails(404, "datatable_not_found", "There is no Data Table with this id in the space.")
            .ForApps(AppAccess.Assets);

        v1.MapPost(
            "/datatables/{id}/rows",
            async (string id, HttpRequest request, [FromServices] DataTableRowStore rowStore, CancellationToken ct) =>
            {
                var (data, refused) = await ReadRowAsync(request, ct).ConfigureAwait(false);
                if (refused is not null)
                {
                    return refused;
                }

                var table = await rowStore.OpenAsync(id, ct).ConfigureAwait(false);
                var row = await table.InsertAsync(data!, ct).ConfigureAwait(false);
                return Results.Ok(row.ToDictionary());
            }
        )
            .WithSummary("Add a row to a Data Table")
            .WithName("AddDataTableRow")
            .WithTags("Data Tables")
            .WithExamples(request: """{"customer":"Acme","amount":120}""", response: """{"id":1,"createdAt":"2026-11-23T10:45:58.16Z","updatedAt":"2026-11-23T10:45:58.16Z","customer":"Acme","amount":120,"paid":false}""", open: RowFields)
            .Fails(400, "datatable_row_invalid", "A column the table does not have, a required column without a value, or a value not of its column's type.")
            .Fails(400, "datatable_row_bad_json", "The body is not a JSON object.")
            .Fails(404, "datatable_not_found", "There is no Data Table with this id in the space.")
            .Fails(415, "datatable_row_not_json", "The body is not sent as application/json.")
            .WithDescription(RowBody)
            .ForApps(AppAccess.Assets);

        v1.MapPut(
            "/datatables/{id}/rows/{rowId:long}",
            async (string id, long rowId, HttpRequest request, [FromServices] DataTableRowStore rowStore, CancellationToken ct) =>
            {
                var (data, refused) = await ReadRowAsync(request, ct).ConfigureAwait(false);
                if (refused is not null)
                {
                    return refused;
                }

                var table = await rowStore.OpenAsync(id, ct).ConfigureAwait(false);
                var row = await table.UpdateAsync(rowId, data!, ct).ConfigureAwait(false);
                if (row is null)
                {
                    return ApiEndpointHelpers.ApiNotFound(code: "datatable_row_not_found", userMessage: "This row could not be found.", detail: $"Row '{rowId}' not found in Data Table '{id}'.", context: new { id, rowId });
                }

                return Results.Ok(row.ToDictionary());
            }
        )
            .WithSummary("Update a row of a Data Table")
            .WithName("UpdateDataTableRow")
            .WithTags("Data Tables")
            .WithExamples(request: """{"paid":true}""", response: """{"id":1,"createdAt":"2026-11-23T10:45:58.16Z","updatedAt":"2026-11-23T10:45:58.16Z","customer":"Acme","amount":120,"paid":true}""", open: RowFields)
            .Fails(400, "datatable_row_invalid", "A column the table does not have, or a value not of its column's type.")
            .Fails(400, "datatable_row_bad_json", "The body is not a JSON object.")
            .Fails(404, "datatable_row_not_found", "There is no row with this id in the table.")
            .Fails(415, "datatable_row_not_json", "The body is not sent as application/json.")
            .WithDescription(RowBody + " Only the columns named are changed; the others keep their values.")
            .ForApps(AppAccess.Assets);

        v1.MapDelete(
            "/datatables/{id}/rows/{rowId:long}",
            async (string id, long rowId, [FromServices] DataTableRowStore rowStore, CancellationToken ct) =>
            {
                var table = await rowStore.OpenAsync(id, ct).ConfigureAwait(false);
                var deleted = await table.DeleteAsync(rowId, ct).ConfigureAwait(false);
                if (!deleted)
                {
                    return ApiEndpointHelpers.ApiNotFound(code: "datatable_row_not_found", userMessage: "This row could not be found.", detail: $"Row '{rowId}' not found in Data Table '{id}'.", context: new { id, rowId });
                }

                return Results.Ok(new { status = "deleted" });
            }
        )
            .WithSummary("Delete a row of a Data Table")
            .WithName("DeleteDataTableRow")
            .WithTags("Data Tables")
            .WithExamples(response: """{"status":"deleted"}""")
            .Fails(404, "datatable_row_not_found", "There is no row with this id in the table.")
            .ForApps(AppAccess.Assets);
    }
}

// ── Request DTOs ──────────────────────────────────────────────────────────────
// Small, self-contained copies of the generic workspace-object request shapes
// (identical in spirit to Agentivity.Host.Agentic's AgenticDtos.cs) — kept local
// so this project never needs to reference Agentivity.Host.

/// <summary>Body for POST /api/v1/datatables/{id}/versions.</summary>
public sealed record CreateVersionRequest(string Label, string? CreatedBy = null);

/// <summary>Body for POST /api/v1/datatables/{id}/versions/{versionId}/restore.</summary>
public sealed record RestoreVersionRequest(string Label, string? RestoredBy = null);

public sealed record CreateFolderRequest(string Name, string? ParentFolderId = null);

public sealed record RenameFolderRequest(string Name);

public sealed record MoveFolderRequest(string? TargetParentFolderId);

public sealed record MoveItemRequest(string? TargetFolderId);
