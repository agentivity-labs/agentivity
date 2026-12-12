using System.Globalization;
using Agentivity.Infrastructure.Models;
using Agentivity.Infrastructure.Storage.Workspace;

namespace Agentivity.Infrastructure.Time;

/// <summary>
/// One stretch of time a chart draws as a group: the day it starts on, the day the next one starts on, and the key the database
/// gives back for it, which also puts the groups in their order. Nothing here is words: what a person reads under the bar is
/// written where it is read, in their own language.
/// </summary>
public sealed record TimeBucket(string Key, DateOnly From, DateOnly To);

/// <summary>
/// Time as the people of this platform live it, not as the server or the database keeps it. Dates are kept and worked on in UTC
/// everywhere; this is the one place that cuts them into days, weeks, months and years, and says what "today" is — for anything that has to say when something happened.
///
/// Where the platform is (<see cref="PlaceSettings"/>) decides it. Left unsaid, each person's own time is used, as their browser
/// says it: a workspace whose people sit in three countries does not have to choose one of them, and nobody has to set anything
/// to get the day they are having. A place named explicitly is used for everyone, for the companies that want one.
///
/// A date reaches the database as ISO 8601 text, and the two databases compare text character by character — that is all they are
/// asked to do. Nothing here asks either of them for the day, the week or the month of a date: those are worked out in the place
/// the workspace is, where a day is 23 or 25 hours long twice a year and a week starts on the day the people there start it, and
/// the database is handed the boundaries that come out of it.
///
/// A column holds either a day alone (2026-11-18) or a moment (2026-11-18T08:14:52.000Z). A day alone is already said in the
/// place it was written; a moment is kept in UTC. The two are told apart by their length, which both databases measure, so one
/// column of each kind reads correctly from the same block.
/// </summary>
public static class PlatformTime
{
    /// <summary>
    /// What a client says of where it is, on every call it makes: how far from UTC it is, in minutes, the way a browser counts
    /// it. Read only when the platform names no place of its own.
    /// </summary>
    public const string OffsetHeader = "X-Agentivity-Utc-Offset";

    /// <summary>How many characters a day alone takes: 2026-11-18.</summary>
    private const int DayLength = 10;

    /// <summary>Where the platform is, or UTC when it says nothing or names a place this machine does not know.</summary>
    public static TimeZoneInfo Zone(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return TimeZoneInfo.Utc;
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(id);
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return TimeZoneInfo.Utc;
        }
    }

    /// <summary>
    /// Where the person reading is: the place the platform names, or, when it names none, the one their own browser said it was
    /// in (how far from UTC, in minutes, on the request). UTC when neither says anything.
    /// </summary>
    public static TimeZoneInfo ZoneOf(PlaceSettings? place, IEnumerable<string>? offsetSaid)
    {
        if (!string.IsNullOrWhiteSpace(place?.TimeZone))
            return Zone(place.TimeZone);
        if (offsetSaid?.FirstOrDefault() is { Length: > 0 } said
            && int.TryParse(said, NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes)
            && minutes is >= -840 and <= 840)
            return Offset(minutes);
        return TimeZoneInfo.Utc;
    }

    /// <summary>A place said only by how far it is from UTC: what a browser knows of where it is.</summary>
    public static TimeZoneInfo Offset(int minutes)
    {
        if (minutes == 0)
            return TimeZoneInfo.Utc;
        var span = TimeSpan.FromMinutes(minutes);
        var name = "UTC" + (minutes < 0 ? "-" : "+") + span.Duration().ToString("hh\\:mm", CultureInfo.InvariantCulture);
        return TimeZoneInfo.CreateCustomTimeZone(name, span, name, name);
    }

    /// <summary>Whether this machine knows a place of that name.</summary>
    public static bool Knows(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
            return true;
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            return false;
        }
    }

    /// <summary>The day it is where the platform is.</summary>
    public static DateOnly Today(TimeZoneInfo zone, DateTimeOffset nowUtc) =>
        DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(nowUtc, zone).DateTime);

    /// <summary>
    /// The stretch of days a period means, counted back from <paramref name="today"/>: the first day it keeps, and the first day
    /// after it. <paramref name="back"/> 1 is the stretch of the same length just before it.
    /// </summary>
    public static (DateOnly From, DateOnly To) Days(string period, DateOnly today, int back = 0)
    {
        var to = today.AddDays(1);
        var from = period switch
        {
            "today" => today,
            "7d" => today.AddDays(-6),
            "30d" => today.AddDays(-29),
            "90d" => today.AddDays(-89),
            "12m" => today.AddYears(-1).AddDays(1),
            "ytd" => new DateOnly(today.Year, 1, 1),
            _ => today,
        };
        // The stretch before this one is as long as this one turned out to be: thirteen days before the last thirteen, and this
        // year so far against the same number of days ending the day before it began.
        for (var i = 0; i < back; i++)
        {
            var days = to.DayNumber - from.DayNumber;
            to = from;
            from = from.AddDays(-days);
        }

        return (from, to);
    }

    /// <summary>
    /// The groups of a chart drawn over time: the last <paramref name="count"/> days, weeks, months, quarters or years, the
    /// oldest first, each ending where the next begins. The last one is the one <paramref name="today"/> falls in.
    /// </summary>
    public static IReadOnlyList<TimeBucket> Grid(string grain, int count, DateOnly today, string weekStarts = "monday")
    {
        count = Math.Clamp(count, 1, 60);
        var starts = new List<DateOnly>(count);
        var first = grain switch
        {
            "day" => today,
            "week" => WeekOf(today, weekStarts),
            "quarter" => new DateOnly(today.Year, (today.Month - 1) / 3 * 3 + 1, 1),
            "year" => new DateOnly(today.Year, 1, 1),
            _ => new DateOnly(today.Year, today.Month, 1),
        };
        for (var i = count - 1; i >= 0; i--)
        {
            starts.Add(grain switch
            {
                "day" => first.AddDays(-i),
                "week" => first.AddDays(-7 * i),
                "quarter" => first.AddMonths(-3 * i),
                "year" => first.AddYears(-i),
                _ => first.AddMonths(-i),
            });
        }

        var buckets = new List<TimeBucket>(starts.Count);
        for (var i = 0; i < starts.Count; i++)
        {
            var from = starts[i];
            var to = grain switch
            {
                "day" => from.AddDays(1),
                "week" => from.AddDays(7),
                "quarter" => from.AddMonths(3),
                "year" => from.AddYears(1),
                _ => from.AddMonths(1),
            };
            // The key is what the database gives back, and what puts the groups in their order.
            buckets.Add(new TimeBucket(i.ToString("D2", CultureInfo.InvariantCulture), from, to));
        }

        return buckets;
    }

    /// <summary>The first day of the week <paramref name="day"/> falls in, where a week starts on <paramref name="weekStarts"/>.</summary>
    public static DateOnly WeekOf(DateOnly day, string weekStarts)
    {
        var start = weekStarts switch
        {
            "sunday" => DayOfWeek.Sunday,
            "saturday" => DayOfWeek.Saturday,
            _ => DayOfWeek.Monday,
        };
        var back = ((int)day.DayOfWeek - (int)start + 7) % 7;
        return day.AddDays(-back);
    }

    /// <summary>
    /// What keeps the rows of one stretch of days, written as SQL over <paramref name="column"/>: from <paramref name="from"/>
    /// up to but not including <paramref name="to"/>, as they are lived in <paramref name="zone"/>.
    ///
    /// A day alone is compared with the days themselves; a moment is compared with the two instants those days begin at there,
    /// which is what makes a figure of "today" the day the people reading it are having. Both bounds are also written once
    /// without the test, loosely, so that a database with an index on that column can still use it before reading what is left.
    /// </summary>
    public static string Keeps(string column, DateOnly from, DateOnly to, TimeZoneInfo zone)
    {
        var name = SqlText.Name(column);
        var day = (DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var moment = (DateOnly d) =>
        {
            var midnight = d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
            // Where a day begins twice or not at all — the hour a clock goes back or forward — the day begins when the offset says.
            var at = new DateTimeOffset(midnight, zone.GetUtcOffset(midnight)).ToUniversalTime();
            return at.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        };

        string Both(Func<DateOnly, string> said, DateOnly a, DateOnly b, string test) =>
            $"({name} >= {SqlText.Text(said(a))} AND {name} < {SqlText.Text(said(b))} AND {test})";

        var days = Both(day, from, to, $"LENGTH({name}) <= {DayLength}");
        var moments = Both(moment, from, to, $"LENGTH({name}) > {DayLength}");
        // Loosely first, so an index is still worth something: nothing outside the wider of the two pairs of bounds can be kept.
        var loose = $"{name} >= {SqlText.Text(Smaller(day(from), moment(from)))} AND {name} < {SqlText.Text(Larger(day(to), moment(to)))}";
        return $"({loose} AND ({days} OR {moments}))";
    }

    private static string Smaller(string a, string b) => string.CompareOrdinal(a, b) <= 0 ? a : b;

    private static string Larger(string a, string b) => string.CompareOrdinal(a, b) >= 0 ? a : b;
}
