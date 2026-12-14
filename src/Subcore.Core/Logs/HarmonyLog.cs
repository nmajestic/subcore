using System.Globalization;

namespace Subcore.Core.Logs;

/// <summary>
/// Finds the patches Harmony refused in <c>harmony.log.txt</c>. The file is in the same folder as
/// <c>Player.log</c>, and only exists when the game ran with <c>HARMONY_DEBUG=1</c>.
/// </summary>
public static class HarmonyLog
{
    public const string FileName = "harmony.log.txt";

    internal const string Category = "Harmony";

    private const string Rejection = "Exception from user ";

    // What can follow a rejection without a line in between.
    private static readonly string[] Sections = [Rejection, "Harmony id=", "Patch: "];

    /// <param name="started">
    /// When the run started, from <see cref="LogReader.Started"/>. Harmony adds to the file of
    /// earlier runs, so this leaves those out. Null reads all of it.
    /// </param>
    /// <returns>The errors, or nothing when there is no such file.</returns>
    public static IReadOnlyList<LogEntry> Read(string path, DateTimeOffset? started, ModIndex mods)
    {
        if (!File.Exists(path))
            return [];

        var parser = new EntryParser(mods, Path.GetFileName(path));
        var entries = new List<LogEntry>();
        // The log has whole seconds only.
        var from = started?.AddSeconds(-1) ?? DateTimeOffset.MinValue;
        var time = DateTimeOffset.MinValue;
        RawEntry? block = null;
        var number = 0;
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (reader.ReadLine() is { } line)
        {
            number++;
            var text = line.StartsWith("### ", StringComparison.Ordinal) ? line[4..] : null;
            if (text is null || Sections.Any(section => text.StartsWith(section, StringComparison.Ordinal)))
                Finish();
            if (text is null)
                continue;

            if (text.StartsWith(Rejection, StringComparison.Ordinal))
                block = new RawEntry(time, number, LogSeverity.Error, Category, [text]);
            else if (block is not null)
                block.Lines.Add(text);
            else if (text.StartsWith("At ", StringComparison.Ordinal)
                && DateTime.TryParseExact(text[3..], "yyyy-MM-dd HH.mm.ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                time = new DateTimeOffset(at, started?.Offset ?? TimeZoneInfo.Local.GetUtcOffset(at));
        }

        Finish();
        return entries;

        void Finish()
        {
            if (block is not null && block.Time >= from)
            {
                var entry = parser.Parse(block);
                // Harmony writes the same error again for each level it passes through.
                if (entries.LastOrDefault()?.Message != entry.Message)
                    entries.Add(entry);
            }

            block = null;
        }
    }
}
