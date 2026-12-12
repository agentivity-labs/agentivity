using System.Text.Json.Nodes;
using Agentivity.Domain.Workflow;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// One application, described as data: its address, its connection, what it can do and how it answers. Its service, a
/// <see cref="ConnectorService"/>, runs it for the step and for the agent tool, so a new application is a description, with code
/// only where an operation needs it.
/// </summary>
public sealed record ConnectorDefinition
{
    /// <summary>Also names the node's connection template, its live lists and a server-side address override.</summary>
    public required string Id { get; init; }
    public required string DisplayName { get; init; }
    public required string CredentialsTemplateId { get; init; }
    public string TokenField { get; init; } = "token";

    /// <summary>Fixed here and never read from the connection: a connection cannot send its token to another address.</summary>
    public required string BaseUrl { get; init; }

    /// <summary>
    /// For a service with one address per customer (Jira's acme.atlassian.net): the connection names its own site, and only that
    /// part. The rest of the address is fixed here, so the token still goes nowhere but to the service.
    /// </summary>
    public ConnectorSite? Site { get; init; }

    /// <summary>
    /// For a service hosted in several regions (Mailgun's US and EU): the connection names its region, and only that. Each region's
    /// address is fixed here; a connection that names none is in the first.
    /// </summary>
    public ConnectorRegion? Region { get; init; }

    /// <summary>
    /// Other addresses of the same service a call may be sent to whole, with the token (Dropbox's and Box's hosts for files'
    /// content): fixed here as the base address is, never read from a connection.
    /// </summary>
    public IReadOnlyList<string> OtherBaseUrls { get; init; } = [];
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>Query parameters that hold a field of the connection when it is given (Vercel's teamId), by parameter.</summary>
    public IReadOnlyDictionary<string, string> FieldQueries { get; init; } = new Dictionary<string, string>();

    /// <summary>
    /// Headers that hold a field of the connection, by header (Copper's X-PW-UserEmail, PagerDuty's From): sent when the connection
    /// gives the field.
    /// </summary>
    public IReadOnlyDictionary<string, string> FieldHeaders { get; init; } = new Dictionary<string, string>();

    /// <summary>Headers that depend on the call, by its method and path: Cal.com asks a version of its own for each endpoint.</summary>
    public Func<HttpMethod, string, IReadOnlyDictionary<string, string>>? HeadersFor { get; init; }

    /// <summary>How the token goes with each call.</summary>
    public ConnectorAuth Auth { get; init; } = ConnectorAuth.Bearer;

    /// <summary>
    /// For a connection that holds an app's client ID and secret rather than a token (Shopify's apps): the service gives a token for
    /// them, kept until shortly before it ends. A connection that holds a token of its own uses it instead.
    /// </summary>
    public ConnectorTokenIssuer? TokenIssuer { get; init; }

    /// <summary>
    /// For a token the person pastes that lasts some weeks and is renewed by itself (Instagram's and Threads' 60 days): once older
    /// than <see cref="ConnectorTokenRenewal.After"/>, renewed, and the new one written on the connection. A connection used at least
    /// once in its token's life so stays connected.
    /// </summary>
    public ConnectorTokenRenewal? TokenRenewal { get; init; }

    /// <summary>
    /// The API's address, found with the token, for a service whose accounts each have their own (DocuSign's base URI): kept for the
    /// token, and taken only on the hosts it names.
    /// </summary>
    public ConnectorBaseUrlFinder? FindBaseUrl { get; init; }

    /// <summary>
    /// The connection's other fields its calls and triggers read (WhatsApp's phone number ID, the app secret it signs with): kept by
    /// the session, read with <see cref="ConnectorSession.FieldOrNull"/>.
    /// </summary>
    public IReadOnlyList<string> SessionFields { get; init; } = [];

    /// <summary>How a body is written: JSON, or a form for a service that reads only forms (Stripe).</summary>
    public ConnectorBodyFormat BodyFormat { get; init; } = ConnectorBodyFormat.Json;

    /// <summary>The media type a JSON body is sent as: a service of JSON:API (Klaviyo) or of its own (Contentful) names its own.</summary>
    public string JsonMediaType { get; init; } = "application/json";
    public required IReadOnlyList<ConnectorResource> Resources { get; init; }
    public IReadOnlyList<ConnectorList> Lists { get; init; } = [];
    public required ConnectorSessionTest ConnectionTest { get; init; }

    /// <summary>What went wrong, in plain words, when the answer is a failure; null when it is not. Read after the status: Slack says it in a 200.</summary>
    public required Func<ConnectorReply, string?> Failure { get; init; }

    /// <summary>Every operation with its stored value, <c>resource.operation</c>.</summary>
    public IEnumerable<(string Key, ConnectorResource Resource, ConnectorOperation Operation)> Operations =>
        Resources.SelectMany(r => r.Operations.Select(o => ($"{r.Id}.{o.Id}", r, o)));
}

/// <param name="Scheme">The word before the token in the Authorization header: Bearer, Bot.</param>
/// <param name="Header">A header of its own that holds the token as it is (Brevo's api-key), instead of Authorization.</param>
/// <param name="PathPrefix">The token goes in the address, after this (Telegram's bot&lt;token&gt;/). Such calls are never logged.</param>
public sealed record ConnectorAuth(string? Scheme, string? Header = null, string? PathPrefix = null)
{
    public static ConnectorAuth Bearer { get; } = new("Bearer");

    public static ConnectorAuth InHeader(string header) => new(Scheme: null, header);

    /// <summary>A header holding a fixed text, then the token (Lucca's Authorization: lucca application=…).</summary>
    public static ConnectorAuth InHeader(string header, string prefix) => new(Scheme: null, header) { ValuePrefix = prefix };

    /// <summary>With <see cref="Header"/>: written before the token.</summary>
    public string ValuePrefix { get; init; } = string.Empty;

    public static ConnectorAuth InPath(string prefix) => new(Scheme: null, PathPrefix: prefix);

    /// <summary>HTTP Basic: this field of the connection as the user (Jira's email), the token as the password.</summary>
    public static ConnectorAuth Basic(string userField, string userSuffix = "") => new(Scheme: null) { BasicUserField = userField, BasicUserSuffix = userSuffix };

    /// <summary>A header holding a field of the connection, a colon and the token, as they are (Qonto's Authorization: login:secret).</summary>
    public static ConnectorAuth Pair(string header, string userField) => new(Scheme: null, header) { PairUserField = userField };

    /// <summary>HTTP Basic with a fixed user and the token as the password (Mailgun's api:key).</summary>
    public static ConnectorAuth BasicAs(string user) => new(Scheme: null) { BasicFixedUser = user };

    /// <summary>HTTP Basic with the token as the user and a fixed password (Freshdesk's key:X).</summary>
    public static ConnectorAuth BasicToken(string password) => new(Scheme: null) { BasicPassword = password };

    /// <summary>Fields of the connection sent as query parameters (Trello's key and token), by parameter name.</summary>
    public static ConnectorAuth InQuery(IReadOnlyDictionary<string, string> fieldsByParameter) => new(Scheme: null) { Query = fieldsByParameter };

    public string? BasicUserField { get; init; }

    /// <summary>Written after the user (Zendesk's email/token).</summary>
    public string BasicUserSuffix { get; init; } = string.Empty;

    /// <summary>Set when the token is the user: the password sent with it.</summary>
    public string? BasicPassword { get; init; }

    /// <summary>With <see cref="Header"/>: the field written before the token and a colon.</summary>
    public string? PairUserField { get; init; }

    /// <summary>Set when the user is always the same word and the token is the password.</summary>
    public string? BasicFixedUser { get; init; }
    public IReadOnlyDictionary<string, string>? Query { get; init; }

    /// <summary>A secret in the address: the request logs write addresses, so such calls are never logged.</summary>
    public bool SecretInAddress => PathPrefix is not null || Query is { Count: > 0 };
}

/// <param name="Field">The connection's field that names the region: us, eu.</param>
/// <param name="BaseUrls">Each region's address, by its name; the first when the connection names none.</param>
public sealed record ConnectorRegion(string Field, IReadOnlyList<(string Name, string BaseUrl)> BaseUrls)
{
    public string AddressOf(string? given, string service)
    {
        string name = (given ?? string.Empty).Trim();
        if (name.Length == 0)
            return BaseUrls[0].BaseUrl;
        foreach ((string region, string address) in BaseUrls)
        {
            if (string.Equals(region, name, StringComparison.OrdinalIgnoreCase))
                return address;
        }

        throw new ConnectorException($"'{given}' is not a {service} region: give {string.Join(" or ", BaseUrls.Select(r => r.Name))}.");
    }
}

/// <param name="Fields">The connection's fields the token is asked with (and that a trigger may need: the secret a service signs with).</param>
public sealed record ConnectorTokenIssuer(IReadOnlyList<string> Fields, Func<ConnectorTokenRequest, CancellationToken, Task<ConnectorIssuedToken>> Issue);

/// <summary>What a token is asked with: the API's address for this connection, its fields, and a client that never logs what it sends.</summary>
public sealed record ConnectorTokenRequest(string BaseUrl, IReadOnlyDictionary<string, string> Fields, HttpClient Http);

public sealed record ConnectorIssuedToken(string Token, DateTimeOffset ExpiresAt);

/// <param name="After">How old a token is renewed: a week for a token of 60 days.</param>
/// <param name="Renew">Gives the new token for the current one; a refusal leaves the current one, still good until it ends.</param>
public sealed record ConnectorTokenRenewal(TimeSpan After, Func<ConnectorTokenRenewalRequest, CancellationToken, Task<string>> Renew)
{
    /// <summary>The connection's field that says when its token was renewed last, written by the renewal.</summary>
    public const string RenewedAtField = "token_renewed_at";
}

/// <summary>What a token is renewed with: the API's address for this connection, the current token, its fields, and a client that never logs what it sends.</summary>
public sealed record ConnectorTokenRenewalRequest(string BaseUrl, string Token, IReadOnlyDictionary<string, string> Fields, HttpClient Http);

/// <param name="Fields">The connection's fields it is found with (the account chosen).</param>
/// <param name="Hosts">The only hosts the address may be on, by their end (.docusign.net).</param>
public sealed record ConnectorBaseUrlFinder(IReadOnlyList<string> Fields, IReadOnlyList<string> Hosts, Func<ConnectorBaseUrlRequest, CancellationToken, Task<string>> Find)
{
    /// <summary>True for an https address on one of the hosts.</summary>
    public static bool IsOwn(string? address, IReadOnlyList<string> hosts) =>
        Uri.TryCreate(address, UriKind.Absolute, out Uri? found) && found.Scheme == Uri.UriSchemeHttps && hosts.Any(h => found.Host.EndsWith(h, StringComparison.OrdinalIgnoreCase));
}

/// <summary>What an address is found with: the token, the connection's fields, and a client that never logs what it sends.</summary>
public sealed record ConnectorBaseUrlRequest(string Token, IReadOnlyDictionary<string, string> Fields, HttpClient Http);

/// <param name="Field">The connection's field that names the site: acme, acme.atlassian.net or its whole address.</param>
/// <param name="HostSuffix">What follows the site's name in the host: .atlassian.net.</param>
/// <param name="Path">The API's path on that host: /rest/api/3.</param>
public sealed partial record ConnectorSite(string Field, string HostSuffix, string Path)
{
    /// <summary>
    /// A site at an address of its owner's (WooCommerce's shop.acme.com): any public host, over https, called through the client that
    /// reaches only the public network. The token is the site's own, so it goes nowhere but where it was made for.
    /// </summary>
    public static ConnectorSite OwnHost(string field, string path, string? defaultHost = null, string? defaultHostPath = null) => new(field, string.Empty, path) { AnyHost = true, DefaultHost = defaultHost, DefaultHostPath = defaultHostPath };

    public bool AnyHost { get; private init; }

    /// <summary>With <see cref="AnyHost"/>: the host when the connection names none (gitlab.com for GitLab).</summary>
    public string? DefaultHost { get; private init; }

    /// <summary>The path on <see cref="DefaultHost"/> when it is not the one of the service's own instances (Umami Cloud's /v1, its own /api).</summary>
    public string? DefaultHostPath { get; private init; }

    /// <summary>The API's address for what the connection gives, or why it is not a site of this service.</summary>
    public string AddressOf(string? given, string service)
    {
        string name = (given ?? string.Empty).Trim().ToLowerInvariant();
        if (name.Length == 0 && AnyHost && DefaultHost is { } fallback)
            name = fallback;
        name = SchemeAndPath().Replace(name, "$1");
        if (AnyHost)
        {
            string address = $"https://{name}{(DefaultHostPath is { } own && name == DefaultHost ? own : Path)}";
            return HostName().IsMatch(name) && Uri.TryCreate(address, UriKind.Absolute, out Uri? uri) && Agentivity.Infrastructure.Web.PublicNetwork.Precheck(uri) is null
                ? address
                : throw new ConnectorException($"'{given}' is not the address of a {service} site on the web: give it as in shop.acme.com.");
        }

        if (name.EndsWith(HostSuffix, StringComparison.Ordinal))
            name = name[..^HostSuffix.Length];
        return SiteName().IsMatch(name) ? $"https://{name}{HostSuffix}{Path}" : throw new ConnectorException($"'{given}' is not a {service} site: give its name, as in name{HostSuffix}.");
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:https?://)?([^/]*).*$")]
    private static partial System.Text.RegularExpressions.Regex SchemeAndPath();

    [System.Text.RegularExpressions.GeneratedRegex(@"^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$")]
    private static partial System.Text.RegularExpressions.Regex SiteName();

    // A host with at least one dot, and a port when one is given: shop.acme.com, acme.fr:8443.
    [System.Text.RegularExpressions.GeneratedRegex(@"^(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z][a-z0-9-]{0,62}(?::\d{1,5})?$")]
    private static partial System.Text.RegularExpressions.Regex HostName();
}

public enum ConnectorBodyFormat
{
    Json,

    /// <summary>application/x-www-form-urlencoded, nested keys in brackets: metadata[plan]=pro, line_items[0][price]=….</summary>
    Form,
}

public sealed record ConnectorResource(string Id, string Label, IReadOnlyList<ConnectorOperation> Operations);

public sealed record ConnectorOperation
{
    public required string Id { get; init; }
    public required string Label { get; init; }

    /// <summary>One sentence: what it does. The agent tool and the Assistant read it.</summary>
    public required string Description { get; init; }
    public HttpMethod Method { get; init; } = HttpMethod.Get;

    /// <summary>Relative to the base address; <c>{name}</c> is a field placed in the path.</summary>
    public string Path { get; init; } = string.Empty;
    public IReadOnlyList<ConnectorField> Fields { get; init; } = [];
    public ConnectorPagination? Pagination { get; init; }

    /// <summary>Where in the answer the result is; the whole answer when empty.</summary>
    public string? ResultPath { get; init; }

    /// <summary>A POST that only reads, such as a search. It may be sent twice.</summary>
    public bool ReadOnly { get; init; }

    /// <summary>The body when the fields alone cannot say it. Runs after the fields are placed.</summary>
    public Func<ConnectorCall, JsonObject, JsonObject>? ShapeBody { get; init; }

    /// <summary>The operation as code, for what a single call cannot do. Method, path and pagination are then not read.</summary>
    public Func<ConnectorCall, CancellationToken, Task<ConnectorOutcome>>? Run { get; init; }

    /// <summary>
    /// The files the operation sends (an e-mail's attachments): read from its field of files, checked against what the service takes,
    /// and placed in the body by <see cref="ConnectorAttachments.Place"/>. Runs after <see cref="ShapeBody"/>.
    /// </summary>
    public ConnectorAttachments? Attachments { get; init; }

    /// <summary>False for what only a step can do: pausing the run, say.</summary>
    public bool ForAgents { get; init; } = true;

    public bool Reads => ReadOnly || (Run is null && Method == HttpMethod.Get);
    public NodeEffects Effects => Reads ? NodeEffects.ReadsExternal : NodeEffects.WritesExternal;
}

/// <param name="Field">The field of files (<see cref="ConnectorFieldKind.Files"/>).</param>
/// <param name="MostBytes">What the service takes, the files together.</param>
/// <param name="Place">Puts the files in the body, as the service reads them.</param>
public sealed record ConnectorAttachments(string Field, long MostBytes, Action<JsonObject, IReadOnlyList<Agentivity.Infrastructure.Workflow.Catalog.Services.Communication.EmailAttachment>> Place);

public enum ConnectorFieldKind
{
    Text,
    LongText,
    Number,
    Boolean,
    Json,
    Choice,

    /// <summary>Files of the workspace (attachments): never placed by itself, read by the operation (<see cref="ConnectorOperation.Attachments"/>).</summary>
    Files,

    /// <summary>One file of the workspace (a file to upload): never placed by itself, read by the operation (<see cref="ConnectorFiles"/>).</summary>
    File,
}

public enum ConnectorFieldPlace
{
    /// <summary>Read by code only.</summary>
    None,
    Path,
    Query,
    Body,
}

/// <param name="Name">The input's name. An input shared by operations keeps one kind and one description.</param>
public sealed record ConnectorField(string Name, string Description, ConnectorFieldKind Kind = ConnectorFieldKind.Text, ConnectorFieldPlace Place = ConnectorFieldPlace.Body)
{
    public bool Required { get; init; }

    /// <summary>What a person reads above it, when its name is not words (<c>chat_id</c>); its name otherwise.</summary>
    public string? Label { get; init; }

    /// <summary>Where it goes, by dots (<c>properties.email</c>); the field's name when empty. A JSON object there is merged.</summary>
    public string? Target { get; init; }

    /// <summary>The live list offered in the Studio; a value can still be typed or bound.</summary>
    public string? List { get; init; }
    public IReadOnlyList<(string Value, string Label)>? Choices { get; init; }
    public object? DefaultValue { get; init; }
    public string? Placeholder { get; init; }
}

/// <param name="ItemsPath">The array of each page.</param>
/// <param name="NextCursorPath">The cursor of the next page; empty or absent on the last.</param>
/// <param name="CursorParam">How the cursor is sent back.</param>
/// <param name="PageSizeParam">How the size of a page is asked.</param>
/// <param name="PageSize">The most one page gives.</param>
/// <param name="InBody">Cursor and size go in the body rather than the address.</param>
/// <param name="MaxItems">What the service can give at all: asking further is refused, so Return All stops here and says so.</param>
public sealed record ConnectorPagination(string ItemsPath, string NextCursorPath, string CursorParam, string PageSizeParam, int PageSize, bool InBody = false, int MaxItems = 10_000)
{
    /// <summary>The cursor is this field of the page's last item (Stripe's and Discord's IDs), not a value of the answer.</summary>
    public string? CursorFromLastItem { get; init; }

    /// <summary>
    /// Where the answer says more pages exist (Stripe's has_more, Zendesk's meta.has_more). Without it, a page shorter than asked is
    /// the last, or one without a next cursor.
    /// </summary>
    public string? HasMorePath { get; init; }

    /// <summary>The cursor is how many items were read so far (Brevo's offset); a page shorter than asked is the last.</summary>
    public bool Offset { get; init; }

    /// <summary>The cursor is the next page's number, from 1 (GitHub's page); a page shorter than asked is the last.</summary>
    public bool PageNumber { get; init; }

    /// <summary>With <see cref="PageNumber"/>: the first page is 0 (ClickUp's), so the next after the first is 1.</summary>
    public bool FromZero { get; init; }
}

/// <summary>A list offered while a step is configured. Never written into the workflow but as the chosen value.</summary>
public sealed record ConnectorList
{
    public required string Id { get; init; }
    public HttpMethod Method { get; init; } = HttpMethod.Get;
    public required string Path { get; init; }
    public IReadOnlyDictionary<string, string> Query { get; init; } = new Dictionary<string, string>();
    public JsonObject? Body { get; init; }
    public required ConnectorPagination Pagination { get; init; }
    public required string ValuePath { get; init; }
    public required Func<JsonNode, string?> Label { get; init; }

    /// <summary>The input this list depends on, passed as <c>{name}</c> in the path: the fields of the chosen object, say.</summary>
    public string? DependsOn { get; init; }
}

/// <summary>A harmless call that proves the token. <paramref name="Describe"/> names what it reaches.</summary>
public sealed record ConnectorSessionTest(string Path, Func<JsonNode?, string> Describe)
{
    /// <summary>Sent as a POST when set: a GraphQL service (Linear) answers only that way.</summary>
    public JsonObject? Body { get; init; }

    /// <summary>Sent as a POST without a body (Dropbox's calls are all POSTs).</summary>
    public bool Post { get; init; }
}

/// <summary>An answer as received.</summary>
public sealed record ConnectorReply(int Status, JsonNode? Json, string Text, bool RateLimited);

public sealed record ConnectorOutcome(JsonNode? Result, int Count, bool HasMore = false);

/// <summary>The service refused or failed; the message is written for the person reading the run.</summary>
public sealed class ConnectorException(string message, int? status = null) : InvalidOperationException(message)
{
    public int? Status { get; } = status;
}
