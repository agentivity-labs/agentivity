using System.Globalization;
using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Hosting;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.Swagger;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Agentivity.Host.OpenApi;

/// <summary>
/// The OpenAPI 3 document of the instance, served by every edition at <see cref="Route"/>, to anyone: it describes the API a program
/// calls (what a key reaches, and the routes said to be part of it, see <see cref="PublicApi"/>), never what is in the instance.
/// The routes of the Studio, of the administration and of the people only are left out: what is not in it may change at any time.
/// </summary>
public static class PublicApiDocument
{
    public const string Route = "/api/v1/openapi.json";
    public const string Name = "v1";

    public const string BearerScheme = "bearer";
    public const string KeyHeaderScheme = "apiKey";
    public const string SessionScheme = "session";
    public const string ErrorSchema = "ApiError";

    /// <summary>The tags of the document, in the order a reader meets them.</summary>
    public static readonly IReadOnlyList<(string Name, string About)> Tags =
    [
        ("Executions", "Start an agent, a team or a workflow, follow it, answer its questions, and stop it."),
        ("Runs", "A run: one turn of an execution."),
        ("Streams", "The events of an execution as they happen (Server-Sent Events)."),
        ("Entities", "The agents, teams and workflows a caller may start."),
        ("Data Tables", "The rows of the Data Tables of a space."),
        ("Knowledge Bases", "Search the Knowledge Bases of a space and add documents to them."),
        ("Keys", "API keys, and the short tokens a key gives to the users of the system it serves."),
        ("Triggers", "The addresses that start an execution when another service calls them."),
        ("Webhooks", "Tell another system, by a signed call, when an execution ends or a question waits."),
    ];

    /// <summary>Whether the route is described: opened to keys (not to anyone: icons, widgets), or said to be part of the API.</summary>
    public static bool Describes(IList<object> metadata) =>
        metadata.OfType<PublicApiMetadata>().Any()
        || metadata.OfType<AppAccessMetadata>().LastOrDefault() is { Access: not (AppAccess.Anyone or AppAccess.Mcp) };

    public static void Configure(SwaggerGenOptions options)
    {
        options.SwaggerDoc(Name, new OpenApiInfo
        {
            Title = "Agentivity API",
            Version = ImageVersion.Current ?? "dev",
            Description = """
                Start the agents, teams and workflows of an Agentivity workspace, follow them, answer their questions, and use the Data Tables
                and Knowledge Bases of its spaces.

                **Authentication.** Give an API key (`agv_…`) or a user token (`agt_…`) as `Authorization: Bearer <key>`, or as the header
                `x-api-key`. A key works in its own space, and does only what its permissions say: `run` (start what it opens, follow and answer
                what it started), `assets` (the rows of the Data Tables and the documents of the Knowledge Bases of its space), `mcp` (the MCP
                server) and `users` (give short tokens to the users of the system it serves). Each operation says which one it needs
                (`x-agentivity-key-permission`). A Community instance has no sign-in: every call is made as its owner.

                **Errors.** An error answers JSON with a code a program can test: `code` (or `error`, for a refused access), and a sentence to
                show, `userMessage` (or `message`).
                """,
        });
        options.DocInclusionPredicate((_, api) => Describes(api.ActionDescriptor.EndpointMetadata));
        // Short names: the classes of a generated client are named after them.
        options.CustomSchemaIds(type => type.IsGenericType ? string.Concat(type.Name.AsSpan(0, type.Name.IndexOf('`', StringComparison.Ordinal)), string.Concat(type.GetGenericArguments().Select(a => a.Name))) : type.Name);
        options.AddSecurityDefinition(BearerScheme, new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.Http,
            Scheme = "bearer",
            BearerFormat = "agv_… (API key) or agt_… (user token)",
            Description = "An API key, or a user token a key gave.",
        });
        options.AddSecurityDefinition(KeyHeaderScheme, new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = AgentivityAuthentication.KeyHeader,
            Description = "The same key or token, in a header of its own.",
        });
        options.AddSecurityDefinition(SessionScheme, new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Cookie,
            Name = AgentivityAuthentication.SessionCookie,
            Description = "The session of a person signed in (POST /api/v1/auth/sign-in).",
        });
        options.OperationFilter<PublicApiOperationFilter>();
        options.DocumentFilter<PublicApiDocumentFilter>();
    }

    /// <summary>Serves the document at <see cref="Route"/>, made once: the routes do not change while the instance runs.</summary>
    public static IEndpointRouteBuilder MapPublicApiDocument(this IEndpointRouteBuilder app)
    {
        Lazy<string>? made = null;
        app.MapGet(Route, (ISwaggerProvider provider) =>
            {
                made ??= new Lazy<string>(() => Write(provider.GetSwagger(Name)), LazyThreadSafetyMode.ExecutionAndPublication);
                return Results.Text(made.Value, "application/json; charset=utf-8");
            })
            .WithSummary("The OpenAPI 3 document of the API: its routes, their bodies, their errors, and who may call them")
            .ExcludeFromDescription()
            .PublicRoute("The description of the API: its routes and what they answer, nothing of what is in the instance.");
        return app;
    }

    /// <summary>The document as OpenAPI 3.0 JSON: the version the generators of clients read best.</summary>
    public static string Write(OpenApiDocument document)
    {
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        document.SerializeAsV3(new OpenApiJsonWriter(text));
        return text.ToString();
    }

    /// <summary>A schema drawn from an example: its properties, their types, the items of its lists.</summary>
    public static OpenApiSchema SchemaOf(JsonNode? node) => node switch
    {
        JsonObject o => new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Properties = o.ToDictionary(p => p.Key, p => (IOpenApiSchema)SchemaOf(p.Value)),
        },
        JsonArray a => new OpenApiSchema { Type = JsonSchemaType.Array, Items = a.Count > 0 ? SchemaOf(a[0]) : new OpenApiSchema() },
        JsonValue v when v.TryGetValue<bool>(out _) => new OpenApiSchema { Type = JsonSchemaType.Boolean },
        JsonValue v when v.TryGetValue<string>(out var s) => DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out _) && s.Contains('T', StringComparison.Ordinal)
            ? new OpenApiSchema { Type = JsonSchemaType.String, Format = "date-time" }
            : new OpenApiSchema { Type = JsonSchemaType.String },
        JsonValue v when v.TryGetValue<long>(out _) => new OpenApiSchema { Type = JsonSchemaType.Integer },
        JsonValue => new OpenApiSchema { Type = JsonSchemaType.Number },
        _ => new OpenApiSchema(),
    };
}

/// <summary>Who may call each operation, with what permission, the errors it answers, and examples of its body and answer.</summary>
internal sealed class PublicApiOperationFilter : IOperationFilter
{
    public void Apply(OpenApiOperation operation, OperationFilterContext context)
    {
        var metadata = context.ApiDescription.ActionDescriptor.EndpointMetadata;
        var document = context.Document;
        var isPublic = metadata.OfType<PublicRouteMetadata>().Any();
        var peopleOnly = metadata.OfType<PeopleOnlyMetadata>().Any();
        var access = metadata.OfType<AppAccessMetadata>().LastOrDefault()?.Access;
        var permission = metadata.OfType<RequiresPermissionMetadata>().LastOrDefault()?.Permission;
        var keyPermission = access is { } opened ? AppAccessExtensions.KeyPermissionOf(opened) : null;

        var readsKey = metadata.OfType<PublicApiMetadata>().Any(m => m.ReadsKey);
        operation.Security = isPublic && readsKey ? [Requirement(document, PublicApiDocument.BearerScheme), Requirement(document, PublicApiDocument.KeyHeaderScheme)]
            : isPublic ? []
            : peopleOnly ? [Requirement(document, PublicApiDocument.SessionScheme)]
            : [Requirement(document, PublicApiDocument.BearerScheme), Requirement(document, PublicApiDocument.KeyHeaderScheme), Requirement(document, PublicApiDocument.SessionScheme)];

        var said = new List<string>();
        if (isPublic && readsKey) said.Add("Give the key (or the token) as for any route: this one checks it itself.");
        else if (isPublic) said.Add("Answers anyone: what it is given proves who calls (a token in its address, a signature, a password).");
        else if (peopleOnly) said.Add("Only a person signed in calls it, never a key.");
        if (keyPermission is not null)
        {
            operation.Extensions ??= new Dictionary<string, IOpenApiExtension>();
            operation.Extensions["x-agentivity-key-permission"] = new JsonNodeExtension(JsonValue.Create(keyPermission));
            said.Add($"A key needs the permission `{keyPermission}`.");
        }
        if (permission is not null)
        {
            operation.Extensions ??= new Dictionary<string, IOpenApiExtension>();
            operation.Extensions["x-agentivity-permission"] = new JsonNodeExtension(JsonValue.Create(permission));
            said.Add($"A person needs the permission `{permission}`.");
        }
        if (said.Count > 0)
            operation.Description = string.Join("\n\n", new[] { operation.Description }.Where(d => !string.IsNullOrWhiteSpace(d)).Concat([string.Join(" ", said)]));

        Examples(operation, metadata, context.SchemaRepository);
        // An answer other than 200 said (201, 202, 204): the 200 the route was given by default is not one it gives.
        if (operation.Responses is { } answers && answers.Keys.Any(k => k is not "200" && k.StartsWith('2')) && answers.TryGetValue("200", out var ok) && ok is OpenApiResponse { Content: null or { Count: 0 } })
            answers.Remove("200");
        Errors(operation, document, Failures(metadata, context.ApiDescription.RelativePath, isPublic, access, peopleOnly));
    }

    private static OpenApiSecurityRequirement Requirement(OpenApiDocument document, string scheme) =>
        new() { [new OpenApiSecuritySchemeReference(scheme, document)] = [] };

    // The errors of the route: those it says, and those every route of its kind answers.
    private static List<ApiErrorMetadata> Failures(IList<object> metadata, string? path, bool isPublic, AppAccess? access, bool peopleOnly)
    {
        var failures = metadata.OfType<ApiErrorMetadata>().ToList();
        if (!isPublic)
        {
            failures.Add(new(StatusCodes.Status401Unauthorized, "sign_in_required", "No key, token or session was given."));
            if (!peopleOnly)
            {
                failures.Add(new(StatusCodes.Status401Unauthorized, "invalid_key", "The key is wrong, revoked or expired."));
                failures.Add(new(StatusCodes.Status401Unauthorized, "invalid_user_token", "The user token is not valid or has expired."));
            }
        }
        if (access is not null)
        {
            failures.Add(new(StatusCodes.Status403Forbidden, "key_scope", "The key does not have the permission the route needs."));
            failures.Add(new(StatusCodes.Status403Forbidden, "key_solutions", "The key does not open what is asked, or a user token asked for what stays with the key."));
        }
        if (!isPublic)
            failures.Add(new(StatusCodes.Status403Forbidden, "permission_denied", "The role of the person (or of the owner of the key) does not allow it."));
        if (path is not null && (path.Contains("{executionId}", StringComparison.Ordinal) || path.Contains("{runId}", StringComparison.Ordinal) || path.Contains("{streamId}", StringComparison.Ordinal)))
            failures.Add(new(StatusCodes.Status404NotFound, "not_found", "There is no such execution, or the caller may not see it."));
        return failures;
    }

    private static void Errors(OpenApiOperation operation, OpenApiDocument document, List<ApiErrorMetadata> failures)
    {
        operation.Responses ??= [];
        foreach (var status in failures.GroupBy(f => f.Status).OrderBy(g => g.Key))
        {
            var codes = status.DistinctBy(f => f.Code).ToList();
            var key = status.Key.ToString(CultureInfo.InvariantCulture);
            var media = new OpenApiMediaType
            {
                Schema = new OpenApiSchemaReference(PublicApiDocument.ErrorSchema, document),
                Examples = codes.ToDictionary(f => f.Code, f => (IOpenApiExample)new OpenApiExample
                {
                    Summary = f.When,
                    Value = new JsonObject { ["code"] = f.Code, ["userMessage"] = f.When },
                }),
            };
            operation.Responses[key] = new OpenApiResponse
            {
                Description = string.Join(" ", codes.Select(f => $"`{f.Code}`: {f.When}")),
                Content = new Dictionary<string, OpenApiMediaType> { ["application/json"] = media },
            };
        }
    }

    // A schema drawn from an example, kept under a name (StartExecutionResponse): the class of a generated client is named after it.
    private static IOpenApiSchema Named(SchemaRepository schemas, string? operationId, string suffix, JsonNode example, IReadOnlyList<string>? open)
    {
        var drawn = Opened(PublicApiDocument.SchemaOf(example), open);
        if (operationId is null)
            return drawn;
        if (drawn is { Type: JsonSchemaType.Array, Items: OpenApiSchema { Type: JsonSchemaType.Object } item })
            return new OpenApiSchema { Type = JsonSchemaType.Array, Items = schemas.AddDefinition(operationId + suffix + "Item", item) };
        return drawn.Type == JsonSchemaType.Object ? schemas.AddDefinition(operationId + suffix, drawn) : drawn;
    }

    // An object whose fields its caller chooses: only those always there are said, and any other is let in.
    private static OpenApiSchema Opened(OpenApiSchema schema, IReadOnlyList<string>? open)
    {
        if (open is null)
            return schema;
        if (schema is { Type: JsonSchemaType.Array, Items: OpenApiSchema items })
        {
            schema.Items = Opened(items, open);
            return schema;
        }
        if (schema.Type != JsonSchemaType.Object)
            return schema;
        schema.Properties = schema.Properties?.Where(p => open.Contains(p.Key, StringComparer.Ordinal)).ToDictionary(p => p.Key, p => p.Value) ?? new Dictionary<string, IOpenApiSchema>();
        schema.AdditionalPropertiesAllowed = true;
        schema.AdditionalProperties = new OpenApiSchema();
        return schema;
    }

    private static void Examples(OpenApiOperation operation, IList<object> metadata, SchemaRepository schemas)
    {
        if (metadata.OfType<ApiExampleMetadata>().LastOrDefault() is not { } example)
            return;

        if (example.Request is { } request && JsonNode.Parse(request) is { } sent)
        {
            if (operation.RequestBody is not OpenApiRequestBody body)
                operation.RequestBody = body = new OpenApiRequestBody { Required = true };
            body.Content ??= new Dictionary<string, OpenApiMediaType>();
            if (!body.Content.TryGetValue("application/json", out var media))
                body.Content["application/json"] = media = new OpenApiMediaType();
            media.Schema ??= Named(schemas, operation.OperationId, "Request", sent, example.Open);
            media.Example = sent;
            foreach (var other in body.Content.Keys.Where(k => k != "application/json").ToList())
                body.Content.Remove(other);
        }

        if (example.Response is { } response && JsonNode.Parse(response) is { } answered)
        {
            operation.Responses ??= [];
            var key = example.Status.ToString(CultureInfo.InvariantCulture);
            if (!operation.Responses.TryGetValue(key, out var found) || found is not OpenApiResponse given)
                operation.Responses[key] = given = new OpenApiResponse { Description = "OK" };
            given.Content ??= new Dictionary<string, OpenApiMediaType>();
            if (!given.Content.TryGetValue("application/json", out var media))
                given.Content["application/json"] = media = new OpenApiMediaType();
            media.Schema ??= Named(schemas, operation.OperationId, "Response", answered, example.Open);
            media.Example = answered;
        }
    }
}

/// <summary>The schema of the errors, and the tags in their order.</summary>
internal sealed class PublicApiDocumentFilter : IDocumentFilter
{
    public void Apply(OpenApiDocument document, DocumentFilterContext context)
    {
        document.Components ??= new OpenApiComponents();
        document.Components.Schemas ??= new Dictionary<string, IOpenApiSchema>();
        document.Components.Schemas[PublicApiDocument.ErrorSchema] = new OpenApiSchema
        {
            Type = JsonSchemaType.Object,
            Description = "An error. Its code is in `code`, or in `error` for a refused access; the sentence to show is in `userMessage`, or `message`.",
            Properties = new Dictionary<string, IOpenApiSchema>
            {
                ["code"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "What went wrong, for a program to test." },
                ["userMessage"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "What went wrong, in a sentence to show." },
                ["detail"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "More about it, for the developer." },
                ["httpStatus"] = new OpenApiSchema { Type = JsonSchemaType.Integer },
                ["status"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "Always `failed`." },
                ["context"] = new OpenApiSchema { Type = JsonSchemaType.Object, Description = "What the error is about (an id, the reasons)." },
                ["error"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "The code of a refused access (401, 403, 404)." },
                ["message"] = new OpenApiSchema { Type = JsonSchemaType.String, Description = "The sentence of a refused access." },
            },
        };
        var used = document.Paths.Values.SelectMany(p => p.Operations?.Values ?? Enumerable.Empty<OpenApiOperation>()).SelectMany(o => o.Tags ?? new HashSet<OpenApiTagReference>()).Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        document.Tags = new HashSet<OpenApiTag>(PublicApiDocument.Tags.Where(t => used.Contains(t.Name)).Select(t => new OpenApiTag { Name = t.Name, Description = t.About }));
    }
}
