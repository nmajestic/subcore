using System.Diagnostics;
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
    private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(1);

    private readonly TestProfile _profile;
    private readonly TestRun _run;
    private readonly DateTime _runSaved;
    private readonly ModIndex _mods;
    private readonly LogReader _reader;
    private readonly LogItems _items = new();
    private readonly HashSet<string> _crashes = [];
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
    /// Like <see cref="Read()"/>, but first waits until the log stands still for a moment. Use this right
    /// after the game got ready, when it can still be writing the errors of its first frames.
    /// </summary>
    public LogSummary ReadWhenQuiet()
    {
        var time = Stopwatch.StartNew();
        var size = -1L;
        while (_profile.InUse && LogSize() is var newSize && newSize != size)
        {
            // A mod that logs every tick never stops. Then the last entry may be half written, so leave it out.
            if (time.Elapsed >= MaxWait)
                return Read(flush: false);
            size = newSize;
            Thread.Sleep(Poll);
        }

        return Read();
    }

    /// <summary>The run so far, or all of it when the game has ended.</summary>
    public LogSummary Read() => Read(flush: true);

    private LogSummary Read(bool flush)
    {
        // Asked first, so what the game writes just before it ends is not missed.
        var inUse = _profile.InUse;
        foreach (var _ in ReadLog(flush || !inUse))
        {
        }

        _ = AddReports().Count();
        return Summary(inUse);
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
            var newSize = LogSize();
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

    private long LogSize() => File.Exists(_profile.PlayerLog) ? new FileInfo(_profile.PlayerLog).Length : 0;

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
            if (_items.Add(entry) is { } item)
                yield return item;
        }

        static bool SameError(LogEntry logged, LogEntry refused) =>
            refused.Message.Split('\n').Where(line => line.Contains("Exception: ", StringComparison.Ordinal))
                .Any(line => logged.Message.Contains(line.Trim().Replace("---> ", ""), StringComparison.Ordinal));
    }

    private LogSummary Summary(bool inUse)
    {
        var state = _items.Problems.Any(item => item.Entry.Category == "Crash") ? RunState.Crashed
            : _closedCleanly ? RunState.ClosedCleanly
            : inUse && !_replaced ? (_started is null ? RunState.Starting : RunState.Running)
            : _started is not null ? RunState.Killed
            : throw new SubcoreException("The last game ended before it wrote a log. Try again with: subcore launch");
        return new LogSummary(_run, state, _started, _items.All(), _items.Engine);
    }

    private static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
}
