namespace Subcore.Core.Hosts;

internal enum ManagedBlockStatus
{
    MissingFile,
    Unreadable,
    MissingBlock,
    Malformed,
    Matched,
    Outdated,
}

internal static class ManagedBlockFile
{
    public const string BeginMarker = "<!-- subcore:begin -->";
    public const string EndMarker = "<!-- subcore:end -->";

    public static string Format(string rulesMarkdown) =>
        $"{BeginMarker}\n{rulesMarkdown.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n')}\n{EndMarker}";

    public static bool TryFind(string text, out int begin, out int end, out bool orphanedBegin)
    {
        begin = text.IndexOf(BeginMarker, StringComparison.Ordinal);
        end = begin >= 0
            ? text.IndexOf(EndMarker, begin + BeginMarker.Length, StringComparison.Ordinal)
            : -1;
        orphanedBegin = begin >= 0 && end < 0;
        return begin >= 0 && end >= 0;
    }

    public static bool Contains(string path)
    {
        if (!File.Exists(path))
            return false;

        try
        {
            var text = File.ReadAllText(path, AtomicFile.Utf8NoBom);
            return TryFind(text, out _, out _, out _);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static bool IsOnlyManagedBlock(string path)
    {
        if (!File.Exists(path))
            return false;

        try
        {
            var original = File.ReadAllText(path, AtomicFile.Utf8NoBom).Replace("\r\n", "\n", StringComparison.Ordinal);
            if (!TryFind(original, out var begin, out var end, out _))
                return false;

            return string.IsNullOrWhiteSpace(original[..begin])
                && string.IsNullOrWhiteSpace(original[(end + EndMarker.Length)..]);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static ManagedBlockStatus Check(string path, string rulesMarkdown)
    {
        if (!File.Exists(path))
            return ManagedBlockStatus.MissingFile;

        string text;
        try
        {
            text = File.ReadAllText(path, AtomicFile.Utf8NoBom).Replace("\r\n", "\n", StringComparison.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return ManagedBlockStatus.Unreadable;
        }

        if (!TryFind(text, out var begin, out var end, out var orphanedBegin))
            return orphanedBegin ? ManagedBlockStatus.Malformed : ManagedBlockStatus.MissingBlock;

        var expectedBlock = Format(rulesMarkdown);
        var actualBlock = text.Substring(begin, end + EndMarker.Length - begin);
        return string.Equals(actualBlock, expectedBlock, StringComparison.Ordinal)
            ? ManagedBlockStatus.Matched
            : ManagedBlockStatus.Outdated;
    }

    public static bool Matches(string path, string rulesMarkdown) =>
        Check(path, rulesMarkdown) == ManagedBlockStatus.Matched;

    public static bool Upsert(string path, string rulesMarkdown)
    {
        var block = Format(rulesMarkdown);
        if (!File.Exists(path))
        {
            AtomicFile.WriteText(path, block + "\n");
            return true;
        }

        var original = File.ReadAllText(path, AtomicFile.Utf8NoBom);
        var usesCrLf = original.Contains("\r\n", StringComparison.Ordinal);
        var normalized = usesCrLf ? original.Replace("\r\n", "\n", StringComparison.Ordinal) : original;

        var found = TryFind(normalized, out var begin, out var end, out var orphanedBegin);
        if (orphanedBegin)
        {
            throw new SubcoreException(
                $"Orphaned '{BeginMarker}' without matching '{EndMarker}' in '{path}'. Fix or remove the orphaned marker before syncing.");
        }

        string updated;
        if (found)
        {
            updated = string.Concat(
                normalized.AsSpan(0, begin),
                block,
                normalized.AsSpan(end + EndMarker.Length));
        }
        else if (string.IsNullOrWhiteSpace(normalized))
        {
            updated = block + "\n";
        }
        else
        {
            updated = normalized.TrimEnd('\n') + "\n\n" + block + "\n";
        }

        if (usesCrLf)
            updated = updated.Replace("\n", "\r\n", StringComparison.Ordinal);

        if (string.Equals(original, updated, StringComparison.Ordinal))
            return false;

        AtomicFile.WriteText(path, updated);
        return true;
    }

    public static bool Strip(string path, Action<string>? deleteFile = null)
    {
        if (!File.Exists(path))
            return false;

        var raw = File.ReadAllText(path, AtomicFile.Utf8NoBom);
        var usesCrLf = raw.Contains("\r\n", StringComparison.Ordinal);
        var original = usesCrLf ? raw.Replace("\r\n", "\n", StringComparison.Ordinal) : raw;
        if (!TryFind(original, out var begin, out var end, out _))
            return false;

        var before = original[..begin].TrimEnd('\n');
        var after = original[(end + EndMarker.Length)..].TrimStart('\n');

        if (string.IsNullOrWhiteSpace(before) && string.IsNullOrWhiteSpace(after))
        {
            (deleteFile ?? File.Delete)(path);
            return true;
        }

        string updated;
        if (string.IsNullOrWhiteSpace(before))
            updated = after.TrimEnd('\n') + "\n";
        else if (string.IsNullOrWhiteSpace(after))
            updated = before + "\n";
        else
            updated = before + "\n\n" + after.TrimEnd('\n') + "\n";

        if (usesCrLf)
            updated = updated.Replace("\n", "\r\n", StringComparison.Ordinal);

        AtomicFile.WriteText(path, updated);
        return true;
    }
}
