using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;

namespace Subcore.Core.Logs;

public enum RunState
{
    Starting,
    Running,
    ClosedCleanly,
    Crashed,
    Killed,
}

// Not safe for use from several threads at once.
public sealed class RunLog
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(500);

    private readonly TestProfile _profile;
    private readonly TestRun _run;
    private readonly DateTime _runSaved;
    private readonly ModIndex _mods;
    private readonly LogReader _reader;
    private readonly RunReadState _state = new();

    private sealed class RunReadState
    {
        public readonly LogItems Items = new();
        public readonly HashSet<string> Crashes = [];
        public int ReportCount;
        public DateTimeOffset? Started;
        public bool ClosedCleanly;
        public bool Replaced;
    }

    private RunLog(TestProfile profile, TestRun run)
    {
        (_profile, _run) = (profile, run);
        _runSaved = File.GetLastWriteTimeUtc(TestRun.FilePath(profile));
        _mods = new ModIndex(run.Mods);
        _reader = new LogReader(profile.PlayerLog, _mods);
    }

    public static RunLog Open(TestProfile profile) =>
        Newest([profile]) ?? throw new SubcoreException($"The profile {Path.GetFileName(profile.Root)} has no test run yet. Start one with: subcore launch");

    public static RunLog OpenNewest(HostEnvironment host, string? profile = null) =>
        Newest(profile is null ? TestProfile.All(host) : [TestProfile.Open(host, profile), TestProfile.Open(host, profile, headless: true)])
        ?? throw new SubcoreException($"There is no test run{(profile is null ? "" : $" in the profile {profile}")} yet. Start one with: subcore launch");

    private static RunLog? Newest(IEnumerable<TestProfile> profiles) => profiles
        .OrderByDescending(profile => File.GetLastWriteTimeUtc(TestRun.FilePath(profile)))
        .Select(profile => TestRun.Load(profile) is { } run ? new RunLog(profile, run) : null)
        .FirstOrDefault(log => log is not null);

    public string FindMod(string name) =>
        (_run.Mods.FirstOrDefault(mod => Same(ModIndex.WithoutSuffix(mod.PackageId), ModIndex.WithoutSuffix(name)))
            ?? _run.Mods.FirstOrDefault(mod => Same(mod.Name, name)))?.PackageId
        ?? throw new SubcoreException(
            $"No mod called '{name}' was active in this run. Active: {string.Join(", ", _run.Mods.Select(mod => mod.PackageId))}");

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

    public LogSummary Read(string? since)
    {
        if (string.IsNullOrWhiteSpace(since))
            return Read();

        var cursorValid = TryParseCursor(since.Trim(), out var expectedHash, out var sinceOffset, out var sinceReportCount);
        var inUse = _profile.InUse;
        var reader = new LogReader(_profile.PlayerLog, _mods);
        var state = new RunReadState();
        var runEntries = new List<(LogEntry Entry, long StartOffset, LogItem? FullItem)>();

        foreach (var (entry, startOffset) in ReadRunEntries(reader, state, flush: true))
        {
            var fullItem = state.Items.AddOrMerge(entry, out _);
            runEntries.Add((entry, startOffset, fullItem));
        }

        var reportEntries = new List<(LogEntry Entry, LogItem? FullItem)>();
        foreach (var entry in ReadReportEntries(state))
        {
            var fullItem = state.Items.AddOrMerge(entry, out _);
            reportEntries.Add((entry, fullItem));
        }

        var (runState, currentHash, newCursor) = BuildStateAndCursor(reader, state, inUse);
        var currentFileLength = File.Exists(_profile.PlayerLog) ? new FileInfo(_profile.PlayerLog).Length : 0L;

        var cursorMatches = cursorValid
            && string.Equals(expectedHash, currentHash, StringComparison.Ordinal)
            && currentFileLength >= sinceOffset
            && state.ReportCount >= sinceReportCount;

        var allFull = state.Items.All();
        if (!cursorMatches)
        {
            return new LogSummary(
                _run,
                runState,
                state.Started,
                allFull,
                state.Items.Engine,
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
            runState,
            state.Started,
            deltaList,
            deltaItems.Engine,
            Cursor: newCursor,
            NewEntriesOnly: true,
            CursorReset: false);
    }

    public IEnumerable<LogItem> Follow(CancellationToken stop)
    {
        var size = -1L;
        while (!stop.IsCancellationRequested && !_state.Replaced)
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

        foreach (var item in AddReports())
            yield return item;
    }

    private IEnumerable<LogItem> ReadLog(bool flush)
    {
        foreach (var (entry, _) in ReadRunEntries(_reader, _state, flush))
        {
            if (_state.Items.Add(entry) is { } item)
                yield return item;
        }
    }

    private IEnumerable<LogItem> AddReports()
    {
        foreach (var entry in ReadReportEntries(_state))
        {
            if (_state.Items.Add(entry) is { } item)
                yield return item;
        }
    }

    private IEnumerable<(LogEntry Entry, long StartOffset)> ReadRunEntries(LogReader reader, RunReadState state, bool flush)
    {
        if (state.Replaced)
            yield break;

        foreach (var (entry, startOffset) in reader.ReadWithOffsets(flush))
        {
            // The log of the run before stays until the game starts its own.
            if (state.Started is null && reader.Started is { } started && started.UtcDateTime >= _runSaved)
                state.Started = started;
            if (state.Started is null)
                continue;
            // Someone started another game in the profile. Its log is not this run's.
            if (reader.Started is { } now && now != state.Started)
            {
                state.Replaced = true;
                yield break;
            }

            yield return (entry, startOffset);
        }

        state.ClosedCleanly = state.Started is not null && reader.ClosedCleanly;
    }

    private IEnumerable<LogEntry> ReadReportEntries(RunReadState state)
    {
        if (state.Started is null || state.Replaced)
            yield break;

        var refusals = HarmonyLog.Read(Path.Combine(Path.GetDirectoryName(_profile.PlayerLog)!, HarmonyLog.FileName), state.Started, _mods)
            // The game's log has those that the mod did not catch, or logged itself.
            .Where(entry => !state.Items.Problems.Any(item => SameError(item.Entry, entry)));
        var crashes = CrashReports.Read(Path.Combine(_profile.DataFolder, "Crashes"), state.Started, _mods)
            .Where(entry => state.Crashes.Add(entry.Source));
        foreach (var entry in refusals.Concat(crashes))
        {
            state.ReportCount++;
            yield return entry;
        }
    }

    private static bool SameError(LogEntry logged, LogEntry refused) =>
        refused.Message.Split('\n').Where(line => line.Contains("Exception: ", StringComparison.Ordinal))
            .Any(line => logged.Message.Contains(line.Trim().Replace("---> ", ""), StringComparison.Ordinal));

    private LogSummary Summary(bool inUse)
    {
        var (state, _, cursor) = BuildStateAndCursor(_reader, _state, inUse);
        return new LogSummary(_run, state, _state.Started, _state.Items.All(), _state.Items.Engine, Cursor: cursor);
    }

    private (RunState State, string RunHash, string Cursor) BuildStateAndCursor(LogReader reader, RunReadState state, bool inUse)
    {
        var runState = ComputeState(state.Items, state.Started, state.ClosedCleanly, inUse, state.Replaced);
        var runHash = ComputeRunHash(_profile.PlayerLog, state.Started, reader.Pid, reader.HeaderFingerprint, _runSaved);
        var cursor = FormatCursor(runHash, reader.Offset, state.ReportCount);
        return (runState, runHash, cursor);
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
