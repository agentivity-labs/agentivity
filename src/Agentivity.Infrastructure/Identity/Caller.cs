using System.Security.Claims;

namespace Agentivity.Infrastructure.Identity;

/// <summary>Who a caller is.</summary>
public enum CallerKind
{
    /// <summary>The owner of an instance without sign-in (Community): every request is theirs, and they may do everything.</summary>
    LocalOwner,

    /// <summary>A person signed in.</summary>
    User,

    /// <summary>
    /// An API key: an access of its own, never a person (<see cref="Caller.Id"/> is the key). It does what its permissions say, in its
    /// space, on the Solutions it opens.
    /// </summary>
    ApiKey,

    /// <summary>
    /// A user of an App the instance declared, known to the App and not to the instance (its own accounts): <see cref="Caller.Id"/>
    /// is <c>app:&lt;app id&gt;:&lt;their id in the App&gt;</c>. The server of the App vouches for them with a short token.
    /// </summary>
    AppUser,

    /// <summary>Someone let in to help: it reads everything, in every space, and writes nothing.</summary>
    Support,
}

/// <summary>
/// Who makes a request. Every request has one: the platform asks what this caller may do, and never whether there is one.
/// </summary>
/// <param name="Id">Who it is: the id of the person, of the key, or <see cref="LocalOwnerId"/>.</param>
/// <param name="Kind">What kind of caller it is.</param>
/// <param name="Name">What to call it in a message or the journal.</param>
public sealed record Caller(string Id, CallerKind Kind, string Name)
{
    public const string LocalOwnerId = "local-owner";

    /// <summary>The owner of an instance without sign-in.</summary>
    public static Caller LocalOwner { get; } = new(LocalOwnerId, CallerKind.LocalOwner, "Owner");

    private const string KindClaim = "agentivity:caller-kind";

    /// <summary>
    /// Whether <paramref name="other"/> is the same one: the same person, the same key, the same user of the same key.
    /// </summary>
    public bool IsSameAs(Caller other) => Family == other.Family && string.Equals(Id, other.Id, StringComparison.Ordinal);

    // The people of the instance, the users of keys, the keys: never one taken for another, whatever their ids.
    private int Family => Kind switch { CallerKind.AppUser => 2, CallerKind.ApiKey => 3, _ => 0 };

    /// <summary>The id of a user of an App, as <see cref="Id"/> keeps it.</summary>
    public static string AppUserId(string appId, string userId) => $"app:{appId}:{userId}";

    /// <summary>The caller as the authentication of a request carries it.</summary>
    public ClaimsPrincipal ToPrincipal(string scheme) =>
        new(new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, Id), new Claim(ClaimTypes.Name, Name), new Claim(KindClaim, Kind.ToString())], scheme));

    /// <summary>The caller a request carries, or null when it was not authenticated.</summary>
    public static Caller? From(ClaimsPrincipal? principal)
    {
        if (principal?.Identity?.IsAuthenticated != true)
            return null;
        var id = principal.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(id) || !Enum.TryParse<CallerKind>(principal.FindFirstValue(KindClaim), out var kind))
            return null;
        return new Caller(id, kind, principal.FindFirstValue(ClaimTypes.Name) ?? id);
    }
}
