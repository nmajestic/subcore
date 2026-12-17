using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Subcore.FakeRimWorld;

internal sealed record FakeGameScript(int Year, int Hour, bool WriteLogHeader, string Before, string Script);

internal static class Program
{
    private static readonly UTF8Encoding Utf8NoBom = new(false);

    public static int Main(string[] args)
    {
        if (args.Length >= 2 && string.Equals(args[0], "--sleep-seconds", StringComparison.Ordinal))
        {
            if (double.TryParse(args[1], CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
                Thread.Sleep(TimeSpan.FromSeconds(seconds));
            return 0;
        }

        var scriptPath = Path.Combine(AppContext.BaseDirectory, "fake-game-script.json");
        if (!File.Exists(scriptPath))
            return 1;

        FakeGameScript? config;
        using (var scriptStream = new FileStream(scriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            config = JsonSerializer.Deserialize<FakeGameScript>(scriptStream);
        if (config is null)
            return 1;

        var logPath = ResolveLogPath(args);
        if (string.IsNullOrEmpty(logPath))
            return 1;

        var logsDir = Path.GetDirectoryName(logPath)!;
        var dataDir = Path.GetDirectoryName(logsDir)!;
        Directory.CreateDirectory(logsDir);
        Directory.CreateDirectory(Path.Combine(dataDir, "Crashes"));
        Environment.CurrentDirectory = logsDir;

        if (!string.IsNullOrWhiteSpace(config.Before))
        {
            var beforeExit = ExecuteBlock(config.Before, config, logPath, args);
            if (beforeExit is { } code)
                return code;
        }

        if (config.WriteLogHeader)
        {
            var header = $"Started:   {config.Year:D4}-12-14 {config.Hour:D2}:00:00.000 +00:00\nProcess:   pid {Environment.ProcessId}\n\n";
            WriteShared(logPath, header, append: false);
        }

        if (!string.IsNullOrWhiteSpace(config.Script))
        {
            var scriptExit = ExecuteBlock(config.Script, config, logPath, args);
            if (scriptExit is { } code)
                return code;
        }

        return 0;
    }

    private static string? ResolveLogPath(string[] args)
    {
        for (var i = 0; i < args.Length - 1; i++)
        {
            if (string.Equals(args[i], "-logFile", StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(args[i + 1]))
                return Path.GetFullPath(args[i + 1]);
        }

        var xdg = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        if (string.IsNullOrWhiteSpace(xdg))
            return null;

        return Path.Combine(xdg, "unity3d", "Ludeon Studios", "RimWorld by Ludeon Studios", "Logs", "Player.log");
    }

    private static int? ExecuteBlock(string block, FakeGameScript config, string logPath, string[] args)
    {
        foreach (var rawLine in block.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            // Handle `while [ ! -e <path> ]; do sleep <seconds>; done` as a single unit before splitting on ';'.
            if (TryExecuteWaitFileLoop(line))
                continue;

            foreach (var stmt in SplitStatements(line))
            {
                var trimmed = stmt.Trim();
                if (trimmed.Length == 0)
                    continue;

                var exitCode = ExecuteStatement(trimmed, config, logPath, args);
                if (exitCode is not null)
                    return exitCode;
            }
        }

        return null;
    }

    private static bool TryExecuteWaitFileLoop(string line)
    {
        if (!line.StartsWith("while [ ! -e ", StringComparison.Ordinal))
            return false;

        var bracketEnd = line.IndexOf(" ];", StringComparison.Ordinal);
        if (bracketEnd < 0)
            return false;

        var target = Unquote(line["while [ ! -e ".Length..bracketEnd].Trim());
        var sleepMs = 50;
        var sleepIndex = line.IndexOf("sleep ", bracketEnd, StringComparison.Ordinal);
        if (sleepIndex >= 0)
        {
            var rest = line[(sleepIndex + "sleep ".Length)..];
            var end = rest.IndexOfAny([';', ' ', '\t']);
            var numText = end >= 0 ? rest[..end] : rest;
            if (double.TryParse(numText, CultureInfo.InvariantCulture, out var secs) && secs > 0)
                sleepMs = Math.Max(10, (int)(secs * 1000));
        }

        while (!File.Exists(target))
            Thread.Sleep(sleepMs);

        return true;
    }

    private static int? ExecuteStatement(string statement, FakeGameScript config, string logPath, string[] args)
    {
        var tokens = Tokenize(statement, args);
        if (tokens.Count == 0)
            return null;

        var idx = 0;
        if (tokens[0] == "exec")
        {
            idx = 1;
            if (idx >= tokens.Count)
                return null;
        }

        var cmd = tokens[idx];
        switch (cmd)
        {
            case "log":
                {
                    if (idx + 2 >= tokens.Count)
                        return null;
                    var ts = tokens[idx + 1];
                    var message = tokens[idx + 2];
                    var category = idx + 3 < tokens.Count ? tokens[idx + 3] : "Verse";
                    var level = idx + 4 < tokens.Count ? tokens[idx + 4] : "INFO";
                    var paddedLevel = level.PadLeft(5);
                    var entry = $"{config.Year:D4}-12-14 {config.Hour:D2}:00:{ts} {paddedLevel} [{category}] {message}\n";
                    WriteShared(logPath, entry, append: true);
                    return null;
                }

            case "sleep":
                {
                    if (idx + 1 < tokens.Count && double.TryParse(tokens[idx + 1], CultureInfo.InvariantCulture, out var seconds) && seconds > 0)
                        Thread.Sleep(TimeSpan.FromSeconds(seconds));
                    return null;
                }

            case "exit":
                {
                    var code = idx + 1 < tokens.Count && int.TryParse(tokens[idx + 1], CultureInfo.InvariantCulture, out var parsed)
                        ? parsed
                        : 0;
                    return code;
                }

            case "touch":
                {
                    for (var i = idx + 1; i < tokens.Count; i++)
                    {
                        var path = tokens[i];
                        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
                        if (!string.IsNullOrEmpty(dir))
                            Directory.CreateDirectory(dir);
                        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                    }

                    return null;
                }

            case "echo":
                {
                    var redirIndex = -1;
                    var append = false;
                    for (var i = idx + 1; i < tokens.Count; i++)
                    {
                        if (tokens[i] is ">" or ">>")
                        {
                            redirIndex = i;
                            append = tokens[i] == ">>";
                            break;
                        }
                    }

                    if (redirIndex > idx && redirIndex + 1 < tokens.Count)
                    {
                        var content = string.Join(' ', tokens.Skip(idx + 1).Take(redirIndex - idx - 1)) + "\n";
                        var target = tokens[redirIndex + 1];
                        var dir = Path.GetDirectoryName(Path.GetFullPath(target));
                        if (!string.IsNullOrEmpty(dir))
                            Directory.CreateDirectory(dir);
                        WriteShared(target, content, append);
                    }

                    return null;
                }

            default:
                return null;
        }
    }

    private static List<string> SplitStatements(string line)
    {
        var result = new List<string>();
        var current = new StringBuilder();
        var inSingle = false;
        var inDouble = false;

        foreach (var c in line)
        {
            if (c == '\'' && !inDouble)
            {
                inSingle = !inSingle;
                current.Append(c);
            }
            else if (c == '"' && !inSingle)
            {
                inDouble = !inDouble;
                current.Append(c);
            }
            else if (c == ';' && !inSingle && !inDouble)
            {
                result.Add(current.ToString());
                current.Clear();
            }
            else
            {
                current.Append(c);
            }
        }

        if (current.Length > 0)
            result.Add(current.ToString());

        return result;
    }

    private static List<string> Tokenize(string statement, string[] args)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var hasToken = false;
        var i = 0;

        while (i < statement.Length)
        {
            var c = statement[i];
            if (char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    tokens.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }

                i++;
                continue;
            }

            if (c == '\'')
            {
                hasToken = true;
                i++;
                while (i < statement.Length && statement[i] != '\'')
                {
                    current.Append(statement[i]);
                    i++;
                }

                if (i < statement.Length)
                    i++;
                continue;
            }

            if (c == '"')
            {
                hasToken = true;
                i++;
                while (i < statement.Length && statement[i] != '"')
                {
                    if (statement[i] == '$')
                        i = ExpandVariable(statement, i, args, current);
                    else
                        current.Append(statement[i++]);
                }

                if (i < statement.Length)
                    i++;
                continue;
            }

            if (c == '>' && !hasToken)
            {
                if (i + 1 < statement.Length && statement[i + 1] == '>')
                {
                    tokens.Add(">>");
                    i += 2;
                }
                else
                {
                    tokens.Add(">");
                    i++;
                }

                continue;
            }

            hasToken = true;
            if (c == '$')
                i = ExpandVariable(statement, i, args, current);
            else
                current.Append(statement[i++]);
        }

        if (hasToken)
            tokens.Add(current.ToString());

        return tokens;
    }

    private static int ExpandVariable(string input, int dollarIndex, string[] args, StringBuilder output)
    {
        var next = dollarIndex + 1;
        if (next >= input.Length)
        {
            output.Append('$');
            return next;
        }

        if (input[next] == '*')
        {
            output.Append(string.Join(' ', args));
            return next + 1;
        }

        if (input[next] == '$')
        {
            output.Append(Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
            return next + 1;
        }

        var end = next;
        while (end < input.Length && (char.IsAsciiLetterOrDigit(input[end]) || input[end] == '_'))
            end++;

        if (end == next)
        {
            output.Append('$');
            return next;
        }

        var name = input[next..end];
        output.Append(Environment.GetEnvironmentVariable(name) ?? string.Empty);
        return end;
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && ((value[0] == '\'' && value[^1] == '\'') || (value[0] == '"' && value[^1] == '"')))
            return value[1..^1];
        return value;
    }

    private static void WriteShared(string path, string content, bool append)
    {
        var mode = append ? FileMode.Append : FileMode.Create;
        using var stream = new FileStream(path, mode, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
        var bytes = Utf8NoBom.GetBytes(content);
        stream.Write(bytes);
        stream.Flush();
    }
}
