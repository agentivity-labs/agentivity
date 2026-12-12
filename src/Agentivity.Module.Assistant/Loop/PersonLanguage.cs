namespace Agentivity.Module.Assistant.Loop;

/// <summary>
/// The language the person writes in, read from their own messages: English or French, the two the Studio speaks. Told to the
/// model in so many words: asked only to "answer in the language of the person", it wrote its questions in French to a request in
/// English, with not a word of French in what it was given.
/// </summary>
public static class PersonLanguage
{
    private static readonly HashSet<string> French = new(StringComparer.Ordinal)
    {
        "le", "la", "les", "des", "du", "un", "une", "et", "est", "pour", "avec", "que", "qui", "dans", "sur", "pas", "je", "vous",
        "nous", "il", "elle", "ce", "cette", "mon", "ma", "mes", "au", "aux", "mais", "très", "chaque", "notre", "votre", "qu", "c",
        "j", "l", "d", "n", "s",
    };

    private static readonly HashSet<string> English = new(StringComparer.Ordinal)
    {
        "the", "a", "an", "and", "is", "are", "to", "of", "for", "with", "that", "which", "in", "on", "not", "i", "you", "we", "it",
        "this", "my", "your", "our", "be", "will", "can", "every", "me", "what", "they", "from", "by",
    };

    /// <summary>A message long enough to say a language; a choice picked in a list is often too short to.</summary>
    private const int EnoughWords = 6;

    /// <summary>
    /// "English" or "French" from the person's messages, oldest first: the last one long enough to tell, or else the first one;
    /// null when none tells.
    /// </summary>
    public static string? Of(IReadOnlyList<string> messages)
    {
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            if (Words(messages[i]).Count >= EnoughWords && Of(messages[i]) is { } said)
                return said;
        }
        return messages.Count > 0 ? Of(messages[0]) : null;
    }

    /// <summary>"English" or "French" for one text; null when it does not tell.</summary>
    public static string? Of(string text)
    {
        var words = Words(text);
        var french = words.Count(French.Contains) + text.Count(c => "éèêàçùâîôûœ".Contains(c, StringComparison.Ordinal));
        var english = words.Count(English.Contains);
        if (french == 0 && english == 0)
            return null;
        return french > english ? "French" : english > french ? "English" : null;
    }

    /// <summary>The line the model reads last, at the end of its instructions; null when the language is not known.</summary>
    public static string? Instruction(IReadOnlyList<string> messages) =>
        Of(messages) is { } language
            ? $"THE PERSON'S LANGUAGE\nThe person writes in {language}: write every word in {language} — your questions and the choices you offer, the plan, the names you give, your summaries — until they write to you in another language."
            : null;

    private static List<string> Words(string text) =>
        [.. text.ToLowerInvariant().Split([' ', '\n', '\r', '\t', ',', '.', ';', ':', '!', '?', '(', ')', '"', '\'', '’', '«', '»', '-'], StringSplitOptions.RemoveEmptyEntries)];
}
