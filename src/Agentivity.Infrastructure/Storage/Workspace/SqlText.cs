using System.Globalization;

namespace Agentivity.Infrastructure.Storage.Workspace;

/// <summary>
/// The one place where something that is not SQL is written as SQL: the name of a table or a column, a word, a number, the pattern
/// of a LIKE. Everything the workspace sends to a database goes through a parameter (<c>@value</c>) or through here; nothing doubles
/// a quote of its own accord, so there is one piece of code to read, to test and to trust rather than one in each corner.
/// <para>
/// A name is wrapped in double quotes with the double quotes inside it doubled — the quoting both SQLite and Postgres read the same
/// way — and refused outright when it is not a name a table could have. A word is wrapped in single quotes with the single quotes
/// inside it doubled, so <c>O'Hara</c> stays a name and <c>' OR 1=1 --</c> stays four words. A number is written as SQL reads one,
/// never as the machine's own language would (<c>0.9</c>, never <c>0,9</c>). A pattern has the wildcards of LIKE taken out of it, so
/// what a person typed is looked for as they typed it; the LIKE that uses it says <c>ESCAPE</c> <see cref="LikeEscape"/>.
/// </para>
/// </summary>
public static class SqlText
{
    /// <summary>How long the name of a table or a column may be.</summary>
    public const int MaxNameLength = 200;

    /// <summary>What a LIKE written with <see cref="Like"/> must name as its escape: <c>ESCAPE '\'</c>.</summary>
    public const string LikeEscape = "'\\'";

    /// <summary>
    /// The name of a table or a column, quoted. Throws <see cref="ArgumentException"/> when it is not one: a name is not empty, is
    /// not longer than <see cref="MaxNameLength"/>, and holds no control character — a name that odd never comes from a schema, so
    /// it comes from somewhere it should not.
    /// </summary>
    public static string Name(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new ArgumentException("A table or a column is named before it is written as SQL.", nameof(name));
        if (name.Length > MaxNameLength)
            throw new ArgumentException($"The name '{name[..40]}…' is longer than a table or a column can be named.", nameof(name));
        foreach (var at in name)
        {
            if (char.IsControl(at))
                throw new ArgumentException("A table or a column is not named with a control character in it.", nameof(name));
        }

        return "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    /// <summary>A word, as a literal. Nothing in it is read as SQL: a quote of its own closes nothing.</summary>
    public static string Text(string? value)
    {
        // A literal cannot hold a NUL in either database, and refusing a search because of a character nobody can see would be
        // worse than looking for the rest of it.
        var said = (value ?? string.Empty).Replace("\0", string.Empty, StringComparison.Ordinal);
        return "'" + said.Replace("'", "''", StringComparison.Ordinal) + "'";
    }

    /// <summary>A number, as SQL reads one wherever the server stands.</summary>
    public static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>A number, as SQL reads one wherever the server stands.</summary>
    public static string Number(long value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// What a person typed, with the wildcards of LIKE taken out of it, so that <c>50%</c> is looked for as "50%" and not as
    /// "50 and then anything". What comes back is still to be written with <see cref="Text"/> and used by a LIKE that says
    /// <c>ESCAPE</c> <see cref="LikeEscape"/>.
    /// </summary>
    public static string Like(string? value) => (value ?? string.Empty)
        .Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("%", "\\%", StringComparison.Ordinal)
        .Replace("_", "\\_", StringComparison.Ordinal);

    /// <summary>A LIKE that looks for a word anywhere in a column, taken as it was typed.</summary>
    public static string Holds(string column, string? word) => $"CAST({Name(column)} AS TEXT) LIKE {Text("%" + Like(word) + "%")} ESCAPE {LikeEscape}";

    /// <summary>A LIKE that looks for a word at the start of a column, taken as it was typed.</summary>
    public static string Starts(string column, string? word) => $"CAST({Name(column)} AS TEXT) LIKE {Text(Like(word) + "%")} ESCAPE {LikeEscape}";
}
