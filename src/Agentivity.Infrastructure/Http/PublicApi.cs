using Agentivity.Infrastructure.Identity;
using Microsoft.AspNetCore.Builder;

namespace Agentivity.Infrastructure.Http;

/// <summary>
/// What the OpenAPI document of the instance says of a route (<c>/api/v1/openapi.json</c>). It describes the routes a program calls:
/// those opened to keys (<see cref="AppAccessMetadata"/>) and those said to be part of it (<see cref="InPublicApi"/>). The routes of
/// the Studio, of the administration and of the people only are left out of it.
/// </summary>
public static class PublicApi
{
    /// <summary>
    /// Puts the route in the OpenAPI document, though the keys do not reach it as such (the keys of a person, the address of a
    /// webhook). <paramref name="readsKey"/>: a public route that reads the key or the token it is given itself (a user token).
    /// </summary>
    public static TBuilder InPublicApi<TBuilder>(this TBuilder builder, bool readsKey = false)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(new PublicApiMetadata(readsKey));

    /// <summary>
    /// An example of what the route is sent (<paramref name="request"/>) and answers (<paramref name="response"/>, with
    /// <paramref name="status"/>), as JSON. A body the route reads itself, or answers without a type, is described from its example.
    /// <paramref name="open"/>: the body holds what its caller chooses (the columns of a row, the event of a webhook), and only
    /// the fields named there are always in it.
    /// </summary>
    public static TBuilder WithExamples<TBuilder>(this TBuilder builder, string? request = null, string? response = null, int status = 200, string[]? open = null)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(new ApiExampleMetadata(request, response, status, open));

    /// <summary>An error the route answers: its status, the code it gives, and when.</summary>
    public static TBuilder Fails<TBuilder>(this TBuilder builder, int status, string code, string when)
        where TBuilder : IEndpointConventionBuilder => builder.WithMetadata(new ApiErrorMetadata(status, code, when));
}

/// <summary>The route is in the OpenAPI document (see <see cref="PublicApi.InPublicApi"/>).</summary>
public sealed record PublicApiMetadata(bool ReadsKey = false);

/// <summary>Examples of a route's body and answer, as JSON (see <see cref="PublicApi.WithExamples"/>).</summary>
public sealed record ApiExampleMetadata(string? Request, string? Response, int Status, IReadOnlyList<string>? Open = null);

/// <summary>An error a route answers (see <see cref="PublicApi.Fails"/>).</summary>
public sealed record ApiErrorMetadata(int Status, string Code, string When);
