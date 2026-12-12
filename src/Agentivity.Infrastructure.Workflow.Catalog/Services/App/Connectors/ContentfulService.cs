using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// Contentful's Content Management API (read 2026-11-19), with a personal access token (CFPAT-…): spaces, their content types, entries
/// and assets. An entry's fields are kept per locale ({"title": {"en-US": "Hello"}}); given plainly with a locale, they are written so.
/// A change asks the entry's version, read first; an entry is made a draft, and is live once published. A space is hosted in the US or Europe.
/// </summary>
public static partial class ContentfulOperations
{
    public const string TemplateId = "contentful";
    internal const string Spaces = "spaces";
    internal const string ContentTypes = "content_types";
    internal const string DefaultEnvironment = "master";

    private static readonly ConnectorPagination Pages = new("items", string.Empty, "skip", "limit", 1000) { Offset = true };

    private static readonly ConnectorField Space = new("space", "The space", Place: ConnectorFieldPlace.None) { Required = true, List = Spaces };
    private static readonly ConnectorField Environment = new("environment", "The environment", Place: ConnectorFieldPlace.None) { DefaultValue = DefaultEnvironment, Placeholder = DefaultEnvironment };
    private static readonly ConnectorField ContentType = new("content_type", "The content type: its ID", Place: ConnectorFieldPlace.None) { List = ContentTypes };
    private static readonly ConnectorField EntryId = new("entry_id", "The entry: its ID", Place: ConnectorFieldPlace.None) { Required = true };
    private static readonly ConnectorField Fields = new("fields", "Its fields, by ID: {\"title\": \"Hello\"} with a locale, or per locale: {\"title\": {\"en-US\": \"Hello\"}}", ConnectorFieldKind.Json, ConnectorFieldPlace.None);
    private static readonly ConnectorField Locale = new("locale", "The locale of fields given plainly: en-US, fr", Place: ConnectorFieldPlace.None) { Placeholder = "en-US" };

    public static ConnectorDefinition Definition { get; } = new()
    {
        Id = "contentful",
        DisplayName = "Contentful",
        CredentialsTemplateId = TemplateId,
        BaseUrl = "https://api.contentful.com",
        Region = new ConnectorRegion("region", [("us", "https://api.contentful.com"), ("eu", "https://api.eu.contentful.com")]),
        JsonMediaType = "application/vnd.contentful.management.v1+json",
        ConnectionTest = new ConnectorSessionTest("users/me", answer => $"Connected to Contentful as {Person(answer)}."),
        Failure = Failure,
        Lists =
        [
            new ConnectorList { Id = Spaces, Path = "spaces", Pagination = Pages, ValuePath = "sys.id", Label = item => ConnectorJson.Text(item["name"]) },
            new ConnectorList { Id = ContentTypes, Path = $"spaces/{{space}}/environments/{DefaultEnvironment}/content_types", DependsOn = "space", Pagination = Pages, ValuePath = "sys.id", Label = item => $"{ConnectorJson.Text(item["name"])} ({ConnectorJson.Text(item["sys"]?["id"])})" },
        ],
        Resources =
        [
            new ConnectorResource("content_type", "Content type", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists a space's content types with their fields: their ID, name, type and whether they are localized.", Fields = [Space, Environment], Pagination = Pages, ReadOnly = true, Run = (call, ct) => PageAsync(call, "content_types", [], ct) }]),
            new ConnectorResource(
                "entry",
                "Entry",
                [
                    new ConnectorOperation
                    {
                        Id = "list",
                        Label = "List",
                        Description = "Lists entries, drafts included: of a content type, or with these words, the latest changed first.",
                        Fields = [Space, Environment, ContentType, new ConnectorField("query", "Only those with these words in a text field", Place: ConnectorFieldPlace.None)],
                        Pagination = Pages,
                        ReadOnly = true,
                        Run = (call, ct) =>
                        {
                            Dictionary<string, string> query = new() { ["order"] = "-sys.updatedAt" };
                            if (call.Inputs.Text("content_type") is { } type)
                                query["content_type"] = type;
                            if (call.Inputs.Text("query") is { } words)
                                query["query"] = words;
                            return PageAsync(call, "entries", query, ct);
                        },
                    },
                    new ConnectorOperation { Id = "get", Label = "Read", Description = "Reads an entry: its fields per locale, its version and whether it is published.", Fields = [Space, Environment, EntryId], ReadOnly = true, Run = async (call, ct) => new ConnectorOutcome((await EntryAsync(call, ct).ConfigureAwait(false)).DeepClone(), 1) },
                    new ConnectorOperation
                    {
                        Id = "create",
                        Label = "Create",
                        Description = "Adds an entry of a content type, as a draft. Publish it to make it live.",
                        Fields = [Space, Environment, ContentType with { Required = true }, Fields with { Required = true }, Locale],
                        Run = async (call, ct) =>
                        {
                            JsonObject body = new() { ["fields"] = Localized(call) };
                            JsonNode? made = await call.Session.SendContentAsync(HttpMethod.Post, $"{Root(call)}/entries", null, () => Content(body, ("X-Contentful-Content-Type", call.Inputs.Require("content_type"))), retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(made?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation
                    {
                        Id = "update",
                        Label = "Update",
                        Description = "Changes the fields given of an entry; the others stay as they are. A published entry changes live once published again.",
                        Fields = [Space, Environment, EntryId, Fields with { Required = true }, Locale],
                        Run = async (call, ct) =>
                        {
                            JsonObject entry = await EntryAsync(call, ct).ConfigureAwait(false);
                            JsonObject fields = entry["fields"]?.DeepClone() as JsonObject ?? [];
                            foreach ((string name, JsonNode? values) in Localized(call))
                            {
                                if (fields[name] is JsonObject kept && values is JsonObject given)
                                {
                                    foreach ((string locale, JsonNode? value) in given)
                                        kept[locale] = value?.DeepClone();
                                }
                                else
                                {
                                    fields[name] = values?.DeepClone();
                                }
                            }

                            JsonObject body = new() { ["fields"] = fields };
                            JsonNode? saved = await call.Session.SendContentAsync(HttpMethod.Put, $"{Root(call)}/entries/{Id(call, "entry_id")}", null, () => Content(body, ("X-Contentful-Version", Version(entry))), retryAll: false, ct).ConfigureAwait(false);
                            return new ConnectorOutcome(saved?.DeepClone(), 1);
                        },
                    },
                    new ConnectorOperation { Id = "publish", Label = "Publish", Description = "Makes an entry live, as it is now.", Fields = [Space, Environment, EntryId], Run = (call, ct) => PublishedAsync(call, HttpMethod.Put, ct) },
                    new ConnectorOperation { Id = "unpublish", Label = "Unpublish", Description = "Takes an entry off the live content: it stays a draft.", Fields = [Space, Environment, EntryId], Run = (call, ct) => PublishedAsync(call, HttpMethod.Delete, ct) },
                ]
            ),
            new ConnectorResource("asset", "Asset", [new ConnectorOperation { Id = "list", Label = "List", Description = "Lists the assets (images, files): their title, file name, type and address per locale.", Fields = [Space, Environment], Pagination = Pages, ReadOnly = true, Run = (call, ct) => PageAsync(call, "assets", new() { ["order"] = "-sys.updatedAt" }, ct) }]),
        ],
    };

    private static string Id(ConnectorCall call, string name) => Uri.EscapeDataString(call.Inputs.Require(name));

    private static string Person(JsonNode? me)
    {
        string name = string.Join(' ', new[] { ConnectorJson.Text(me?["firstName"]), ConnectorJson.Text(me?["lastName"]) }.Where(n => !string.IsNullOrWhiteSpace(n)));
        return name.Length > 0 ? name : ConnectorJson.Text(me?["email"]) ?? "this account";
    }

    internal static string EnvironmentOf(IConnectorArguments settings) => settings.Text("environment")?.Trim() is { Length: > 0 } environment ? environment : DefaultEnvironment;

    private static string Root(ConnectorCall call) => $"spaces/{Id(call, "space")}/environments/{Uri.EscapeDataString(call.Inputs.Text("environment") ?? DefaultEnvironment)}";

    private static Task<ConnectorOutcome> PageAsync(ConnectorCall call, string what, Dictionary<string, string> query, CancellationToken ct) =>
        call.Session.PaginateAsync(HttpMethod.Get, $"{Root(call)}/{what}", query, null, Pages, call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1), retryAll: true, ct);

    private static async Task<JsonObject> EntryAsync(ConnectorCall call, CancellationToken ct) =>
        await call.Session.SendAsync(HttpMethod.Get, $"{Root(call)}/entries/{Id(call, "entry_id")}", null, null, retryAll: true, ct).ConfigureAwait(false) as JsonObject
        ?? throw new ConnectorException("Contentful cannot find this entry.", 404);

    private static string Version(JsonObject entry) => ConnectorJson.Text(entry["sys"]?["version"]) ?? throw new ConnectorException("Contentful gave the entry without its version.");

    private static async Task<ConnectorOutcome> PublishedAsync(ConnectorCall call, HttpMethod method, CancellationToken ct)
    {
        JsonObject entry = await EntryAsync(call, ct).ConfigureAwait(false);
        JsonNode? answer = await call.Session.SendContentAsync(method, $"{Root(call)}/entries/{Id(call, "entry_id")}/published", null, () => Content(null, ("X-Contentful-Version", Version(entry))), retryAll: false, ct).ConfigureAwait(false);
        return new ConnectorOutcome(answer?.DeepClone(), 1);
    }

    // Fields given plainly are written in the locale given (en-US when none); fields given per locale stay as they are.
    private static JsonObject Localized(ConnectorCall call)
    {
        JsonObject given = call.Inputs.Json("fields") as JsonObject ?? throw new ConnectorException("Give the fields as a JSON object, by field ID.");
        string locale = call.Inputs.Text("locale") ?? "en-US";
        JsonObject fields = [];
        foreach ((string name, JsonNode? value) in given)
        {
            bool perLocale = value is JsonObject values && values.Count > 0 && values.All(v => LocaleCode().IsMatch(v.Key));
            fields[name] = perLocale && call.Inputs.Text("locale") is null ? value!.DeepClone() : new JsonObject { [locale] = value?.DeepClone() };
        }

        return fields;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^[a-z]{2,3}(-[A-Za-z0-9]{2,8})*$")]
    private static partial System.Text.RegularExpressions.Regex LocaleCode();

    private static HttpContent Content(JsonObject? body, (string Name, string Value) header)
    {
        ByteArrayContent content = new(System.Text.Encoding.UTF8.GetBytes(body?.ToJsonString() ?? string.Empty));
        content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/vnd.contentful.management.v1+json");
        content.Headers.TryAddWithoutValidation(header.Name, header.Value);
        return content;
    }

    private static string? Failure(ConnectorReply reply)
    {
        if (reply.Status is >= 200 and < 300)
            return null;
        string? said = ConnectorJson.Text(reply.Json?["message"]);
        string? why = reply.Json?["details"]?["errors"] is JsonArray errors && errors.Count > 0
            ? string.Join("; ", errors.Select(e => $"{(e?["path"] is JsonArray p ? string.Join('.', p.Select(ConnectorJson.Text)) + ": " : "")}{ConnectorJson.Text(e?["details"]) ?? ConnectorJson.Text(e?["name"])}"))
            : null;
        return reply.Status switch
        {
            401 => "Contentful refused the token. Make a personal access token in Contentful: your profile, Account settings, CMA tokens.",
            403 => $"Contentful does not allow this to this token{(said is null ? "" : $": {said}")}. The token acts with its person's role in the space.",
            404 => "Contentful cannot find this space, environment or entry. Check its ID.",
            409 => "This entry changed in Contentful while it was being changed here. Run the step again.",
            _ => said is null ? ConnectorJson.StatusMessage("Contentful", reply) : $"Contentful: {said}{(why is null ? "" : $" ({why})")}",
        };
    }
}

/// <summary>Contentful's API, shared by its step and its agent tool.</summary>
public sealed class ContentfulService(CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    : ConnectorService(ContentfulOperations.Definition, credentialsService, httpClientFactory, logger, configuration);
