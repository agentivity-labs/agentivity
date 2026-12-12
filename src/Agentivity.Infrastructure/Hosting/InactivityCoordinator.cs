using System.Collections.Concurrent;
using System.Diagnostics.Metrics;

namespace Agentivity.Infrastructure.Hosting;

/// <summary>
/// What the server is busy with, and since when it has been idle. Whatever goes on takes a ticket (<see cref="Busy"/>) and gives
/// it back by disposing it, once, whatever its end: a request being answered, an execution, a resumed run, a Knowledge Base
/// being read, a prompt being optimised. A ticket that keeps the server up holds it; one that does not (an open stream of events)
/// is only counted. Whoever follows it is told when the server becomes busy and when it becomes quiet (<see cref="KeepingUpChanged"/>).
/// <para>
/// Published on the server only, for whoever looks at the machine (<c>dotnet-counters monitor Agentivity.Workspace</c>): the
/// tickets held, by kind.
/// </para>
/// </summary>
public sealed class InactivityCoordinator
{
    public const string MeterName = "Agentivity.Workspace";

    /// <summary>The kind of a request being answered; of an open stream of events, and of a read made by an app by itself (both counted, never keeping the server up).</summary>
    public const string Request = "request";
    public const string Stream = "stream";
    public const string Watch = "watch";

    /// <summary>The coordinator of this server, the one published.</summary>
    public static InactivityCoordinator Current { get; } = new(TimeProvider.System, new Meter(MeterName));

    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, int> _byKind = new(StringComparer.Ordinal);
    private int _keepingUp;
    private long _lastActivityTicks;

    /// <summary>A coordinator of its own, published nowhere (the tests).</summary>
    public InactivityCoordinator(TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _lastActivityTicks = _time.GetUtcNow().UtcTicks;
    }

    private InactivityCoordinator(TimeProvider time, Meter meter)
        : this(time)
    {
        meter.CreateObservableUpDownCounter("agentivity.activity.in_progress",
            () => _byKind.Select(k => new Measurement<int>(k.Value, new KeyValuePair<string, object?>("kind", k.Key))),
            description: "What the server is busy with now, by kind.");
    }

    /// <summary>Told true when a first ticket keeps the server up, false when the last one is given back.</summary>
    public event Action<bool>? KeepingUpChanged;

    /// <summary>The clock of the coordinator.</summary>
    public TimeProvider Time => _time;

    /// <summary>How many tickets keep the server up now.</summary>
    public int KeepingUp => Volatile.Read(ref _keepingUp);

    /// <summary>When a ticket was last taken or given back (UTC): the start, before any.</summary>
    public DateTimeOffset LastActivityAt => new(Interlocked.Read(ref _lastActivityTicks), TimeSpan.Zero);

    /// <summary>The tickets held now, by kind (only the kinds with some).</summary>
    public IReadOnlyDictionary<string, int> ByKind() => _byKind.Where(k => k.Value > 0).ToDictionary(k => k.Key, k => k.Value);

    /// <summary>A ticket for <paramref name="kind"/>: dispose it when what it is for ends, whatever the end (given back once).</summary>
    /// <param name="keepsServerUp">False for what only watches (an open stream): counted, never holding the server.</param>
    /// <param name="isActivity">
    /// False for the server's own rounds (a look every minute at what is due): held while it works, but neither its start nor its
    /// end counts as activity.
    /// </param>
    public IDisposable Busy(string kind, bool keepsServerUp = true, bool isActivity = true)
    {
        _byKind.AddOrUpdate(kind, 1, (_, n) => n + 1);
        if (keepsServerUp)
        {
            if (isActivity)
                Touch();
            if (Interlocked.Increment(ref _keepingUp) == 1)
                KeepingUpChanged?.Invoke(true);
        }
        return new Ticket(this, kind, keepsServerUp, isActivity);
    }

    /// <summary>Runs <paramref name="work"/> in the background, with a ticket from its start to its end.</summary>
    /// <param name="isActivity">False for the server's own rounds: see <see cref="Busy"/>.</param>
    public Task Run(string kind, Func<Task> work, CancellationToken cancellationToken = default, bool isActivity = true)
    {
        var ticket = Busy(kind, isActivity: isActivity);
        var task = Task.Run(async () =>
        {
            using (ticket)
                await work().ConfigureAwait(false);
        }, cancellationToken);
        // Cancelled before it began, it never ran its first line: given back all the same.
        _ = task.ContinueWith(_ => ticket.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return task;
    }

    private void Touch() => Interlocked.Exchange(ref _lastActivityTicks, _time.GetUtcNow().UtcTicks);

    private void GiveBack(string kind, bool keepsServerUp, bool isActivity)
    {
        _byKind.AddOrUpdate(kind, 0, (_, n) => Math.Max(0, n - 1));
        if (!keepsServerUp)
            return;
        if (isActivity)
            Touch();
        if (Interlocked.Decrement(ref _keepingUp) == 0)
            KeepingUpChanged?.Invoke(false);
    }

    private sealed class Ticket(InactivityCoordinator owner, string kind, bool keepsServerUp, bool isActivity) : IDisposable
    {
        private int _givenBack;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _givenBack, 1) == 0)
                owner.GiveBack(kind, keepsServerUp, isActivity);
        }
    }
}
