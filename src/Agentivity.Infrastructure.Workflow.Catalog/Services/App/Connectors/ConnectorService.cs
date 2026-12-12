using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Agentivity.Domain.Credentials;
using Agentivity.Infrastructure.Web;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement.OAuth;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Workflow.Catalog.Services.App.Connectors;

/// <summary>
/// What every application's service shares: its connection, its calls with their retries and refusals, its pages, the test of a
/// connection and its live lists. As for the other integrations, a node builds its service and the step and the tool use the same.
/// </summary>
public abstract class ConnectorService
{
    private readonly CredentialsService _credentialsService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly IConfiguration? _configuration;

    protected ConnectorService(ConnectorDefinition definition, CredentialsService credentialsService, IHttpClientFactory httpClientFactory, ILogger logger, IConfiguration? configuration = null)
    {
        Definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _credentialsService = credentialsService ?? throw new ArgumentNullException(nameof(credentialsService));
        _httpClientFactory = httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory));
        Logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _configuration = configuration;
    }

    public ConnectorDefinition Definition { get; }

    protected CredentialsService Credentials => _credentialsService;

    protected ILogger Logger { get; }

    public async Task<ConnectorSession> OpenAsync(string credentialsId, CancellationToken cancellationToken)
    {
        Credentials credentials = await _credentialsService.GetByIdAsync(credentialsId, cancellationToken).ConfigureAwait(false) ?? throw new ConnectorException($"The {Definition.DisplayName} connection could not be found.");
        return await OpenAsync(credentials, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The session of a connection. One made by signing in (<see cref="OAuthConnections"/>) gives a token renewed when it is about to
    /// expire; one that has lost its access stops the call, saying it must be signed in again.
    /// </summary>
    public Task<ConnectorSession> OpenAsync(Credentials credentials, CancellationToken cancellationToken) => OpenAsync(credentials, renew: true, cancellationToken);

    private async Task<ConnectorSession> OpenAsync(Credentials credentials, bool renew, CancellationToken cancellationToken)
    {
        if (Definition.TokenIssuer is { } issuer && string.IsNullOrWhiteSpace(credentials.GetField(Definition.TokenField)))
            return Session(credentials, await IssuedTokenAsync(issuer, credentials, cancellationToken).ConfigureAwait(false));

        // A connection being tried is not saved yet: its token is not renewed, nothing is written.
        if (renew && Definition.TokenRenewal is { } renewal && !string.IsNullOrEmpty(credentials.Id))
            credentials = await RenewedAsync(credentials, renewal, cancellationToken).ConfigureAwait(false);

        if (OAuthConnections.ProviderOf(credentials) is null)
            return Definition.FindBaseUrl is null ? Open(credentials) : await FoundAsync(credentials, Open(credentials).Token, cancellationToken).ConfigureAwait(false);

        string token;
        try
        {
            token = await new OAuthConnections(_credentialsService, _httpClientFactory, _configuration ?? EmptyConfiguration).AccessTokenAsync(credentials, cancellationToken).ConfigureAwait(false);
        }
        catch (OAuthException refused)
        {
            throw new ConnectorException(refused.Message);
        }

        return Definition.FindBaseUrl is null ? Session(credentials, token) : await FoundAsync(credentials, token, cancellationToken).ConfigureAwait(false);
    }

    // One renewal at a time for a connection; after a refusal (a token renewed less than a day ago), the next try an hour later.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> Renewing = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTimeOffset> NextRenewal = new();

    private async Task<Credentials> RenewedAsync(Credentials credentials, ConnectorTokenRenewal renewal, CancellationToken cancellationToken)
    {
        bool Due(Credentials connection) =>
            !(DateTimeOffset.TryParse(connection.GetField(ConnectorTokenRenewal.RenewedAtField), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset at) && DateTimeOffset.UtcNow - at < renewal.After)
            && !(NextRenewal.TryGetValue(connection.Id, out DateTimeOffset next) && next > DateTimeOffset.UtcNow);

        if (!Due(credentials))
            return credentials;
        SemaphoreSlim gate = Renewing.GetOrAdd(credentials.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another call may have renewed it while this one waited.
            Credentials current = await _credentialsService.GetByIdAsync(credentials.Id, cancellationToken).ConfigureAwait(false) ?? credentials;
            if (!Due(current) || current.GetField(Definition.TokenField)?.Trim() is not { Length: > 0 } token)
                return current;
            Dictionary<string, string> fields = new(StringComparer.OrdinalIgnoreCase);
            foreach (string name in Definition.SessionFields)
            {
                if (current.GetField(name)?.Trim() is { Length: > 0 } value)
                    fields[name] = value;
            }

            string renewed;
            try
            {
                renewed = await renewal.Renew(new ConnectorTokenRenewalRequest(BaseUrlOf(current), token, fields, _httpClientFactory.CreateClient(UnloggedHttpClient.Name)), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is ConnectorException or HttpRequestException or TaskCanceledException && !cancellationToken.IsCancellationRequested)
            {
                // The token in hand is still good until it ends: used as it is, renewed later.
                NextRenewal[current.Id] = DateTimeOffset.UtcNow.AddHours(1);
                Logger.LogInformation("{Service}: the token of connection {Connection} was not renewed this time: {Reason}", Definition.DisplayName, current.Id, ex.Message);
                return current;
            }

            List<CredentialsField> written = [.. current.Fields.Where(f => !string.Equals(f.Key, Definition.TokenField, StringComparison.OrdinalIgnoreCase) && !string.Equals(f.Key, ConnectorTokenRenewal.RenewedAtField, StringComparison.OrdinalIgnoreCase))];
            written.Add(new CredentialsField { Key = Definition.TokenField, Value = renewed });
            written.Add(new CredentialsField { Key = ConnectorTokenRenewal.RenewedAtField, Value = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture) });
            return await _credentialsService.UpdateAsync(current.Id, current.Name, current.Description, written, cancellationToken).ConfigureAwait(false) ?? current;
        }
        finally
        {
            gate.Release();
        }
    }

    // By the token and the fields it was found with: a new token finds it again, at one call. Never written anywhere.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Found = new();

    private async Task<ConnectorSession> FoundAsync(Credentials credentials, string token, CancellationToken cancellationToken)
    {
        if (_configuration?[$"Connectors:{Definition.Id}:BaseUrl"] is { Length: > 0 })
            return Session(credentials, token);
        ConnectorBaseUrlFinder finder = Definition.FindBaseUrl!;
        Dictionary<string, string> fields = new(StringComparer.OrdinalIgnoreCase);
        foreach (string name in finder.Fields)
        {
            if (credentials.GetField(name)?.Trim() is { Length: > 0 } value)
                fields[name] = value;
        }

        string key = Definition.Id + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', fields.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key}={f.Value}").Prepend(token)))));
        if (!Found.TryGetValue(key, out string? baseUrl))
        {
            baseUrl = await finder.Find(new ConnectorBaseUrlRequest(token, fields, _httpClientFactory.CreateClient(UnloggedHttpClient.Name)), cancellationToken).ConfigureAwait(false);
            if (!ConnectorBaseUrlFinder.IsOwn(baseUrl, finder.Hosts))
                throw new ConnectorException($"{Definition.DisplayName} gave an address that is not its own: {baseUrl}.");
            Found[key] = baseUrl;
        }

        return Session(credentials, token, baseUrl);
    }

    private static readonly IConfiguration EmptyConfiguration = new ConfigurationBuilder().Build();

    // By the address and the fields they were given for: a changed secret asks a new one. Never written anywhere.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, ConnectorIssuedToken> Issued = new();

    private async Task<string> IssuedTokenAsync(ConnectorTokenIssuer issuer, Credentials credentials, CancellationToken cancellationToken)
    {
        string baseUrl = BaseUrlOf(credentials);
        Dictionary<string, string> fields = new(StringComparer.OrdinalIgnoreCase);
        foreach (string name in issuer.Fields)
        {
            if (credentials.GetField(name)?.Trim() is { Length: > 0 } value)
                fields[name] = value;
        }

        string key = Definition.Id + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|', fields.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key}={f.Value}").Prepend(baseUrl)))));
        if (Issued.TryGetValue(key, out ConnectorIssuedToken? kept) && kept.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(5))
            return kept.Token;

        ConnectorIssuedToken issued = await issuer.Issue(new ConnectorTokenRequest(baseUrl, fields, _httpClientFactory.CreateClient(UnloggedHttpClient.Name)), cancellationToken).ConfigureAwait(false);
        Issued[key] = issued;
        return issued.Token;
    }

    private string BaseUrlOf(Credentials credentials) =>
        _configuration?[$"Connectors:{Definition.Id}:BaseUrl"] is { Length: > 0 } standIn
            ? standIn
            : Definition.Site is { } site ? site.AddressOf(credentials.GetField(site.Field), Definition.DisplayName)
            : Definition.Region is { } region ? region.AddressOf(credentials.GetField(region.Field), Definition.DisplayName)
            : Definition.BaseUrl;

    public ConnectorSession Open(Credentials credentials)
    {
        string token = credentials.GetField(Definition.TokenField)?.Trim() is { Length: > 0 } found ? found : throw new ConnectorException($"The {Definition.DisplayName} connection has no token.");
        return Session(credentials, token);
    }

    private ConnectorSession Session(Credentials credentials, string token, string? foundBaseUrl = null)
    {
        // A stand-in for tests is set on the server only. A connection only names its own site, never the rest of the address.
        string baseUrl = foundBaseUrl ?? BaseUrlOf(credentials);
        // A site at its owner's own address is reached through the public network only: never the instance's own network.
        bool ownHost = Definition.Site?.AnyHost == true && _configuration?[$"Connectors:{Definition.Id}:BaseUrl"] is not { Length: > 0 };
        HttpClient http = ownHost ? _httpClientFactory.CreateClient(PublicNetwork.HttpClientName)
            : Definition.Auth.SecretInAddress ? _httpClientFactory.CreateClient(UnloggedHttpClient.Name)
            : _httpClientFactory.CreateClient();
        Dictionary<string, string> fields = new(StringComparer.OrdinalIgnoreCase);
        foreach (string name in (Definition.Auth.Query?.Values ?? []).Append(Definition.Auth.BasicUserField).Append(Definition.Auth.PairUserField).OfType<string>())
        {
            fields[name] = credentials.GetField(name)?.Trim() is { Length: > 0 } value ? value : throw new ConnectorException($"The {Definition.DisplayName} connection has no {name}.");
        }

        foreach (string name in Definition.FieldHeaders.Values.Concat(Definition.FieldQueries.Values))
        {
            if (credentials.GetField(name)?.Trim() is { Length: > 0 } value)
                fields[name] = value;
        }

        foreach (string name in (Definition.TokenIssuer?.Fields ?? []).Concat(Definition.FindBaseUrl?.Fields ?? []).Concat(Definition.SessionFields))
        {
            if (credentials.GetField(name)?.Trim() is { Length: > 0 } value)
                fields[name] = value;
        }

        return new ConnectorSession(Definition, http, _httpClientFactory.CreateClient(PublicNetwork.HttpClientName), baseUrl.TrimEnd('/'), token, Logger, fields);
    }

    /// <summary>Tries the connection and says what is wrong. Nothing is changed at the service.</summary>
    public async Task<ConnectorTestResult> TestAsync(Credentials credentials, CancellationToken cancellationToken)
    {
        try
        {
            ConnectorSession session = await OpenAsync(credentials, renew: false, cancellationToken).ConfigureAwait(false);
            ConnectorSessionTest test = Definition.ConnectionTest;
            // A test may name a field of the connection in its path ({website_id}): the session holds it.
            string path = System.Text.RegularExpressions.Regex.Replace(test.Path, @"\{([a-z_]+)\}", m => Uri.EscapeDataString(session.FieldOrNull(m.Groups[1].Value) ?? throw new ConnectorException($"The {Definition.DisplayName} connection has no {m.Groups[1].Value}.")));
            JsonNode? answer = await session.SendAsync(test.Body is null && !test.Post ? HttpMethod.Get : HttpMethod.Post, path, null, test.Body?.DeepClone().AsObject(), retryAll: true, cancellationToken).ConfigureAwait(false);
            return new ConnectorTestResult("valid", Definition.ConnectionTest.Describe(answer));
        }
        catch (ConnectorException ex)
        {
            return new ConnectorTestResult("invalid", ex.Message);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or WebRequestDebugException)
        {
            return new ConnectorTestResult("error", $"{Definition.DisplayName} could not be reached. Try again in a moment.");
        }
    }

    /// <summary>Reads a live list. A page is enough to choose from: past it, the value is typed.</summary>
    public async Task<ConnectorListResult> ListAsync(ConnectorList list, string credentialsId, string? dependsOn, string? search, CancellationToken cancellationToken)
    {
        ConnectorSession session = await OpenAsync(credentialsId, cancellationToken).ConfigureAwait(false);
        string path = list.DependsOn is { } name ? list.Path.Replace($"{{{name}}}", Uri.EscapeDataString(dependsOn ?? string.Empty), StringComparison.Ordinal) : list.Path;
        Dictionary<string, string> query = new(list.Query);
        JsonObject? body = list.Body?.DeepClone().AsObject();
        ConnectorOutcome page = await session.PaginateAsync(list.Method, path, query, body, list.Pagination, ConnectorListResult.MaxItems, retryAll: true, cancellationToken).ConfigureAwait(false);

        List<ConnectorListItem> items = [];
        foreach (JsonNode? item in page.Result?.AsArray() ?? [])
        {
            if (item is not null && ConnectorJson.Text(ConnectorJson.Read(item, list.ValuePath)) is { Length: > 0 } value)
            {
                items.Add(new ConnectorListItem(value, list.Label(item) ?? value));
            }
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            items = items.Where(i => i.Label.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        }

        return new ConnectorListResult(items, page.HasMore);
    }

    /// <summary>Runs one operation, for the step and for the agent tool alike.</summary>
    public static async Task<ConnectorOutcome> RunAsync(ConnectorCall call, CancellationToken cancellationToken)
    {
        ConnectorOperation operation = call.Operation;
        if (operation.Run is not null)
        {
            return await operation.Run(call, cancellationToken).ConfigureAwait(false);
        }

        call.Inputs.CheckRequired();
        (string path, Dictionary<string, string> query, JsonObject? body) = call.Inputs.Place(operation.Path);
        if (operation.ShapeBody is not null)
        {
            body = operation.ShapeBody(call, body ?? []);
        }

        if (operation.Attachments is { } attachments)
        {
            var files = await call.Inputs.AttachmentsAsync(attachments.Field, attachments.MostBytes, call.Session.ServiceName, cancellationToken).ConfigureAwait(false);
            if (files.Count > 0)
                attachments.Place(body ??= [], files);
        }

        if (operation.Pagination is { } pagination)
        {
            int limit = call.Inputs.All ? int.MaxValue : Math.Max(call.Inputs.Limit, 1);
            return await call.Session.PaginateAsync(operation.Method, path, query, body, pagination, limit, operation.Reads, cancellationToken).ConfigureAwait(false);
        }

        JsonNode? answer = await call.Session.SendAsync(operation.Method, path, query, body, operation.Reads, cancellationToken).ConfigureAwait(false);
        return new ConnectorOutcome(ConnectorJson.Read(answer, operation.ResultPath)?.DeepClone(), 1);
    }
}

public sealed record ConnectorTestResult(string Status, string Message);

public sealed record ConnectorListItem(string Value, string Label);

public sealed record ConnectorListResult(IReadOnlyList<ConnectorListItem> Items, bool HasMore)
{
    public const int MaxItems = 500;
}

/// <summary>Calls to one application with one token, inside its service: retries, the provider's failures said in plain words, and pagination.</summary>
public sealed class ConnectorSession
{
    private const long MaxFileBytes = 100L * 1024 * 1024;

    private readonly ConnectorDefinition _definition;
    private readonly HttpClient _http;
    private readonly HttpClient _publicHttp;
    private readonly string _baseUrl;
    private readonly string _token;
    private readonly ILogger _logger;

    // The connection's other secrets the calls need: Jira's email, Trello's key.
    private readonly IReadOnlyDictionary<string, string> _fields;

    /// <summary>The service's name, as a person reads it: SendGrid.</summary>
    public string ServiceName => _definition.DisplayName;

    internal ConnectorSession(ConnectorDefinition definition, HttpClient http, HttpClient publicHttp, string baseUrl, string token, ILogger logger, IReadOnlyDictionary<string, string>? fields = null)
    {
        _definition = definition;
        _http = http;
        _publicHttp = publicHttp;
        _baseUrl = baseUrl;
        _token = token;
        _logger = logger;
        _fields = fields ?? new Dictionary<string, string>();
    }

    public static ConnectorSession ForTests(ConnectorDefinition definition, HttpClient http, string baseUrl, string token, ILogger logger, IReadOnlyDictionary<string, string>? fields = null) =>
        new(definition, http, http, baseUrl, token, logger, fields);

    private string Field(string name) => _fields.TryGetValue(name, out string? value) ? value : throw new ConnectorException($"The {_definition.DisplayName} connection has no {name}.");

    /// <summary>A field of the connection the session was given (see <see cref="ConnectorTokenIssuer.Fields"/> and <see cref="ConnectorDefinition.SessionFields"/>), or null.</summary>
    internal string? FieldOrNull(string name) => _fields.TryGetValue(name, out string? value) ? value : null;

    /// <summary>The connection's token, for a trigger whose service signs with it (Twilio's Auth Token). Kept encrypted, never logged.</summary>
    internal string Token => _token;

    /// <param name="retryAll">Reads are tried again on any passing failure. Anything else only when the service said it did not take the call in.</param>
    public async Task<JsonNode?> SendAsync(HttpMethod method, string path, IReadOnlyDictionary<string, string>? query, JsonObject? body, bool retryAll, CancellationToken cancellationToken)
    {
        string? content = body?.ToJsonString();
        List<KeyValuePair<string, string>>? form = body is not null && _definition.BodyFormat == ConnectorBodyFormat.Form ? ConnectorForm.Flatten(body) : null;
        Func<HttpContent?> make = () => form is not null ? new FormUrlEncodedContent(form) : content is not null ? Json(content) : null;
        using HttpResponseMessage response = await SendRawAsync(method, path, query, make, retryAll, cancellationToken).ConfigureAwait(false);
        return Read(await Reply(response, cancellationToken).ConfigureAwait(false));
    }

    // StringContent would add "; charset=utf-8", which a vendor media type (Contentful's) may refuse: UTF-8 is JSON's own.
    private HttpContent Json(string content)
    {
        ByteArrayContent json = new(Encoding.UTF8.GetBytes(content));
        json.Headers.ContentType = new MediaTypeHeaderValue(_definition.JsonMediaType);
        if (_definition.JsonMediaType == "application/json")
            json.Headers.ContentType.CharSet = "utf-8";
        return json;
    }

    /// <summary>As the other SendAsync, with headers of this call only (Axonaut's page, Supabase's Prefer), and any JSON as its body: an array of rows.</summary>
    public async Task<JsonNode?> SendAsync(HttpMethod method, string path, IReadOnlyDictionary<string, string>? query, JsonNode? body, IReadOnlyDictionary<string, string> headers, bool retryAll, CancellationToken cancellationToken)
    {
        string? content = body?.ToJsonString();
        using HttpResponseMessage response = await SendRawAsync(method, path, query, () => content is not null ? Json(content) : null, retryAll, cancellationToken, headers).ConfigureAwait(false);
        return Read(await Reply(response, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>As SendAsync, with one header of the answer: a service that names what it made only there (LinkedIn's x-restli-id).</summary>
    public async Task<(JsonNode? Json, string? Header)> SendReadingHeaderAsync(HttpMethod method, string path, IReadOnlyDictionary<string, string>? query, JsonObject? body, string header, bool retryAll, CancellationToken cancellationToken)
    {
        string? content = body?.ToJsonString();
        using HttpResponseMessage response = await SendRawAsync(method, path, query, () => content is not null ? Json(content) : null, retryAll, cancellationToken).ConfigureAwait(false);
        string? value = response.Headers.TryGetValues(header, out IEnumerable<string>? values) ? values.FirstOrDefault() : null;
        return (Read(await Reply(response, cancellationToken).ConfigureAwait(false)), value);
    }

    /// <summary>A body that is not JSON (a file with its description, for Google Drive), made anew for each try; the answer read as JSON.</summary>
    public async Task<JsonNode?> SendContentAsync(HttpMethod method, string path, IReadOnlyDictionary<string, string>? query, Func<HttpContent> content, bool retryAll, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendRawAsync(method, path, query, content, retryAll, cancellationToken).ConfigureAwait(false);
        return Read(await Reply(response, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// An answer that is a file's content, as bytes, up to <paramref name="maxBytes"/>, for any method and body (Dropbox's download is
    /// a POST that names the file in a header). A failure is said as for any call.
    /// </summary>
    public async Task<byte[]> ReadContentAsync(HttpMethod method, string path, IReadOnlyDictionary<string, string>? query, Func<HttpContent?> content, long maxBytes, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendRawAsync(method, path, query, content, retryAll: true, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            _ = Read(await Reply(response, cancellationToken).ConfigureAwait(false));
        }

        if (response.Content.Headers.ContentLength > maxBytes)
        {
            throw new ConnectorException($"This file is larger than {maxBytes / (1024 * 1024)} MB: too large to read.");
        }

        byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return bytes.Length <= maxBytes ? bytes : throw new ConnectorException($"This file is larger than {maxBytes / (1024 * 1024)} MB: too large to read.");
    }

    /// <summary>An answer that is a file's content, read as text, up to <paramref name="maxBytes"/>. A failure is said as for any call.</summary>
    public async Task<string> ReadTextAsync(string path, IReadOnlyDictionary<string, string>? query, long maxBytes, CancellationToken cancellationToken)
    {
        using HttpResponseMessage response = await SendRawAsync(HttpMethod.Get, path, query, () => null, retryAll: true, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            _ = Read(await Reply(response, cancellationToken).ConfigureAwait(false));
        }

        if (response.Content.Headers.ContentLength > maxBytes)
        {
            throw new ConnectorException($"This file is larger than {maxBytes / (1024 * 1024)} MB: too large to read as text.");
        }

        byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return bytes.Length <= maxBytes ? Encoding.UTF8.GetString(bytes) : throw new ConnectorException($"This file is larger than {maxBytes / (1024 * 1024)} MB: too large to read as text.");
    }

    private async Task<HttpResponseMessage> SendRawAsync(HttpMethod method, string path, IReadOnlyDictionary<string, string>? query, Func<HttpContent?> content, bool retryAll, CancellationToken cancellationToken, IReadOnlyDictionary<string, string>? callHeaders = null)
    {
        string address = Address(path, query);
        return (await WebRateLimiting.SendAsync(
            _http,
            () =>
            {
                HttpRequestMessage request = new(method, address);
                ConnectorAuth auth = _definition.Auth;
                if (auth.BasicUserField is { } user)
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{Field(user)}{auth.BasicUserSuffix}:{_token}")));
                }
                else if (auth.BasicFixedUser is { } fixedUser)
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{fixedUser}:{_token}")));
                }
                else if (auth.BasicPassword is { } password)
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_token}:{password}")));
                }
                else if (auth.Query is { Count: > 0 })
                {
                    // In the address, written by Address.
                }
                else if (auth.Header is { } header)
                {
                    request.Headers.TryAddWithoutValidation(header, auth.PairUserField is { } pair ? $"{Field(pair)}:{_token}" : auth.ValuePrefix + _token);
                }
                else if (auth.Scheme is { } scheme)
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue(scheme, _token);
                }

                foreach ((string name, string value) in _definition.Headers)
                {
                    request.Headers.TryAddWithoutValidation(name, value);
                }

                foreach ((string name, string field) in _definition.FieldHeaders)
                {
                    if (FieldOrNull(field) is { } value)
                        request.Headers.TryAddWithoutValidation(name, value);
                }

                foreach ((string name, string value) in _definition.HeadersFor?.Invoke(method, path) ?? new Dictionary<string, string>())
                {
                    request.Headers.TryAddWithoutValidation(name, value);
                }

                foreach ((string name, string value) in callHeaders ?? new Dictionary<string, string>())
                {
                    request.Headers.TryAddWithoutValidation(name, value);
                }

                request.Content = content();
                return request;
            },
            WebRateLimitProfile.Medium,
            _logger,
            kind: "connector",
            provider: _definition.Id,
            cancellationToken,
            onlyWhenNotTakenIn: !retryAll
        ).ConfigureAwait(false)).Response;
    }

    /// <summary>Sends bytes to an address the service gave. No token goes with them: the address is the permission.</summary>
    public async Task UploadAsync(string address, byte[] bytes, CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, address) { Content = new ByteArrayContent(bytes) };
        using HttpResponseMessage response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new ConnectorException($"{_definition.DisplayName} refused the file (HTTP {(int)response.StatusCode}).", (int)response.StatusCode);
        }
    }

    /// <summary>
    /// Posts a form to a public address that is not the service's API (a WebSub hub), with no token: the form is the whole request.
    /// Never the local machine or a private network.
    /// </summary>
    public async Task PostFormAsync(string address, IReadOnlyDictionary<string, string> form, CancellationToken cancellationToken)
    {
        Uri at = new(address);
        if (PublicNetwork.Precheck(at) is { } refused)
        {
            throw new ConnectorException(refused);
        }

        using HttpResponseMessage response = await _publicHttp.PostAsync(at, new FormUrlEncodedContent(form), cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            string said = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            throw new ConnectorException($"{at.Host} refused the request (HTTP {(int)response.StatusCode}){(said.Length is > 0 and < 300 ? $": {said.Trim()}" : string.Empty)}.", (int)response.StatusCode);
        }
    }

    /// <summary>Fetches a file from a public address, for an operation that sends one on. Never the local machine or a private network.</summary>
    public async Task<byte[]> DownloadAsync(string address, CancellationToken cancellationToken)
    {
        // A file's address often leads to its storage (Zoom's recordings): up to five redirects, each one to the public web only.
        Uri at = new(address);
        HttpResponseMessage response = await _publicHttp.GetAsync(at, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        for (int hops = 0; (int)response.StatusCode is >= 300 and < 400 && response.Headers.Location is { } next && hops < 5; hops++)
        {
            at = next.IsAbsoluteUri ? next : new Uri(at, next);
            response.Dispose();
            if (PublicNetwork.Precheck(at) is { } refused)
            {
                throw new ConnectorException(refused);
            }

            response = await _publicHttp.GetAsync(at, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        }

        using HttpResponseMessage _ = response;
        if (!response.IsSuccessStatusCode)
        {
            throw new ConnectorException($"The file could not be fetched (HTTP {(int)response.StatusCode}).", (int)response.StatusCode);
        }

        if (response.Content.Headers.ContentLength > MaxFileBytes)
        {
            throw new ConnectorException("This file is too large to send.");
        }

        byte[] bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        return bytes.Length <= MaxFileBytes ? bytes : throw new ConnectorException("This file is too large to send.");
    }

    /// <summary>Follows the pages up to <paramref name="limit"/> items, or what the service can give.</summary>
    public async Task<ConnectorOutcome> PaginateAsync(HttpMethod method, string path, Dictionary<string, string> query, JsonObject? body, ConnectorPagination pagination, int limit, bool retryAll, CancellationToken cancellationToken)
    {
        JsonArray items = [];
        int wanted = Math.Min(limit, pagination.MaxItems);
        string? cursor = null;
        int pages = 0;
        while (true)
        {
            int size = Math.Min(pagination.PageSize, wanted - items.Count);
            if (pagination.InBody)
            {
                body ??= [];
                body[pagination.PageSizeParam] = size;
                if (cursor is not null)
                {
                    body[pagination.CursorParam] = cursor;
                }
            }
            else
            {
                // No size parameter: the service sets its pages itself, and some refuse a parameter they do not know.
                if (pagination.PageSizeParam.Length > 0)
                {
                    query[pagination.PageSizeParam] = size.ToString(System.Globalization.CultureInfo.InvariantCulture);
                }

                if (cursor is not null)
                {
                    query[pagination.CursorParam] = cursor;
                }
            }

            JsonNode? page = await SendAsync(method, path, query, body, retryAll, cancellationToken).ConfigureAwait(false);
            JsonArray found = ConnectorJson.Read(page, pagination.ItemsPath) as JsonArray ?? [];
            foreach (JsonNode? item in found)
            {
                items.Add(item?.DeepClone());
            }

            pages++;
            cursor = NextCursor(pagination, page, found, size, items.Count, pages);
            if (string.IsNullOrEmpty(cursor) || items.Count >= wanted)
            {
                return new ConnectorOutcome(items, items.Count, HasMore: !string.IsNullOrEmpty(cursor));
            }
        }
    }

    private static string? NextCursor(ConnectorPagination pagination, JsonNode? page, JsonArray found, int asked, int read, int pages)
    {
        if (pagination.Offset)
        {
            return found.Count < asked ? null : read.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (pagination.PageNumber)
        {
            return found.Count < asked ? null : (pagination.FromZero ? pages : pages + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (pagination.CursorFromLastItem is not { } field)
        {
            // Zendesk gives a cursor on its last page too, and says beside it that there is no more.
            if (pagination.HasMorePath is { } last && !(ConnectorJson.Read(page, last) is JsonValue hasMore && hasMore.TryGetValue(out bool any) && any))
            {
                return null;
            }

            return ConnectorJson.Text(ConnectorJson.Read(page, pagination.NextCursorPath));
        }

        bool more = pagination.HasMorePath is { } flag ? ConnectorJson.Read(page, flag) is JsonValue value && value.TryGetValue(out bool said) && said : found.Count >= asked;
        return more && found.Count > 0 ? ConnectorJson.Text(ConnectorJson.Read(found[^1], field)) : null;
    }

    private string Address(string path, IReadOnlyDictionary<string, string>? query)
    {
        string root = _definition.Auth.PathPrefix is { } prefix ? $"{_baseUrl}/{prefix}{_token}" : _baseUrl;
        // A whole address goes only to one the service names as its own.
        bool whole = path.StartsWith("https://", StringComparison.Ordinal);
        if (whole && !_definition.OtherBaseUrls.Any(b => path.StartsWith(b.TrimEnd('/') + "/", StringComparison.Ordinal)))
        {
            throw new ConnectorException($"{_definition.DisplayName} is not called at {new Uri(path).Host}.");
        }

        StringBuilder address = new(whole ? path : $"{root}/{path.TrimStart('/')}");
        char separator = path.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        IEnumerable<KeyValuePair<string, string>> secrets = (_definition.Auth.Query ?? new Dictionary<string, string>())
            .Select(p => new KeyValuePair<string, string>(p.Key, string.Equals(p.Value, _definition.TokenField, StringComparison.OrdinalIgnoreCase) ? _token : Field(p.Value)))
            .Concat(_definition.FieldQueries.Where(q => FieldOrNull(q.Value) is not null && !whole).Select(q => new KeyValuePair<string, string>(q.Key, FieldOrNull(q.Value)!)));
        foreach ((string name, string value) in (query ?? new Dictionary<string, string>()).Concat(secrets))
        {
            address.Append(separator).Append(Uri.EscapeDataString(name)).Append('=').Append(Uri.EscapeDataString(value));
            separator = '&';
        }

        return address.ToString();
    }

    private static async Task<ConnectorReply> Reply(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        JsonNode? json = null;
        try
        {
            json = text.Length > 0 ? JsonNode.Parse(text) : null;
        }
        catch (JsonException)
        {
            // Not JSON: a gateway's page. The status says what is known.
        }

        return new ConnectorReply((int)response.StatusCode, json, text, response.StatusCode == HttpStatusCode.TooManyRequests);
    }

    private JsonNode? Read(ConnectorReply reply)
    {
        if (_definition.Failure(reply) is { } failure)
        {
            throw new ConnectorException(failure, reply.Status);
        }

        return reply.Status is >= 200 and < 300 ? reply.Json : throw new ConnectorException(ConnectorJson.StatusMessage(_definition.DisplayName, reply), reply.Status);
    }
}

/// <summary>A JSON body as a form, the way Stripe reads one: objects and lists by brackets, metadata[plan]=pro, line_items[0][price]=….</summary>
public static class ConnectorForm
{
    public static List<KeyValuePair<string, string>> Flatten(JsonObject body)
    {
        List<KeyValuePair<string, string>> fields = [];
        foreach ((string name, JsonNode? value) in body)
        {
            Add(fields, name, value);
        }

        return fields;
    }

    private static void Add(List<KeyValuePair<string, string>> fields, string key, JsonNode? value)
    {
        switch (value)
        {
            case null:
                return;
            case JsonObject inner:
                foreach ((string name, JsonNode? item) in inner)
                {
                    Add(fields, $"{key}[{name}]", item);
                }

                return;
            case JsonArray list:
                for (int i = 0; i < list.Count; i++)
                {
                    Add(fields, $"{key}[{i}]", list[i]);
                }

                return;
            case JsonValue single when single.TryGetValue(out bool flag):
                fields.Add(new(key, flag ? "true" : "false"));
                return;
            default:
                fields.Add(new(key, ConnectorJson.Text(value) ?? value.ToJsonString()));
                return;
        }
    }
}

public static class ConnectorJson
{
    /// <summary>The value at a dotted path, or null.</summary>
    public static JsonNode? Read(JsonNode? node, string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return node;
        }

        foreach (string part in path.Split('.'))
        {
            node = (node as JsonObject)?[part];
        }

        return node;
    }

    /// <summary>The text as JSON, or null when it is not (a gateway's page).</summary>
    public static JsonNode? TryParse(string? text)
    {
        try
        {
            return string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static string? Text(JsonNode? node) =>
        node is JsonValue value ? (value.TryGetValue(out string? text) ? text : value.ToJsonString()) : null;

    /// <summary>Puts a value at a dotted path. Two objects meet by merging: custom properties join the named ones.</summary>
    public static void Write(JsonObject root, string path, JsonNode value)
    {
        string[] parts = path.Split('.');
        JsonObject at = root;
        foreach (string part in parts[..^1])
        {
            if (at[part] is not JsonObject next)
            {
                next = [];
                at[part] = next;
            }

            at = next;
        }

        string last = parts[^1];
        if (at[last] is JsonObject existing && value is JsonObject added)
        {
            foreach ((string name, JsonNode? item) in added.ToList())
            {
                existing[name] = item?.DeepClone();
            }
        }
        else
        {
            at[last] = value;
        }
    }

    /// <summary>What a status means when the service said nothing clearer.</summary>
    public static string StatusMessage(string service, ConnectorReply reply) =>
        reply.Status switch
        {
            401 => $"{service} refused the token. Check that it is complete and has not been revoked.",
            403 => $"{service} says this token is not allowed to do this. Add the missing permission, or use another token.",
            404 => $"{service} could not find this. Check the ID, and that the token can reach it.",
            429 => $"{service} is receiving too many requests from this token, even after waiting. Try again later.",
            >= 500 => $"{service} is failing right now (HTTP {reply.Status}). Try again later.",
            _ => $"{service} refused the request (HTTP {reply.Status}).",
        };
}
