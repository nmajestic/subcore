using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;

namespace Subcore.Core.Logs;

public enum RunState
{
    /// <summary>The game has not written a log yet.</summary>
    Starting,
    Running,
    ClosedCleanly,
    Crashed,

    /// <summary>The log just stops, and there is no crash report.</summary>
    Killed,
}

/// <summary>The problems of the last test game in a profile, from its log, its crash reports and Harmony's log.</summary>
/// <remarks>Not safe for use from several threads at once.</remarks>
public sealed class RunLog
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(500);

    private readonly TestProfile _profile;
    private readonly TestRun _run;
    private readonly DateTime _runSaved;
    private readonly ModIndex _mods;
    private readonly LogReader _reader;
    private readonly LogItems _items = new();
    private readonly HashSet<string> _crashes = [];
    private int _reportCount;
    private DateTimeOffset? _started;
    private bool _closedCleanly;
    private bool _replaced;

    private RunLog(TestProfile profile, TestRun run)
    {
        (_profile, _run) = (profile, run);
        _runSaved = File.GetLastWriteTimeUtc(TestRun.FilePath(profile));
        _mods = new ModIndex(run.Mods);
        _reader = new LogReader(profile.PlayerLog, _mods);
    }

    /// <summary>Opens the last run in a profile.</summary>
    /// <exception cref="SubcoreException">There was no run in it yet.</exception>
    public static RunLog Open(TestProfile profile) =>
        Newest([profile]) ?? throw new SubcoreException($"The profile {Path.GetFileName(profile.Root)} has no test run yet. Start one with: subcore launch");

    /// <summary>Opens the newest run of all profiles, or of the profile with this name, headless or not.</summary>
    /// <exception cref="SubcoreException">There was no run yet.</exception>
    public static RunLog OpenNewest(HostEnvironment host, string? profile = null) =>
        Newest(profile is null ? TestProfile.All(host) : [TestProfile.Open(host, profile), TestProfile.Open(host, profile, headless: true)])
        ?? throw new SubcoreException($"There is no test run{(profile is null ? "" : $" in the profile {profile}")} yet. Start one with: subcore launch");

    private static RunLog? Newest(IEnumerable<TestProfile> profiles) => profiles
        .OrderByDescending(profile => File.GetLastWriteTimeUtc(TestRun.FilePath(profile)))
        .Select(profile => TestRun.Load(profile) is { } run ? new RunLog(profile, run) : null)
        .FirstOrDefault(log => log is not null);

    /// <summary>Finds an active mod by package id or name, in any case.</summary>
    /// <returns>Its package id.</returns>
    /// <exception cref="SubcoreException">No active mod has that name.</exception>
    public string FindMod(string name) =>
        (_run.Mods.FirstOrDefault(mod => Same(ModIndex.WithoutSuffix(mod.PackageId), ModIndex.WithoutSuffix(name)))
            ?? _run.Mods.FirstOrDefault(mod => Same(mod.Name, name)))?.PackageId
        ?? throw new SubcoreException(
            $"No mod called '{name}' was active in this run. Active: {string.Join(", ", _run.Mods.Select(mod => mod.PackageId))}");

    /// <summary>
    /// Like <see cref="Read"/>, but first lets the game run for a while, or until it ends. Use this right
    /// after the game got ready, when most errors of a mod's running code are still to come.
    /// </summary>
    public LogSummary ReadAfter(TimeSpan wait, CancellationToken stop)
    {
        var time = Stopwatch.StartNew();
        while (_profile.InUse && time.Elapsed < wait)
        {
            var remaining = wait - time.Elapsed;
            if (stop.WaitHandle.WaitOne(remaining < Poll ? remaining : Poll))
                break;
        }

        return Read();
    }

    /// <summary>The run so far, or all of it when the game has ended.</summary>
    public LogSummary Read()
    {
        // Asked first, so what the game writes just before it ends is not missed.
        var inUse = _profile.InUse;
        foreach (var _ in ReadLog(flush: true))
        {
        }

        _ = AddReports().Count();
        return Summary(inUse);
    }

    /// <summary>
    /// The run so far, or only entries added after <paramref name="since"/> when it matches the current run.
    /// If the game restarted (new run header or smaller file), transparently falls back to a full summary with
    /// <see cref="LogSummary.CursorReset"/> set to <see langword="true"/>.
    /// </summary>
    public LogSummary Read(string? since)
    {
        if (string.IsNullOrWhiteSpace(since))
            return Read();

        var cursorValid = TryParseCursor(since.Trim(), out var expectedHash, out var sinceOffset, out var sinceReportCount);
        var inUse = _profile.InUse;
        var reader = new LogReader(_profile.PlayerLog, _mods);
        var fullItems = new LogItems();
        var runEntries = new List<(LogEntry Entry, long StartOffset, LogItem? FullItem)>();

        DateTimeOffset? started = null;
        var replaced = false;
        foreach (var (entry, startOffset) in reader.ReadWithOffsets(flush: true))
        {
            if (started is null && reader.Started is { } readerStarted && readerStarted.UtcDateTime >= _runSaved)
                started = readerStarted;
            if (started is null)
                continue;
            if (reader.Started is { } now && now != started)
            {
                replaced = true;
                break;
            }

            var fullItem = fullItems.AddOrMerge(entry, out _);
            runEntries.Add((entry, startOffset, fullItem));
        }

        var closedCleanly = started is not null && reader.ClosedCleanly;
        var reportEntries = new List<(LogEntry Entry, LogItem? FullItem)>();
        if (started is not null && !replaced)
        {
            var seenCrashes = new HashSet<string>();
            var refusals = HarmonyLog.Read(Path.Combine(Path.GetDirectoryName(_profile.PlayerLog)!, HarmonyLog.FileName), started, _mods)
                .Where(entry => !fullItems.Problems.Any(item => SameError(item.Entry, entry)));
            var crashes = CrashReports.Read(Path.Combine(_profile.DataFolder, "Crashes"), started, _mods)
                .Where(entry => seenCrashes.Add(entry.Source));
            foreach (var entry in refusals.Concat(crashes))
            {
                var fullItem = fullItems.AddOrMerge(entry, out _);
                reportEntries.Add((entry, fullItem));
            }
        }

        var state = ComputeState(fullItems, started, closedCleanly, inUse, replaced);
        var currentHash = ComputeRunHash(_profile.PlayerLog, started, reader.Pid, reader.HeaderFingerprint, _runSaved);
        var currentFileLength = File.Exists(_profile.PlayerLog) ? new FileInfo(_profile.PlayerLog).Length : 0L;
        var newCursor = FormatCursor(currentHash, reader.Offset, reportEntries.Count);

        var cursorMatches = cursorValid
            && string.Equals(expectedHash, currentHash, StringComparison.Ordinal)
            && currentFileLength >= sinceOffset
            && reportEntries.Count >= sinceReportCount;

        var allFull = fullItems.All();
        if (!cursorMatches)
        {
            return new LogSummary(
                _run,
                state,
                started,
                allFull,
                fullItems.Engine,
                Cursor: newCursor,
                NewEntriesOnly: false,
                CursorReset: true);
        }

        var deltaItems = new LogItems();
        var fullByDelta = new Dictionary<LogItem, LogItem>();
        foreach (var (entry, startOffset, fullItem) in runEntries)
        {
            if (startOffset < sinceOffset)
                continue;

            var deltaItem = deltaItems.AddOrMerge(entry, out _);
            if (deltaItem is not null && fullItem is not null)
                fullByDelta.TryAdd(deltaItem, fullItem);
        }

        foreach (var (entry, fullItem) in reportEntries.Skip(sinceReportCount))
        {
            var deltaItem = deltaItems.AddOrMerge(entry, out _);
            if (deltaItem is not null && fullItem is not null)
                fullByDelta.TryAdd(deltaItem, fullItem);
        }

        var deltaList = deltaItems.All();
        foreach (var item in deltaList)
        {
            if (fullByDelta.TryGetValue(item, out var canonical))
                item.Number = canonical.Number;
        }

        return new LogSummary(
            _run,
            state,
            started,
            deltaList,
            deltaItems.Engine,
            Cursor: newCursor,
            NewEntriesOnly: true,
            CursorReset: false);
    }

    /// <summary>
    /// The items of the run as they appear, starting with those that are already there. Ends when the
    /// game does, or when stopped. Call <see cref="Read"/> after it.
    /// </summary>
    public IEnumerable<LogItem> Follow(CancellationToken stop)
    {
        var size = -1L;
        while (!stop.IsCancellationRequested && !_replaced)
        {
            var inUse = _profile.InUse;
            // The last entry may still grow. When the log stood still for a while, it is complete.
            var newSize = File.Exists(_profile.PlayerLog) ? new FileInfo(_profile.PlayerLog).Length : 0;
            foreach (var item in ReadLog(flush: !inUse || newSize == size))
                yield return item;
            if (!inUse)
                break;
            size = newSize;
            stop.WaitHandle.WaitOne(Poll);
        }

        // These get their numbers last, as they do when a finished run is read.
        foreach (var item in AddReports())
            yield return item;
    }

    private IEnumerable<LogItem> ReadLog(bool flush)
    {
        if (_replaced)
            yield break;
        foreach (var entry in _reader.Read(flush))
        {
            // The log of the run before stays until the game starts its own.
            if (_started is null && _reader.Started is { } started && started.UtcDateTime >= _runSaved)
                _started = started;
            if (_started is null)
                continue;
            // Someone started another game in the profile. Its log is not this run's.
            if (_reader.Started is { } now && now != _started)
            {
                _replaced = true;
                yield break;
            }

            if (_items.Add(entry) is { } item)
                yield return item;
        }

        _closedCleanly = _started is not null && _reader.ClosedCleanly;
    }

    private IEnumerable<LogItem> AddReports()
    {
        if (_started is null || _replaced)
            yield break;

        var refusals = HarmonyLog.Read(Path.Combine(Path.GetDirectoryName(_profile.PlayerLog)!, HarmonyLog.FileName), _started, _mods)
            // The game's log has those that the mod did not catch, or logged itself.
            .Where(entry => !_items.Problems.Any(item => SameError(item.Entry, entry)));
        // This can run more than once, so a crash report counts only the first time.
        var crashes = CrashReports.Read(Path.Combine(_profile.DataFolder, "Crashes"), _started, _mods)
            .Where(entry => _crashes.Add(entry.Source));
        foreach (var entry in refusals.Concat(crashes))
        {
            _reportCount++;
            if (_items.Add(entry) is { } item)
                yield return item;
        }
    }

    private static bool SameError(LogEntry logged, LogEntry refused) =>
        refused.Message.Split('\n').Where(line => line.Contains("Exception: ", StringComparison.Ordinal))
            .Any(line => logged.Message.Contains(line.Trim().Replace("---> ", ""), StringComparison.Ordinal));

    private LogSummary Summary(bool inUse)
    {
        var state = ComputeState(_items, _started, _closedCleanly, inUse, _replaced);
        var runHash = ComputeRunHash(_profile.PlayerLog, _started, _reader.Pid, _reader.HeaderFingerprint, _runSaved);
        var cursor = FormatCursor(runHash, _reader.Offset, _reportCount);
        return new LogSummary(_run, state, _started, _items.All(), _items.Engine, Cursor: cursor);
    }

    private static RunState ComputeState(LogItems items, DateTimeOffset? started, bool closedCleanly, bool inUse, bool replaced) =>
        items.Problems.Any(item => item.Entry.Category == "Crash") ? RunState.Crashed
        : closedCleanly ? RunState.ClosedCleanly
        : inUse && !replaced ? (started is null ? RunState.Starting : RunState.Running)
        : started is not null ? RunState.Killed
        : throw new SubcoreException("The last game ended before it wrote a log. Try again with: subcore launch");

    private static string ComputeRunHash(
        string playerLogPath,
        DateTimeOffset? started,
        int? pid,
        string headerFingerprint,
        DateTime runSavedUtc)
    {
        var normalizedPath = Path.GetFullPath(playerLogPath);
        var fingerprint = started is { } s
            ? $"{normalizedPath}|{s.UtcDateTime.Ticks}|{pid ?? -1}|{headerFingerprint}"
            : $"{normalizedPath}|starting|{runSavedUtc.Ticks}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint));
        return Convert.ToHexStringLower(bytes.AsSpan(0, 6));
    }

    private static string FormatCursor(string runHash, long offset, int reportCount) =>
        reportCount > 0
            ? $"v1:{runHash}:{offset.ToString(CultureInfo.InvariantCulture)}:{reportCount.ToString(CultureInfo.InvariantCulture)}"
            : $"v1:{runHash}:{offset.ToString(CultureInfo.InvariantCulture)}";

    private static bool TryParseCursor(string cursor, out string runHash, out long offset, out int reportCount)
    {
        runHash = string.Empty;
        offset = 0;
        reportCount = 0;

        var parts = cursor.Split(':');
        if (parts.Length is not (3 or 4) || !string.Equals(parts[0], "v1", StringComparison.Ordinal))
            return false;

        if (parts[1].Length == 0)
            return false;

        if (!long.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out offset) || offset < 0)
            return false;

        if (parts.Length == 4 && (!int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out reportCount) || reportCount < 0))
            return false;

        runHash = parts[1];
        return true;
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
