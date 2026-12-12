using System.Net;
using Agentivity.Infrastructure.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Agentivity.Host.Host;

/// <summary>
/// Which web pages a browser lets call the API (CORS), and, on an instance without sign-in, which pages and which addresses the
/// API answers at all. Calls made outside a browser are concerned only by the second.
/// <para>
/// <b>Without sign-in</b> (<see cref="EditionFeatures.Auth"/> off, Community): every request is made by the owner of the instance,
/// so a page of any site the person visits could read, change and delete their workflows and Data Tables, and start runs on
/// their AI keys. There, by default, only the pages of the instance itself (the Studio it serves) may call it: a request a
/// browser sends from another origin is refused (403), not only left unreadable. A page of another origin (a VibeApp on its own
/// domain, a sample on another port) is let in by naming its origin in <see cref="AllowedOriginsKey"/>
/// (<c>Cors__AllowedOrigins__0=https://app.example.com</c>); "*" lets any page in again, and says so in the log. Against a DNS
/// rebinding (a site whose name turns into 127.0.0.1), the API answers only the addresses of this machine (localhost,
/// 127.0.0.1, [::1]) unless <see cref="AllowedHostsKey"/> lists others ("*": any): to reach the instance from another machine
/// or through a tunnel, its name is listed there.
/// </para>
/// <para>
/// <b>With sign-in</b>: the session cookie is SameSite=Strict and a key is never sent by a page of
/// another site, so a page of any origin may call the API without credentials, unless <see cref="AllowedOriginsKey"/> narrows
/// it. Nothing is checked of the address.
/// </para>
/// <para>
/// <b>In development only</b> (the environment Development), the Studio runs on a server of its own (flutter run, another port of
/// the same machine): a page of this machine (localhost, 127.0.0.1, [::1]) is answered by name with credentials, so that its
/// session cookie is kept. No other environment ever answers with credentials.
/// </para>
/// </summary>
public static class ApiCors
{
    public const string PolicyName = "Api";

    /// <summary>The setting that lists the addresses whose pages may call the API.</summary>
    public const string AllowedOriginsKey = "Cors:AllowedOrigins";

    /// <summary>The setting that lists the names an instance without sign-in answers to (Host header); "*" for any.</summary>
    public const string AllowedHostsKey = "Cors:AllowedHosts";

    /// <summary>The header that says how many rows a search found, when its answer is one page of them.</summary>
    public const string TotalCountHeader = "X-Total-Count";

    /// <summary>The names of this machine, which an instance without sign-in answers by default.</summary>
    public static readonly IReadOnlyList<string> LocalHosts = ["localhost", "127.0.0.1", "[::1]"];

    public static IServiceCollection AddApiCors(this IServiceCollection services, IConfiguration configuration, bool development = false)
    {
        services.AddCors();
        services.TryAddSingleton(sp => new ApiAccessRules(configuration, sp.GetService<IEdition>() ?? new ConfiguredEdition(configuration), development));
        services.Replace(ServiceDescriptor.Singleton<ICorsPolicyProvider, ApiCorsPolicyProvider>());
        return services;
    }

    public static WebApplication UseApiCors(this WebApplication app)
    {
        var rules = app.Services.GetRequiredService<ApiAccessRules>();
        var logger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ApiCors));
        if (!rules.SignIn && rules.AnyOrigin)
            logger.LogWarning("{Key} lets the pages of any site call this instance, which has no sign-in: any site its user visits may read and change their workspace and run on their AI keys. List the origins that need it instead.", AllowedOriginsKey);
        if (!rules.SignIn && rules.AnyHost)
            logger.LogWarning("{Key} lets this instance, which has no sign-in, answer any name: a site that turns its name into this machine's address (DNS rebinding) may then use it. List the names it is reached by instead.", AllowedHostsKey);

        app.UseCors(PolicyName);
        if (!rules.SignIn)
            app.Use(async (context, next) =>
            {
                if (!rules.AllowsHost(context.Request.Host))
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    await context.Response.WriteAsJsonAsync(new { error = "host_not_allowed", message = $"This instance does not answer the name '{context.Request.Host.Host}'. Add it to {AllowedHostsKey} to reach it so." }, context.RequestAborted).ConfigureAwait(false);
                    return;
                }

                if (context.Request.Headers.Origin.ToString() is { Length: > 0 } origin && !ApiAccessRules.IsSameOrigin(origin, context.Request.Host) && !rules.AllowsCrossOrigin(origin))
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    await context.Response.WriteAsJsonAsync(new { error = "origin_not_allowed", message = $"Pages of {origin} may not call this instance. Add the origin to {AllowedOriginsKey} to let them." }, context.RequestAborted).ConfigureAwait(false);
                    return;
                }

                await next(context).ConfigureAwait(false);
            });
        return app;
    }
}

/// <summary>What <see cref="ApiCors"/> decides from the settings, the edition and the environment.</summary>
public sealed class ApiAccessRules
{
    private readonly string[] _origins;
    private readonly string[] _hosts;

    public ApiAccessRules(IConfiguration configuration, IEdition edition, bool development)
    {
        var origins = Listed(configuration, ApiCors.AllowedOriginsKey).Select(o => o.TrimEnd('/')).ToArray();
        _origins = [.. origins.Where(o => o != "*")];
        AnyOrigin = origins.Contains("*");
        var hosts = Listed(configuration, ApiCors.AllowedHostsKey).ToArray();
        _hosts = hosts.Length == 0 ? [.. ApiCors.LocalHosts.Select(Bare)] : [.. hosts.Where(h => h != "*").Select(Bare)];
        AnyHost = hosts.Contains("*");
        SignIn = edition.Has(EditionFeatures.Auth);
        Development = development;
    }

    /// <summary>Whether a person signs in to use the instance.</summary>
    public bool SignIn { get; }

    /// <summary>Whether the instance runs in the environment Development: the only one that answers a page with credentials.</summary>
    public bool Development { get; }

    /// <summary>Whether "*" is among the origins: any page may call.</summary>
    public bool AnyOrigin { get; }

    /// <summary>Whether "*" is among the names: an instance without sign-in answers any.</summary>
    public bool AnyHost { get; }

    /// <summary>The origins named, "*" left out.</summary>
    public IReadOnlyList<string> Origins => _origins;

    /// <summary>Whether a page of <paramref name="origin"/>, another than the instance's, may call the API.</summary>
    public bool AllowsCrossOrigin(string origin)
    {
        origin = origin.Trim().TrimEnd('/');
        return AnyOrigin
            || _origins.Contains(origin, StringComparer.OrdinalIgnoreCase)
            || (Development && IsLocalOrigin(origin))
            // With sign-in and nothing listed, any page, without credentials: a foreign page never sends the cookie nor a key.
            || (SignIn && _origins.Length == 0);
    }

    /// <summary>Whether the page of <paramref name="origin"/> is answered by name with its credentials: in development, a page of this machine.</summary>
    public bool WithCredentials(string origin) => Development && IsLocalOrigin(origin.Trim().TrimEnd('/'));

    /// <summary>Whether an instance without sign-in answers the name <paramref name="host"/>.</summary>
    public bool AllowsHost(HostString host) => AnyHost || !host.HasValue || _hosts.Contains(Bare(host.Host), StringComparer.OrdinalIgnoreCase);

    /// <summary>Whether <paramref name="origin"/> is the instance's own: same name and port as the request (its scheme may differ behind a proxy).</summary>
    public static bool IsSameOrigin(string origin, HostString host)
    {
        if (!host.HasValue || !Uri.TryCreate(origin, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https"))
            return false;
        var port = host.Port ?? (uri.Scheme == "https" ? 443 : 80);
        return string.Equals(Bare(uri.Host), Bare(host.Host), StringComparison.OrdinalIgnoreCase) && uri.Port == port;
    }

    /// <summary>Whether <paramref name="origin"/> is a page of this machine (localhost, 127.0.0.1, [::1]), whatever its port.</summary>
    public static bool IsLocalOrigin(string origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && uri.Scheme is ("http" or "https")
        && (string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(Bare(uri.Host), out var ip) && IPAddress.IsLoopback(ip)));

    private static IEnumerable<string> Listed(IConfiguration configuration, string key) =>
        (configuration.GetSection(key).Get<string[]>() ?? []).Select(o => o.Trim()).Where(o => o.Length > 0);

    // A name without the brackets of an IPv6 address, and without its port.
    private static string Bare(string host)
    {
        host = host.Trim();
        if (host.StartsWith('['))
            return host[1..(host.IndexOf(']') is > 0 and var end ? end : host.Length)];
        return host.Count(c => c == ':') == 1 ? host[..host.IndexOf(':')] : host;
    }
}

/// <summary>The CORS policy of each request, as <see cref="ApiAccessRules"/> decides it from the page's origin.</summary>
internal sealed class ApiCorsPolicyProvider(ApiAccessRules rules) : ICorsPolicyProvider
{
    private static readonly CorsPolicy None = Build(p => p.SetIsOriginAllowed(_ => false));
    private static readonly CorsPolicy Any = Build(p => p.AllowAnyOrigin());

    private readonly CorsPolicy _listed = Build(p => p.SetIsOriginAllowed(rules.AllowsCrossOrigin));

    // Only in development: the origin answered by name, with credentials.
    private readonly CorsPolicy _withCredentials = Build(p => p.SetIsOriginAllowed(rules.WithCredentials).AllowCredentials());

    public Task<CorsPolicy?> GetPolicyAsync(HttpContext context, string? policyName)
    {
        var origin = context.Request.Headers.Origin.ToString();
        CorsPolicy policy;
        if (origin.Length == 0)
            policy = None;
        else if (rules.WithCredentials(origin))
            policy = _withCredentials;
        else if (rules.AnyOrigin || (rules.SignIn && rules.Origins.Count == 0))
            policy = Any;
        else
            policy = _listed;
        return Task.FromResult<CorsPolicy?>(policy);
    }

    private static CorsPolicy Build(Action<CorsPolicyBuilder> origins)
    {
        // A page reads only the headers named here: the total a search of a Data Table found is one of them.
        var builder = new CorsPolicyBuilder().AllowAnyHeader().AllowAnyMethod().WithExposedHeaders(ApiCors.TotalCountHeader);
        origins(builder);
        return builder.Build();
    }
}
