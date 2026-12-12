using Agentivity.Infrastructure.Core;
using Agentivity.Infrastructure.Execution.Executions;
using Agentivity.Infrastructure.Execution.Executions.Metrics;
using Agentivity.Infrastructure.Execution.Runs;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Agentivity.Infrastructure.Execution.History;

/// <summary>
/// The history the instance kept on its disk before (one JSON file per execution, run and metrics, under _cache/runs), taken into the
/// database of the workspace the first time it is used, before anything is read there: every file, in batches, what is already there
/// kept as it is (so that it can be done again). The counts are compared and said; a folder all of whose files were taken is renamed
/// <c>&lt;folder&gt;.taken-over-&lt;date&gt;</c>, never deleted: it is the way back. A folder with a file that could not be read is left
/// as it is, and said.
/// </summary>
public sealed class HistoryTakeOver(IHistoryStore history, ILogger<HistoryTakeOver> logger, IConfiguration? configuration = null)
{
    private const int Batch = 200;
    private readonly Lazy<Task> _done = new(() => TakeOverAsync(history, logger, configuration), LazyThreadSafetyMode.ExecutionAndPublication);

    /// <summary>Done once for the process; what waits for it waits only the first time.</summary>
    public Task EnsureAsync() => _done.Value;

    /// <summary>Where each kind was kept on disk (the defaults of the disk stores, or what the settings name).</summary>
    public static IReadOnlyList<(string Kind, string Folder)> FoldersOf(IConfiguration? configuration) =>
    [
        (HistoryKinds.Execution, configuration?["History:Legacy:Executions"] is { Length: > 0 } e ? e : "_cache/runs/executions"),
        (HistoryKinds.Run, configuration?["History:Legacy:Runs"] is { Length: > 0 } r ? r : "_cache/runs/records"),
        (HistoryKinds.Metrics, configuration?["History:Legacy:Metrics"] is { Length: > 0 } m ? m : "_cache/runs/metrics"),
    ];

    private static async Task TakeOverAsync(IHistoryStore history, ILogger logger, IConfiguration? configuration)
    {
        foreach (var (kind, folder) in FoldersOf(configuration))
        {
            var path = PathResolver.Resolve(folder);
            RemoveOldAside(path, logger);
            if (!Directory.Exists(path))
                continue;
            try
            {
                await TakeOverFolderAsync(history, kind, path, logger).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                // Taken again at the next start: what was written stays, the folder stays.
                logger.LogError(ex, "The history kept in {Folder} could not be taken into the database; it stays there and is taken at the next start", path);
            }
        }
    }

    /// <summary>Takes the files of <paramref name="path"/> as rows of <paramref name="kind"/>; how many files, new rows, and unreadable files.</summary>
    public static async Task<(int Files, int New, int Unreadable)> TakeOverFolderAsync(IHistoryStore history, string kind, string path, ILogger logger)
    {
        var files = Directory.EnumerateFiles(path, "*.json", SearchOption.AllDirectories).ToList();
        if (files.Count == 0)
        {
            Rename(path, logger);
            return (0, 0, 0);
        }

        logger.LogInformation("Taking {Count} {Kind} record(s) of {Folder} into the database of the workspace", files.Count, kind, path);
        var started = DateTimeOffset.UtcNow;
        var (fresh, unreadable, ids) = (0, 0, new HashSet<string>(StringComparer.Ordinal));
        var rows = new List<HistoryRow>(Batch);
        foreach (var file in files)
        {
            if (RowOf(kind, await File.ReadAllTextAsync(file).ConfigureAwait(false)) is { } row)
            {
                rows.Add(row);
                ids.Add(row.Id);
            }
            else
            {
                unreadable++;
                logger.LogWarning("{File} could not be read as a {Kind} record: left in its folder", file, kind);
            }
            if (rows.Count == Batch)
            {
                fresh += await history.SaveManyAsync(rows, onlyNew: true).ConfigureAwait(false);
                rows.Clear();
            }
        }
        fresh += await history.SaveManyAsync(rows, onlyNew: true).ConfigureAwait(false);

        // Every record read is in the database (a newer one written there since stays as it is).
        var missing = 0;
        foreach (var id in ids)
            if (await history.GetAsync(kind, id).ConfigureAwait(false) is null)
                missing++;
        logger.LogInformation("{Kind}: {Files} file(s), {Read} read, {New} new row(s), {Kept} already there, {Missing} missing, {Unreadable} unreadable, in {Seconds:0.0} s",
            kind, files.Count, ids.Count, fresh, ids.Count - fresh, missing, unreadable, (DateTimeOffset.UtcNow - started).TotalSeconds);

        if (missing == 0 && unreadable == 0)
            Rename(path, logger);
        else
            logger.LogWarning("{Folder} is kept as it is: {Missing} record(s) not found in the database, {Unreadable} unreadable", path, missing, unreadable);
        return (files.Count, fresh, unreadable);
    }

    private static HistoryRow? RowOf(string kind, string json)
    {
        try
        {
            return kind switch
            {
                HistoryKinds.Execution => HistoryRecordStore<ExecutionRecord>.Parse(json) is { ExecutionId.Length: > 0 } e ? new HistoryExecutionRecordStore(NoStore.Instance).RowOf(e, json) : null,
                HistoryKinds.Run => HistoryRecordStore<RunRecord>.Parse(json) is { RunId.Length: > 0 } r ? new HistoryRunRecordStore(NoStore.Instance).RowOf(r, json) : null,
                HistoryKinds.Metrics => MetricsOf(json) is var (m, kept) && m is { ExecutionId.Length: > 0 } ? new HistoryExecutionMetricsStore(NoStore.Instance).RowOf(m, kept) : null,
                _ => null,
            };
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <summary>How long a folder taken over is kept aside before it is removed: a disk does not fill up with it.</summary>
    public static readonly TimeSpan KeptAside = TimeSpan.FromDays(30);

    /// <summary>Removes the folders <paramref name="path"/> was put aside as more than <see cref="KeptAside"/> ago, and says so.</summary>
    public static void RemoveOldAside(string path, ILogger logger, DateTimeOffset? now = null)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Path.GetDirectoryName(trimmed) is not { } parent || !Directory.Exists(parent))
            return;
        var prefix = Path.GetFileName(trimmed) + ".taken-over-";
        foreach (var aside in Directory.EnumerateDirectories(parent, prefix + "*"))
        {
            var stamp = Path.GetFileName(aside)[prefix.Length..];
            if (!DateTimeOffset.TryParseExact(stamp, "yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var at) || (now ?? DateTimeOffset.UtcNow) - at < KeptAside)
                continue;
            try
            {
                Directory.Delete(aside, recursive: true);
                logger.LogInformation("{Aside} was put aside on {At:yyyy-MM-dd}, after its history was taken into the database: removed after {Days} days", aside, at, KeptAside.TotalDays);
            }
            catch (IOException ex)
            {
                logger.LogWarning(ex, "{Aside} could not be removed: tried again at the next start", aside);
            }
        }
    }

    // The metrics kept until July 2026 named their execution runId: they are kept under executionId, as since.
    private static (ExecutionMetricsRecord? Record, string Json) MetricsOf(string json)
    {
        if (System.Text.Json.Nodes.JsonNode.Parse(json) is System.Text.Json.Nodes.JsonObject node && node["executionId"] is null && node["runId"] is { } runId)
        {
            node["executionId"] = runId.DeepClone();
            node.Remove("runId");
            json = node.ToJsonString();
        }
        return (HistoryRecordStore<ExecutionMetricsRecord>.Parse(json), json);
    }

    /// <summary>Puts a folder taken over aside, beside where it was: the way back.</summary>
    public static void Rename(string path, ILogger logger)
    {
        var aside = $"{path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)}.taken-over-{DateTimeOffset.UtcNow:yyyyMMdd-HHmmss}";
        try
        {
            Directory.Move(path, aside);
            logger.LogInformation("{Folder} is taken into the database; the files stay in {Aside}", path, aside);
        }
        catch (IOException ex)
        {
            logger.LogWarning(ex, "{Folder} is taken into the database but could not be put aside: it is read again, with nothing new, at the next start", path);
        }
    }

    // Only to describe a record (RowOf): never reached.
    private sealed class NoStore : IHistoryStore
    {
        public static readonly NoStore Instance = new();
        public ValueTask SaveAsync(HistoryRow row, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<int> SaveManyAsync(IReadOnlyList<HistoryRow> rows, bool onlyNew, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<HistoryRow?> GetAsync(string kind, string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<IReadOnlyList<HistoryRow>> ListAsync(string kind, HistoryFilter? filter = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<bool> DeleteAsync(string kind, string id, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<long> DeleteOfExecutionAsync(string executionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask<long> CountAsync(string kind, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
