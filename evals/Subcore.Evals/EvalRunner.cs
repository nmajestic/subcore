using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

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

/// <summary>Headless CLI evaluation runner for Subcore (Claude Code, Antigravity CLI, and mock).</summary>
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

    public static IReadOnlyList<string> BuildHostCommand(string host, string mode, string prompt, string? homeDir = null)
    {
        var home = homeDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (host == "claude-code")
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

        if (host == "antigravity-cli")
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

        throw new ArgumentException($"Unsupported host for CLI command: {host}", nameof(host));
    }

    public static TaskRunResult RunSingleTask(
        EvalTaskSpec task,
        string host,
        string mode,
        string tasksFilePath,
        string repoRoot,
        string outputDir,
        string? subcoreBin)
    {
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
                if (host == "mock")
                {
                    rawOutput = GenerateMockTranscript(task, mode);
                }
                else
                {
                    var cmd = BuildHostCommand(host, mode, task.Prompt);
                    var restoreAgy = false;
                    if (host == "antigravity-cli" && mode == "without-subcore")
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
                            errorMsg = $"{host} exited with code {exitCode}: {err}";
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

            var parsed = host == "antigravity-cli"
                ? ParseAgyTranscript(rawOutput)
                : ParseClaudeTranscript(rawOutput);

            if (errorMsg is null)
            {
                var verification = TaskVerifier.VerifyTask(task.Id, workdir, subcoreBin);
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
                host,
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
            if (Directory.Exists(tmpRoot))
                Directory.Delete(tmpRoot, recursive: true);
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
        int maxParallel)
    {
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
                    host,
                    jobs[i].Mode,
                    tasksFilePath,
                    repoRoot,
                    outputDir,
                    subcoreBin);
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
                        host,
                        jobs[i].Mode,
                        tasksFilePath,
                        repoRoot,
                        outputDir,
                        subcoreBin);
                });
        }

        var resultsJsonPath = Path.Combine(outputDir, "results.json");
        var resultsMdPath = Path.Combine(outputDir, "results.md");

        var report = new
        {
            schema_version = 1,
            generated_at = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            host,
            mode,
            results = ordered,
        };

        File.WriteAllText(resultsJsonPath, JsonSerializer.Serialize(report, JsonOptions) + "\n", Utf8NoBom);
        File.WriteAllText(resultsMdPath, RenderResultsMarkdown(ordered, host, mode), Utf8NoBom);

        return (resultsJsonPath, resultsMdPath);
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

    private static (int ExitCode, string Stdout, string Stderr, bool TimedOut) RunCommand(
        string fileName,
        IReadOnlyList<string> arguments,
        string workingDirectory,
        TimeSpan timeout)
    {
        var psi = new ProcessStartInfo(fileName)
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

    private static string NormalizeName(string name)
    {
        var cleaned = name.Trim();
        var colon = cleaned.IndexOf(':');
        return colon >= 0 ? cleaned[(colon + 1)..] : cleaned;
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
