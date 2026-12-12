using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Typeform's Create, Responses and Webhooks APIs (read 2026-11-12), with a personal access token: forms, their responses, and a
/// response as a trigger. Webhooks need a paid Typeform plan; the API itself works on the free one.
/// </summary>
public static class TypeformOperations
{
    public const string TemplateId = "typeform";
    internal const string Forms = "forms";

    private static readonly ConnectorPagination FormPages = new("items", string.Empty, "page", "page_size", 200) { PageNumber = true };

    // Newest first; the next page is what came before the last response read.
    private static readonly ConnectorPagination ResponsePages = new("items", string.Empty, "before", "page_size", 1000) { CursorFromLastItem = "token" };

    internal static readonly ConnectorField FormId = new("form_id", "The form: its ID, as in the form's address (form/AbC123xy)", Place: ConnectorFieldPlace.Path) { Required = true, List = Forms };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "typeform",
        DisplayName = "Typeform",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.typeform.com",
        ConnectionTest = new ConnectorSessionTest("me", answer => $"Connected to Typeform as {ConnectorJson.Text(answer?["email"]) ?? ConnectorJson.Text(answer?["alias"]) ?? "this account"}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = Forms, Path = "forms", Query = new Dictionary<string, string> { ["sort_by"] = "last_updated_at", ["order_by"] = "desc" }, Pagination = FormPages, ValuePath = "id", Label = item => ConnectorJson.Text(item["title"]) },
        ],
        Resources =
        [
            new ConnectorResource(
                "form",
                "Form",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists the forms, the last changed first: their ID, title and address.",
                        Path = "forms",
                        Fields = [new ConnectorField("search", "Only the forms whose title holds these words", Place: ConnectorFieldPlace.Query)],
                        Pagination = FormPages,
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a form: its questions (fields, with their ID and title), its hidden fields and its settings.", Path = "forms/{form_id}", Fields = [FormId] },
                ]
            ),
            new ConnectorResource(
                "response",
                "Response",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a form's responses, the newest first. Each answer names its question by field ID: read the form to have their titles. Typeform can take up to 30 minutes to list a new response.",
                        Path = "forms/{form_id}/responses",
                        Fields =
                        [
                            FormId,
                            new ConnectorField("since", "Only those sent from this moment: ISO 8601, 2026-11-01T00:00:00Z", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("until", "Only those sent until this moment: ISO 8601", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("query", "Only those whose answers hold this text", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("response_type", "Which ones", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Choices = [("completed", "Sent"), ("partial", "Started, not sent"), ("started", "Opened only")] },
                        ],
                        Pagination = ResponsePages,
                    },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete",
                        Description = "Deletes responses of a form, for good: up to 1,000 at a time, by their response IDs.",
                        Method = HttpMethod.Delete,
                        Path = "forms/{form_id}/responses",
                        Fields = [FormId, new ConnectorField("included_response_ids", "The responses' IDs, separated by commas", Place: ConnectorFieldPlace.Query) { Required = true }],
                    },
                ]
            ),
        ],
    };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["description"]) ?? ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "Typeform refused the token. Make a new one in Typeform: your account, Personal tokens.",
            403 => $"Typeform does not allow this with this token or this plan{(said is null ? "" : $": {said}")}. Webhooks, and so this trigger, need a paid Typeform plan; a token needs the scope of what it does.",
            404 => "Typeform cannot find this form or response. Check its ID, and that the token's account owns it.",
            _ => said is null ? ConnectorJson.StatusMessage("Typeform", reply) : $"Typeform: {said}",
        };
    }
}

/// <summary>Tally's API (read 2026-11-12), with an API key: forms, their questions and submissions, and a submission as a trigger.</summary>
public static class TallyOperations
{
    public const string TemplateId = "tally";
    internal const string Forms = "forms";

    private static readonly ConnectorPagination FormPages = new("items", string.Empty, "page", "limit", 500) { PageNumber = true };
    private static readonly ConnectorPagination SubmissionPages = new("submissions", string.Empty, "page", "limit", 500) { PageNumber = true };

    internal static readonly ConnectorField FormId = new("form_id", "The form: its ID, as in its address (tally.so/r/wA1bCd)", Place: ConnectorFieldPlace.Path) { Required = true, List = Forms };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "tally",
        DisplayName = "Tally",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.tally.so",
        ConnectionTest = new ConnectorSessionTest("forms?limit=1", answer => answer?["total"] is JsonValue total ? $"Connected to Tally: {total.ToJsonString()} form(s)." : "Connected to Tally."),
        Failure = Failure,
        Lists = [new ConnectorList { Id = Forms, Path = "forms", Pagination = FormPages, ValuePath = "id", Label = item => ConnectorJson.Text(item["name"]) }],
        Resources =
        [
            new ConnectorResource(
                "form",
                "Form",
                [
                    new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the forms: their ID, name, status and how many submissions each has.", Path = "forms", Pagination = FormPages },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads a form: its blocks and settings.", Path = "forms/{form_id}", Fields = [FormId] },
                    new ConnectorOperation { Id = "questions", Label = "Read its questions", Description = "Reads a form's questions: their ID, type and title.", Path = "forms/{form_id}/questions", Fields = [FormId], ResultPath = "questions" },
                ]
            ),
            new ConnectorResource(
                "submission",
                "Submission",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists a form's submissions. Each answer names its question by ID: the answer's questionId is a question of Read its questions.",
                        Path = "forms/{form_id}/submissions",
                        Fields =
                        [
                            FormId,
                            new ConnectorField("filter", "Which ones", ConnectorFieldKind.Choice, ConnectorFieldPlace.Query) { Choices = [("all", "All"), ("completed", "Completed"), ("partial", "Partial")] },
                            new ConnectorField("startDate", "Only those from this moment: ISO 8601", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("endDate", "Only those until this moment: ISO 8601", Place: ConnectorFieldPlace.Query),
                            new ConnectorField("afterId", "Only those after this submission: its ID", Place: ConnectorFieldPlace.Query),
                        ],
                        Pagination = SubmissionPages,
                    },
                    new ConnectorOperation
                    {
                        Id = "delete",
                        Label = "Delete",
                        Description = "Deletes a submission, for good.",
                        Method = HttpMethod.Delete,
                        Path = "forms/{form_id}/submissions/{submission_id}",
                        Fields = [FormId, new ConnectorField("submission_id", "The submission's ID", Place: ConnectorFieldPlace.Path) { Required = true }],
                    },
                ]
            ),
        ],
    };

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        return reply.Status switch
        {
            401 => "Tally refused the API key. Make a new one in Tally: Settings, API keys.",
            404 => "Tally cannot find this form or submission. Check its ID, and that the key's account can open it.",
            _ => said is null ? ConnectorJson.StatusMessage("Tally", reply) : $"Tally: {said}",
        };
    }
}

/// <summary>Typeform's API, shared by its step and its agent tool.</summary>
public sealed class TypeformService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(TypeformOperations.Definition, credentialsService, httpClientFactory, logger, configuration);

/// <summary>Tally's API, shared by its step and its agent tool.</summary>
public sealed class TallyService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(TallyOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
