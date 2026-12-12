using System.Diagnostics;
using Serilog;

namespace Agentivity.Host.Host;

/// <summary>
/// The time each step of the start takes, written in the logs under its own source (kept like the request lines while the other
/// Information lines are dropped): a slow start says where its time went.
/// </summary>
public static class StartupClock
{
    /// <summary>The source of these lines.</summary>
    public const string Source = "Agentivity.Startup";

    private static readonly Stopwatch SinceLastMark = Stopwatch.StartNew();

    /// <summary>Writes that <paramref name="step"/> is done: since the process started, and since the previous mark.</summary>
    public static void Mark(string step)
    {
        var sinceStart = DateTime.Now - Process.GetCurrentProcess().StartTime;
        Log.ForContext(Serilog.Core.Constants.SourceContextPropertyName, Source)
            .Information("Start: {Step} at {SinceStartMs} ms ({StepMs} ms for this step)", step, (long)sinceStart.TotalMilliseconds, SinceLastMark.ElapsedMilliseconds);
        SinceLastMark.Restart();
    }
}
