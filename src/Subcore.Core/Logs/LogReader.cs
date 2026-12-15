using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Subcore.Core.Logs;

/// <summary>
/// Reads <c>Player.log</c>, complete or still being written. The format is described in
/// docs/research/eng-926-logs-and-config.md.
/// </summary>
/// <remarks>Not safe for use from several threads at once.</remarks>
public sealed partial class LogReader(string path, ModIndex mods)
{
    private readonly EntryParser _parser = new(mods, Path.GetFileName(path));

    // The first bytes hold the start time, so they tell one run's log from the next.
    private byte[] _head = [];
    private readonly List<string> _headerLines = [];
    private long _offset;
    private long _pendingStartOffset;
    private int _line;
    private RawEntry? _pending;
    private RawEntry? _flushed;

    /// <summary>Current byte offset reached in the log file.</summary>
    public long Offset => _offset;

    /// <summary>When the game started, from the header. Null until the header is read.</summary>
    public DateTimeOffset? Started { get; private set; }

    /// <summary>The game's process id, from the header.</summary>
    public int? Pid { get; private set; }

    /// <summary>Whether the game ended normally. If not, it crashed, was killed, or is still running.</summary>
    public bool ClosedCleanly { get; private set; }

    internal string HeaderFingerprint => string.Join('\n', _headerLines);

    /// <summary>
    /// The entries added since the last call, or all of them the first time. They are read one by
    /// one, so a large log does not have to fit in memory. When a new run has replaced the log,
    /// this continues at the start of the new one, and <see cref="Started"/> changes.
    /// </summary>
    /// <param name="flush">
    /// Also return the last entry. Without this it is held back until the next entry starts or the
    /// log is closed, because more lines may follow. Ask for it once the game has ended.
    /// </param>
    public IEnumerable<LogEntry> Read(bool flush = false) =>
        ReadWithOffsets(flush).Select(item => item.Entry);

    internal IEnumerable<(LogEntry Entry, long StartOffset)> ReadWithOffsets(bool flush = false)
    {
        // The log is briefly absent while a new run moves the old one away.
        using var file = Open();
        if (file is not null)
        {
            if (IsNewRun(file))
            {
                if (Take() is { } last)
                    yield return last;
                _headerLines.Clear();
                (_offset, _pendingStartOffset, _line, _flushed, Started, Pid, ClosedCleanly) = (0, 0, 0, null, null, null, false);
            }

            file.Position = _offset;
            var buffer = new byte[1 << 16];
            var (start, searched, end) = (0, 0, 0);
            while (true)
            {
                var newline = Array.IndexOf(buffer, (byte)'\n', searched, end - searched);
                if (newline < 0)
                {
                    searched = end - start;
                    buffer.AsSpan(start, end - start).CopyTo(buffer);
                    (start, end) = (0, end - start);
                    if (end == buffer.Length)
                        Array.Resize(ref buffer, buffer.Length * 2);
                    var read = file.Read(buffer, end, buffer.Length - end);
                    end += read;
                    if (read > 0)
                        continue;
                    if (!flush || end == 0)
                        break;
                    newline = end;
                }

                var lineStartOffset = _offset;
                var finished = Add(Encoding.UTF8.GetString(buffer, start, newline - start).TrimEnd('\r'), lineStartOffset);
                _offset += Math.Min(newline + 1, end) - start;
                start = searched = Math.Min(newline + 1, end);
                if (finished is not null)
                    yield return finished.Value;
            }
        }

        if ((flush || ClosedCleanly) && Take() is { } held)
            yield return held;
    }

    private FileStream? Open()
    {
        try
        {
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private bool IsNewRun(FileStream file)
    {
        var head = new byte[256];
        head = head[..file.ReadAtLeast(head, head.Length, throwOnEndOfStream: false)];
        var isNew = file.Length < _offset || !head.AsSpan().StartsWith(_head);
        _head = head;
        return isNew;
    }

    /// <summary>Adds a line, and returns the entry before it if this line starts a new one.</summary>
    private (LogEntry Entry, long StartOffset)? Add(string line, long lineStartOffset)
    {
        _line++;
        if (ParseStart(line) is { } next)
        {
            var finished = Take();
            _pending = next;
            _pendingStartOffset = lineStartOffset;
            ClosedCleanly = next is { Category: null } && next.Lines[0] == "Log closed.";
            return finished;
        }

        if (_pending is null && _flushed is null)
        {
            if (!string.IsNullOrWhiteSpace(line))
                _headerLines.Add(line);
            ReadHeader(line);
            return null;
        }

        // Lines that arrive after their entry was flushed become an entry of their own.
        if (_pending is null)
        {
            _pending = _flushed! with { Line = _line, Lines = [] };
            _pendingStartOffset = lineStartOffset;
        }

        _pending.Lines.Add(line);
        return null;
    }

    private (LogEntry Entry, long StartOffset)? Take()
    {
        if (_pending is not { } entry)
            return null;
        var startOffset = _pendingStartOffset;
        (_pending, _flushed) = (null, entry);
        return entry.Lines.All(string.IsNullOrWhiteSpace) ? null : (_parser.Parse(entry), startOffset);
    }

    private RawEntry? ParseStart(string line)
    {
        if (line.Length < 30 || !char.IsAsciiDigit(line[0]) || EntryStart().Match(line) is not { Success: true } match)
            return null;
        if (!DateTime.TryParseExact(match.Groups[1].ValueSpan, "yyyy-MM-dd HH:mm:ss.fff",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return null;

        var severity = match.Groups[2].ValueSpan.Trim() switch
        {
            "TRACE" => LogSeverity.Trace,
            "DEBUG" => LogSeverity.Debug,
            "INFO" => LogSeverity.Info,
            "WARN" => LogSeverity.Warning,
            "ERROR" => LogSeverity.Error,
            _ => LogSeverity.Critical,
        };
        // Only the header has the UTC offset.
        var offset = Started?.Offset ?? TimeZoneInfo.Local.GetUtcOffset(time);
        var category = match.Groups[3].Success ? match.Groups[3].Value : null;
        return new RawEntry(new DateTimeOffset(time, offset), _line, severity, category, [match.Groups[4].Value]);
    }

    private void ReadHeader(string line)
    {
        if (line.StartsWith("Started:", StringComparison.Ordinal)
            && DateTimeOffset.TryParse(line["Started:".Length..], CultureInfo.InvariantCulture, out var started))
            Started = started;
        else if (line.StartsWith("Process:", StringComparison.Ordinal)
            && int.TryParse(line["Process:".Length..].Replace("pid", ""), CultureInfo.InvariantCulture, out var pid))
            Pid = pid;
    }

    [GeneratedRegex(@"^(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d\.\d{3}) (TRACE|DEBUG| INFO| WARN|ERROR| CRIT)(?: \[([^\]]+)\])? (.*)$")]
    private static partial Regex EntryStart();
}
