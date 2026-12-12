using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agentivity.Domain.Credentials;
using Agentivity.Infrastructure.Http;
using Microsoft.Extensions.Configuration;

namespace Agentivity.Infrastructure.Workflow.Services.CredentialsManagement.OAuth;

/// <summary>The fields of a connection made by signing in. The server fills them; only the client of an app of one's own is typed.</summary>
public static class OAuthFields
{
    public const string AccessToken = "access_token";
    public const string RefreshToken = "refresh_token";
    public const string ExpiresAt = "expires_at";
    public const string Scopes = "scopes";
    public const string Account = "account";
    public const string Status = "status";
    public const string ClientId = "client_id";
    public const string ClientSecret = "client_secret";

    /// <summary>The provider refused to renew the access (taken back, password changed): only signing in again gives it back.</summary>
    public const string ReconnectNeeded = "reconnect_needed";
}

/// <param name="TemplateId">The kind of connection to make (it names its provider).</param>
/// <param name="ConnectionId">The connection to sign in again, keeping its id: what uses it keeps working.</param>
/// <param name="Scopes">What it may do; null for all the provider offers. Never more than <see cref="OAuthProvider.OfferedScopes"/>.</param>
/// <param name="ClientId">The client of an app of one's own (with <paramref name="ClientSecret"/>), instead of Agentivity's.</param>
public sealed record OAuthStartRequest(string TemplateId, string? Name = null, string? ConnectionId = null, IReadOnlyList<string>? Scopes = null, string? ClientId = null, string? ClientSecret = null);

/// <summary>Where to send the person to sign in, and the state that follows their sign-in.</summary>
public sealed record OAuthStarted(string State, string AuthorizeUrl);

public enum OAuthSignInStatus
{
    Pending,
    Connected,
    Failed,
}

/// <summary>Where a sign-in stands: waiting for the person, connected (to <see cref="ConnectionId"/>), or failed (and why).</summary>
public sealed record OAuthSignIn(OAuthSignInStatus Status, string? ConnectionId, string? Error);

/// <summary>Why a connection could not be made or used: a code, and what to do in words.</summary>
public sealed class OAuthException(string code, string message, int httpStatus = 400) : Exception(message), IUserFacingError
{
    public int HttpStatus => httpStatus;
    public string Code => code;
    public string UserMessage => Message;
}

/// <summary>
/// Connections made by signing in at a provider (OAuth 2.0, authorization code with PKCE). The server makes the sign-in address,
/// receives the code, exchanges it with the client secret — which never leaves the server — and keeps the tokens as the secrets of
/// a connection. Before a call it gives a token that is still valid, renewing it once at a time; when the provider refuses to
/// renew it, the connection says it needs signing in again, and the call stops with that reason.
/// <para>
/// The app is the person's own, given with the connection, the one this installation is given (<c>OAuth:&lt;provider&gt;:ClientId</c>,
/// <c>ClientSecret</c>), or one a module offers (<see cref="IOAuthBroker"/>). The return address is
/// <c>OAuth:&lt;provider&gt;:RedirectUri</c> when set (a relay in front of the instance), the instance's own otherwise. A node builds
/// this with what its service already has: no registration needed.
/// </para>
/// </summary>
public sealed class OAuthConnections(CredentialsService credentials, IHttpClientFactory httpClientFactory, IConfiguration configuration, TimeProvider? clock = null, IOAuthBroker? broker = null)
{
    private IOAuthBroker? Broker => broker ?? OAuthBrokers.Current;

    private static readonly TimeSpan SignInLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan RenewBefore = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    // The sign-ins under way, by state: a state is used once, and forgotten ten minutes after it was made.
    private static readonly ConcurrentDictionary<string, PendingSignIn> SignIns = new(StringComparer.Ordinal);

    // One renewal at a time per connection: two calls at once must not each spend the renewal token (some providers rotate it).
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Renewals = new(StringComparer.Ordinal);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <summary>The provider of a connection made by signing in, or null for one whose fields are typed.</summary>
    public static OAuthProvider? ProviderOf(Credentials connection) => OAuthProviders.ById(CredentialsTemplateRegistry.Get(connection.TemplateId)?.OAuthProvider);

    /// <summary>Makes the sign-in address for <paramref name="request"/>. <paramref name="defaultRedirectUri"/> is the instance's own return address.</summary>
    public async Task<OAuthStarted> StartAsync(OAuthStartRequest request, string defaultRedirectUri, string? userId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var provider = OAuthProviders.ById(CredentialsTemplateRegistry.Get(request.TemplateId)?.OAuthProvider) ?? throw new OAuthException("oauth_kind_unknown", "This kind of connection is not made by signing in.");

        Credentials? existing = null;
        if (!string.IsNullOrWhiteSpace(request.ConnectionId))
        {
            existing = await credentials.GetByIdAsync(request.ConnectionId, cancellationToken).ConfigureAwait(false) ?? throw new OAuthException("credentials_not_found", "This connection could not be found.", 404);
            if (!string.Equals(existing.TemplateId, request.TemplateId, StringComparison.OrdinalIgnoreCase))
                throw new OAuthException("oauth_kind_mismatch", "This connection is of another type.");
        }

        var scopes = request.Scopes is { Count: > 0 } asked ? asked.Select(s => s.Trim()).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList() : [.. provider.OfferedScopes];
        if (scopes.FirstOrDefault(s => !provider.OfferedScopes.Contains(s, StringComparer.Ordinal)) is { } notOffered)
            throw new OAuthException("oauth_scope_not_offered", $"Agentivity does not request the '{notOffered}' access from {provider.DisplayName}.");

        var client = await ClientOfAsync(provider, request.ClientId, request.ClientSecret, existing, starting: true, cancellationToken).ConfigureAwait(false);
        var redirectUri = client.RedirectUri ?? (configuration[$"OAuth:{provider.Id}:RedirectUri"] is { Length: > 0 } relay ? relay : defaultRedirectUri);

        ForgetOldSignIns();
        // Through a broker's relay, the state may start with what tells the relay where to send the person back.
        var state = client.StatePrefix + RandomToken(32);
        var verifier = RandomToken(64);
        var query = new Dictionary<string, string>
        {
            ["response_type"] = "code",
            ["client_id"] = client.Id,
            ["redirect_uri"] = redirectUri,
            ["scope"] = string.Join(' ', provider.AccountScopes.Concat(scopes).Distinct(StringComparer.Ordinal)),
            ["state"] = state,
            ["code_challenge"] = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))),
            ["code_challenge_method"] = "S256",
        };
        foreach (var (key, value) in provider.AuthorizeParameters)
            query[key] = value;

        SignIns[state] = new PendingSignIn(provider, request.TemplateId, request.Name?.Trim(), existing?.Id, verifier, redirectUri, client, userId, _clock.GetUtcNow());
        return new OAuthStarted(state, provider.AuthorizeUrl + "?" + string.Join('&', query.Select(p => $"{Uri.EscapeDataString(p.Key)}={Uri.EscapeDataString(p.Value)}")));
    }

    /// <summary>
    /// Where the sign-in of <paramref name="state"/> stands, for the person who started it; null when there is none (unknown,
    /// older than ten minutes, or someone else's).
    /// </summary>
    public OAuthSignIn? Find(string state, string? userId) =>
        SignIns.TryGetValue(state, out var pending) && !Expired(pending) && string.Equals(pending.UserId, userId, StringComparison.Ordinal) ? pending.Describe() : null;

    /// <summary>
    /// What the provider sent back to the return address: the code (or the error) of the sign-in of <paramref name="state"/>. The code
    /// is exchanged and the connection saved; a state is only used once.
    /// </summary>
    public async Task<OAuthSignIn> CompleteAsync(string? state, string? code, string? error, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrEmpty(state) || !SignIns.TryGetValue(state, out var pending) || Expired(pending))
            throw new OAuthException("oauth_sign_in_unknown", "This sign-in is unknown or took more than ten minutes. Start again from Agentivity.");

        lock (pending)
        {
            if (pending.Status != OAuthSignInStatus.Pending || pending.Completing)
                return pending.Describe();
            pending.Completing = true;
        }

        try
        {
            if (!string.IsNullOrEmpty(error))
                throw new OAuthException("oauth_refused", error == "access_denied" ? $"You did not allow Agentivity to use your {pending.Provider.DisplayName} account." : $"{pending.Provider.DisplayName} did not complete the sign-in ({error}).");
            if (string.IsNullOrEmpty(code))
                throw new OAuthException("oauth_refused", $"{pending.Provider.DisplayName} did not complete the sign-in. Start again from Agentivity.");

            var tokens = await RequestTokensAsync(pending.Provider, pending.Client, new() { ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = pending.RedirectUri, ["code_verifier"] = pending.Verifier }, cancellationToken).ConfigureAwait(false);
            var account = await AccountAsync(pending.Provider, tokens.AccessToken, cancellationToken).ConfigureAwait(false);
            pending.Connected(await SaveAsync(pending, tokens, account, cancellationToken).ConfigureAwait(false));
        }
        catch (OAuthException refused)
        {
            pending.Failed(refused.Message);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The page that waits must not wait ten minutes for a sign-in that will not end.
            pending.Failed($"The {pending.Provider.DisplayName} connection could not be saved. Try again in a moment.");
            throw;
        }

        return pending.Describe();
    }

    /// <summary>
    /// A token the provider accepts now for <paramref name="connection"/>: the one kept while it is valid for more than a minute, a
    /// renewed one otherwise. Throws <c>oauth_reconnect_needed</c> when only signing in again can give access back.
    /// </summary>
    public async Task<string> AccessTokenAsync(Credentials connection, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var provider = ProviderOf(connection) ?? throw new OAuthException("oauth_kind_unknown", $"The connection '{connection.Name}' is not made by signing in.");
        if (Usable(connection, provider) is { } token)
            return token;

        var gate = Renewals.GetOrAdd(connection.Id, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another call may have renewed it while this one waited.
            var current = await credentials.GetByIdAsync(connection.Id, cancellationToken).ConfigureAwait(false) ?? throw new OAuthException("credentials_not_found", $"The connection '{connection.Name}' could not be found.", 404);
            if (Usable(current, provider) is { } renewed)
                return renewed;

            if (current.GetField(OAuthFields.RefreshToken) is not { Length: > 0 } refreshToken)
                throw await NeedsReconnectAsync(current, provider, cancellationToken).ConfigureAwait(false);

            OAuthTokens tokens;
            try
            {
                tokens = await RequestTokensAsync(provider, await ClientOfAsync(provider, null, null, current, starting: false, cancellationToken).ConfigureAwait(false), new() { ["grant_type"] = "refresh_token", ["refresh_token"] = refreshToken }, cancellationToken).ConfigureAwait(false);
            }
            catch (OAuthException refused) when (refused.Code == "oauth_grant_refused")
            {
                throw await NeedsReconnectAsync(current, provider, cancellationToken).ConfigureAwait(false);
            }

            await WriteAsync(current, current.Name, tokens with { RefreshToken = tokens.RefreshToken ?? refreshToken }, current.GetField(OAuthFields.Account), status: string.Empty, cancellationToken).ConfigureAwait(false);
            return tokens.AccessToken;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Takes the access back at the provider. False when it could not be told (the connection is deleted all the same).</summary>
    public async Task<bool> RevokeAsync(Credentials connection, CancellationToken cancellationToken = default)
    {
        if (ProviderOf(connection) is not { RevokeUrl: { } revokeUrl })
            return false;
        var token = connection.GetField(OAuthFields.RefreshToken) is { Length: > 0 } refresh ? refresh : connection.GetField(OAuthFields.AccessToken);
        if (string.IsNullOrEmpty(token))
            return false;

        try
        {
            using var client = Client();
            using var response = await client.PostAsync(revokeUrl, new FormUrlEncodedContent(new Dictionary<string, string> { ["token"] = token }), cancellationToken).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }

    private string? Usable(Credentials connection, OAuthProvider provider)
    {
        if (connection.GetField(OAuthFields.Status) == OAuthFields.ReconnectNeeded)
            throw ReconnectNeeded(connection, provider);
        return connection.GetField(OAuthFields.AccessToken) is { Length: > 0 } token
            && DateTimeOffset.TryParse(connection.GetField(OAuthFields.ExpiresAt), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind, out var expiresAt)
            && expiresAt - RenewBefore > _clock.GetUtcNow()
            ? token
            : null;
    }

    private async Task<OAuthException> NeedsReconnectAsync(Credentials connection, OAuthProvider provider, CancellationToken cancellationToken)
    {
        await WriteAsync(connection, connection.Name, null, connection.GetField(OAuthFields.Account), OAuthFields.ReconnectNeeded, cancellationToken).ConfigureAwait(false);
        return ReconnectNeeded(connection, provider);
    }

    private static OAuthException ReconnectNeeded(Credentials connection, OAuthProvider provider) =>
        new("oauth_reconnect_needed", $"The connection '{connection.Name}' has lost its access to {provider.DisplayName} (the access was removed, or the password changed). Open it in the Studio and sign in again.", 409);

    /// <summary>
    /// The app a connection is made with: one's own, the one this installation is given (<c>OAuth:&lt;provider&gt;:ClientId</c>), or
    /// the one of a broker (<see cref="IOAuthBroker"/>), which keeps its secret: the instance learns its public id, the return
    /// address and the start of its state when a sign-in starts, and has the broker exchange each code and renewal.
    /// </summary>
    private async Task<OAuthClient> ClientOfAsync(OAuthProvider provider, string? clientId, string? clientSecret, Credentials? existing, bool starting, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(clientId))
        {
            return string.IsNullOrWhiteSpace(clientSecret)
                ? throw new OAuthException("oauth_client_secret_missing", $"Enter the client secret of your {provider.DisplayName} app, together with its client ID.")
                : new OAuthClient(clientId.Trim(), clientSecret.Trim(), Own: true);
        }

        if (existing?.GetField(OAuthFields.ClientId) is { Length: > 0 } ownId && existing.GetField(OAuthFields.ClientSecret) is { Length: > 0 } ownSecret)
            return new OAuthClient(ownId, ownSecret, Own: true);

        if (configuration[$"OAuth:{provider.Id}:ClientId"] is { Length: > 0 } id && configuration[$"OAuth:{provider.Id}:ClientSecret"] is { Length: > 0 } secret)
            return new OAuthClient(id, secret, Own: false);

        if (Broker is not { } offered)
            throw new OAuthException("oauth_not_configured", $"This installation has no {provider.DisplayName} app. Enter the client ID and the client secret of your own {provider.DisplayName} app.");
        if (!starting)
            return new OAuthClient(string.Empty, string.Empty, Own: false, ViaBroker: true);

        var brokered = await offered.ClientAsync(provider, cancellationToken).ConfigureAwait(false)
            ?? throw new OAuthException("oauth_not_configured", $"This installation has no {provider.DisplayName} app. Enter the client ID and the client secret of your own {provider.DisplayName} app.");
        return new OAuthClient(brokered.ClientId, string.Empty, Own: false, ViaBroker: true, brokered.RedirectUri, brokered.StatePrefix);
    }

    private async Task<OAuthTokens> RequestTokensAsync(OAuthProvider provider, OAuthClient client, Dictionary<string, string> form, CancellationToken cancellationToken)
    {
        HttpResponseMessage response;
        if (client.ViaBroker)
        {
            // The broker adds its app and the return address: neither is known here.
            form.Remove("redirect_uri");
            response = await (Broker ?? throw new OAuthException("oauth_not_configured", $"This installation has no {provider.DisplayName} app.")).TokenAsync(provider, form, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            if (!provider.ClientInHeader)
            {
                form["client_id"] = client.Id;
                form["client_secret"] = client.Secret;
            }

            try
            {
                using var http = Client();
                using var request = new HttpRequestMessage(HttpMethod.Post, provider.TokenUrl) { Content = new FormUrlEncodedContent(form) };
                if (provider.ClientInHeader)
                    request.Headers.Authorization = new AuthenticationHeaderValue("Basic", Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"{client.Id}:{client.Secret}")));
                response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                throw new OAuthException("oauth_unreachable", $"{provider.DisplayName} could not be reached. Try again in a moment.", 502);
            }
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var document = Parse(body);
            var root = document?.RootElement;
            if (!response.IsSuccessStatusCode)
            {
                var error = Text(root, "error");
                // The grant itself is refused (taken back, expired, password changed): only signing in again helps. Anything else may pass.
                if (error is "invalid_grant" or "unauthorized_client")
                    throw new OAuthException("oauth_grant_refused", $"{provider.DisplayName} refused the access ({Text(root, "error_description") ?? error}).");
                throw new OAuthException("oauth_unreachable", $"{provider.DisplayName} did not give access ({Text(root, "error_description") ?? error ?? ((int)response.StatusCode).ToString(System.Globalization.CultureInfo.InvariantCulture)}). Try again in a moment.", 502);
            }

            var accessToken = Text(root, "access_token") ?? throw new OAuthException("oauth_unreachable", $"{provider.DisplayName} gave no access token.", 502);
            DateTimeOffset? expiresAt = root?.TryGetProperty("expires_in", out var lifetime) == true && lifetime.TryGetInt32(out var seconds) ? _clock.GetUtcNow().AddSeconds(seconds) : null;
            return new OAuthTokens(accessToken, Text(root, "refresh_token"), expiresAt, Text(root, "scope"));
        }
    }

    // The address of the account, to tell connections apart; none when the provider does not say.
    private async Task<string?> AccountAsync(OAuthProvider provider, string accessToken, CancellationToken cancellationToken)
    {
        try
        {
            using var http = Client();
            using var request = new HttpRequestMessage(HttpMethod.Get, provider.UserInfoUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                return null;
            using var document = Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            return Text(document?.RootElement, "email");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    private async Task<string> SaveAsync(PendingSignIn pending, OAuthTokens tokens, string? account, CancellationToken cancellationToken)
    {
        var existing = pending.ConnectionId is { } id ? await credentials.GetByIdAsync(id, cancellationToken).ConfigureAwait(false) : null;
        // A provider gives a renewal token only when consent is asked; without one, the connection would stop working within the hour.
        var refreshToken = tokens.RefreshToken ?? existing?.GetField(OAuthFields.RefreshToken);
        if (string.IsNullOrEmpty(refreshToken))
            throw new OAuthException("oauth_no_refresh_token", $"{pending.Provider.DisplayName} did not let Agentivity stay connected. Remove Agentivity from the apps connected to your {pending.Provider.DisplayName} account, then connect again.");

        var name = pending.Name is { Length: > 0 } given ? given : existing?.Name ?? (account is null ? pending.Provider.DisplayName : $"{pending.Provider.DisplayName} ({account})");
        var withClient = pending.Client.Own ? pending.Client : null;
        if (existing is not null)
        {
            await WriteAsync(existing, name, tokens with { RefreshToken = refreshToken }, account ?? existing.GetField(OAuthFields.Account), string.Empty, cancellationToken, withClient).ConfigureAwait(false);
            return existing.Id;
        }

        var made = await credentials.CreateAsync(name, pending.TemplateId, null, Fields(pending.TemplateId, null, tokens with { RefreshToken = refreshToken }, account, string.Empty, withClient), cancellationToken).ConfigureAwait(false);
        return made.Id;
    }

    // Every field is written, the others as they were: an update keeps only the fields it is given.
    private async Task WriteAsync(Credentials connection, string name, OAuthTokens? tokens, string? account, string status, CancellationToken cancellationToken, OAuthClient? ownClient = null) =>
        _ = await credentials.UpdateAsync(connection.Id, name, connection.Description, Fields(connection.TemplateId, connection, tokens, account, status, ownClient), cancellationToken).ConfigureAwait(false)
            ?? throw new OAuthException("credentials_not_found", $"The connection '{connection.Name}' could not be found.", 404);

    private static List<CredentialsField> Fields(string templateId, Credentials? kept, OAuthTokens? tokens, string? account, string status, OAuthClient? ownClient)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase) { [OAuthFields.Status] = status, [OAuthFields.Account] = account };
        if (tokens is not null)
        {
            values[OAuthFields.AccessToken] = tokens.AccessToken;
            values[OAuthFields.RefreshToken] = tokens.RefreshToken;
            values[OAuthFields.ExpiresAt] = tokens.ExpiresAt?.ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            if (tokens.Scope is { Length: > 0 } scope)
                values[OAuthFields.Scopes] = scope;
        }
        if (ownClient is not null)
        {
            values[OAuthFields.ClientId] = ownClient.Id;
            values[OAuthFields.ClientSecret] = ownClient.Secret;
        }

        var keys = (CredentialsTemplateRegistry.Get(templateId)?.Fields.Select(f => f.Key) ?? []).Concat(kept?.Fields.Select(f => f.Key) ?? []).Distinct(StringComparer.OrdinalIgnoreCase);
        return keys.Select(key => new CredentialsField { Key = key, Value = (values.TryGetValue(key, out var value) ? value : kept?.GetField(key)) ?? string.Empty }).ToList();
    }

    private bool Expired(PendingSignIn pending) => _clock.GetUtcNow() - pending.StartedAt > SignInLifetime;

    private void ForgetOldSignIns()
    {
        foreach (var (state, pending) in SignIns)
        {
            if (Expired(pending))
                SignIns.TryRemove(state, out _);
        }
    }

    private HttpClient Client()
    {
        var client = httpClientFactory.CreateClient();
        client.Timeout = Timeout;
        return client;
    }

    private static string RandomToken(int bytes) => Base64Url(RandomNumberGenerator.GetBytes(bytes));

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static JsonDocument? Parse(string body)
    {
        try
        {
            return JsonDocument.Parse(body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement? element, string name) =>
        element is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(name, out var found) && found.ValueKind == JsonValueKind.String && found.GetString() is { Length: > 0 } text ? text : null;

    // ViaBroker: the app of a broker (IOAuthBroker); its secret is only with the broker.
    private sealed record OAuthClient(string Id, string Secret, bool Own, bool ViaBroker = false, string? RedirectUri = null, string StatePrefix = "");

    private sealed record OAuthTokens(string AccessToken, string? RefreshToken, DateTimeOffset? ExpiresAt, string? Scope);

    private sealed class PendingSignIn(OAuthProvider provider, string templateId, string? name, string? connectionId, string verifier, string redirectUri, OAuthClient client, string? userId, DateTimeOffset startedAt)
    {
        public OAuthProvider Provider { get; } = provider;
        public string TemplateId { get; } = templateId;
        public string? Name { get; } = name;
        public string? ConnectionId { get; } = connectionId;
        public string Verifier { get; } = verifier;
        public string RedirectUri { get; } = redirectUri;
        public OAuthClient Client { get; } = client;
        public string? UserId { get; } = userId;
        public DateTimeOffset StartedAt { get; } = startedAt;

        public bool Completing { get; set; }
        public OAuthSignInStatus Status { get; private set; } = OAuthSignInStatus.Pending;
        private string? _connectionId;
        private string? _error;

        public void Connected(string connectionId)
        {
            _connectionId = connectionId;
            Status = OAuthSignInStatus.Connected;
        }

        public void Failed(string error)
        {
            _error = error;
            Status = OAuthSignInStatus.Failed;
        }

        public OAuthSignIn Describe() => new(Status, _connectionId, _error);
    }
}
