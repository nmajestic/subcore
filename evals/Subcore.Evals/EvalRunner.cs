using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Subcore.Core.Configuration;

namespace Subcore.Evals;

public sealed record EvalTaskSpec(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("starting_repo")] string StartingRepo,
    [property: JsonPropertyName("prompt")] string Prompt,
    [property: JsonPropertyName("expected_skills")] IReadOnlyList<string> ExpectedSkills,
    [property: JsonPropertyName("expected_subagents")] IReadOnlyList<string> ExpectedSubagents,
    [property: JsonPropertyName("requires_game")] bool RequiresGame,
    [property: JsonPropertyName("timeout_seconds")] int TimeoutSeconds,
    [property: JsonPropertyName("verifier")] string Verifier);

public sealed record EvalTasksFile(
    [property: JsonPropertyName("schema_version")] int SchemaVersion,
    [property: JsonPropertyName("tasks")] IReadOnlyList<EvalTaskSpec> Tasks);

public sealed record ToolCallSummary(
    [property: JsonPropertyName("total")] int Total,
    [property: JsonPropertyName("by_tool")] IReadOnlyDictionary<string, int> ByTool);

public sealed record ParsedTranscript(
    int InputTokens,
    int OutputTokens,
    int CacheReadTokens,
    int TotalTokens,
    ToolCallSummary ToolCalls,
    IReadOnlyList<string> TriggeredSkills,
    IReadOnlyList<string> TriggeredSubagents,
    int? DurationMs);

public sealed record TriggerMetrics(double Recall, double Precision, int Tp, int Fp, int Fn);

public sealed record ModeSummary(
    int TotalTasks,
    int PassedTasks,
    double PassRate,
    long TotalTokens,
    double MedianToolCalls,
    double MedianWallSeconds,
    double TotalWallSeconds,
    double SkillRecall,
    double SkillPrecision,
    double SubagentRecall,
    double SubagentPrecision);

public sealed record TaskRunResult(
    [property: JsonPropertyName("task_id")] string TaskId,
    [property: JsonPropertyName("category")] string Category,
    [property: JsonPropertyName("title")] string Title,
    [property: JsonPropertyName("host")] string Host,
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("pass")] bool Pass,
    [property: JsonPropertyName("wall_seconds")] double WallSeconds,
    [property: JsonPropertyName("input_tokens")] int InputTokens,
    [property: JsonPropertyName("output_tokens")] int OutputTokens,
    [property: JsonPropertyName("cache_read_tokens")] int CacheReadTokens,
    [property: JsonPropertyName("total_tokens")] int TotalTokens,
    [property: JsonPropertyName("tool_calls")] ToolCallSummary ToolCalls,
    [property: JsonPropertyName("triggered_skills")] IReadOnlyList<string> TriggeredSkills,
    [property: JsonPropertyName("expected_skills")] IReadOnlyList<string> ExpectedSkills,
    [property: JsonPropertyName("triggered_subagents")] IReadOnlyList<string> TriggeredSubagents,
    [property: JsonPropertyName("expected_subagents")] IReadOnlyList<string> ExpectedSubagents,
    [property: JsonPropertyName("skill_match_status")] string SkillMatchStatus,
    [property: JsonPropertyName("verifier_checks")] IReadOnlyList<VerifierCheck> VerifierChecks,
    [property: JsonPropertyName("error")] string? Error);

public sealed record T3ThreadStartPayload(
    string? ThreadId,
    string? RunId,
    string? Status,
    string? Reply,
    string? Error);

/// <summary>Headless CLI evaluation runner for Subcore (Claude Code, Antigravity CLI, T3 Code, and mock).</summary>
public static class EvalRunner
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static string FindRepoRoot(string? startDir = null)
    {
        var current = new DirectoryInfo(Path.GetFullPath(startDir ?? Directory.GetCurrentDirectory()));
        while (current is not null)
        {
            if (File.Exists(Path.Combine(current.FullName, "Subcore.slnx"))
                || File.Exists(Path.Combine(current.FullName, "evals", "tasks.json")))
            {
                return current.FullName;
            }

            current = current.Parent;
        }

        return Path.GetFullPath(startDir ?? Directory.GetCurrentDirectory());
    }

    public static EvalTasksFile LoadTasksFile(string path)
    {
        var text = File.ReadAllText(path, Encoding.UTF8);
        return JsonSerializer.Deserialize<EvalTasksFile>(text, JsonOptions)
            ?? throw new InvalidOperationException($"Failed to parse tasks file: {path}");
    }

    public static ParsedTranscript ParseClaudeTranscript(string rawOutput)
    {
        var events = ParseJsonLinesOrBlob(rawOutput);
        var toolCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var triggeredSkills = new List<string>();
        var triggeredSubagents = new List<string>();

        (int Inp, int Out, int Cache)? resultUsage = null;
        var msgUsageById = new Dictionary<string, (int Inp, int Out, int Cache)>(StringComparer.Ordinal);
        var anonUsages = new List<(int Inp, int Out, int Cache)>();
        int? durationMs = null;

        foreach (var ev in events)
        {
            var etype = GetString(ev, "type");
            if (etype == "assistant" && ev["message"] is JsonObject message)
            {
                if (message["content"] is JsonArray content)
                {
                    foreach (var block in content.OfType<JsonObject>())
                    {
                        if (GetString(block, "type") == "tool_use")
                        {
                            RecordToolUse(
                                GetString(block, "name") ?? string.Empty,
                                block["input"] as JsonObject,
                                toolCounts,
                                triggeredSkills,
                                triggeredSubagents);
                        }
                    }
                }

                if (message["usage"] is JsonObject usage)
                {
                    var parsedU = ParseUsage(usage);
                    var msgId = GetString(message, "id");
                    if (!string.IsNullOrEmpty(msgId))
                        msgUsageById[msgId] = parsedU;
                    else
                        anonUsages.Add(parsedU);
                }
            }
            else if (etype == "tool_use")
            {
                RecordToolUse(
                    GetString(ev, "name") ?? string.Empty,
                    ev["input"] as JsonObject,
                    toolCounts,
                    triggeredSkills,
                    triggeredSubagents);
            }
            else if (etype == "result" || (etype is null && ev.ContainsKey("usage")))
            {
                if (ev["usage"] is JsonObject usage)
                    resultUsage = ParseUsage(usage);
                if (TryGetInt(ev, "duration_ms", out var dur))
                    durationMs = dur;
            }
        }

        int inp, outTok, cache;
        if (resultUsage is { } r)
        {
            (inp, outTok, cache) = r;
        }
        else
        {
            var all = msgUsageById.Values.Concat(anonUsages).ToList();
            inp = all.Sum(u => u.Inp);
            outTok = all.Sum(u => u.Out);
            cache = all.Sum(u => u.Cache);
        }

        return new ParsedTranscript(
            inp,
            outTok,
            cache,
            inp + outTok + cache,
            new ToolCallSummary(toolCounts.Values.Sum(), toolCounts),
            DedupePreserveOrder(triggeredSkills),
            DedupePreserveOrder(triggeredSubagents),
            durationMs);
    }

    public static ParsedTranscript ParseAgyTranscript(string rawOutput)
    {
        var events = ParseJsonLinesOrBlob(rawOutput);
        var toolCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var triggeredSkills = new List<string>();
        var triggeredSubagents = new List<string>();

        (int Inp, int Out, int Cache)? resultUsage = null;
        var turnUsages = new List<(int Inp, int Out, int Cache)>();
        int? durationMs = null;

        foreach (var ev in events)
        {
            var etype = GetString(ev, "type");
            if (etype == "assistant" && ev["message"] is JsonObject message)
            {
                if (message["content"] is JsonArray content)
                {
                    foreach (var block in content.OfType<JsonObject>())
                    {
                        var btype = GetString(block, "type");
                        if (btype is "tool_use" or "tool_call")
                        {
                            RecordToolUse(
                                GetString(block, "name") ?? GetString(block, "tool") ?? string.Empty,
                                block["input"] as JsonObject ?? block["arguments"] as JsonObject,
                                toolCounts,
                                triggeredSkills,
                                triggeredSubagents);
                        }
                    }
                }

                if (message["usage"] is JsonObject usage)
                    turnUsages.Add(ParseUsage(usage));
            }
            else if (etype is "tool_use" or "tool_call")
            {
                RecordToolUse(
                    GetString(ev, "name") ?? GetString(ev, "tool") ?? string.Empty,
                    ev["input"] as JsonObject ?? ev["arguments"] as JsonObject,
                    toolCounts,
                    triggeredSkills,
                    triggeredSubagents);
            }
            else if (etype == "item.completed" && ev["item"] is JsonObject item)
            {
                var itype = GetString(item, "type");
                if (itype is "tool_call" or "tool_use")
                {
                    RecordToolUse(
                        GetString(item, "name") ?? GetString(item, "tool") ?? string.Empty,
                        item["arguments"] as JsonObject ?? item["input"] as JsonObject,
                        toolCounts,
                        triggeredSkills,
                        triggeredSubagents);
                }
            }
            else if (etype is "skill" or "skill_load")
            {
                var skillName = GetString(ev, "name") ?? GetString(ev, "skill");
                if (!string.IsNullOrWhiteSpace(skillName))
                    triggeredSkills.Add(skillName.Trim());
            }
            else if (etype == "usage")
            {
                var usage = ev["usage"] as JsonObject ?? ev;
                turnUsages.Add(ParseUsage(usage));
            }
            else if (etype is "result" or "turn.completed" || (etype is null && ev.ContainsKey("usage")))
            {
                if (ev["usage"] is JsonObject usage)
                    resultUsage = ParseUsage(usage);
                if (TryGetInt(ev, "duration_ms", out var dur))
                    durationMs = dur;
            }
        }

        int inp, outTok, cache;
        if (resultUsage is { } r)
        {
            (inp, outTok, cache) = r;
        }
        else
        {
            inp = turnUsages.Sum(u => u.Inp);
            outTok = turnUsages.Sum(u => u.Out);
            cache = turnUsages.Sum(u => u.Cache);
        }

        return new ParsedTranscript(
            inp,
            outTok,
            cache,
            inp + outTok + cache,
            new ToolCallSummary(toolCounts.Values.Sum(), toolCounts),
            DedupePreserveOrder(triggeredSkills),
            DedupePreserveOrder(triggeredSubagents),
            durationMs);
    }

    public static T3ThreadStartPayload ParseT3StartPayload(string rawOutput)
    {
        foreach (var ev in ParseJsonLinesOrBlob(rawOutput))
        {
            if (ev.ContainsKey("threadId") || ev.ContainsKey("status") || ev.ContainsKey("reply"))
            {
                return new T3ThreadStartPayload(
                    GetString(ev, "threadId"),
                    GetString(ev, "runId"),
                    GetString(ev, "status"),
                    GetString(ev, "reply"),
                    GetString(ev, "error"));
            }
        }

        return new T3ThreadStartPayload(null, null, null, null, null);
    }

    public static ParsedTranscript ParseT3Transcript(string rawOutput)
    {
        var events = ParseJsonLinesOrBlob(rawOutput);
        var toolCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var triggeredSkills = new List<string>();
        var triggeredSubagents = new List<string>();

        (int Inp, int Out, int Cache)? resultUsage = null;
        var turnUsages = new List<(int Inp, int Out, int Cache)>();
        int? durationMs = null;

        void ExtractTelemetryFromObject(JsonObject obj)
        {
            if (obj["tool_calls"] is JsonArray toolCalls)
            {
                foreach (var tc in toolCalls.OfType<JsonObject>())
                {
                    RecordToolUse(
                        GetString(tc, "name") ?? GetString(tc, "tool") ?? string.Empty,
                        tc["input"] as JsonObject ?? tc["arguments"] as JsonObject,
                        toolCounts,
                        triggeredSkills,
                        triggeredSubagents);
                }
            }

            if (obj["toolCalls"] is JsonArray camelToolCalls)
            {
                foreach (var tc in camelToolCalls.OfType<JsonObject>())
                {
                    RecordToolUse(
                        GetString(tc, "name") ?? GetString(tc, "tool") ?? string.Empty,
                        tc["input"] as JsonObject ?? tc["arguments"] as JsonObject,
                        toolCounts,
                        triggeredSkills,
                        triggeredSubagents);
                }
            }

            if (obj["content"] is JsonArray content)
            {
                foreach (var block in content.OfType<JsonObject>())
                {
                    var btype = GetString(block, "type");
                    if (btype is "tool_use" or "tool_call")
                    {
                        RecordToolUse(
                            GetString(block, "name") ?? GetString(block, "tool") ?? string.Empty,
                            block["input"] as JsonObject ?? block["arguments"] as JsonObject,
                            toolCounts,
                            triggeredSkills,
                            triggeredSubagents);
                    }
                }
            }

            AddStringArray(obj["skills"] as JsonArray ?? obj["triggered_skills"] as JsonArray, triggeredSkills);
            AddStringArray(obj["subagents"] as JsonArray ?? obj["triggered_subagents"] as JsonArray, triggeredSubagents);
        }

        foreach (var ev in events)
        {
            ExtractTelemetryFromObject(ev);

            if (ev["messages"] is JsonArray messages)
            {
                foreach (var msg in messages.OfType<JsonObject>())
                {
                    ExtractTelemetryFromObject(msg);
                    if (msg["usage"] is JsonObject msgUsage)
                        turnUsages.Add(ParseUsage(msgUsage));
                }
            }

            if (ev["usage"] is JsonObject usage)
                resultUsage = ParseUsage(usage);

            if (TryGetInt(ev, "duration_ms", out var dur))
                durationMs = dur;
        }

        int inp, outTok, cache;
        if (resultUsage is { } r)
        {
            (inp, outTok, cache) = r;
        }
        else
        {
            inp = turnUsages.Sum(u => u.Inp);
            outTok = turnUsages.Sum(u => u.Out);
            cache = turnUsages.Sum(u => u.Cache);
        }

        return new ParsedTranscript(
            inp,
            outTok,
            cache,
            inp + outTok + cache,
            new ToolCallSummary(toolCounts.Values.Sum(), toolCounts),
            DedupePreserveOrder(triggeredSkills),
            DedupePreserveOrder(triggeredSubagents),
            durationMs);
    }

    public static string ComputeSkillMatchStatus(
        IReadOnlyList<string> expectedSkills,
        IReadOnlyList<string> triggeredSkills)
    {
        var expectedNorm = expectedSkills.Where(s => !string.IsNullOrWhiteSpace(s)).Select(NormalizeName).ToHashSet(StringComparer.Ordinal);
        var triggeredNorm = triggeredSkills.Where(s => !string.IsNullOrWhiteSpace(s)).Select(NormalizeName).ToHashSet(StringComparer.Ordinal);

        if (expectedNorm.Except(triggeredNorm).Any())
            return "missed";
        if (triggeredNorm.Except(expectedNorm).Any())
            return "unexpected";
        return "hit";
    }

    public static TriggerMetrics ComputeTriggerMetrics(
        IReadOnlyList<TaskRunResult> results,
        Func<TaskRunResult, IReadOnlyList<string>> expectedSelector,
        Func<TaskRunResult, IReadOnlyList<string>> triggeredSelector)
    {
        int tp = 0, fp = 0, fn = 0;
        foreach (var row in results)
        {
            var exp = expectedSelector(row).Where(s => !string.IsNullOrWhiteSpace(s)).Select(NormalizeName).ToHashSet(StringComparer.Ordinal);
            var trig = triggeredSelector(row).Where(s => !string.IsNullOrWhiteSpace(s)).Select(NormalizeName).ToHashSet(StringComparer.Ordinal);
            tp += exp.Intersect(trig).Count();
            fp += trig.Except(exp).Count();
            fn += exp.Except(trig).Count();
        }

        var recall = tp + fn > 0 ? (double)tp / (tp + fn) : 1.0;
        var precision = tp + fp > 0 ? (double)tp / (tp + fp) : 1.0;
        return new TriggerMetrics(recall, precision, tp, fp, fn);
    }

    public static ModeSummary SummarizeMode(IReadOnlyList<TaskRunResult> results)
    {
        var total = results.Count;
        var passed = results.Count(r => r.Pass);
        var passRate = total > 0 ? (double)passed / total : 0.0;
        var totalTokens = results.Sum(r => (long)r.TotalTokens);
        var medianTools = Median(results.Select(r => (double)r.ToolCalls.Total));
        var medianWall = Median(results.Select(r => r.WallSeconds));
        var totalWall = results.Sum(r => r.WallSeconds);
        var skillMetrics = ComputeTriggerMetrics(results, r => r.ExpectedSkills, r => r.TriggeredSkills);
        var subagentMetrics = ComputeTriggerMetrics(results, r => r.ExpectedSubagents, r => r.TriggeredSubagents);

        return new ModeSummary(
            total,
            passed,
            passRate,
            totalTokens,
            medianTools,
            medianWall,
            totalWall,
            skillMetrics.Recall,
            skillMetrics.Precision,
            subagentMetrics.Recall,
            subagentMetrics.Precision);
    }

    public static string RenderResultsMarkdown(IReadOnlyList<TaskRunResult> results, string host, string mode)
    {
        var inv = CultureInfo.InvariantCulture;
        var lines = new List<string>
        {
            $"# Subcore Eval Results ({host} / {mode})",
            "",
        };

        if (mode == "compare")
        {
            var withSum = SummarizeMode(results.Where(r => r.Mode == "with-subcore").ToList());
            var withoutSum = SummarizeMode(results.Where(r => r.Mode == "without-subcore").ToList());

            lines.AddRange(
            [
                "## Comparison Summary (`with-subcore` vs `without-subcore`)",
                "",
                "| Metric | with-subcore | without-subcore |",
                "| --- | --- | --- |",
                $"| Pass Rate | {withSum.PassedTasks}/{withSum.TotalTasks} ({(withSum.PassRate * 100).ToString("F1", inv)}%) | {withoutSum.PassedTasks}/{withoutSum.TotalTasks} ({(withoutSum.PassRate * 100).ToString("F1", inv)}%) |",
                $"| Total Tokens | {withSum.TotalTokens.ToString("N0", inv)} | {withoutSum.TotalTokens.ToString("N0", inv)} |",
                $"| Median Tool Calls | {withSum.MedianToolCalls.ToString("F1", inv)} | {withoutSum.MedianToolCalls.ToString("F1", inv)} |",
                $"| Total Wall Time (s) | {withSum.TotalWallSeconds.ToString("F2", inv)} | {withoutSum.TotalWallSeconds.ToString("F2", inv)} |",
                $"| Median Wall Time (s) | {withSum.MedianWallSeconds.ToString("F2", inv)} | {withoutSum.MedianWallSeconds.ToString("F2", inv)} |",
                $"| Skill Trigger Recall | {(withSum.SkillRecall * 100).ToString("F1", inv)}% | {(withoutSum.SkillRecall * 100).ToString("F1", inv)}% |",
                $"| Skill Trigger Precision | {(withSum.SkillPrecision * 100).ToString("F1", inv)}% | {(withoutSum.SkillPrecision * 100).ToString("F1", inv)}% |",
                "",
            ]);
        }
        else
        {
            var summary = SummarizeMode(results);
            lines.AddRange(
            [
                "## Summary",
                "",
                $"- **Pass Rate:** {summary.PassedTasks}/{summary.TotalTasks} ({(summary.PassRate * 100).ToString("F1", inv)}%)",
                $"- **Total Tokens:** {summary.TotalTokens.ToString("N0", inv)}",
                $"- **Median Tool Calls:** {summary.MedianToolCalls.ToString("F1", inv)}",
                $"- **Total Wall Time:** {summary.TotalWallSeconds.ToString("F2", inv)}s (median {summary.MedianWallSeconds.ToString("F2", inv)}s)",
                $"- **Skill Trigger Recall / Precision:** {(summary.SkillRecall * 100).ToString("F1", inv)}% / {(summary.SkillPrecision * 100).ToString("F1", inv)}%",
                "",
            ]);
        }

        lines.AddRange(
        [
            "## Per-Task Results",
            "",
            "| Task | Mode | Pass | Wall (s) | Tokens (in/out/cache/total) | Tool Calls | Skill Status | Triggered Skills | Expected Skills |",
            "| --- | --- | --- | --- | --- | --- | --- | --- | --- |",
        ]);

        foreach (var r in results)
        {
            var passStr = r.Pass ? "PASS" : "FAIL";
            var tokStr = $"{r.InputTokens}/{r.OutputTokens}/{r.CacheReadTokens}/{r.TotalTokens}";
            var trigSkills = r.TriggeredSkills.Count > 0 ? string.Join(", ", r.TriggeredSkills) : "-";
            var expSkills = r.ExpectedSkills.Count > 0 ? string.Join(", ", r.ExpectedSkills) : "-";
            lines.Add(
                $"| {r.TaskId} | {r.Mode} | {passStr} | {r.WallSeconds.ToString("F2", inv)} | {tokStr} | {r.ToolCalls.Total} | {r.SkillMatchStatus} | {trigSkills} | {expSkills} |");
        }

        lines.Add("");
        return string.Join('\n', lines);
    }

    public static string NormalizeHostName(string host)
    {
        var trimmed = host.Trim();
        return string.Equals(trimmed, "t3code", StringComparison.OrdinalIgnoreCase)
            ? "t3-code"
            : trimmed.ToLowerInvariant();
    }

    public static string BuildT3SettingsJson(
        string mode,
        string? subcoreMcpPath = null,
        IReadOnlyDictionary<string, string>? extraEnv = null)
    {
        JsonObject root;
        if (mode == "with-subcore")
        {
            var mcpCommand = string.IsNullOrWhiteSpace(subcoreMcpPath) ? "subcore-mcp" : subcoreMcpPath;
            var envArray = new JsonArray();
            if (extraEnv is not null)
            {
                foreach (var (key, value) in extraEnv)
                {
                    envArray.Add(new JsonObject
                    {
                        ["name"] = key,
                        ["value"] = value,
                        ["sensitive"] = false,
                    });
                }
            }

            root = new JsonObject
            {
                ["mcpServers"] = new JsonObject
                {
                    ["subcore"] = new JsonObject
                    {
                        ["enabled"] = true,
                        ["transport"] = new JsonObject
                        {
                            ["type"] = "stdio",
                            ["command"] = mcpCommand,
                            ["args"] = new JsonArray(),
                            ["env"] = envArray,
                        },
                    },
                },
                ["disabledAgentMcpServers"] = new JsonArray(),
            };
        }
        else if (mode == "without-subcore")
        {
            root = new JsonObject
            {
                ["mcpServers"] = new JsonObject(),
                ["disabledAgentMcpServers"] = new JsonArray("subcore"),
            };
        }
        else
        {
            throw new ArgumentException($"Unsupported mode for T3 settings: {mode}", nameof(mode));
        }

        return root.ToJsonString(JsonOptions) + "\n";
    }

    public static string WriteT3Settings(
        string baseDir,
        string mode,
        string? subcoreMcpPath = null,
        IReadOnlyDictionary<string, string>? extraEnv = null)
    {
        var userDataDir = Path.Combine(baseDir, "userdata");
        Directory.CreateDirectory(userDataDir);
        var settingsPath = Path.Combine(userDataDir, "settings.json");
        File.WriteAllText(settingsPath, BuildT3SettingsJson(mode, subcoreMcpPath, extraEnv), Utf8NoBom);
        return settingsPath;
    }

    public static IReadOnlyList<string> BuildT3ThreadStartCommand(
        string projectPath,
        string prompt,
        string baseDir,
        string? provider = null,
        string? model = null,
        string? worktree = null)
    {
        var hasProvider = !string.IsNullOrWhiteSpace(provider);
        var hasModel = !string.IsNullOrWhiteSpace(model);
        if (hasProvider != hasModel)
            throw new ArgumentException("T3 Code requires both --provider and --model when either is specified.");

        var cmd = new List<string>
        {
            "t3",
            "thread",
            "start",
            "--base-dir",
            baseDir,
        };

        if (hasProvider && hasModel)
        {
            cmd.Add("--provider");
            cmd.Add(provider!);
            cmd.Add("--model");
            cmd.Add(model!);
        }

        if (!string.IsNullOrWhiteSpace(worktree))
        {
            cmd.Add("--worktree");
            cmd.Add(worktree);
        }

        cmd.Add("--wait");
        cmd.Add("--json");
        cmd.Add(projectPath);
        cmd.Add(prompt);
        return cmd;
    }

    public static IReadOnlyList<string> BuildHostCommand(string host, string mode, string prompt, string? homeDir = null)
    {
        var normalizedHost = NormalizeHostName(host);
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (normalizedHost == "claude-code")
        {
            var cmd = new List<string>
            {
                "claude",
                "-p",
                prompt,
                "--output-format",
                "stream-json",
                "--verbose",
                "--dangerously-skip-permissions",
                "--no-session-persistence",
            };

            if (mode == "with-subcore")
            {
                var pluginDir = Path.Combine(home, ".claude", "skills", "subcore");
                if (File.Exists(Path.Combine(pluginDir, ".claude-plugin", "plugin.json")))
                {
                    cmd.Add("--plugin-dir");
                    cmd.Add(pluginDir);
                }
            }
            else if (mode == "without-subcore")
            {
                cmd.Add("--strict-mcp-config");
                cmd.Add("--disable-slash-commands");
                cmd.Add("--settings");
                cmd.Add("""{"enabledPlugins":{"subcore@subcore":false,"subcore":false}}""");
            }

            return cmd;
        }

        if (normalizedHost == "antigravity-cli")
        {
            var cmd = new List<string>
            {
                "agy",
                "-p",
                prompt,
                "--output-format",
                "stream-json",
                "--dangerously-skip-permissions",
            };

            if (mode == "without-subcore")
                cmd.Add("--disable-slash-commands");

            return cmd;
        }

        if (normalizedHost == "t3-code")
            return BuildT3ThreadStartCommand(".", prompt, home);

        throw new ArgumentException($"Unsupported host for CLI command: {host}", nameof(host));
    }

    public static TaskRunResult RunSingleTask(
        EvalTaskSpec task,
        string host,
        string mode,
        string tasksFilePath,
        string repoRoot,
        string outputDir,
        string? subcoreBin,
        string? provider = null,
        string? model = null,
        string? worktree = null)
    {
        var normalizedHost = NormalizeHostName(host);
        var transcriptDir = Path.Combine(outputDir, "transcripts");
        Directory.CreateDirectory(transcriptDir);
        var transcriptPath = Path.Combine(transcriptDir, $"{task.Id}__{mode}.jsonl");

        string? errorMsg = null;
        var rawOutput = string.Empty;
        var wallSeconds = 0.0;
        var passed = false;
        IReadOnlyList<VerifierCheck> verifierChecks = [];

        var tmpRoot = Path.Combine(Path.GetTempPath(), $"subcore_eval_{task.Id}_{Guid.NewGuid():N}");
        var workdir = Path.Combine(tmpRoot, "repo");
        var verifyDir = workdir;

        try
        {
            try
            {
                var srcRepo = ResolveStartingRepo(task.StartingRepo, tasksFilePath, repoRoot);
                TaskVerifier.CopyDirectory(srcRepo, workdir);
            }
            catch (Exception ex)
            {
                errorMsg = $"Failed to prepare starting_repo: {ex.Message}";
                Directory.CreateDirectory(workdir);
            }

            if (errorMsg is null)
            {
                var sw = Stopwatch.StartNew();
                if (normalizedHost == "mock")
                {
                    rawOutput = GenerateMockTranscript(task, mode);
                }
                else if (normalizedHost == "t3-code")
                {
                    try
                    {
                        (rawOutput, errorMsg, verifyDir) = RunT3Task(
                            task,
                            mode,
                            workdir,
                            tmpRoot,
                            repoRoot,
                            subcoreBin,
                            provider,
                            model,
                            worktree);
                    }
                    catch (Exception ex)
                    {
                        errorMsg = $"t3-code failed: {ex.Message}";
                    }
                }
                else
                {
                    var cmd = BuildHostCommand(normalizedHost, mode, task.Prompt);
                    var restoreAgy = false;
                    if (normalizedHost == "antigravity-cli" && mode == "without-subcore")
                    {
                        restoreAgy = IsAgySubcoreEnabled();
                        if (restoreAgy)
                            RunQuickCommand("agy", ["plugin", "disable", "subcore"], 30_000);
                    }

                    try
                    {
                        var (exitCode, stdout, stderr, timedOut) = RunCommand(
                            cmd[0],
                            cmd.Skip(1).ToList(),
                            workdir,
                            TimeSpan.FromSeconds(task.TimeoutSeconds > 0 ? task.TimeoutSeconds : 300));
                        rawOutput = stdout;
                        if (timedOut)
                        {
                            errorMsg = $"Timed out after {task.TimeoutSeconds}s";
                        }
                        else if (exitCode != 0 && string.IsNullOrWhiteSpace(rawOutput))
                        {
                            var err = stderr.Trim();
                            if (err.Length > 400)
                                err = err[..400];
                            errorMsg = $"{normalizedHost} exited with code {exitCode}: {err}";
                        }
                    }
                    catch (Exception ex)
                    {
                        errorMsg = $"Host CLI failed: {ex.Message}";
                    }
                    finally
                    {
                        if (restoreAgy)
                            RunQuickCommand("agy", ["plugin", "enable", "subcore"], 30_000);
                    }
                }

                sw.Stop();
                wallSeconds = Math.Round(sw.Elapsed.TotalSeconds, 3);
            }

            File.WriteAllText(transcriptPath, rawOutput, Utf8NoBom);

            var parsed = normalizedHost switch
            {
                "antigravity-cli" => ParseAgyTranscript(rawOutput),
                "t3-code" => ParseT3Transcript(rawOutput),
                _ => ParseClaudeTranscript(rawOutput),
            };

            if (errorMsg is null)
            {
                var verification = TaskVerifier.VerifyTask(task.Id, verifyDir, subcoreBin);
                passed = verification.Passed;
                verifierChecks = verification.Checks;
            }
            else
            {
                passed = false;
                verifierChecks = [new VerifierCheck("host_execution", false, errorMsg)];
            }

            var skillStatus = ComputeSkillMatchStatus(task.ExpectedSkills, parsed.TriggeredSkills);
            return new TaskRunResult(
                task.Id,
                task.Category,
                task.Title,
                normalizedHost,
                mode,
                passed,
                wallSeconds,
                parsed.InputTokens,
                parsed.OutputTokens,
                parsed.CacheReadTokens,
                parsed.TotalTokens,
                parsed.ToolCalls,
                parsed.TriggeredSkills,
                task.ExpectedSkills,
                parsed.TriggeredSubagents,
                task.ExpectedSubagents,
                skillStatus,
                verifierChecks,
                errorMsg);
        }
        finally
        {
            DeleteDirectoryForce(tmpRoot);
        }
    }

    public static (string JsonPath, string MarkdownPath) RunSuite(
        IReadOnlyList<EvalTaskSpec> tasks,
        string host,
        string mode,
        string tasksFilePath,
        string repoRoot,
        string outputDir,
        string? subcoreBin,
        int maxParallel,
        string? provider = null,
        string? model = null,
        string? worktree = null)
    {
        var normalizedHost = NormalizeHostName(host);
        Directory.CreateDirectory(outputDir);
        string[] modes = mode == "compare" ? ["with-subcore", "without-subcore"] : [mode];
        var jobs = (from t in tasks from m in modes select (Task: t, Mode: m)).ToList();

        var ordered = new TaskRunResult[jobs.Count];
        var workers = Math.Max(1, maxParallel);
        if (workers == 1)
        {
            for (var i = 0; i < jobs.Count; i++)
            {
                ordered[i] = RunSingleTask(
                    jobs[i].Task,
                    normalizedHost,
                    jobs[i].Mode,
                    tasksFilePath,
                    repoRoot,
                    outputDir,
                    subcoreBin,
                    provider,
                    model,
                    worktree);
            }
        }
        else
        {
            Parallel.For(
                0,
                jobs.Count,
                new ParallelOptions { MaxDegreeOfParallelism = workers },
                i =>
                {
                    ordered[i] = RunSingleTask(
                        jobs[i].Task,
                        normalizedHost,
                        jobs[i].Mode,
                        tasksFilePath,
                        repoRoot,
                        outputDir,
                        subcoreBin,
                        provider,
                        model,
                        worktree);
                });
        }

        var resultsJsonPath = Path.Combine(outputDir, "results.json");
        var resultsMdPath = Path.Combine(outputDir, "results.md");

        var report = new
        {
            schema_version = 1,
            generated_at = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            host = normalizedHost,
            mode,
            results = ordered,
        };

        File.WriteAllText(resultsJsonPath, JsonSerializer.Serialize(report, JsonOptions) + "\n", Utf8NoBom);
        File.WriteAllText(resultsMdPath, RenderResultsMarkdown(ordered, normalizedHost, mode), Utf8NoBom);

        return (resultsJsonPath, resultsMdPath);
    }

    public static IReadOnlyList<VerifierCheck> RunT3SelfTests()
    {
        var checks = new List<VerifierCheck>();

        var withSettings = JsonNode.Parse(BuildT3SettingsJson("with-subcore", "/abs/subcore-mcp"))?.AsObject();
        var subcoreEntry = withSettings?["mcpServers"]?["subcore"]?.AsObject();
        var transport = subcoreEntry?["transport"]?.AsObject();
        var withDisabled = withSettings?["disabledAgentMcpServers"]?.AsArray();
        var withOk = subcoreEntry?["enabled"]?.GetValue<bool>() == true
            && transport?["type"]?.GetValue<string>() == "stdio"
            && transport?["command"]?.GetValue<string>() == "/abs/subcore-mcp"
            && withDisabled is not null
            && !withDisabled.Any(x => x?.GetValue<string>() == "subcore");
        checks.Add(new VerifierCheck("t3_settings_with_subcore", withOk, "Validated stdio transport and enabled subcore MCP"));

        var withoutSettings = JsonNode.Parse(BuildT3SettingsJson("without-subcore"))?.AsObject();
        var withoutMcpServers = withoutSettings?["mcpServers"]?.AsObject();
        var withoutEmptyServers = withoutMcpServers is not null && withoutMcpServers.Count == 0;
        var withoutDisabled = withoutSettings?["disabledAgentMcpServers"]?.AsArray()
            .Any(x => x?.GetValue<string>() == "subcore") == true;
        checks.Add(new VerifierCheck("t3_settings_without_subcore", withoutEmptyServers && withoutDisabled, "Validated empty mcpServers and disabledAgentMcpServers"));

        var cmd = BuildT3ThreadStartCommand("/tmp/work", "hello", "/tmp/t3-base", "claudeAgent", "claude-sonnet-4-6", "main");
        var cmdOk = cmd.Count >= 14
            && cmd[0] == "t3"
            && cmd[1] == "thread"
            && cmd[2] == "start"
            && cmd.Contains("--base-dir")
            && cmd.Contains("--provider")
            && cmd.Contains("--model")
            && cmd.Contains("--worktree")
            && cmd.Contains("--wait")
            && cmd.Contains("--json")
            && cmd[^2] == "/tmp/work"
            && cmd[^1] == "hello";
        checks.Add(new VerifierCheck("t3_command_construction", cmdOk, string.Join(' ', cmd.Take(10))));

        var sampleStart = """{"threadId":"th_1","runId":"run_1","status":"completed","reply":"Done","error":null}""";
        var sampleShow = """{"thread":{"id":"th_1"},"messages":[{"role":"assistant","runId":"run_1","text":"Done","tool_calls":[{"name":"Skill","input":{"skill":"rimworld-mod"}}]}],"usage":{"input_tokens":120,"output_tokens":45,"cache_read_input_tokens":30}}""";
        var startPayload = ParseT3StartPayload(sampleStart);
        var parsedTranscript = ParseT3Transcript($"{sampleStart}\n{sampleShow}");
        var parseOk = startPayload.ThreadId == "th_1"
            && startPayload.Status == "completed"
            && parsedTranscript.TotalTokens == 195
            && parsedTranscript.TriggeredSkills.SequenceEqual(["rimworld-mod"]);
        checks.Add(new VerifierCheck("t3_transcript_parsing", parseOk, $"tokens={parsedTranscript.TotalTokens}, skills={string.Join(',', parsedTranscript.TriggeredSkills)}"));

        return checks;
    }

    private static string ResolveStartingRepo(string startingRepo, string tasksFilePath, string repoRoot)
    {
        if (Path.IsPathRooted(startingRepo) && Directory.Exists(startingRepo))
            return startingRepo;

        var tasksDir = Path.GetDirectoryName(Path.GetFullPath(tasksFilePath)) ?? repoRoot;
        var relToTasks = Path.Combine(tasksDir, startingRepo);
        if (Directory.Exists(relToTasks))
            return relToTasks;

        var relToRoot = Path.Combine(repoRoot, startingRepo);
        if (Directory.Exists(relToRoot))
            return relToRoot;

        throw new DirectoryNotFoundException($"starting_repo not found: {startingRepo}");
    }

    private static string GenerateMockTranscript(EvalTaskSpec task, string mode)
    {
        var events = new List<JsonObject>();
        int inp, outTok, cache;
        if (mode == "with-subcore")
        {
            foreach (var skill in task.ExpectedSkills)
            {
                events.Add(new JsonObject
                {
                    ["type"] = "assistant",
                    ["message"] = new JsonObject
                    {
                        ["id"] = $"msg_skill_{skill}",
                        ["content"] = new JsonArray(new JsonObject
                        {
                            ["type"] = "tool_use",
                            ["name"] = "Skill",
                            ["input"] = new JsonObject { ["skill"] = skill },
                        }),
                    },
                });
            }

            foreach (var subagent in task.ExpectedSubagents)
            {
                events.Add(new JsonObject
                {
                    ["type"] = "assistant",
                    ["message"] = new JsonObject
                    {
                        ["id"] = $"msg_agent_{subagent}",
                        ["content"] = new JsonArray(new JsonObject
                        {
                            ["type"] = "tool_use",
                            ["name"] = "Agent",
                            ["input"] = new JsonObject { ["subagent_type"] = subagent, ["prompt"] = "mock" },
                        }),
                    },
                });
            }

            (inp, outTok, cache) = (1200, 350, 800);
        }
        else
        {
            events.Add(new JsonObject
            {
                ["type"] = "assistant",
                ["message"] = new JsonObject
                {
                    ["id"] = "msg_read",
                    ["content"] = new JsonArray(new JsonObject
                    {
                        ["type"] = "tool_use",
                        ["name"] = "Read",
                        ["input"] = new JsonObject { ["file_path"] = "README.md" },
                    }),
                },
            });
            (inp, outTok, cache) = (2400, 500, 0);
        }

        events.Add(new JsonObject
        {
            ["type"] = "result",
            ["subtype"] = "success",
            ["duration_ms"] = mode == "with-subcore" ? 250 : 400,
            ["usage"] = new JsonObject
            {
                ["input_tokens"] = inp,
                ["output_tokens"] = outTok,
                ["cache_read_input_tokens"] = cache,
            },
        });

        return string.Join('\n', events.Select(e => e.ToJsonString())) + "\n";
    }

    private static bool IsAgySubcoreEnabled()
    {
        try
        {
            var (exitCode, stdout, _, timedOut) = RunCommand("agy", ["plugin", "list", "--json"], Directory.GetCurrentDirectory(), TimeSpan.FromSeconds(30));
            if (timedOut || exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
                return false;

            if (JsonNode.Parse(stdout) is not JsonArray plugins)
                return false;

            return plugins.OfType<JsonObject>()
                .Any(item => GetString(item, "name") == "subcore"
                    && item["enabled"] is JsonValue v
                    && v.TryGetValue<bool>(out var enabled)
                    && enabled);
        }
        catch
        {
            return false;
        }
    }

    private static void RunQuickCommand(string fileName, IReadOnlyList<string> arguments, int timeoutMs)
    {
        try
        {
            RunCommand(fileName, arguments, Directory.GetCurrentDirectory(), TimeSpan.FromMilliseconds(timeoutMs));
        }
        catch
        {
        }
    }

    /// <summary>
    /// Recursively deletes a directory, clearing any <see cref="FileAttributes.ReadOnly"/> attributes
    /// (such as those created by <c>git</c> in <c>.git/objects</c> on Windows) first.
    /// </summary>
    public static void DeleteDirectoryForce(string path)
    {
        if (!Directory.Exists(path))
            return;

        foreach (var entry in Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(entry, FileAttributes.Normal);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        File.SetAttributes(path, FileAttributes.Normal);
        Directory.Delete(path, recursive: true);
    }

    /// <summary>
    /// Resolves a bare command name on <c>PATH</c> (including <c>PATHEXT</c> shims such as
    /// <c>.cmd</c> and <c>.exe</c> on Windows) so <see cref="ProcessStartInfo"/> with
    /// <c>UseShellExecute = false</c> can invoke CLI shims like <c>t3.cmd</c>, <c>claude.cmd</c>,
    /// and <c>agy.cmd</c>.
    /// </summary>
    public static string ResolveCommand(string fileName, HostEnvironment? host = null)
    {
        if (string.IsNullOrWhiteSpace(fileName)
            || Path.IsPathRooted(fileName)
            || fileName.Contains(Path.DirectorySeparatorChar)
            || fileName.Contains(Path.AltDirectorySeparatorChar)
            || Path.HasExtension(fileName))
        {
            return fileName;
        }

        host ??= HostEnvironment.Current;
        if (!host.IsWindows)
            return fileName;

        var dirs = PlatformPaths.SplitPathList(host.Variable("PATH"), host.IsWindows);
        return PlatformPaths.FindCommand(fileName, dirs, host) ?? fileName;
    }

    private static (int ExitCode, string Stdout, string Stderr, bool TimedOut) RunCommand(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan timeout)
    {
        var resolvedFile = ResolveCommand(fileName);
        var psi = new ProcessStartInfo(resolvedFile)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in arguments)
            psi.ArgumentList.Add(arg);

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException($"Failed to start {fileName}");
        var stdoutTask = proc.StandardOutput.ReadToEndAsync();
        var stderrTask = proc.StandardError.ReadToEndAsync();

        if (!proc.WaitForExit((int)Math.Min(timeout.TotalMilliseconds, int.MaxValue)))
        {
            try
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(5000);
            }
            catch
            {
            }

            return (-1, stdoutTask.IsCompleted ? stdoutTask.Result : string.Empty, string.Empty, true);
        }

        return (proc.ExitCode, stdoutTask.GetAwaiter().GetResult(), stderrTask.GetAwaiter().GetResult(), false);
    }

    private static List<JsonObject> ParseJsonLinesOrBlob(string rawOutput)
    {
        var text = rawOutput.Trim();
        if (text.Length == 0)
            return [];

        var events = new List<JsonObject>();
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || (line[0] != '{' && line[0] != '['))
                continue;

            try
            {
                var node = JsonNode.Parse(line);
                if (node is JsonObject obj)
                    events.Add(obj);
                else if (node is JsonArray arr)
                    events.AddRange(arr.OfType<JsonObject>());
            }
            catch (JsonException)
            {
            }
        }

        if (events.Count > 0)
            return events;

        try
        {
            var node = JsonNode.Parse(text);
            if (node is JsonObject obj)
                return [obj];
            if (node is JsonArray arr)
                return arr.OfType<JsonObject>().ToList();
        }
        catch (JsonException)
        {
        }

        return [];
    }

    private static void RecordToolUse(
        string toolName,
        JsonObject? toolInput,
        Dictionary<string, int> toolCounts,
        List<string> triggeredSkills,
        List<string> triggeredSubagents)
    {
        if (string.IsNullOrEmpty(toolName))
            return;

        toolCounts[toolName] = toolCounts.GetValueOrDefault(toolName) + 1;
        var lower = toolName.ToLowerInvariant();

        if (lower == "skill")
        {
            var skill = GetString(toolInput, "skill")
                ?? GetString(toolInput, "skill_name")
                ?? GetString(toolInput, "name");
            if (!string.IsNullOrWhiteSpace(skill))
                triggeredSkills.Add(skill.Trim());
        }
        else if (lower is "read" or "read_file" or "view_file")
        {
            var path = GetString(toolInput, "file_path")
                ?? GetString(toolInput, "Path")
                ?? GetString(toolInput, "path")
                ?? GetString(toolInput, "AbsolutePath");
            if (ExtractSkillFromPath(path) is { } skill)
                triggeredSkills.Add(skill);
        }
        else if (lower is "agent" or "task" or "invoke_subagent" or "delegate_task")
        {
            var subagent = GetString(toolInput, "subagent_type")
                ?? GetString(toolInput, "TypeName")
                ?? GetString(toolInput, "type_name")
                ?? GetString(toolInput, "Role")
                ?? GetString(toolInput, "role")
                ?? GetString(toolInput, "name");
            if (!string.IsNullOrWhiteSpace(subagent))
                triggeredSubagents.Add(subagent.Trim());
            else if (lower == "delegate_task")
                triggeredSubagents.Add("delegate_task");
        }
    }

    private static string? ExtractSkillFromPath(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        var parts = filePath.Replace('\\', '/').TrimEnd('/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && parts[^1].Equals("skill.md", StringComparison.OrdinalIgnoreCase)
            ? parts[^2]
            : null;
    }

    private static (int Inp, int Out, int Cache) ParseUsage(JsonObject usage)
    {
        var inp = GetIntOrZero(usage, "input_tokens", "prompt_tokens");
        var outTok = GetIntOrZero(usage, "output_tokens", "completion_tokens");
        var cache = GetIntOrZero(usage, "cache_read_input_tokens", "cache_read_tokens", "cached_input_tokens");
        return (inp, outTok, cache);
    }

    public static string NormalizeName(string name)
    {
        var cleaned = name.Trim();
        var colon = cleaned.IndexOf(':');
        if (colon >= 0)
            cleaned = cleaned[(colon + 1)..];
        if (cleaned.StartsWith("subcore-", StringComparison.OrdinalIgnoreCase))
            cleaned = cleaned["subcore-".Length..];
        return cleaned;
    }

    private static List<string> DedupePreserveOrder(List<string> items)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var result = new List<string>(items.Count);
        foreach (var item in items)
        {
            if (!string.IsNullOrEmpty(item) && seen.Add(item))
                result.Add(item);
        }

        return result;
    }

    private static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(v => v).ToList();
        if (sorted.Count == 0)
            return 0.0;

        var mid = sorted.Count / 2;
        return sorted.Count % 2 == 1
            ? sorted[mid]
            : (sorted[mid - 1] + sorted[mid]) / 2.0;
    }

    private static string? GetString(JsonObject? obj, string key) =>
        obj?[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static bool TryGetInt(JsonObject? obj, string key, out int value)
    {
        value = 0;
        if (obj?[key] is not JsonValue v)
            return false;
        if (v.TryGetValue<int>(out value))
            return true;
        if (v.TryGetValue<double>(out var d))
        {
            value = (int)d;
            return true;
        }

        return false;
    }

    public static string? TryExtractT3WorktreePath(string? showJson, string t3BaseDir)
    {
        if (!string.IsNullOrWhiteSpace(showJson))
        {
            try
            {
                if (JsonNode.Parse(showJson) is JsonObject root)
                {
                    var threadObj = root["thread"] as JsonObject;
                    var wt = GetString(threadObj, "worktreePath") ?? GetString(root, "worktreePath");
                    if (!string.IsNullOrWhiteSpace(wt))
                        return wt.Trim();
                }
            }
            catch (JsonException)
            {
            }
        }

        var worktreesRoot = Path.Combine(t3BaseDir, "worktrees");
        if (!Directory.Exists(worktreesRoot))
            return null;

        var candidates = Directory.GetDirectories(worktreesRoot);
        if (candidates.Length != 1)
            return null;

        var single = candidates[0];
        if (!HasGitEntry(single))
        {
            var nested = Directory.GetDirectories(single);
            return nested.Length == 1 && HasGitEntry(nested[0]) ? nested[0] : null;
        }

        return single;
    }

    private static bool HasGitEntry(string dir) =>
        Directory.Exists(Path.Combine(dir, ".git")) || File.Exists(Path.Combine(dir, ".git"));

    private static bool IsValidJsonFile(string path)
    {
        try
        {
            if (!File.Exists(path))
                return false;
            var text = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(text))
                return false;
            return JsonNode.Parse(text) is not null;
        }
        catch (IOException)
        {
            return false;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public static string? EnsureGitRepoForWorktree(string workdir, string branchRef)
    {
        if (HasGitEntry(workdir))
            return null;

        var timeout = TimeSpan.FromSeconds(15);
        var isBranchRef = !string.IsNullOrWhiteSpace(branchRef)
            && !string.Equals(branchRef, "HEAD", StringComparison.OrdinalIgnoreCase);
        if (isBranchRef)
        {
            var (refExit, _, _, refTimedOut) = RunCommand("git", ["check-ref-format", "--branch", branchRef], workdir, timeout);
            isBranchRef = !refTimedOut && refExit == 0;
        }

        if (isBranchRef)
        {
            var (initExit, _, _, initTimedOut) = RunCommand("git", ["init", "-b", branchRef], workdir, timeout);
            if (initTimedOut || initExit != 0)
            {
                var (fallbackInitExit, _, fallbackInitErr, fallbackInitTimedOut) = RunCommand("git", ["init"], workdir, timeout);
                if (fallbackInitTimedOut || fallbackInitExit != 0)
                    return $"git init failed ({fallbackInitExit}): {(fallbackInitTimedOut ? "timed out" : fallbackInitErr.Trim())}";

                var (checkoutExit, _, checkoutErr, checkoutTimedOut) = RunCommand("git", ["checkout", "-B", branchRef], workdir, timeout);
                if (checkoutTimedOut || checkoutExit != 0)
                    return $"git checkout -B {branchRef} failed ({checkoutExit}): {(checkoutTimedOut ? "timed out" : checkoutErr.Trim())}";
            }
        }
        else
        {
            var (initExit, _, initErr, initTimedOut) = RunCommand("git", ["init"], workdir, timeout);
            if (initTimedOut || initExit != 0)
                return $"git init failed ({initExit}): {(initTimedOut ? "timed out" : initErr.Trim())}";
        }

        var (emailExit, _, emailErr, emailTimedOut) = RunCommand("git", ["config", "user.email", "eval@subcore.local"], workdir, timeout);
        if (emailTimedOut || emailExit != 0)
            return $"git config user.email failed ({emailExit}): {emailErr.Trim()}";

        var (nameExit, _, nameErr, nameTimedOut) = RunCommand("git", ["config", "user.name", "SubcoreEval"], workdir, timeout);
        if (nameTimedOut || nameExit != 0)
            return $"git config user.name failed ({nameExit}): {nameErr.Trim()}";

        var (addExit, _, addErr, addTimedOut) = RunCommand("git", ["add", "-A"], workdir, timeout);
        if (addTimedOut || addExit != 0)
            return $"git add -A failed ({addExit}): {addErr.Trim()}";

        var (commitExit, _, commitErr, commitTimedOut) = RunCommand(
            "git",
            ["-c", "commit.gpgsign=false", "commit", "--allow-empty", "-m", "initial fixture"],
            workdir,
            timeout);
        if (commitTimedOut || commitExit != 0)
            return $"git commit failed ({commitExit}): {commitErr.Trim()}";

        return null;
    }

    public static int AllocateLoopbackPort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    public static IReadOnlyList<string> BuildT3ServeArguments(string t3BaseDir, int port)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(t3BaseDir);
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be between 1 and 65535.");

        return
        [
            "serve",
            "--base-dir",
            t3BaseDir,
            "--port",
            port.ToString(CultureInfo.InvariantCulture),
            "--no-browser",
        ];
    }

    public static ProcessStartInfo CreateT3ServeStartInfo(
        string t3Bin,
        string t3BaseDir,
        int port,
        bool allowOutsideProjects)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(t3Bin);
        var args = BuildT3ServeArguments(t3BaseDir, port);

        var psi = new ProcessStartInfo(t3Bin)
        {
            WorkingDirectory = t3BaseDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.Environment.Remove("T3CODE_PORT");
        psi.Environment["T3CODE_AUTO_BOOTSTRAP_PROJECT_FROM_CWD"] = "false";
        if (allowOutsideProjects)
            psi.Environment["SUBCORE_ALLOW_OUTSIDE_PROJECTS"] = "1";

        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        return psi;
    }

    public static bool IsT3ProjectAddSatisfied(int exitCode, string? stdout, string? stderr, bool timedOut)
    {
        if (timedOut)
            return false;
        if (exitCode == 0)
            return true;

        return (!string.IsNullOrEmpty(stderr) && stderr.Contains("already exists", StringComparison.OrdinalIgnoreCase))
            || (!string.IsNullOrEmpty(stdout) && stdout.Contains("already exists", StringComparison.OrdinalIgnoreCase));
    }

    private static (string RawOutput, string? Error, string VerifyDir) RunT3Task(
        EvalTaskSpec task,
        string mode,
        string workdir,
        string tmpRoot,
        string repoRoot,
        string? subcoreBin,
        string? provider,
        string? model,
        string? worktree)
    {
        if (!string.IsNullOrWhiteSpace(worktree))
        {
            var gitErr = EnsureGitRepoForWorktree(workdir, worktree);
            if (gitErr is not null)
                return (string.Empty, gitErr, workdir);
        }

        var t3BaseDir = Path.Combine(tmpRoot, "t3-home", mode);
        var subcoreMcpPath = mode == "with-subcore" ? ResolveSubcoreMcpPath(repoRoot, subcoreBin) : null;
        IReadOnlyDictionary<string, string>? extraEnv = mode == "with-subcore"
            ? new Dictionary<string, string> { ["SUBCORE_ALLOW_OUTSIDE_PROJECTS"] = "1" }
            : null;
        WriteT3Settings(t3BaseDir, mode, subcoreMcpPath, extraEnv);

        var port = AllocateLoopbackPort();
        var t3Bin = ResolveCommand("t3");
        var servePsi = CreateT3ServeStartInfo(t3Bin, t3BaseDir, port, mode == "with-subcore");

        using var serveProc = Process.Start(servePsi)
            ?? throw new InvalidOperationException("Failed to start t3 serve");
        var serveStdoutTask = serveProc.StandardOutput.ReadToEndAsync();
        var serveStderrTask = serveProc.StandardError.ReadToEndAsync();

        try
        {
            var runtimeFile = Path.Combine(t3BaseDir, "userdata", "server-runtime.json");
            var readyDeadline = DateTime.UtcNow.AddSeconds(20);
            var runtimeReady = false;
            while (DateTime.UtcNow < readyDeadline)
            {
                if (IsValidJsonFile(runtimeFile))
                {
                    runtimeReady = true;
                    break;
                }

                if (serveProc.HasExited)
                {
                    var serveErr = serveStderrTask.Wait(1000)
                        ? serveStderrTask.Result.Trim()
                        : string.Empty;
                    return (string.Empty, $"t3 serve exited prematurely ({serveProc.ExitCode}): {serveErr}", workdir);
                }

                Thread.Sleep(100);
            }

            if (!runtimeReady)
                return (string.Empty, "Timed out waiting for t3 serve server-runtime.json", workdir);

            var (addExit, addOut, addErr, addTimedOut) = RunCommand(
                "t3",
                ["project", "add", "--base-dir", t3BaseDir, workdir],
                workdir,
                TimeSpan.FromSeconds(30));
            if (!IsT3ProjectAddSatisfied(addExit, addOut, addErr, addTimedOut))
            {
                var detail = addTimedOut ? "timed out" : (string.IsNullOrWhiteSpace(addErr) ? addOut : addErr).Trim();
                return (string.Empty, $"t3 project add failed ({addExit}): {detail}", workdir);
            }

            var startCmd = BuildT3ThreadStartCommand(workdir, task.Prompt, t3BaseDir, provider, model, worktree);
            var timeout = TimeSpan.FromSeconds(task.TimeoutSeconds > 0 ? task.TimeoutSeconds : 300);
            var (exitCode, stdout, stderr, timedOut) = RunCommand(
                startCmd[0],
                startCmd.Skip(1).ToList(),
                workdir,
                timeout);

            var transcriptLines = new List<string>();
            if (!string.IsNullOrWhiteSpace(stdout))
                transcriptLines.Add(stdout.Trim());

            var showOut = string.Empty;
            var startPayload = ParseT3StartPayload(stdout);
            if (!string.IsNullOrWhiteSpace(startPayload.ThreadId))
            {
                var (showExit, showStdout, _, showTimedOut) = RunCommand(
                    "t3",
                    ["thread", "show", "--base-dir", t3BaseDir, "--messages", "100", "--json", startPayload.ThreadId],
                    workdir,
                    TimeSpan.FromSeconds(30));
                if (!showTimedOut && showExit == 0 && !string.IsNullOrWhiteSpace(showStdout))
                {
                    showOut = showStdout;
                    transcriptLines.Add(showStdout.Trim());
                }
            }

            var verifyDir = workdir;
            if (!string.IsNullOrWhiteSpace(worktree))
            {
                var wtPath = TryExtractT3WorktreePath(showOut, t3BaseDir);
                if (!string.IsNullOrWhiteSpace(wtPath) && Directory.Exists(wtPath))
                    verifyDir = wtPath;
            }

            var rawOutput = transcriptLines.Count > 0 ? string.Join('\n', transcriptLines) + "\n" : string.Empty;

            if (timedOut)
                return (rawOutput, $"Timed out after {task.TimeoutSeconds}s", verifyDir);

            if (exitCode == 2)
                return (rawOutput, $"t3-code run waiting for user input (threadId={startPayload.ThreadId ?? "unknown"})", verifyDir);

            if (exitCode != 0
                || string.Equals(startPayload.Status, "failed", StringComparison.OrdinalIgnoreCase)
                || string.Equals(startPayload.Status, "error", StringComparison.OrdinalIgnoreCase))
            {
                var err = !string.IsNullOrWhiteSpace(startPayload.Error) ? startPayload.Error : stderr.Trim();
                if (err.Length > 400)
                    err = err[..400];
                return (rawOutput, $"t3-code exited with code {exitCode}: {err}", verifyDir);
            }

            return (rawOutput, null, verifyDir);
        }
        finally
        {
            try
            {
                if (!serveProc.HasExited)
                    serveProc.Kill(entireProcessTree: true);
                serveProc.WaitForExit(5000);
                Task.WhenAll(serveStdoutTask, serveStderrTask).Wait(1000);
            }
            catch
            {
            }
        }
    }

    private static string ResolveSubcoreMcpPath(string repoRoot, string? subcoreBin)
    {
        var exeName = OperatingSystem.IsWindows() ? "subcore-mcp.exe" : "subcore-mcp";

        if (!string.IsNullOrWhiteSpace(subcoreBin))
        {
            var binDir = Path.GetDirectoryName(Path.GetFullPath(subcoreBin));
            if (!string.IsNullOrEmpty(binDir))
            {
                var sibling = Path.Combine(binDir, exeName);
                if (File.Exists(sibling))
                    return sibling;
            }
        }

        string[] candidates =
        [
            Path.Combine(repoRoot, "src", "Subcore.Mcp", "bin", "Release", "net10.0", exeName),
            Path.Combine(repoRoot, "src", "Subcore.Mcp", "bin", "Debug", "net10.0", exeName),
        ];

        foreach (var candidate in candidates)
        {
            if (File.Exists(candidate))
                return candidate;
        }

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), exeName);
            if (File.Exists(candidate))
                return candidate;
        }

        return exeName;
    }

    private static void AddStringArray(JsonArray? arr, List<string> target)
    {
        if (arr is null)
            return;

        foreach (var item in arr)
        {
            if (item is JsonValue v && v.TryGetValue<string>(out var s) && !string.IsNullOrWhiteSpace(s))
                target.Add(s.Trim());
        }
    }

    private static int GetIntOrZero(JsonObject obj, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (TryGetInt(obj, key, out var val))
                return val;
        }

        return 0;
    }
}
