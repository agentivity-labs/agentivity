using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>Airtable's Web API with a personal access token (read 2026-11-10): records by base and table, five calls a second per base.</summary>
public static class AirtableOperations
{
    public const string TemplateId = "airtable";

    internal const string BaseList = "bases";
    internal const string TableList = "tables";

    // Airtable writes at most ten records in one call.
    private const int RecordsPerCall = 10;

    private static readonly ConnectorField Base = new("base", "The base's ID, app…", Place: ConnectorFieldPlace.Path) { Required = true, List = BaseList };
    private static readonly ConnectorField Table = new("table", "The table: its name or its ID, tbl…", Place: ConnectorFieldPlace.Path) { Required = true, List = TableList };
    private static readonly ConnectorField RecordId = new("record_id", "The record's ID, rec…", Place: ConnectorFieldPlace.Path) { Required = true };
    private static readonly ConnectorField Fields = new("fields", "The record's fields, by name: {\"Name\": \"Anna\", \"Status\": \"Lead\"}", ConnectorFieldKind.Json) { Required = true };
    private static readonly ConnectorField Typecast = new("typecast", "Let Airtable convert text to the field's type: a date, a choice, a link to another record", ConnectorFieldKind.Boolean);

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "airtable",
        DisplayName = "Airtable",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.airtable.com/v0",
        ConnectionTest = new ConnectorSessionTest("meta/whoami", answer => ConnectorJson.Text(answer?["email"]) is { } email ? $"Connected to Airtable as {email}." : "Connected to Airtable."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList
            {
                Id = BaseList,
                Path = "meta/bases",
                Pagination = new ConnectorPagination("bases", "offset", "offset", string.Empty, ConnectorListResult.MaxItems),
                ValuePath = "id",
                Label = item => ConnectorJson.Text(item["name"]),
            },
            new ConnectorList
            {
                Id = TableList,
                Path = "meta/bases/{base}/tables",
                DependsOn = "base",
                Pagination = new ConnectorPagination("tables", string.Empty, string.Empty, string.Empty, ConnectorListResult.MaxItems),
                ValuePath = "id",
                Label = item => ConnectorJson.Text(item["name"]),
            },
        ],
        Resources =
        [
            new ConnectorResource(
                "record",
                "Record",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a table's records: all of them, or only those that match a formula or a view.",
                        Path = "{base}/{table}",
                        Fields =
                        [
                            Base,
                            Table,
                            new ConnectorField("formula", "An Airtable formula; a record is kept when it is true: {Status} = 'Lead'", Place: ConnectorFieldPlace.Query) { Target = "filterByFormula" },
                            new ConnectorField("view", "A view of the table, by name or ID: its filters and its sort order apply", Place: ConnectorFieldPlace.Query),
                        ],
                        Pagination = new ConnectorPagination("records", "offset", "offset", "pageSize", 100),
                    },
                    new ConnectorOperation
                    {
                        Id = "get",
                        Label = "Read",
                        Description = "Reads a record by ID.",
                        Path = "{base}/{table}/{record_id}",
                        Fields = [Base, Table, RecordId],
                    },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds a record to a table.",
                        Method = HttpMethod.Post,
                        Path = "{base}/{table}",
                        Fields = [Base, Table, Fields, Typecast],
                    },
                    new ConnectorOperation
                    {
                        Id = "create_many",
                        Label = "Create many",
                        Description = "Adds several records to a table, sent to Airtable ten at a time.",
                        Fields =
                        [
                            Base,
                            Table,
                            new ConnectorField("records", "The records, each one as its fields by name: [{\"Name\": \"Anna\"}, {\"Name\": \"Ben\"}]", ConnectorFieldKind.Json) { Required = true },
                            Typecast,
                        ],
                        Run = CreateManyAsync,
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes the fields given; the other fields keep their value.",
                        Method = HttpMethod.Patch,
                        Path = "{base}/{table}/{record_id}",
                        Fields = [Base, Table, RecordId, Fields, Typecast],
                    },
                    new ConnectorOperation
                    {
                        Id = "upsert",
                        Label = "Create or update",
                        Description = "Updates the record that matches on the fields in merge_on, or adds a new one if none does. Fails when several records match.",
                        Method = HttpMethod.Patch,
                        Path = "{base}/{table}",
                        Fields =
                        [
                            Base,
                            Table,
                            new ConnectorField("merge_on", "The fields used to find the record, by name, one to three, separated by commas", Place: ConnectorFieldPlace.None) { Required = true, Placeholder = "Email" },
                            Fields with { Place = ConnectorFieldPlace.None },
                            Typecast,
                        ],
                        ShapeBody = (call, body) =>
                        {
                            body["performUpsert"] = new JsonObject { ["fieldsToMergeOn"] = new JsonArray(call.Inputs.Require("merge_on").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(n => (JsonNode)n).ToArray()) };
                            body["records"] = new JsonArray(new JsonObject { ["fields"] = call.Inputs.Json("fields")?.DeepClone() });
                            return body;
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete",
                        Description = "Deletes a record.",
                        Method = HttpMethod.Delete,
                        Path = "{base}/{table}/{record_id}",
                        Fields = [Base, Table, RecordId],
                    },
                ]
            ),
        ],
    };

    private static async Task<ConnectorOutcome> CreateManyAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        string path = $"{Uri.EscapeDataString(call.Inputs.Require("base"))}/{Uri.EscapeDataString(call.Inputs.Require("table"))}";
        if (call.Inputs.Json("records") is not JsonArray records || records.Count == 0)
        {
            throw new ConnectorException("'records' must be a JSON list of records, each one its fields by name.");
        }

        if (records.FirstOrDefault(r => r is not JsonObject) is { } wrong)
        {
            throw new ConnectorException($"Each record must be its fields by name, as an object: {wrong?.ToJsonString() ?? "null"} is not.");
        }

        JsonArray created = [];
        foreach (JsonNode?[] chunk in records.Chunk(RecordsPerCall))
        {
            JsonObject body = new() { ["records"] = new JsonArray(chunk.Select(r => (JsonNode)new JsonObject { ["fields"] = r!.DeepClone() }).ToArray()) };
            if (call.Inputs.Flag("typecast") == true)
            {
                body["typecast"] = true;
            }

            // A failure halfway says how many were added: those are in Airtable, the rest are not.
            JsonNode? answer;
            try
            {
                answer = await call.Session.SendAsync(HttpMethod.Post, path, null, body, retryAll: false, cancellationToken).ConfigureAwait(false);
            }
            catch (ConnectorException failure) when (created.Count > 0)
            {
                throw new ConnectorException($"{created.Count} of {records.Count} records were added, then: {failure.Message}", failure.Status);
            }

            foreach (JsonNode? record in answer?["records"] as JsonArray ?? [])
            {
                created.Add(record?.DeepClone());
            }
        }

        return new ConnectorOutcome(created, created.Count);
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300 || reply.Status == 401 || reply.Json is not JsonObject answer)
        {
            return null;
        }

        // Airtable says an error as {"error": {"type", "message"}}, or as {"error": "NOT_FOUND"}.
        JsonObject? error = answer["error"] as JsonObject;
        string? type = ConnectorJson.Text(answer["error"]) ?? ConnectorJson.Text(error?["type"]);
        string? said = ConnectorJson.Text(error?["message"]);
        return type switch
        {
            "NOT_FOUND" or "INVALID_PERMISSIONS_OR_MODEL_NOT_FOUND" or "MODEL_ID_NOT_FOUND" => "Airtable cannot find this base, table or record, or the token cannot reach it. Check the IDs, and that the base is added to the token's access.",
            "INVALID_PERMISSIONS" => "This token is not allowed to do this. Give it the scope it lacks (data.records:write to change records).",
            "UNKNOWN_FIELD_NAME" => $"This table has no such field. {said}",
            _ => said ?? (type is null ? null : $"Airtable: {type}"),
        };
    }
}

/// <summary>Airtable's API, shared by its step and its agent tool.</summary>
public sealed class AirtableService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(AirtableOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
