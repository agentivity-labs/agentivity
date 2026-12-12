using System.Net;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Identity;
using Agentivity.Infrastructure.Workflow.Services.CredentialsManagement.OAuth;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Agentivity.Host.Credentials;

/// <summary>
/// Connections made by signing in at a provider (<see cref="OAuthConnections"/>). The Studio asks for the sign-in address and opens
/// it in a window; the provider sends the person back to <c>/api/v1/oauth/callback</c>, where the server exchanges the code and keeps
/// the tokens; the Studio asks how the sign-in went until it is connected or failed. The tokens never reach the browser.
/// Routes: /api/v1/credentials/oauth/start, /api/v1/credentials/oauth/sign-ins/{state}, /api/v1/oauth/callback
/// </summary>
internal static class OAuthEndpoints
{
    public const string CallbackPath = "/oauth/callback";

    public static IEndpointRouteBuilder MapOAuthApi(this IEndpointRouteBuilder routes)
    {
        var v1 = routes.MapV1();

        v1.MapPost(
            "/credentials/oauth/start",
            async (StartOAuthRequest request, HttpContext context, OAuthConnections oauth, CancellationToken ct) =>
            {
                if (string.IsNullOrWhiteSpace(request.TemplateId))
                    return ApiEndpointHelpers.ApiValidationError(code: "oauth_kind_missing", userMessage: "Say which kind of connection to make.", detail: "templateId is required.");
                var started = await oauth.StartAsync(new OAuthStartRequest(request.TemplateId, request.Name, request.ConnectionId, request.Scopes, request.ClientId, request.ClientSecret), OwnCallback(context.Request), UserOf(context), ct);
                return Results.Ok(new { state = started.State, authorizeUrl = started.AuthorizeUrl });
            }
        )
            .WithSummary("Start a connection made by signing in at a provider: the address to open, and the state to follow it with");

        v1.MapGet(
            "/credentials/oauth/sign-ins/{state}",
            (string state, HttpContext context, OAuthConnections oauth) =>
                oauth.Find(state, UserOf(context)) is { } signIn
                    ? Results.Ok(new { status = signIn.Status.ToString().ToLowerInvariant(), connectionId = signIn.ConnectionId, error = signIn.Error })
                    : ApiEndpointHelpers.ApiNotFound(code: "oauth_sign_in_unknown", userMessage: "This sign-in is unknown or took more than ten minutes.", detail: $"No sign-in '{state}'.", context: new { state })
        )
            .WithSummary("How a sign-in at a provider went: pending, connected (with the connection) or failed (and why)");

        v1.MapGet(
            CallbackPath,
            async (string? state, string? code, string? error, OAuthConnections oauth, CancellationToken ct) =>
            {
                try
                {
                    var signIn = await oauth.CompleteAsync(state, code, error, ct);
                    return Page(signIn.Status == OAuthSignInStatus.Connected, signIn.Error);
                }
                catch (OAuthException unknown)
                {
                    return Page(false, unknown.Message);
                }
            }
        )
            .PublicRoute("The provider sends the person back here: the state names a sign-in a signed-in person started, used once, within ten minutes")
            .WithSummary("Where a provider sends a person back after they signed in");

        return routes;
    }

    // This instance's return address, as the provider must be given it: the one the Studio's API is reached at.
    // Behind a reverse proxy, the address people reach is the one it forwards, never the machine's: the provider must be given
    // that one.
    private static string OwnCallback(HttpRequest request)
    {
        var host = request.Headers["X-Forwarded-Host"].ToString().Split(',')[0].Trim() is { Length: > 0 } forwardedHost ? forwardedHost : request.Host.ToString();
        var scheme = request.Headers["X-Forwarded-Proto"].ToString().Split(',')[0].Trim() is { Length: > 0 } forwardedScheme ? forwardedScheme : request.Scheme;
        return $"{scheme}://{host}{request.PathBase}/api/v1{CallbackPath}";
    }

    private static string? UserOf(HttpContext context) => Caller.From(context.User)?.Id;

    // What the person sees in the window: it closes by itself when the connection is made; the Studio learns it by asking.
    private static IResult Page(bool connected, string? error)
    {
        var title = connected ? "Connected" : "Not connected";
        var message = connected ? "You can close this window and go back to Agentivity." : WebUtility.HtmlEncode(error ?? "The connection could not be made.") + " You can close this window.";
        var close = connected ? "<script>setTimeout(function () { window.close(); }, 800);</script>" : string.Empty;
        return Results.Content(
            $$"""
            <!doctype html>
            <html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{{title}} · Agentivity</title>
            <style>body{font-family:system-ui,sans-serif;max-width:32rem;margin:4rem auto;padding:0 1rem;color:#1b2430}h1{font-size:1.4rem}</style></head>
            <body><h1>{{title}}</h1><p>{{message}}</p>{{close}}</body></html>
            """,
            "text/html; charset=utf-8",
            statusCode: connected ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest
        );
    }
}

internal sealed record StartOAuthRequest(string? TemplateId, string? Name, string? ConnectionId, IReadOnlyList<string>? Scopes, string? ClientId, string? ClientSecret);
