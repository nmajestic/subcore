using System.Globalization;
using System.IO.Compression;
using System.Text.Json;

namespace Subcore.Core.Logs;

/// <summary>
/// Reads crashes in native code from the game's <c>Crashes</c> folder. The game's log just stops
/// at one. Other crashes are in the log itself, as a <c>Crash</c> entry.
/// </summary>
/// <remarks>
/// Only <c>core.crashreport.json</c> is read. Never open the zip's <c>core</c> file: it is the
/// game's memory, with the environment variables and everything else in it.
/// </remarks>
public static class CrashReports
{
    /// <param name="folder">The <c>Crashes</c> folder next to <c>Logs</c>.</param>
    /// <param name="started">When the run started. Earlier crashes are left out. Null reads all of them.</param>
    /// <returns>
    /// The crashes, oldest first. The game writes the zip after it has ended and renames it when
    /// complete, so it can be some seconds late.
    /// </returns>
    public static IReadOnlyList<LogEntry> Read(string folder, DateTimeOffset? started, ModIndex mods)
    {
        if (!Directory.Exists(folder))
            return [];

        var entries = new List<LogEntry>();
        foreach (var zip in Directory.GetFiles(folder, "*.zip").Order(StringComparer.Ordinal))
        {
            if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(zip), "yyyy-MM-dd_HH-mm-ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var name))
                continue;
            var time = new DateTimeOffset(name, started?.Offset ?? TimeZoneInfo.Local.GetUtcOffset(name));
            if (time >= (started?.AddSeconds(-1) ?? DateTimeOffset.MinValue) && ReadZip(zip, time, mods) is { } entry)
                entries.Add(entry);
        }

        return entries;
    }

    private static LogEntry? ReadZip(string zip, DateTimeOffset time, ModIndex mods)
    {
        try
        {
            using var archive = ZipFile.OpenRead(zip);
            if (archive.Entries.FirstOrDefault(file => file.Name == "core.crashreport.json") is not { } report)
                return null;
            using var stream = report.Open();
            using var json = JsonDocument.Parse(stream);
            var thread = json.RootElement.GetProperty("payload").GetProperty("threads").EnumerateArray()
                .FirstOrDefault(thread => Text(thread, "crashed") == "true");
            if (thread.ValueKind == JsonValueKind.Undefined || Text(thread, "managed_exception_type") is not null)
                return null;

            var parser = new EntryParser(mods, Path.GetFileName(zip));
            var frames = thread.GetProperty("stack_frames").EnumerateArray().Select(frame => Frame(frame, parser)).ToList();
            return new LogEntry(time, 0, LogSeverity.Critical, "Crash",
                "The game crashed in native code, so its log stops without an error.",
                frames,
                frames.Select(frame => frame.Mod).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                Source = Path.GetFileName(zip),
                IsRootCause = true,
            };
        }
        catch (Exception e) when (e is InvalidDataException or IOException or JsonException
            or KeyNotFoundException or InvalidOperationException)
        {
            return null;
        }
    }

    private static LogFrame Frame(JsonElement frame, EntryParser parser)
    {
        if (Text(frame, "method_name") is { } method)
            return parser.Frame(Text(frame, "filename") is { } file ? $"{method} in {file}" : method);
        var text = $"{Text(frame, "unmanaged_name") ?? "unknown function"} in {Text(frame, "native_module") ?? "unknown module"}";
        return new LogFrame(LogScrubber.Scrub(text), LogFrameKind.Engine, null);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
