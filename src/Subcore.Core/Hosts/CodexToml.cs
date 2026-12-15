using System.Globalization;
using System.Text;

namespace Subcore.Core.Hosts;

internal enum TomlRemoveStatus
{
    NotFound,
    Removed,
    Malformed,
}

internal readonly record struct CodexServerInfo(McpServerCommand? Command, bool Disabled);

/// <summary>
/// Minimal, structure-preserving TOML reader/editor for <c>~/.codex/config.toml</c>'s <c>[mcp_servers.subcore]</c> section.
/// Preserves all existing comments, formatting, and unrelated tables verbatim and rejects malformed TOML safely.
/// </summary>
internal static class CodexToml
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static CodexServerInfo TryReadServerFromFile(string path)
    {
        if (!File.Exists(path))
            return new CodexServerInfo(null, false);

        try
        {
            return TryReadServer(File.ReadAllText(path, Utf8NoBom));
        }
        catch (IOException)
        {
            return new CodexServerInfo(null, false);
        }
        catch (UnauthorizedAccessException)
        {
            return new CodexServerInfo(null, false);
        }
    }

    public static CodexServerInfo TryReadServer(string content)
    {
        if (!TryScan(content, out var doc) || doc.HasConflictingInlineSubcore)
            return new CodexServerInfo(null, false);

        var subcoreSections = doc.Sections
            .Where(s => !s.IsArrayTable && IsSubcoreSection(s.Path))
            .ToList();

        if (subcoreSections.Count != 1)
            return new CodexServerInfo(null, false);

        var section = subcoreSections[0];
        string? command = null;
        IReadOnlyList<string>? args = null;
        var disabled = false;
        var seenCommand = false;
        var seenArgs = false;
        var seenEnabled = false;

        foreach (var entry in section.Entries)
        {
            if (entry.KeyPath.Count != 1)
                continue;

            var key = entry.KeyPath[0];
            if (string.Equals(key, "command", StringComparison.Ordinal))
            {
                if (seenCommand)
                    return new CodexServerInfo(null, false);
                seenCommand = true;
                if (!TryParseStringValue(entry.RawValue, out var cmd) || string.IsNullOrWhiteSpace(cmd))
                    return new CodexServerInfo(null, false);
                command = cmd;
            }
            else if (string.Equals(key, "args", StringComparison.Ordinal))
            {
                if (seenArgs)
                    return new CodexServerInfo(null, false);
                seenArgs = true;
                if (!TryParseStringArrayValue(entry.RawValue, out var parsedArgs))
                    return new CodexServerInfo(null, false);
                args = parsedArgs;
            }
            else if (string.Equals(key, "enabled", StringComparison.Ordinal))
            {
                if (seenEnabled)
                    return new CodexServerInfo(null, false);
                seenEnabled = true;
                var trimmed = StripInlineComment(entry.RawValue).Trim();
                if (string.Equals(trimmed, "false", StringComparison.Ordinal))
                    disabled = true;
                else if (string.Equals(trimmed, "true", StringComparison.Ordinal))
                    disabled = false;
            }
        }

        if (command is null)
            return new CodexServerInfo(null, false);

        return new CodexServerInfo(new McpServerCommand(command, args ?? []), disabled);
    }

    public static bool HasServer(string path, McpServerCommand expected)
    {
        if (!File.Exists(path))
            return false;

        string content;
        try
        {
            content = File.ReadAllText(path, Utf8NoBom);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        var info = TryReadServer(content);
        return info.Command is not null
            && string.Equals(info.Command.Command, expected.Command, StringComparison.Ordinal)
            && info.Command.Args.SequenceEqual(expected.Args, StringComparer.Ordinal);
    }

    public static bool TryUpsertServer(string? existingContent, McpServerCommand mcp, out string updatedContent)
    {
        updatedContent = string.Empty;
        var source = existingContent ?? string.Empty;
        if (!TryScan(source, out var doc))
            return false;

        if (doc.HasConflictingInlineSubcore)
            return false;

        var subcoreSections = doc.Sections
            .Where(s => !s.IsArrayTable && IsSubcoreSection(s.Path))
            .ToList();

        if (subcoreSections.Count > 1)
            return false;

        var commandLine = $"command = {FormatBasicString(mcp.Command)}";
        var argsLine = $"args = {FormatStringArray(mcp.Args)}";

        var lines = new List<string>(doc.Lines);
        if (subcoreSections.Count == 1)
        {
            var section = subcoreSections[0];
            var commandEntries = section.Entries.Where(e => e.KeyPath.Count == 1 && e.KeyPath[0] == "command").ToList();
            var argsEntries = section.Entries.Where(e => e.KeyPath.Count == 1 && e.KeyPath[0] == "args").ToList();
            if (commandEntries.Count > 1 || argsEntries.Count > 1)
                return false;

            var commandEntry = commandEntries.FirstOrDefault();
            var argsEntry = argsEntries.FirstOrDefault();

            var replacements = new List<(int Start, int End, string Replacement)>();
            if (commandEntry is not null)
                replacements.Add((commandEntry.StartLine, commandEntry.EndLine, commandLine));
            if (argsEntry is not null)
                replacements.Add((argsEntry.StartLine, argsEntry.EndLine, argsLine));

            foreach (var (start, end, replacement) in replacements.OrderByDescending(r => r.Start))
            {
                lines.RemoveRange(start, end - start + 1);
                lines.Insert(start, replacement);
            }

            var insertAt = section.HeaderLine + 1;
            if (commandEntry is null)
            {
                lines.Insert(insertAt, commandLine);
                insertAt++;
            }

            if (argsEntry is null)
            {
                if (commandEntry is not null)
                {
                    // Insert right after the updated command line.
                    var cmdIdx = lines.FindIndex(section.HeaderLine + 1, l => l == commandLine);
                    insertAt = cmdIdx >= 0 ? cmdIdx + 1 : section.HeaderLine + 1;
                }

                lines.Insert(insertAt, argsLine);
            }

            updatedContent = JoinLines(lines);
            return true;
        }

        // Trim trailing empty lines so we insert a single clean blank separator when non-empty.
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
            lines.RemoveAt(lines.Count - 1);

        if (lines.Count > 0)
            lines.Add(string.Empty);

        lines.Add("[mcp_servers.subcore]");
        lines.Add(commandLine);
        lines.Add(argsLine);

        updatedContent = JoinLines(lines);
        return true;
    }

    public static TomlRemoveStatus TryRemoveServer(string existingContent, out string updatedContent)
    {
        updatedContent = existingContent;
        if (!TryScan(existingContent, out var doc))
            return TomlRemoveStatus.Malformed;

        var matchingSections = doc.Sections
            .Where(s => IsSubcoreOrSubtable(s.Path))
            .OrderByDescending(s => s.HeaderLine)
            .ToList();

        if (matchingSections.Count == 0)
            return doc.HasConflictingInlineSubcore ? TomlRemoveStatus.Malformed : TomlRemoveStatus.NotFound;

        if (doc.HasConflictingInlineSubcore)
            return TomlRemoveStatus.Malformed;

        var lines = new List<string>(doc.Lines);
        foreach (var section in matchingSections)
        {
            var start = section.HeaderLine;
            var endExclusive = section.EndLineExclusive;

            // Preserve leading comment blocks attached directly to the following [table] header.
            if (endExclusive < lines.Count)
            {
                while (endExclusive > start + 1 && lines[endExclusive - 1].TrimStart().StartsWith('#'))
                    endExclusive--;
            }

            // Remove the section lines.
            lines.RemoveRange(start, endExclusive - start);

            // Collapse adjacent duplicate blank lines at the splice point.
            while (start > 0 && start < lines.Count &&
                   string.IsNullOrWhiteSpace(lines[start - 1]) &&
                   string.IsNullOrWhiteSpace(lines[start]))
            {
                lines.RemoveAt(start);
            }

            // If removing a section left leading blank lines at start of file, trim them.
            if (start == 0)
            {
                while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[0]))
                    lines.RemoveAt(0);
            }
        }

        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1]))
            lines.RemoveAt(lines.Count - 1);

        updatedContent = lines.Count == 0 ? string.Empty : JoinLines(lines);
        return TomlRemoveStatus.Removed;
    }

    private static string JoinLines(List<string> lines) =>
        lines.Count == 0 ? string.Empty : string.Join('\n', lines) + "\n";

    private static bool IsSubcoreSection(IReadOnlyList<string> path) =>
        path.Count == 2 &&
        string.Equals(path[0], "mcp_servers", StringComparison.Ordinal) &&
        string.Equals(path[1], "subcore", StringComparison.Ordinal);

    private static bool IsSubcoreOrSubtable(IReadOnlyList<string> path) =>
        path.Count >= 2 &&
        string.Equals(path[0], "mcp_servers", StringComparison.Ordinal) &&
        string.Equals(path[1], "subcore", StringComparison.Ordinal);

    private static string FormatBasicString(string value)
    {
        var sb = new StringBuilder(value.Length + 2);
        sb.Append('"');
        foreach (var ch in value)
        {
            switch (ch)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\b': sb.Append("\\b"); break;
                case '\t': sb.Append("\\t"); break;
                case '\n': sb.Append("\\n"); break;
                case '\f': sb.Append("\\f"); break;
                case '\r': sb.Append("\\r"); break;
                default:
                    if (ch < 0x20 || ch == 0x7F)
                        sb.Append("\\u").Append(((int)ch).ToString("X4", CultureInfo.InvariantCulture));
                    else
                        sb.Append(ch);
                    break;
            }
        }

        sb.Append('"');
        return sb.ToString();
    }

    private static string FormatStringArray(IReadOnlyList<string> args)
    {
        if (args.Count == 0)
            return "[]";

        return "[" + string.Join(", ", args.Select(FormatBasicString)) + "]";
    }

    private sealed record TomlEntry(IReadOnlyList<string> KeyPath, int StartLine, int EndLine, string RawValue);

    private sealed class TomlSection(IReadOnlyList<string> path, bool isArrayTable, int headerLine)
    {
        public IReadOnlyList<string> Path { get; } = path;
        public bool IsArrayTable { get; } = isArrayTable;
        public int HeaderLine { get; } = headerLine;
        public int EndLineExclusive { get; set; }
        public List<TomlEntry> Entries { get; } = [];
    }

    private sealed record TomlDocument(
        IReadOnlyList<string> Lines,
        IReadOnlyList<TomlSection> Sections,
        bool HasConflictingInlineSubcore);

    private static bool TryScan(string content, out TomlDocument document)
    {
        document = default!;
        var normalized = content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        var rawLines = normalized.Length == 0
            ? []
            : (normalized.EndsWith('\n') ? normalized[..^1] : normalized).Split('\n');

        var sections = new List<TomlSection>();
        TomlSection? currentSection = null;
        var hasConflictingInlineSubcore = false;

        var i = 0;
        while (i < rawLines.Length)
        {
            var line = rawLines[i];
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed.StartsWith('#'))
            {
                i++;
                continue;
            }

            if (trimmed.StartsWith('['))
            {
                if (!TryParseTableHeader(trimmed, out var path, out var isArrayTable))
                    return false;

                if (currentSection is not null)
                    currentSection.EndLineExclusive = i;

                currentSection = new TomlSection(path, isArrayTable, i);
                sections.Add(currentSection);
                i++;
                continue;
            }

            if (!TrySplitKeyValue(line, out var keyPath, out var valueStart))
                return false;

            if (IsConflictingSubcoreKey(currentSection?.Path, keyPath))
                hasConflictingInlineSubcore = true;

            var valueBuilder = new StringBuilder();
            var firstValuePart = line[valueStart..];
            valueBuilder.Append(firstValuePart);

            if (!TryScanValue(rawLines, ref i, valueStart, valueBuilder))
                return false;

            var endLine = i;
            var rawValue = valueBuilder.ToString().Trim();
            if (rawValue.Length == 0)
                return false;

            if (currentSection is not null)
                currentSection.Entries.Add(new TomlEntry(keyPath, endLine - CountLines(valueBuilder) + 1, endLine, rawValue));

            i++;
        }

        if (currentSection is not null)
            currentSection.EndLineExclusive = rawLines.Length;

        document = new TomlDocument(rawLines, sections, hasConflictingInlineSubcore);
        return true;
    }

    private static int CountLines(StringBuilder sb)
    {
        var count = 1;
        for (var k = 0; k < sb.Length; k++)
        {
            if (sb[k] == '\n')
                count++;
        }

        return count;
    }

    private static bool IsConflictingSubcoreKey(IReadOnlyList<string>? sectionPath, IReadOnlyList<string> keyPath)
    {
        if (sectionPath is null || sectionPath.Count == 0)
        {
            return keyPath.Count >= 1
                && string.Equals(keyPath[0], "mcp_servers", StringComparison.Ordinal)
                && (keyPath.Count == 1 || string.Equals(keyPath[1], "subcore", StringComparison.Ordinal));
        }

        if (sectionPath.Count == 1 &&
            string.Equals(sectionPath[0], "mcp_servers", StringComparison.Ordinal) &&
            keyPath.Count >= 1 &&
            string.Equals(keyPath[0], "subcore", StringComparison.Ordinal))
        {
            return true;
        }

        return false;
    }

    private static bool TryParseTableHeader(string trimmed, out IReadOnlyList<string> path, out bool isArrayTable)
    {
        path = [];
        isArrayTable = false;

        var pos = 0;
        if (trimmed.StartsWith("[[", StringComparison.Ordinal))
        {
            isArrayTable = true;
            pos = 2;
        }
        else if (trimmed.StartsWith('['))
        {
            pos = 1;
        }
        else
        {
            return false;
        }

        if (!TryParseKeyPath(trimmed, ref pos, out var segments))
            return false;

        SkipWhitespace(trimmed, ref pos);
        if (isArrayTable)
        {
            if (pos + 1 >= trimmed.Length || trimmed[pos] != ']' || trimmed[pos + 1] != ']')
                return false;
            pos += 2;
        }
        else
        {
            if (pos >= trimmed.Length || trimmed[pos] != ']')
                return false;
            pos++;
        }

        SkipWhitespace(trimmed, ref pos);
        if (pos < trimmed.Length && trimmed[pos] != '#')
            return false;

        path = segments;
        return true;
    }

    private static bool TrySplitKeyValue(string line, out IReadOnlyList<string> keyPath, out int valueStart)
    {
        keyPath = [];
        valueStart = 0;

        var pos = 0;
        SkipWhitespace(line, ref pos);
        if (!TryParseKeyPath(line, ref pos, out var segments))
            return false;

        SkipWhitespace(line, ref pos);
        if (pos >= line.Length || line[pos] != '=')
            return false;

        pos++;
        SkipWhitespace(line, ref pos);
        if (pos >= line.Length || line[pos] == '#')
            return false;

        keyPath = segments;
        valueStart = pos;
        return true;
    }

    private static bool TryParseKeyPath(string text, ref int pos, out List<string> segments)
    {
        segments = [];
        while (true)
        {
            SkipWhitespace(text, ref pos);
            if (!TryParseKeySegment(text, ref pos, out var seg))
                return false;
            segments.Add(seg);

            SkipWhitespace(text, ref pos);
            if (pos < text.Length && text[pos] == '.')
            {
                pos++;
                continue;
            }

            break;
        }

        return segments.Count > 0;
    }

    private static bool TryParseKeySegment(string text, ref int pos, out string segment)
    {
        segment = string.Empty;
        if (pos >= text.Length)
            return false;

        if (text[pos] == '"')
            return TryParseBasicString(text, ref pos, out segment);

        if (text[pos] == '\'')
            return TryParseLiteralString(text, ref pos, out segment);

        var start = pos;
        while (pos < text.Length && IsBareKeyChar(text[pos]))
            pos++;

        if (pos == start)
            return false;

        segment = text[start..pos];
        return true;
    }

    private static bool IsBareKeyChar(char c) =>
        (c >= 'a' && c <= 'z') ||
        (c >= 'A' && c <= 'Z') ||
        (c >= '0' && c <= '9') ||
        c == '_' || c == '-';

    private static bool TryScanValue(string[] lines, ref int lineIdx, int startCol, StringBuilder valueBuilder)
    {
        var bracketDepth = 0;
        var braceDepth = 0;
        var inMultiBasic = false;
        var inMultiLiteral = false;
        var col = startCol;

        while (true)
        {
            var line = lines[lineIdx];
            while (col < line.Length)
            {
                if (inMultiBasic)
                {
                    if (line[col] == '\\')
                    {
                        col += 2;
                        continue;
                    }

                    if (col + 2 < line.Length && line[col] == '"' && line[col + 1] == '"' && line[col + 2] == '"')
                    {
                        col += 3;
                        while (col < line.Length && line[col] == '"')
                            col++;
                        inMultiBasic = false;
                        continue;
                    }

                    col++;
                    continue;
                }

                if (inMultiLiteral)
                {
                    if (col + 2 < line.Length && line[col] == '\'' && line[col + 1] == '\'' && line[col + 2] == '\'')
                    {
                        col += 3;
                        while (col < line.Length && line[col] == '\'')
                            col++;
                        inMultiLiteral = false;
                        continue;
                    }

                    col++;
                    continue;
                }

                var ch = line[col];
                if (ch == '#')
                {
                    col = line.Length;
                    break;
                }

                if (ch == '"')
                {
                    if (col + 2 < line.Length && line[col + 1] == '"' && line[col + 2] == '"')
                    {
                        inMultiBasic = true;
                        col += 3;
                        continue;
                    }

                    if (!TryParseBasicString(line, ref col, out _))
                        return false;
                    continue;
                }

                if (ch == '\'')
                {
                    if (col + 2 < line.Length && line[col + 1] == '\'' && line[col + 2] == '\'')
                    {
                        inMultiLiteral = true;
                        col += 3;
                        continue;
                    }

                    if (!TryParseLiteralString(line, ref col, out _))
                        return false;
                    continue;
                }

                if (ch == '[')
                {
                    bracketDepth++;
                    col++;
                    continue;
                }

                if (ch == ']')
                {
                    if (bracketDepth == 0)
                        return false;
                    bracketDepth--;
                    col++;
                    continue;
                }

                if (ch == '{')
                {
                    braceDepth++;
                    col++;
                    continue;
                }

                if (ch == '}')
                {
                    if (braceDepth == 0)
                        return false;
                    braceDepth--;
                    col++;
                    continue;
                }

                col++;
            }

            if (!inMultiBasic && !inMultiLiteral && bracketDepth == 0 && braceDepth == 0)
                return true;

            lineIdx++;
            if (lineIdx >= lines.Length)
                return false;

            valueBuilder.Append('\n').Append(lines[lineIdx]);
            col = 0;
        }
    }

    private static bool TryParseStringValue(string rawValue, out string value)
    {
        value = string.Empty;
        var pos = 0;
        SkipWhitespace(rawValue, ref pos);
        if (pos >= rawValue.Length)
            return false;

        bool ok;
        if (rawValue[pos] == '"')
            ok = TryParseBasicString(rawValue, ref pos, out value);
        else if (rawValue[pos] == '\'')
            ok = TryParseLiteralString(rawValue, ref pos, out value);
        else
            return false;

        if (!ok)
            return false;

        SkipWhitespace(rawValue, ref pos);
        return pos >= rawValue.Length || rawValue[pos] == '#';
    }

    private static bool TryParseStringArrayValue(string rawValue, out IReadOnlyList<string> values)
    {
        values = [];
        var pos = 0;
        SkipWhitespaceAndComments(rawValue, ref pos);
        if (pos >= rawValue.Length || rawValue[pos] != '[')
            return false;
        pos++;

        var list = new List<string>();
        while (true)
        {
            SkipWhitespaceAndComments(rawValue, ref pos);
            if (pos >= rawValue.Length)
                return false;

            if (rawValue[pos] == ']')
            {
                pos++;
                break;
            }

            string item;
            if (rawValue[pos] == '"')
            {
                if (!TryParseBasicString(rawValue, ref pos, out item))
                    return false;
            }
            else if (rawValue[pos] == '\'')
            {
                if (!TryParseLiteralString(rawValue, ref pos, out item))
                    return false;
            }
            else
            {
                return false;
            }

            list.Add(item);
            SkipWhitespaceAndComments(rawValue, ref pos);
            if (pos >= rawValue.Length)
                return false;

            if (rawValue[pos] == ',')
            {
                pos++;
                continue;
            }

            if (rawValue[pos] == ']')
            {
                pos++;
                break;
            }

            return false;
        }

        SkipWhitespaceAndComments(rawValue, ref pos);
        if (pos < rawValue.Length)
            return false;

        values = list;
        return true;
    }

    private static bool TryParseBasicString(string text, ref int pos, out string value)
    {
        value = string.Empty;
        if (pos >= text.Length || text[pos] != '"')
            return false;

        pos++;
        var sb = new StringBuilder();
        while (pos < text.Length)
        {
            var ch = text[pos++];
            if (ch == '"')
            {
                value = sb.ToString();
                return true;
            }

            if (ch == '\n' || ch == '\r')
                return false;

            if (ch == '\\')
            {
                if (pos >= text.Length)
                    return false;

                var esc = text[pos++];
                switch (esc)
                {
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'u':
                        if (pos + 4 > text.Length
                            || !int.TryParse(text.AsSpan(pos, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var u4)
                            || (u4 is >= 0xD800 and <= 0xDFFF))
                            return false;
                        sb.Append((char)u4);
                        pos += 4;
                        break;
                    case 'U':
                        if (pos + 8 > text.Length
                            || !int.TryParse(text.AsSpan(pos, 8), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var u8)
                            || u8 < 0
                            || u8 > 0x10FFFF
                            || (u8 is >= 0xD800 and <= 0xDFFF))
                            return false;
                        sb.Append(char.ConvertFromUtf32(u8));
                        pos += 8;
                        break;
                    default:
                        return false;
                }

                continue;
            }

            sb.Append(ch);
        }

        return false;
    }

    private static bool TryParseLiteralString(string text, ref int pos, out string value)
    {
        value = string.Empty;
        if (pos >= text.Length || text[pos] != '\'')
            return false;

        pos++;
        var start = pos;
        while (pos < text.Length)
        {
            var ch = text[pos];
            if (ch == '\'')
            {
                value = text[start..pos];
                pos++;
                return true;
            }

            if (ch == '\n' || ch == '\r')
                return false;

            pos++;
        }

        return false;
    }

    private static string StripInlineComment(string raw)
    {
        var inDouble = false;
        var inSingle = false;
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (inDouble)
            {
                if (ch == '\\' && i + 1 < raw.Length)
                    i++;
                else if (ch == '"')
                    inDouble = false;
            }
            else if (inSingle)
            {
                if (ch == '\'')
                    inSingle = false;
            }
            else if (ch == '"')
            {
                inDouble = true;
            }
            else if (ch == '\'')
            {
                inSingle = true;
            }
            else if (ch == '#')
            {
                return raw[..i];
            }
        }

        return raw;
    }

    private static void SkipWhitespace(string text, ref int pos)
    {
        while (pos < text.Length && (text[pos] == ' ' || text[pos] == '\t'))
            pos++;
    }

    private static void SkipWhitespaceAndComments(string text, ref int pos)
    {
        while (pos < text.Length)
        {
            var ch = text[pos];
            if (ch is ' ' or '\t' or '\r' or '\n')
            {
                pos++;
                continue;
            }

            if (ch == '#')
            {
                while (pos < text.Length && text[pos] != '\n')
                    pos++;
                continue;
            }

            break;
        }
    }
}
