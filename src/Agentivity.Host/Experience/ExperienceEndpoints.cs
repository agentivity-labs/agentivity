using System.Text.Json.Nodes;
using Agentivity.Infrastructure.Experience;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Identity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Agentivity.Host.Experience;

/// <summary>
/// One's own experience: what the person calling has seen and done in the Studio (see <see cref="ExperienceStates"/>). Only a person
/// reaches it, signed in or the owner of an instance without sign-in, and only their own: never a key, never someone else's.
/// Routes: /api/v1/experience/state
/// </summary>
public static class ExperienceEndpoints
{
    public static IEndpointRouteBuilder MapExperienceApi(this IEndpointRouteBuilder routes)
    {
        var v1 = routes.MapV1();

        v1.MapGet("/experience/state", async (HttpContext context, ExperienceStates states, CancellationToken ct) =>
                PersonOf(context) is { } person ? Results.Ok(Describe(await states.GetAsync(person, ct))) : NoPerson())
            .WithSummary("What one has seen and done in the Studio")
            .PeopleOnly()
            .AnyoneSignedIn();

        v1.MapPut("/experience/state/{key}", async (string key, ExperienceValueRequest request, HttpContext context, ExperienceStates states, TimeProvider time, CancellationToken ct) =>
                PersonOf(context) is { } person ? Results.Ok(Describe(await states.SetAsync(person, key, request.Value, time.GetUtcNow(), ct))) : NoPerson())
            .WithSummary("Note what one has seen or done in the Studio (onboarding.dismissed…)")
            .PeopleOnly()
            .AnyoneSignedIn();

        v1.MapDelete("/experience/state", async (string? prefix, HttpContext context, ExperienceStates states, TimeProvider time, CancellationToken ct) =>
                PersonOf(context) is { } person ? Results.Ok(Describe(await states.ForgetAsync(person, prefix, time.GetUtcNow(), ct))) : NoPerson())
            .WithSummary("Forget what one has seen and done (all of it, or the keys that start with prefix): the guide starts over")
            .PeopleOnly()
            .AnyoneSignedIn();

        return routes;
    }

    // A person signed in, or the owner of an instance without sign-in: their own experience. Anything else has none.
    private static string? PersonOf(HttpContext context) =>
        Caller.From(context.User) is { Kind: CallerKind.User or CallerKind.LocalOwner } caller ? caller.Id : null;

    private static IResult NoPerson() =>
        Results.Json(new { error = "no_person", message = "Only a person has an experience to keep." }, statusCode: StatusCodes.Status403Forbidden);

    private static object Describe(IReadOnlyDictionary<string, ExperienceValue> state) =>
        new { values = state.ToDictionary(e => e.Key, e => new { value = e.Value.Value, at = e.Value.At }) };
}

/// <summary>The value to keep under a key of one's experience: a string, a number or true/false.</summary>
public sealed record ExperienceValueRequest(JsonNode? Value);
