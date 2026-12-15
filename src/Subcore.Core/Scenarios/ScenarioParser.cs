using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Subcore.Core.Scenarios;

public static class ScenarioParser
{
    private static readonly HashSet<string> SupportedStepTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "spawn",
        "incident",
        "time",
        "pawn",
        "dev_action",
        "save_and_reload"
    };

    private static readonly HashSet<string> SupportedPawnActions = new(StringComparer.OrdinalIgnoreCase)
    {
        "damage",
        "heal",
        "kill",
        "add_hediff",
        "remove_hediff"
    };

    private static readonly HashSet<string> SupportedMetrics = new(StringComparer.OrdinalIgnoreCase)
    {
        "colonists",
        "pawns",
        "things",
        "wealth",
        "incident_count",
        "def_field",
        "tps_min",
        "min_tps",
        "tps_mean",
        "max_method_ms",
        "max_alloc_bytes_per_tick",
        "ticks_elapsed",
        "days_elapsed",
        "log_errors",
        "program_state"
    };

    public static ScenarioDefinition ParseFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new SubcoreException("Scenario file path cannot be empty.");
        }

        if (!File.Exists(path))
        {
            throw new SubcoreException($"Scenario file not found: {path}");
        }

        var content = File.ReadAllText(path);
        return Parse(content, path);
    }

    public static ScenarioDefinition Parse(string content, string? sourcePath = null)
    {
        if (content is null)
        {
            throw new SubcoreException("Scenario content cannot be null.");
        }

        var trimmed = content.AsSpan().TrimStart();
        if (trimmed.IsEmpty)
        {
            throw Error(sourcePath, 1, "Scenario content is empty.");
        }

        return trimmed[0] == '{'
            ? ParseJson(content, sourcePath)
            : ParseYaml(content, sourcePath);
    }

    private static string DefaultName(string? sourcePath)
    {
        if (!string.IsNullOrWhiteSpace(sourcePath))
        {
            var fileName = Path.GetFileNameWithoutExtension(sourcePath);
            if (!string.IsNullOrWhiteSpace(fileName))
            {
                return fileName;
            }
        }

        return "unnamed-scenario";
    }

    private static SubcoreException Error(string? sourcePath, int line, string message) =>
        string.IsNullOrWhiteSpace(sourcePath)
            ? new SubcoreException($"Line {line}: {message}")
            : new SubcoreException($"{sourcePath}:{line}: {message}");

    #region JSON Parsing

    private static ScenarioDefinition ParseJson(string content, string? sourcePath)
    {
        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(content, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
        }
        catch (JsonException ex)
        {
            var line = ex.LineNumber.HasValue ? (int)ex.LineNumber.Value + 1 : 1;
            throw Error(sourcePath, line, $"Invalid JSON: {ex.Message}");
        }

        using (doc)
        {
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw Error(sourcePath, 1, "Scenario JSON root must be an object.");
            }

            return BuildFromJson(doc.RootElement, sourcePath);
        }
    }

    private static ScenarioDefinition BuildFromJson(JsonElement root, string? sourcePath)
    {
        var name = DefaultName(sourcePath);
        var seed = "subcore-seed-1";
        var repeat = 1;
        var seeds = new List<string>();
        var mapSize = 75;
        string? storyteller = null;
        string? difficulty = null;
        var mods = new List<string>();
        var fastMode = true;
        var storytellerOnlyMode = false;
        var allowErrors = false;
        var maxWallSeconds = 300;
        var runTicks = 0;
        var runDays = 0.0;
        var setup = new List<ScenarioStep>();
        var assertions = new List<ScenarioAssertion>();

        foreach (var prop in root.EnumerateObject())
        {
            var key = prop.Name.ToLowerInvariant();
            var val = prop.Value;
            switch (key)
            {
                case "name":
                    name = ReadJsonString(val, key, sourcePath, 1);
                    break;
                case "seed":
                    seed = ReadJsonString(val, key, sourcePath, 1);
                    break;
                case "repeat":
                    repeat = ReadJsonInt(val, key, sourcePath, 1);
                    break;
                case "seeds":
                    seeds = ReadJsonStringList(val, key, sourcePath, 1);
                    break;
                case "map_size":
                    mapSize = ReadJsonInt(val, key, sourcePath, 1);
                    break;
                case "storyteller":
                    storyteller = val.ValueKind == JsonValueKind.Null ? null : ReadJsonString(val, key, sourcePath, 1);
                    break;
                case "difficulty":
                    difficulty = val.ValueKind == JsonValueKind.Null ? null : ReadJsonString(val, key, sourcePath, 1);
                    break;
                case "mods":
                    mods = ReadJsonStringList(val, key, sourcePath, 1);
                    break;
                case "fast_mode":
                    fastMode = ReadJsonBool(val, key, sourcePath, 1);
                    break;
                case "storyteller_only_mode":
                    storytellerOnlyMode = ReadJsonBool(val, key, sourcePath, 1);
                    break;
                case "allow_errors":
                    allowErrors = ReadJsonBool(val, key, sourcePath, 1);
                    break;
                case "max_wall_seconds":
                    maxWallSeconds = ReadJsonInt(val, key, sourcePath, 1);
                    break;
                case "run_ticks":
                    runTicks = ReadJsonInt(val, key, sourcePath, 1);
                    break;
                case "run_days":
                    runDays = ReadJsonDouble(val, key, sourcePath, 1);
                    break;
                case "run":
                    if (val.ValueKind != JsonValueKind.Object)
                    {
                        throw Error(sourcePath, 1, "'run' must be an object.");
                    }

                    foreach (var runProp in val.EnumerateObject())
                    {
                        var rKey = runProp.Name.ToLowerInvariant();
                        switch (rKey)
                        {
                            case "ticks":
                                runTicks = ReadJsonInt(runProp.Value, "run.ticks", sourcePath, 1);
                                break;
                            case "days":
                                runDays = ReadJsonDouble(runProp.Value, "run.days", sourcePath, 1);
                                break;
                            default:
                                throw Error(sourcePath, 1, $"Unknown key '{runProp.Name}' in 'run' block.");
                        }
                    }
                    break;
                case "setup":
                    if (val.ValueKind != JsonValueKind.Array)
                    {
                        throw Error(sourcePath, 1, "'setup' must be an array.");
                    }

                    var stepIndex = 0;
                    foreach (var item in val.EnumerateArray())
                    {
                        stepIndex++;
                        if (item.ValueKind != JsonValueKind.Object)
                        {
                            throw Error(sourcePath, 1, $"setup[{stepIndex}] must be an object.");
                        }

                        setup.Add(ParseJsonStep(item, sourcePath, 1));
                    }
                    break;
                case "assertions":
                    if (val.ValueKind != JsonValueKind.Array)
                    {
                        throw Error(sourcePath, 1, "'assertions' must be an array.");
                    }

                    var assertIndex = 0;
                    foreach (var item in val.EnumerateArray())
                    {
                        assertIndex++;
                        if (item.ValueKind != JsonValueKind.Object)
                        {
                            throw Error(sourcePath, 1, $"assertions[{assertIndex}] must be an object.");
                        }

                        assertions.Add(ParseJsonAssertion(item, sourcePath, 1));
                    }
                    break;
                default:
                    throw Error(sourcePath, 1, $"Unknown scenario key '{prop.Name}'.");
            }
        }

        return new ScenarioDefinition(
            name,
            sourcePath,
            seed,
            repeat,
            seeds,
            mapSize,
            storyteller,
            difficulty,
            mods,
            fastMode,
            storytellerOnlyMode,
            allowErrors,
            maxWallSeconds,
            runTicks,
            runDays,
            setup,
            assertions);
    }

    private static ScenarioStep ParseJsonStep(JsonElement obj, string? sourcePath, int line)
    {
        string? type = null;
        var stepParams = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var prop in obj.EnumerateObject())
        {
            var key = prop.Name.ToLowerInvariant();
            if (key == "type")
            {
                type = ReadJsonString(prop.Value, "type", sourcePath, line);
            }
            else
            {
                stepParams[key] = JsonScalarToString(prop.Value, key, sourcePath, line);
            }
        }

        return ValidateAndBuildStep(type, stepParams, sourcePath, line);
    }

    private static ScenarioAssertion ParseJsonAssertion(JsonElement obj, string? sourcePath, int line)
    {
        string? metric = null;
        string? target = null;
        double? equalTo = null;
        double? min = null;
        double? max = null;
        string? stringEquals = null;
        string? contains = null;
        string? label = null;

        foreach (var prop in obj.EnumerateObject())
        {
            var key = prop.Name.ToLowerInvariant();
            switch (key)
            {
                case "metric":
                    metric = ReadJsonString(prop.Value, key, sourcePath, line);
                    break;
                case "target":
                    target = prop.Value.ValueKind == JsonValueKind.Null ? null : ReadJsonString(prop.Value, key, sourcePath, line);
                    break;
                case "equals":
                case "equal_to":
                    equalTo = ReadJsonDouble(prop.Value, key, sourcePath, line);
                    break;
                case "min":
                    min = ReadJsonDouble(prop.Value, key, sourcePath, line);
                    break;
                case "max":
                    max = ReadJsonDouble(prop.Value, key, sourcePath, line);
                    break;
                case "between":
                    if (prop.Value.ValueKind != JsonValueKind.Array || prop.Value.GetArrayLength() != 2)
                    {
                        throw Error(sourcePath, line, "'between' must be a 2-element array [min, max].");
                    }

                    min = ReadJsonDouble(prop.Value[0], "between[0]", sourcePath, line);
                    max = ReadJsonDouble(prop.Value[1], "between[1]", sourcePath, line);
                    break;
                case "string_equals":
                    stringEquals = ReadJsonString(prop.Value, key, sourcePath, line);
                    break;
                case "contains":
                    contains = ReadJsonString(prop.Value, key, sourcePath, line);
                    break;
                case "label":
                    label = prop.Value.ValueKind == JsonValueKind.Null ? null : ReadJsonString(prop.Value, key, sourcePath, line);
                    break;
                default:
                    throw Error(sourcePath, line, $"Unknown assertion key '{prop.Name}'.");
            }
        }

        return ValidateAndBuildAssertion(metric, target, equalTo, min, max, stringEquals, contains, label, sourcePath, line);
    }

    private static string ReadJsonString(JsonElement el, string key, string? sourcePath, int line) =>
        el.ValueKind == JsonValueKind.String
            ? el.GetString() ?? string.Empty
            : throw Error(sourcePath, line, $"'{key}' must be a string.");

    private static int ReadJsonInt(JsonElement el, string key, string? sourcePath, int line) =>
        el.ValueKind == JsonValueKind.Number && el.TryGetInt32(out var val)
            ? val
            : throw Error(sourcePath, line, $"'{key}' must be an integer.");

    private static double ReadJsonDouble(JsonElement el, string key, string? sourcePath, int line) =>
        el.ValueKind == JsonValueKind.Number && el.TryGetDouble(out var val)
            ? val
            : throw Error(sourcePath, line, $"'{key}' must be a number.");

    private static bool ReadJsonBool(JsonElement el, string key, string? sourcePath, int line) =>
        el.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? el.GetBoolean()
            : throw Error(sourcePath, line, $"'{key}' must be a boolean.");

    private static List<string> ReadJsonStringList(JsonElement el, string key, string? sourcePath, int line)
    {
        if (el.ValueKind != JsonValueKind.Array)
        {
            throw Error(sourcePath, line, $"'{key}' must be an array.");
        }

        var list = new List<string>();
        foreach (var item in el.EnumerateArray())
        {
            list.Add(ReadJsonString(item, key, sourcePath, line));
        }

        return list;
    }

    private static string JsonScalarToString(JsonElement el, string key, string? sourcePath, int line) =>
        el.ValueKind switch
        {
            JsonValueKind.String => el.GetString() ?? string.Empty,
            JsonValueKind.Number => el.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            JsonValueKind.Null => string.Empty,
            _ => throw Error(sourcePath, line, $"Step parameter '{key}' must be a scalar value.")
        };

    #endregion

    #region YAML Parsing

    private readonly record struct SourceLine(int LineNumber, int Indent, string Text);

    private abstract record YamlNode(int Line);

    private sealed record YamlScalar(string Value, bool IsQuoted, int Line) : YamlNode(Line);

    private sealed record YamlList(IReadOnlyList<YamlNode> Items, int Line) : YamlNode(Line);

    private sealed record YamlMap(
        IReadOnlyList<KeyValuePair<string, YamlNode>> Entries,
        int Line) : YamlNode(Line);

    private static ScenarioDefinition ParseYaml(string content, string? sourcePath)
    {
        var lines = PreprocessYamlLines(content, sourcePath);
        if (lines.Count == 0)
        {
            throw Error(sourcePath, 1, "Scenario YAML contains no data.");
        }

        var index = 0;
        var root = ParseYamlMapping(lines, ref index, lines[0].Indent, sourcePath);
        if (index < lines.Count)
        {
            throw Error(sourcePath, lines[index].LineNumber, "Unexpected trailing content.");
        }

        return BuildFromYaml(root, sourcePath);
    }

    private static List<SourceLine> PreprocessYamlLines(string content, string? sourcePath)
    {
        var result = new List<SourceLine>();
        var rawLines = content.Split('\n');

        for (var i = 0; i < rawLines.Length; i++)
        {
            var lineNumber = i + 1;
            var raw = rawLines[i].TrimEnd('\r');

            var indent = 0;
            while (indent < raw.Length)
            {
                if (raw[indent] == ' ')
                {
                    indent++;
                }
                else if (raw[indent] == '\t')
                {
                    throw Error(sourcePath, lineNumber, "Tabs are not allowed for YAML indentation.");
                }
                else
                {
                    break;
                }
            }

            if (indent == raw.Length)
            {
                continue;
            }

            var contentSpan = StripYamlComment(raw.AsSpan(indent), lineNumber, sourcePath).TrimEnd();
            if (contentSpan.Length == 0)
            {
                continue;
            }

            result.Add(new SourceLine(lineNumber, indent, contentSpan));
        }

        return result;
    }

    private static string StripYamlComment(ReadOnlySpan<char> span, int lineNumber, string? sourcePath)
    {
        var inSingle = false;
        var inDouble = false;

        for (var i = 0; i < span.Length; i++)
        {
            var c = span[i];
            if (inDouble)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inDouble = false;
                }
            }
            else if (inSingle)
            {
                if (c == '\'')
                {
                    if (i + 1 < span.Length && span[i + 1] == '\'')
                    {
                        i++;
                    }
                    else
                    {
                        inSingle = false;
                    }
                }
            }
            else
            {
                if (c == '"')
                {
                    inDouble = true;
                }
                else if (c == '\'')
                {
                    inSingle = true;
                }
                else if (c == '#' && (i == 0 || char.IsWhiteSpace(span[i - 1])))
                {
                    return span[..i].ToString();
                }
            }
        }

        if (inDouble || inSingle)
        {
            throw Error(sourcePath, lineNumber, "Unterminated quoted string.");
        }

        return span.ToString();
    }

    private static bool IsSequenceItem(string text) =>
        text == "-" || text.StartsWith("- ", StringComparison.Ordinal);

    private static YamlNode ParseYamlBlock(List<SourceLine> lines, ref int index, int expectedIndent, string? sourcePath)
    {
        var line = lines[index];
        return IsSequenceItem(line.Text)
            ? ParseYamlSequence(lines, ref index, line.Indent, sourcePath)
            : ParseYamlMapping(lines, ref index, expectedIndent, sourcePath);
    }

    private static YamlMap ParseYamlMapping(List<SourceLine> lines, ref int index, int expectedIndent, string? sourcePath)
    {
        var entries = new List<KeyValuePair<string, YamlNode>>();
        var startLine = lines[index].LineNumber;

        while (index < lines.Count)
        {
            var line = lines[index];
            if (line.Indent < expectedIndent)
            {
                break;
            }

            if (line.Indent > expectedIndent)
            {
                throw Error(sourcePath, line.LineNumber, $"Unexpected indentation (expected {expectedIndent} spaces, found {line.Indent}).");
            }

            if (IsSequenceItem(line.Text))
            {
                throw Error(sourcePath, line.LineNumber, "Unexpected list item '-' inside mapping.");
            }

            if (!TrySplitKeyValue(line.Text, line.LineNumber, sourcePath, out var key, out var valueText))
            {
                throw Error(sourcePath, line.LineNumber, "Expected 'key: value' mapping entry.");
            }

            index++;
            var valueNode = ParseMappingValue(lines, ref index, expectedIndent, valueText, line.LineNumber, sourcePath);
            entries.Add(new KeyValuePair<string, YamlNode>(key, valueNode));
        }

        return new YamlMap(entries, startLine);
    }

    private static YamlNode ParseMappingValue(
        List<SourceLine> lines,
        ref int index,
        int keyIndent,
        string valueText,
        int lineNumber,
        string? sourcePath)
    {
        if (valueText.Length > 0)
        {
            return ParseInlineValue(valueText, lineNumber, sourcePath);
        }

        if (index < lines.Count)
        {
            var next = lines[index];
            if (next.Indent >= keyIndent && IsSequenceItem(next.Text))
            {
                return ParseYamlSequence(lines, ref index, next.Indent, sourcePath);
            }

            if (next.Indent > keyIndent)
            {
                return ParseYamlBlock(lines, ref index, next.Indent, sourcePath);
            }
        }

        return new YamlScalar(string.Empty, false, lineNumber);
    }

    private static YamlList ParseYamlSequence(List<SourceLine> lines, ref int index, int seqIndent, string? sourcePath)
    {
        var items = new List<YamlNode>();
        var startLine = lines[index].LineNumber;

        while (index < lines.Count)
        {
            var line = lines[index];
            if (line.Indent < seqIndent)
            {
                break;
            }

            if (line.Indent > seqIndent)
            {
                throw Error(sourcePath, line.LineNumber, $"Unexpected indentation in list (expected {seqIndent} spaces, found {line.Indent}).");
            }

            if (!IsSequenceItem(line.Text))
            {
                break;
            }

            var rawAfterDash = line.Text.Length == 1 ? string.Empty : line.Text[1..];
            var trimmedAfterDash = rawAfterDash.TrimStart();
            var itemCol = line.Indent + 1 + (rawAfterDash.Length - trimmedAfterDash.Length);
            index++;

            if (trimmedAfterDash.Length == 0)
            {
                if (index < lines.Count && lines[index].Indent > seqIndent)
                {
                    items.Add(ParseYamlBlock(lines, ref index, lines[index].Indent, sourcePath));
                }
                else
                {
                    items.Add(new YamlScalar(string.Empty, false, line.LineNumber));
                }
            }
            else if (TrySplitKeyValue(trimmedAfterDash, line.LineNumber, sourcePath, out var firstKey, out var firstVal))
            {
                var mapEntries = new List<KeyValuePair<string, YamlNode>>();
                var firstNode = ParseMappingValue(lines, ref index, itemCol, firstVal, line.LineNumber, sourcePath);
                mapEntries.Add(new KeyValuePair<string, YamlNode>(firstKey, firstNode));

                while (index < lines.Count)
                {
                    var next = lines[index];
                    if (next.Indent < itemCol)
                    {
                        break;
                    }

                    if (next.Indent > itemCol)
                    {
                        throw Error(sourcePath, next.LineNumber, $"Unexpected indentation (expected {itemCol} spaces, found {next.Indent}).");
                    }

                    if (IsSequenceItem(next.Text))
                    {
                        throw Error(sourcePath, next.LineNumber, "Unexpected list item '-' inside mapping.");
                    }

                    if (!TrySplitKeyValue(next.Text, next.LineNumber, sourcePath, out var siblingKey, out var siblingVal))
                    {
                        throw Error(sourcePath, next.LineNumber, "Expected 'key: value' mapping entry.");
                    }

                    index++;
                    var siblingNode = ParseMappingValue(lines, ref index, itemCol, siblingVal, next.LineNumber, sourcePath);
                    mapEntries.Add(new KeyValuePair<string, YamlNode>(siblingKey, siblingNode));
                }

                items.Add(new YamlMap(mapEntries, line.LineNumber));
            }
            else
            {
                items.Add(ParseInlineValue(trimmedAfterDash, line.LineNumber, sourcePath));
            }
        }

        return new YamlList(items, startLine);
    }

    private static bool TrySplitKeyValue(
        string text,
        int lineNumber,
        string? sourcePath,
        out string key,
        out string value)
    {
        var inSingle = false;
        var inDouble = false;

        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inDouble)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inDouble = false;
                }
            }
            else if (inSingle)
            {
                if (c == '\'')
                {
                    if (i + 1 < text.Length && text[i + 1] == '\'')
                    {
                        i++;
                    }
                    else
                    {
                        inSingle = false;
                    }
                }
            }
            else
            {
                if (c == '"')
                {
                    inDouble = true;
                }
                else if (c == '\'')
                {
                    inSingle = true;
                }
                else if (c == ':' && (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1])))
                {
                    var rawKey = text[..i].Trim();
                    if (rawKey.Length == 0)
                    {
                        throw Error(sourcePath, lineNumber, "Empty mapping key.");
                    }

                    key = UnquoteScalar(rawKey, lineNumber, sourcePath, out _);
                    value = text[(i + 1)..].Trim();
                    return true;
                }
            }
        }

        key = string.Empty;
        value = string.Empty;
        return false;
    }

    private static YamlNode ParseInlineValue(string text, int lineNumber, string? sourcePath)
    {
        if (text.StartsWith('['))
        {
            if (!text.EndsWith(']'))
            {
                throw Error(sourcePath, lineNumber, "Unterminated inline list '['.");
            }

            var inner = text[1..^1].Trim();
            var items = new List<YamlNode>();
            if (inner.Length > 0)
            {
                foreach (var element in SplitInlineList(inner, lineNumber, sourcePath))
                {
                    var unquoted = UnquoteScalar(element, lineNumber, sourcePath, out var isQuoted);
                    items.Add(new YamlScalar(unquoted, isQuoted, lineNumber));
                }
            }

            return new YamlList(items, lineNumber);
        }

        var scalar = UnquoteScalar(text, lineNumber, sourcePath, out var quoted);
        return new YamlScalar(scalar, quoted, lineNumber);
    }

    private static List<string> SplitInlineList(string inner, int lineNumber, string? sourcePath)
    {
        var parts = new List<string>();
        var start = 0;
        var inSingle = false;
        var inDouble = false;

        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];
            if (inDouble)
            {
                if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inDouble = false;
                }
            }
            else if (inSingle)
            {
                if (c == '\'')
                {
                    if (i + 1 < inner.Length && inner[i + 1] == '\'')
                    {
                        i++;
                    }
                    else
                    {
                        inSingle = false;
                    }
                }
            }
            else
            {
                if (c == '"')
                {
                    inDouble = true;
                }
                else if (c == '\'')
                {
                    inSingle = true;
                }
                else if (c == ',')
                {
                    var item = inner[start..i].Trim();
                    if (item.Length == 0)
                    {
                        throw Error(sourcePath, lineNumber, "Empty element in inline list.");
                    }

                    parts.Add(item);
                    start = i + 1;
                }
            }
        }

        var last = inner[start..].Trim();
        if (last.Length == 0)
        {
            throw Error(sourcePath, lineNumber, "Trailing comma in inline list.");
        }

        parts.Add(last);
        return parts;
    }

    private static string UnquoteScalar(string raw, int lineNumber, string? sourcePath, out bool isQuoted)
    {
        if (raw.Length >= 2 && raw[0] == '"')
        {
            if (raw[^1] != '"')
            {
                throw Error(sourcePath, lineNumber, "Unterminated double-quoted string.");
            }

            isQuoted = true;
            var sb = new StringBuilder(raw.Length - 2);
            for (var i = 1; i < raw.Length - 1; i++)
            {
                var c = raw[i];
                if (c == '\\' && i + 1 < raw.Length - 1)
                {
                    i++;
                    sb.Append(raw[i] switch
                    {
                        'n' => '\n',
                        'r' => '\r',
                        't' => '\t',
                        '"' => '"',
                        '\\' => '\\',
                        var other => other
                    });
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        if (raw.Length >= 2 && raw[0] == '\'')
        {
            if (raw[^1] != '\'')
            {
                throw Error(sourcePath, lineNumber, "Unterminated single-quoted string.");
            }

            isQuoted = true;
            var sb = new StringBuilder(raw.Length - 2);
            for (var i = 1; i < raw.Length - 1; i++)
            {
                var c = raw[i];
                if (c == '\'' && i + 1 < raw.Length - 1 && raw[i + 1] == '\'')
                {
                    i++;
                    sb.Append('\'');
                }
                else
                {
                    sb.Append(c);
                }
            }

            return sb.ToString();
        }

        isQuoted = false;
        return raw;
    }

    private static ScenarioDefinition BuildFromYaml(YamlMap root, string? sourcePath)
    {
        var name = DefaultName(sourcePath);
        var seed = "subcore-seed-1";
        var repeat = 1;
        var seeds = new List<string>();
        var mapSize = 75;
        string? storyteller = null;
        string? difficulty = null;
        var mods = new List<string>();
        var fastMode = true;
        var storytellerOnlyMode = false;
        var allowErrors = false;
        var maxWallSeconds = 300;
        var runTicks = 0;
        var runDays = 0.0;
        var setup = new List<ScenarioStep>();
        var assertions = new List<ScenarioAssertion>();

        foreach (var (rawKey, node) in root.Entries)
        {
            var key = rawKey.ToLowerInvariant();
            switch (key)
            {
                case "name":
                    name = ReadYamlString(node, key, sourcePath);
                    break;
                case "seed":
                    seed = ReadYamlString(node, key, sourcePath);
                    break;
                case "repeat":
                    repeat = ReadYamlInt(node, key, sourcePath);
                    break;
                case "seeds":
                    seeds = ReadYamlStringList(node, key, sourcePath);
                    break;
                case "map_size":
                    mapSize = ReadYamlInt(node, key, sourcePath);
                    break;
                case "storyteller":
                    storyteller = ReadYamlNullableString(node, key, sourcePath);
                    break;
                case "difficulty":
                    difficulty = ReadYamlNullableString(node, key, sourcePath);
                    break;
                case "mods":
                    mods = ReadYamlStringList(node, key, sourcePath);
                    break;
                case "fast_mode":
                    fastMode = ReadYamlBool(node, key, sourcePath);
                    break;
                case "storyteller_only_mode":
                    storytellerOnlyMode = ReadYamlBool(node, key, sourcePath);
                    break;
                case "allow_errors":
                    allowErrors = ReadYamlBool(node, key, sourcePath);
                    break;
                case "max_wall_seconds":
                    maxWallSeconds = ReadYamlInt(node, key, sourcePath);
                    break;
                case "run_ticks":
                    runTicks = ReadYamlInt(node, key, sourcePath);
                    break;
                case "run_days":
                    runDays = ReadYamlDouble(node, key, sourcePath);
                    break;
                case "run":
                    if (node is not YamlMap runMap)
                    {
                        throw Error(sourcePath, node.Line, "'run' must be a mapping.");
                    }

                    foreach (var (rRawKey, rNode) in runMap.Entries)
                    {
                        var rKey = rRawKey.ToLowerInvariant();
                        switch (rKey)
                        {
                            case "ticks":
                                runTicks = ReadYamlInt(rNode, "run.ticks", sourcePath);
                                break;
                            case "days":
                                runDays = ReadYamlDouble(rNode, "run.days", sourcePath);
                                break;
                            default:
                                throw Error(sourcePath, rNode.Line, $"Unknown key '{rRawKey}' in 'run' block.");
                        }
                    }
                    break;
                case "setup":
                    if (node is YamlScalar emptySetup && emptySetup.Value.Length == 0 && !emptySetup.IsQuoted)
                    {
                        break;
                    }

                    if (node is not YamlList setupList)
                    {
                        throw Error(sourcePath, node.Line, "'setup' must be a list.");
                    }

                    foreach (var item in setupList.Items)
                    {
                        if (item is not YamlMap stepMap)
                        {
                            throw Error(sourcePath, item.Line, "Each 'setup' item must be a mapping.");
                        }

                        setup.Add(ParseYamlStep(stepMap, sourcePath));
                    }
                    break;
                case "assertions":
                    if (node is YamlScalar emptyAssertions && emptyAssertions.Value.Length == 0 && !emptyAssertions.IsQuoted)
                    {
                        break;
                    }

                    if (node is not YamlList assertList)
                    {
                        throw Error(sourcePath, node.Line, "'assertions' must be a list.");
                    }

                    foreach (var item in assertList.Items)
                    {
                        if (item is not YamlMap assertMap)
                        {
                            throw Error(sourcePath, item.Line, "Each 'assertions' item must be a mapping.");
                        }

                        assertions.Add(ParseYamlAssertion(assertMap, sourcePath));
                    }
                    break;
                default:
                    throw Error(sourcePath, node.Line, $"Unknown scenario key '{rawKey}'.");
            }
        }

        return new ScenarioDefinition(
            name,
            sourcePath,
            seed,
            repeat,
            seeds,
            mapSize,
            storyteller,
            difficulty,
            mods,
            fastMode,
            storytellerOnlyMode,
            allowErrors,
            maxWallSeconds,
            runTicks,
            runDays,
            setup,
            assertions);
    }

    private static ScenarioStep ParseYamlStep(YamlMap map, string? sourcePath)
    {
        string? type = null;
        var stepParams = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (rawKey, node) in map.Entries)
        {
            var key = rawKey.ToLowerInvariant();
            if (node is not YamlScalar scalar)
            {
                throw Error(sourcePath, node.Line, $"Step parameter '{rawKey}' must be a scalar value.");
            }

            if (key == "type")
            {
                type = scalar.Value;
            }
            else
            {
                stepParams[key] = scalar.Value;
            }
        }

        return ValidateAndBuildStep(type, stepParams, sourcePath, map.Line);
    }

    private static ScenarioAssertion ParseYamlAssertion(YamlMap map, string? sourcePath)
    {
        string? metric = null;
        string? target = null;
        double? equalTo = null;
        double? min = null;
        double? max = null;
        string? stringEquals = null;
        string? contains = null;
        string? label = null;

        foreach (var (rawKey, node) in map.Entries)
        {
            var key = rawKey.ToLowerInvariant();
            switch (key)
            {
                case "metric":
                    metric = ReadYamlString(node, key, sourcePath);
                    break;
                case "target":
                    target = ReadYamlNullableString(node, key, sourcePath);
                    break;
                case "equals":
                case "equal_to":
                    equalTo = ReadYamlDouble(node, key, sourcePath);
                    break;
                case "min":
                    min = ReadYamlDouble(node, key, sourcePath);
                    break;
                case "max":
                    max = ReadYamlDouble(node, key, sourcePath);
                    break;
                case "between":
                    if (node is not YamlList rangeList || rangeList.Items.Count != 2)
                    {
                        throw Error(sourcePath, node.Line, "'between' must be a 2-element list [min, max].");
                    }

                    min = ReadYamlDouble(rangeList.Items[0], "between[0]", sourcePath);
                    max = ReadYamlDouble(rangeList.Items[1], "between[1]", sourcePath);
                    break;
                case "string_equals":
                    stringEquals = ReadYamlString(node, key, sourcePath);
                    break;
                case "contains":
                    contains = ReadYamlString(node, key, sourcePath);
                    break;
                case "label":
                    label = ReadYamlNullableString(node, key, sourcePath);
                    break;
                default:
                    throw Error(sourcePath, node.Line, $"Unknown assertion key '{rawKey}'.");
            }
        }

        return ValidateAndBuildAssertion(metric, target, equalTo, min, max, stringEquals, contains, label, sourcePath, map.Line);
    }

    private static string ReadYamlString(YamlNode node, string key, string? sourcePath) =>
        node is YamlScalar s
            ? s.Value
            : throw Error(sourcePath, node.Line, $"'{key}' must be a scalar string.");

    private static string? ReadYamlNullableString(YamlNode node, string key, string? sourcePath)
    {
        if (node is not YamlScalar s)
        {
            throw Error(sourcePath, node.Line, $"'{key}' must be a scalar string.");
        }

        return !s.IsQuoted && (s.Value.Length == 0 || s.Value.Equals("null", StringComparison.OrdinalIgnoreCase) || s.Value == "~")
            ? null
            : s.Value;
    }

    private static int ReadYamlInt(YamlNode node, string key, string? sourcePath)
    {
        if (node is YamlScalar s && int.TryParse(s.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var val))
        {
            return val;
        }

        throw Error(sourcePath, node.Line, $"'{key}' must be an integer.");
    }

    private static double ReadYamlDouble(YamlNode node, string key, string? sourcePath)
    {
        if (node is YamlScalar s && double.TryParse(s.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
        {
            return val;
        }

        throw Error(sourcePath, node.Line, $"'{key}' must be a number.");
    }

    private static bool ReadYamlBool(YamlNode node, string key, string? sourcePath)
    {
        if (node is YamlScalar s && bool.TryParse(s.Value, out var val))
        {
            return val;
        }

        throw Error(sourcePath, node.Line, $"'{key}' must be a boolean (true/false).");
    }

    private static List<string> ReadYamlStringList(YamlNode node, string key, string? sourcePath)
    {
        if (node is YamlScalar empty && empty.Value.Length == 0 && !empty.IsQuoted)
        {
            return [];
        }

        if (node is not YamlList list)
        {
            throw Error(sourcePath, node.Line, $"'{key}' must be a list.");
        }

        var result = new List<string>(list.Items.Count);
        foreach (var item in list.Items)
        {
            result.Add(ReadYamlString(item, key, sourcePath));
        }

        return result;
    }

    #endregion

    #region Shared Validation

    private static ScenarioStep ValidateAndBuildStep(
        string? rawType,
        Dictionary<string, string> stepParams,
        string? sourcePath,
        int line)
    {
        if (string.IsNullOrWhiteSpace(rawType))
        {
            throw Error(sourcePath, line, "Scenario step is missing required 'type'.");
        }

        var normalizedType = rawType.Trim().ToLowerInvariant();
        if (!SupportedStepTypes.Contains(normalizedType))
        {
            throw Error(sourcePath, line, $"Unknown scenario step type '{rawType}'.");
        }

        if (normalizedType == "pawn" && stepParams.TryGetValue("action", out var action))
        {
            var normalizedAction = action.Trim().ToLowerInvariant();
            if (!SupportedPawnActions.Contains(normalizedAction))
            {
                throw Error(sourcePath, line, $"Unknown pawn action '{action}'.");
            }

            stepParams["action"] = normalizedAction;
        }

        return new ScenarioStep(normalizedType, stepParams, line);
    }

    private static ScenarioAssertion ValidateAndBuildAssertion(
        string? rawMetric,
        string? target,
        double? equalTo,
        double? min,
        double? max,
        string? stringEquals,
        string? contains,
        string? label,
        string? sourcePath,
        int line)
    {
        if (string.IsNullOrWhiteSpace(rawMetric))
        {
            throw Error(sourcePath, line, "Assertion is missing required 'metric'.");
        }

        var normalizedMetric = rawMetric.Trim().ToLowerInvariant();
        if (!SupportedMetrics.Contains(normalizedMetric))
        {
            throw Error(sourcePath, line, $"Unknown assertion metric '{rawMetric}'.");
        }

        if (equalTo is null && min is null && max is null && stringEquals is null && contains is null)
        {
            throw Error(sourcePath, line, $"Assertion for '{normalizedMetric}' must specify at least one condition (equals, equal_to, min, max, between, string_equals, or contains).");
        }

        return new ScenarioAssertion(
            normalizedMetric,
            target,
            equalTo,
            min,
            max,
            stringEquals,
            contains,
            label,
            line);
    }

    #endregion
}
