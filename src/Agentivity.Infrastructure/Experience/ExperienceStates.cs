using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Agentivity.Infrastructure.Http;
using Agentivity.Infrastructure.Storage.Workspace;

namespace Agentivity.Infrastructure.Experience;

/// <summary>
/// What each person of the workspace has seen and done in the Studio, kept by the workspace so that it follows them from one
/// browser to another: the welcome guide closed and its steps, later the announcements seen or dismissed, the first times. A domain
/// of its own (never reachable by the Storage nodes of a workflow), one document per person. A value is a short string, number or
/// boolean under a key such as <c>onboarding.dismissed</c>; nothing a person wrote or ran is kept here.
/// </summary>
public sealed partial class ExperienceStates(IWorkspaceObjectStore store)
{
    public const string ObjectType = "experience.person";

    /// <summary>The object types of the domain.</summary>
    public static readonly IReadOnlyList<string> ObjectTypes = [ObjectType];

    /// <summary>How many keys a person may have, and how long a value may be: what a guide or a message needs, far from a store.</summary>
    public const int MaxKeys = 200;

    public const int MaxValueLength = 500;

    [GeneratedRegex("^[a-z0-9][a-z0-9_.-]{0,99}$", RegexOptions.CultureInvariant)]
    private static partial Regex ValidKey();

    private readonly SemaphoreSlim _writing = new(1, 1);

    /// <summary>The state of <paramref name="personId"/>: each key with its value and when it was set. Empty for someone not seen yet.</summary>
    public async Task<IReadOnlyDictionary<string, ExperienceValue>> GetAsync(string personId, CancellationToken cancellationToken = default)
    {
        var kept = await store.GetAsync(ObjectType, IdOf(personId), cancellationToken).ConfigureAwait(false);
        return kept.Success ? Read(kept.Value!.Payload) : new Dictionary<string, ExperienceValue>(StringComparer.Ordinal);
    }

    /// <summary>Sets <paramref name="key"/> for <paramref name="personId"/>. Throws <see cref="ExperienceStateException"/> for a key or a value the state does not take.</summary>
    public async Task<IReadOnlyDictionary<string, ExperienceValue>> SetAsync(string personId, string key, JsonNode? value, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        CheckKey(key);
        CheckValue(value);
        return await ChangeAsync(personId, state =>
        {
            if (!state.ContainsKey(key) && state.Count >= MaxKeys)
                throw new ExperienceStateException("too_many_keys", $"A person keeps at most {MaxKeys} values of their experience.");
            state[key] = new ExperienceValue(value!.DeepClone(), nowUtc);
        }, nowUtc, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Forgets the keys of <paramref name="personId"/> that start with <paramref name="prefix"/> (all of them when it is empty): the guide started over.</summary>
    public async Task<IReadOnlyDictionary<string, ExperienceValue>> ForgetAsync(string personId, string? prefix, DateTimeOffset nowUtc, CancellationToken cancellationToken = default)
    {
        var start = (prefix ?? string.Empty).Trim();
        return await ChangeAsync(personId, state =>
        {
            foreach (var key in state.Keys.Where(k => k.StartsWith(start, StringComparison.Ordinal)).ToList())
                state.Remove(key);
        }, nowUtc, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyDictionary<string, ExperienceValue>> ChangeAsync(string personId, Action<Dictionary<string, ExperienceValue>> change, DateTimeOffset nowUtc, CancellationToken cancellationToken)
    {
        // One person's state is one document: two changes at once must not lose one another.
        await _writing.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var id = IdOf(personId);
            var kept = await store.GetAsync(ObjectType, id, cancellationToken).ConfigureAwait(false);
            var state = kept.Success ? new Dictionary<string, ExperienceValue>(Read(kept.Value!.Payload), StringComparer.Ordinal) : new Dictionary<string, ExperienceValue>(StringComparer.Ordinal);
            change(state);

            var values = new JsonObject();
            foreach (var (key, entry) in state.OrderBy(e => e.Key, StringComparer.Ordinal))
                values[key] = new JsonObject { ["value"] = entry.Value?.DeepClone(), ["at"] = entry.At.ToString("O") };
            var payload = new JsonObject { ["name"] = "Experience", ["person"] = personId, ["values"] = values };
            var created = kept.Success ? kept.Value!.Metadata.CreatedAtUtc : nowUtc;
            var saved = await store.SaveAsync(WorkspaceObjectEnvelope.CreateJson(ObjectType, id, "Experience", payload.ToJsonString(), new WorkspaceObjectMetadata(created, nowUtc)), cancellationToken).ConfigureAwait(false);
            if (!saved.Success)
                throw new InvalidOperationException($"The experience of a person could not be kept: {saved.Error}");
            return state;
        }
        finally
        {
            _writing.Release();
        }
    }

    private static Dictionary<string, ExperienceValue> Read(string payload)
    {
        var state = new Dictionary<string, ExperienceValue>(StringComparer.Ordinal);
        if (JsonNode.Parse(payload)?["values"] is not JsonObject values)
            return state;
        foreach (var (key, node) in values)
        {
            if (node is JsonObject entry && DateTimeOffset.TryParse(entry["at"]?.GetValue<string>(), out var at))
                state[key] = new ExperienceValue(entry["value"]?.DeepClone(), at);
        }

        return state;
    }

    // The person's id may be anything their sign-in gives (local-owner, a guid): kept under a name a file can have.
    private static string IdOf(string personId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(personId);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(personId)));
    }

    private static void CheckKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || !ValidKey().IsMatch(key))
            throw new ExperienceStateException("key_invalid", $"'{key}' is not a key of the experience: lowercase letters, digits, '.', '_' and '-', 100 at most, like onboarding.dismissed.");
    }

    private static void CheckValue(JsonNode? value)
    {
        if (value is not JsonValue scalar || scalar.GetValueKind() is not (JsonValueKind.String or JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False))
            throw new ExperienceStateException("value_invalid", "A value of the experience is a string, a number or true/false.");
        if (scalar.ToJsonString().Length > MaxValueLength)
            throw new ExperienceStateException("value_too_long", $"A value of the experience is {MaxValueLength} characters at most.");
    }
}

/// <summary>A value of a person's experience, and when it was set.</summary>
public sealed record ExperienceValue(JsonNode? Value, DateTimeOffset At);

/// <summary>A key or a value the experience does not take.</summary>
public sealed class ExperienceStateException(string code, string message) : ArgumentException(message), IUserFacingError
{
    public int HttpStatus => 400;
    public string Code => code;
    public string UserMessage => Message;
}
