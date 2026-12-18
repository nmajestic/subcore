using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Subcore.Core.Launch;

public enum StopOutcome
{
    NotRunning,
    Normal,
    Forced,
    Crashed,
}

/// <param name="CrashReport">
/// The zip with the crash report, when the game crashed and wrote one. It holds a dump of the game's
/// memory, which can have private data in it: pass on the path, never the contents.
/// </param>
public sealed record StopResult(StopOutcome Outcome, string? CrashReport, bool CrashKilled = false);

public static class GameStopper
{
    // A game without a window can take 3 s to close, and one that is still loading 8 s.
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(15);

    // A crash report takes about 2 s.
    private static readonly TimeSpan CrashTimeout = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan StartTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan KillTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// A game that has crashed gets no signal, because that would stop it from writing its crash report.
    /// Dispose the <see cref="ProfileLock"/> first, or the profile never becomes free.
    /// </summary>
    public static StopResult Stop(
        TestProfile profile, int? onlyPid = null, TimeSpan? exitTimeout = null, TimeSpan? crashTimeout = null, TimeSpan? startTimeout = null) =>
        StopCoreAsync(profile, onlyPid, exitTimeout, crashTimeout, startTimeout, async: false, CancellationToken.None)
            .GetAwaiter()
            .GetResult();

    /// <summary>
    /// Asynchronously stops a running test game, waiting with <see cref="Task.Delay(int, CancellationToken)"/>
    /// instead of blocking the calling thread.
    /// </summary>
    public static Task<StopResult> StopAsync(
        TestProfile profile,
        int? onlyPid = null,
        TimeSpan? exitTimeout = null,
        TimeSpan? crashTimeout = null,
        TimeSpan? startTimeout = null,
        CancellationToken ct = default) =>
        StopCoreAsync(profile, onlyPid, exitTimeout, crashTimeout, startTimeout, async: true, ct);

    private static async Task<StopResult> StopCoreAsync(
        TestProfile profile,
        int? onlyPid,
        TimeSpan? exitTimeout,
        TimeSpan? crashTimeout,
        TimeSpan? startTimeout,
        bool async,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (onlyPid is not null && profile.GamePid != onlyPid)
            return new StopResult(StopOutcome.NotRunning, null);
        if (await WaitForGameAsync(profile, startTimeout ?? StartTimeout, async, ct).ConfigureAwait(false) is not { } pid
            || pid != (onlyPid ?? pid))
            return new StopResult(StopOutcome.NotRunning, null);

        var exitLimit = exitTimeout ?? ExitTimeout;
        var crashScanner = new CrashLogScanner(profile, pid);

        var crashed = HasCrashed();
        if (!crashed)
        {
            GameProcesses.Find(profile).Signal(GameProcesses.Terminate);
            await WaitUntilAsync(() => HasEnded() || (crashed = HasCrashed()), exitLimit, async, ct).ConfigureAwait(false);
            crashed = crashed || HasCrashed();
        }

        if (crashed)
        {
            // The crash handler holds the lock too, so once that is free the report is complete.
            if (await WaitUntilAsync(() => HasEnded() || FindReport(profile) is not null, crashTimeout ?? CrashTimeout, async, ct).ConfigureAwait(false))
                await WaitUntilAsync(HasEnded, exitLimit, async, ct).ConfigureAwait(false);
        }

        var killed = !HasEnded();
        if (killed)
        {
            GameProcesses.Find(profile).Signal(GameProcesses.Kill);
            if (!await WaitUntilAsync(HasEnded, KillTimeout, async, ct).ConfigureAwait(false))
            {
                var inspectCmd = OperatingSystem.IsWindows() ? $"tasklist /FI \"PID eq {pid}\"" : $"ps -s {pid}";
                throw new SubcoreException(
                    $"The game in profile '{profile.Name}' (process {pid}) is still there after it was killed. Check what it is doing with: {inspectCmd}");
            }
        }

        new RuntimeSessionStore(profile.Host).ClearGame(profile.Name, pid);

        return crashed
            ? new StopResult(StopOutcome.Crashed, FindReport(profile), killed)
            : new StopResult(killed ? StopOutcome.Forced : StopOutcome.Normal, null);

        // Asks for the lock, not for the process. An ended game is a zombie while its starter runs.
        bool HasEnded() => profile.GamePid != pid;

        // Only an unhandled exception is logged. A crash in native code just starts the handler.
        bool HasCrashed() => GameProcesses.Find(profile).HandlingCrash || crashScanner.HasCrash() || FindReport(profile) is not null;
    }

    internal static string? FindReport(TestProfile profile)
    {
        // The lock file was last written when the game started.
        var started = File.GetLastWriteTimeUtc(profile.LockFile);
        // An unfinished report ends in .zip.tmp.
        var folder = new DirectoryInfo(Path.Combine(profile.DataFolder, "Crashes"));
        return !folder.Exists ? null : folder.GetFiles("*.zip")
            .Where(file => file.LastWriteTimeUtc >= started)
            .MaxBy(file => file.LastWriteTimeUtc)?.FullName;
    }

    private static async ValueTask<int?> WaitForGameAsync(TestProfile profile, TimeSpan limit, bool async, CancellationToken ct)
    {
        // Between taking the lock and starting the game there is no process id, or only an old one.
        int? pid = null;
        if (!await WaitUntilAsync(() => (pid = profile.GamePid) is null ? !profile.InUse : GameProcesses.Find(profile).Any, limit, async, ct).ConfigureAwait(false))
            throw new SubcoreException(
                $"Profile '{profile.Name}' is in use, but no game is running in it. Another Subcore command may be about to start one. Try again in a moment.");
        return pid;
    }

    private sealed class CrashLogScanner(TestProfile profile, int pid)
    {
        private const int ReadBufferSize = 16 * 1024;
        private static ReadOnlySpan<byte> CrashMarkerBytes => " CRIT [Crash] === CRASH ==="u8;

        private long _offset;
        private bool _headerDone;
        private bool _isCurrent;
        private bool _crashFound;

        public bool HasCrash()
        {
            if (_crashFound)
                return true;

            // An earlier game can have had the same process id. The lock file was written when this one started.
            var log = profile.PlayerLog;
            try
            {
                if (!File.Exists(log) || File.GetLastWriteTimeUtc(log) < File.GetLastWriteTimeUtc(profile.LockFile))
                    return false;

                using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                var length = stream.Length;
                if (length < _offset)
                    Reset();

                if (length == _offset || (_headerDone && !_isCurrent))
                    return false;

                stream.Seek(_offset, SeekOrigin.Begin);
                return ScanFromCurrentPosition(stream);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or IOException)
            {
                return false;
            }
        }

        private void Reset()
        {
            _offset = 0;
            _headerDone = false;
            _isCurrent = false;
        }

        private bool ScanFromCurrentPosition(FileStream stream)
        {
            var buffer = new byte[ReadBufferSize];
            MemoryStream? partial = null;
            var position = _offset;

            try
            {
                while (true)
                {
                    var read = stream.Read(buffer, 0, buffer.Length);
                    if (read == 0)
                        break;

                    var segmentStart = 0;
                    for (var i = 0; i < read; i++)
                    {
                        if (buffer[i] != (byte)'\n')
                            continue;

                        var segment = buffer.AsSpan(segmentStart, i - segmentStart);
                        ReadOnlySpan<byte> lineBytes;
                        if (partial is { Length: > 0 })
                        {
                            partial.Write(segment);
                            lineBytes = partial.GetBuffer().AsSpan(0, (int)partial.Length);
                        }
                        else
                        {
                            lineBytes = segment;
                        }

                        var matched = ProcessCompleteLine(TrimTrailingCarriageReturn(lineBytes));
                        partial?.SetLength(0);

                        segmentStart = i + 1;
                        _offset = position + segmentStart;

                        if (matched)
                        {
                            _crashFound = true;
                            return true;
                        }

                        if (_headerDone && !_isCurrent)
                            return false;
                    }

                    if (segmentStart < read)
                    {
                        partial ??= new MemoryStream();
                        partial.Write(buffer.AsSpan(segmentStart, read - segmentStart));
                    }

                    position += read;
                }

                // Check an unterminated trailing line for the crash marker without advancing _offset past it.
                if (_headerDone && _isCurrent && partial is { Length: > 0 })
                {
                    var trailing = TrimTrailingCarriageReturn(partial.GetBuffer().AsSpan(0, (int)partial.Length));
                    if (trailing.EndsWith(CrashMarkerBytes))
                    {
                        _crashFound = true;
                        return true;
                    }
                }

                return false;
            }
            finally
            {
                partial?.Dispose();
            }
        }

        private bool ProcessCompleteLine(ReadOnlySpan<byte> line)
        {
            // The header ends at the first empty line. Without this pid in it, the log is from an earlier game.
            if (!_headerDone)
            {
                if (line.Length == 0)
                    _headerDone = true;
                else if (!_isCurrent && IsCurrentProcessLine(Encoding.UTF8.GetString(line), pid))
                    _isCurrent = true;

                return false;
            }

            return _isCurrent && line.EndsWith(CrashMarkerBytes);
        }

        private static ReadOnlySpan<byte> TrimTrailingCarriageReturn(ReadOnlySpan<byte> line) =>
            line.Length > 0 && line[^1] == (byte)'\r' ? line[..^1] : line;
    }

    private static bool IsCurrentProcessLine(string line, int pid)
    {
        if (!line.StartsWith("Process:", StringComparison.Ordinal))
            return false;

        if (line.EndsWith($" pid {pid}", StringComparison.Ordinal))
            return true;

        var markerIndex = line.LastIndexOf(" pid ", StringComparison.Ordinal);
        if (markerIndex < 0)
            return false;

        var pidSpan = line.AsSpan(markerIndex + 5).Trim();
        return int.TryParse(pidSpan, CultureInfo.InvariantCulture, out var loggedPid)
            && GameProcesses.IsInProcessGroup(loggedPid, pid);
    }

    private static async ValueTask<bool> WaitUntilAsync(Func<bool> condition, TimeSpan limit, bool async, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            if (watch.Elapsed > limit)
                return false;

            if (async)
            {
                await Task.Delay(50, ct).ConfigureAwait(false);
            }
            else
            {
                ct.ThrowIfCancellationRequested();
                Thread.Sleep(50);
            }
        }

        return true;
    }
}
