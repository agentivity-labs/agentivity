using System.Text.RegularExpressions;

namespace Agentivity.Infrastructure.Experience;

/// <summary>
/// The steps people take in the instance (a model connected, a Template imported, an execution that succeeded…), for a module that
/// keeps them (<see cref="IJourneySink"/>). Never what anyone wrote or ran: a name (<see cref="JourneyNames"/>), when, and short
/// properties. Without such a module, nothing is kept.
/// <para>
/// Noting never fails nor slows what it follows: <see cref="Note"/> returns at once.
/// </para>
/// </summary>
public static class Journey
{
    private static IJourneySink? _sink;

    /// <summary>Where the steps are noted from now on (null: nowhere).</summary>
    public static void Use(IJourneySink? sink) => _sink = sink;

    /// <summary>Notes <paramref name="name"/> now, with its <paramref name="properties"/>, done by <paramref name="personId"/> when a person did it.</summary>
    public static void Note(string name, IReadOnlyDictionary<string, object?>? properties = null, string? personId = null) =>
        _sink?.Note(name, properties, personId);
}

/// <summary>What keeps the steps of <see cref="Journey"/>; it returns at once and never fails.</summary>
public interface IJourneySink
{
    void Note(string name, IReadOnlyDictionary<string, object?>? properties, string? personId);
}

/// <summary>The names of the steps the instance notes.</summary>
public static partial class JourneyNames
{
    public const string SignedIn = "session.signed_in";
    public const string ModelConnected = "model.connected";
    public const string ModelTestFailed = "model.test_failed";
    public const string TemplateImported = "template.imported";
    public const string ItemCreated = "item.created";
    public const string ExecutionStarted = "execution.started";
    public const string ExecutionSucceeded = "execution.succeeded";
    public const string ExecutionFailed = "execution.failed";
    public const string MemberInvited = "member.invited";
    public const string TriggerCreated = "trigger.created";
    public const string AssistantUsed = "assistant.used";
    public const string LimitReached = "limit.reached";

    [GeneratedRegex("^[a-z0-9/][a-z0-9_.:/-]{0,99}$", RegexOptions.CultureInvariant)]
    public static partial Regex SimpleValue();
}
