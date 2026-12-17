using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Game;

namespace Subcore.Evals;

public sealed class NullableMetricJsonConverter : JsonConverter<double?>
{
    public override bool HandleNull => true;

    public override double? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null)
            return null;
        if (reader.TokenType == JsonTokenType.String)
        {
            var s = reader.GetString();
            if (string.Equals(s, "N/A", StringComparison.OrdinalIgnoreCase))
                return null;
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
                return parsed;
            return null;
        }

        return reader.GetDouble();
    }

    public override void Write(Utf8JsonWriter writer, double? value, JsonSerializerOptions options)
    {
        if (value is null)
            writer.WriteStringValue("N/A");
        else
            writer.WriteNumberValue(value.Value);
    }
}

public sealed class NullableMetricDictJsonConverter : JsonConverter<IReadOnlyDictionary<string, double?>>
{
    public override IReadOnlyDictionary<string, double?> Read(
        ref Utf8JsonReader reader,
        Type typeToConvert,
        JsonSerializerOptions options)
    {
        var result = new Dictionary<string, double?>(StringComparer.Ordinal);
        if (reader.TokenType != JsonTokenType.StartObject)
            throw new JsonException("Expected object for metric dictionary.");

        while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
        {
            var key = reader.GetString() ?? string.Empty;
            reader.Read();
            if (reader.TokenType == JsonTokenType.Null
                || (reader.TokenType == JsonTokenType.String
                    && string.Equals(reader.GetString(), "N/A", StringComparison.OrdinalIgnoreCase)))
            {
                result[key] = null;
            }
            else
            {
                result[key] = reader.GetDouble();
            }
        }

        return result;
    }

    public override void Write(
        Utf8JsonWriter writer,
        IReadOnlyDictionary<string, double?> value,
        JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        foreach (var (key, metric) in value)
        {
            writer.WritePropertyName(key);
            if (metric is null)
                writer.WriteStringValue("N/A");
            else
                writer.WriteNumberValue(metric.Value);
        }

        writer.WriteEndObject();
    }
}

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
    int? DurationMs)
{
    public int NonCachedTokens => InputTokens + OutputTokens;
}

public sealed record TriggerMetrics(
    [property: JsonPropertyName("recall"), JsonConverter(typeof(NullableMetricJsonConverter))] double? Recall,
    [property: JsonPropertyName("precision"), JsonConverter(typeof(NullableMetricJsonConverter))] double? Precision,
    [property: JsonPropertyName("tp")] int Tp,
    [property: JsonPropertyName("fp")] int Fp,
    [property: JsonPropertyName("fn")] int Fn);

public sealed record TaskTrialSummary(
    [property: JsonPropertyName("task_id")] string TaskId,
    [property: JsonPropertyName("mode")] string Mode,
    [property: JsonPropertyName("trials_requested")] int TrialsRequested,
    [property: JsonPropertyName("trials_scored")] int TrialsScored,
    [property: JsonPropertyName("passed")] int Passed,
    [property: JsonPropertyName("failed")] int Failed,
    [property: JsonPropertyName("infra_errors")] int InfraErrors,
    [property: JsonPropertyName("skipped")] int Skipped,
    [property: JsonPropertyName("pass_at_k"), JsonConverter(typeof(NullableMetricDictJsonConverter))] IReadOnlyDictionary<string, double?> PassAtK);

public sealed record ModeSummary(
    [property: JsonPropertyName("total_tasks")] int TotalTasks,
    [property: JsonPropertyName("passed_tasks")] int PassedTasks,
    [property: JsonPropertyName("failed_tasks")] int FailedTasks,
    [property: JsonPropertyName("infra_error_tasks")] int InfraErrorTasks,
    [property: JsonPropertyName("skipped_tasks")] int SkippedTasks,
    [property: JsonPropertyName("pass_rate")] double PassRate,
    [property: JsonPropertyName("input_tokens")] long InputTokens,
    [property: JsonPropertyName("cache_read_tokens")] long CacheReadTokens,
    [property: JsonPropertyName("output_tokens")] long OutputTokens,
    [property: JsonPropertyName("non_cached_tokens")] long NonCachedTokens,
    [property: JsonPropertyName("median_tool_calls")] double MedianToolCalls,
    [property: JsonPropertyName("median_wall_seconds")] double MedianWallSeconds,
    [property: JsonPropertyName("total_wall_seconds")] double TotalWallSeconds,
    [property: JsonPropertyName("skill_recall"), JsonConverter(typeof(NullableMetricJsonConverter))] double? SkillRecall,
    [property: JsonPropertyName("skill_precision"), JsonConverter(typeof(NullableMetricJsonConverter))] double? SkillPrecision,
    [property: JsonPropertyName("subagent_recall"), JsonConverter(typeof(NullableMetricJsonConverter))] double? SubagentRecall,
    [property: JsonPropertyName("subagent_precision"), JsonConverter(typeof(NullableMetricJsonConverter))] double? SubagentPrecision,
    [property: JsonPropertyName("pass_at_k"), JsonConverter(typeof(NullableMetricDictJsonConverter))] IReadOnlyDictionary<string, double?>? PassAtK = null);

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
    [property: JsonPropertyName("error")] string? Error,
    [property: JsonPropertyName("infra_error")] bool InfraError = false,
    [property: JsonPropertyName("skipped")] bool Skipped = false,
    [property: JsonPropertyName("skip_reason")] string? SkipReason = null,
    [property: JsonPropertyName("trial")] int Trial = 1);

public sealed record T3ThreadStartPayload(
    string? ThreadId,
    string? RunId,
    string? Status,
    string? Reply,
    string? Error);

public sealed record GlobalPluginStateHooks(
    Func<bool> IsEnabled,
    Action<bool> SetEnabled);

public static class EvalRunner
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
    };

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly Lock AgyPluginStateLock = new();

    private static readonly string[] InfraErrorPatterns =
    [
        "timed out",
        "timeout",
        "429",
        "rate limit",
        "rate_limit",
        "too many requests",
        "quota",
        "resource_exhausted",
        "overloaded",
        "529",
        "502",
        "503",
        "504",
        "service unavailable",
        "temporarily unavailable",
        "capacity",
        "econnreset",
        "econnrefused",
        "etimedout",
        "connection reset",
        "socket hang up",
        "network error",
        "fetch failed",
        "unauthorized",
        "invalid api key",
        "host cli failed",
        "failed to prepare starting_repo",
        "t3 serve exited",
        "t3 project add failed",
        "t3-code failed",
        "provider crashed",
    ];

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
            if (row.Skipped || row.InfraError)
                continue;

            var exp = expectedSelector(row).Where(s => !string.IsNullOrWhiteSpace(s)).Select(NormalizeName).ToHashSet(StringComparer.Ordinal);
            var trig = triggeredSelector(row).Where(s => !string.IsNullOrWhiteSpace(s)).Select(NormalizeName).ToHashSet(StringComparer.Ordinal);
            tp += exp.Intersect(trig).Count();
            fp += trig.Except(exp).Count();
            fn += exp.Except(trig).Count();
        }

        double? recall = tp + fn > 0 ? (double)tp / (tp + fn) : null;
        double? precision = tp + fp > 0 ? (double)tp / (tp + fp) : null;
        return new TriggerMetrics(recall, precision, tp, fp, fn);
    }

    public static bool IsInfrastructureError(string? error, string? rawOutput = null)
    {
        if (!string.IsNullOrWhiteSpace(error))
        {
            foreach (var pattern in InfraErrorPatterns)
            {
                if (error.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                    return true;
            }

            if (error.Contains("exited with code", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (!string.IsNullOrWhiteSpace(rawOutput))
        {
            foreach (var ev in ParseJsonLinesOrBlob(rawOutput))
            {
                var isError = ev["is_error"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
                var evError = GetString(ev, "error")
                    ?? (isError ? GetString(ev, "result") ?? GetString(ev, "message") : null);
                if (!string.IsNullOrWhiteSpace(evError))
                {
                    foreach (var pattern in InfraErrorPatterns)
                    {
                        if (evError.Contains(pattern, StringComparison.OrdinalIgnoreCase))
                            return true;
                    }
                }
            }
        }

        return false;
    }

    public static double? ComputePassAtK(int n, int c, int k)
    {
        if (k < 1 || n < k || c < 0 || c > n)
            return null;

        if (n - c < k)
            return 1.0;

        var failProb = 1.0;
        for (var i = 0; i < k; i++)
            failProb *= (double)(n - c - i) / (n - i);

        return 1.0 - failProb;
    }

    public static IReadOnlyList<int> SelectPassAtKValues(int trials)
    {
        if (trials <= 1)
            return [1];

        var candidates = new SortedSet<int> { 1, trials };
        if (trials >= 3)
            candidates.Add(3);
        if (trials >= 5)
            candidates.Add(5);
        return candidates.ToList();
    }

    public static IReadOnlyList<TaskTrialSummary> SummarizePerTaskTrials(
        IReadOnlyList<TaskRunResult> results,
        int trials)
    {
        var ks = SelectPassAtKValues(trials);
        var groups = results
            .GroupBy(r => (r.TaskId, r.Mode))
            .ToList();

        var summaries = new List<TaskTrialSummary>(groups.Count);
        foreach (var group in groups)
        {
            var list = group.ToList();
            var skipped = list.Count(r => r.Skipped);
            var infra = list.Count(r => !r.Skipped && r.InfraError);
            var scored = list.Where(r => !r.Skipped && !r.InfraError).ToList();
            var passed = scored.Count(r => r.Pass);
            var failed = scored.Count - passed;

            var passAtK = new Dictionary<string, double?>(StringComparer.Ordinal);
            foreach (var k in ks)
                passAtK[$"pass@{k}"] = ComputePassAtK(scored.Count, passed, k);

            summaries.Add(new TaskTrialSummary(
                group.Key.TaskId,
                group.Key.Mode,
                Math.Max(trials, list.Count),
                scored.Count,
                passed,
                failed,
                infra,
                skipped,
                passAtK));
        }

        return summaries;
    }

    public static ModeSummary SummarizeMode(IReadOnlyList<TaskRunResult> results, int trials = 1)
    {
        var skipped = results.Count(r => r.Skipped);
        var infraErrors = results.Count(r => !r.Skipped && r.InfraError);
        var scored = results.Where(r => !r.Skipped && !r.InfraError).ToList();

        var total = scored.Count;
        var passed = scored.Count(r => r.Pass);
        var failed = total - passed;
        var passRate = total > 0 ? (double)passed / total : 0.0;
        var inputTokens = scored.Sum(r => (long)r.InputTokens);
        var cacheReadTokens = scored.Sum(r => (long)r.CacheReadTokens);
        var outputTokens = scored.Sum(r => (long)r.OutputTokens);
        var nonCachedTokens = inputTokens + outputTokens;
        var medianTools = Median(scored.Select(r => (double)r.ToolCalls.Total));
        var medianWall = Median(scored.Select(r => r.WallSeconds));
        var totalWall = scored.Sum(r => r.WallSeconds);
        var skillMetrics = ComputeTriggerMetrics(scored, r => r.ExpectedSkills, r => r.TriggeredSkills);
        var subagentMetrics = ComputeTriggerMetrics(scored, r => r.ExpectedSubagents, r => r.TriggeredSubagents);

        IReadOnlyDictionary<string, double?>? modePassAtK = null;
        if (trials > 1)
        {
            var perTask = SummarizePerTaskTrials(results, trials);
            var ks = SelectPassAtKValues(trials);
            var agg = new Dictionary<string, double?>(StringComparer.Ordinal);
            foreach (var k in ks)
            {
                var key = $"pass@{k}";
                var vals = perTask
                    .Select(t => t.PassAtK.TryGetValue(key, out var v) ? v : null)
                    .Where(v => v.HasValue)
                    .Select(v => v!.Value)
                    .ToList();
                agg[key] = vals.Count > 0 ? vals.Average() : null;
            }

            modePassAtK = agg;
        }

        return new ModeSummary(
            total,
            passed,
            failed,
            infraErrors,
            skipped,
            passRate,
            inputTokens,
            cacheReadTokens,
            outputTokens,
            nonCachedTokens,
            medianTools,
            medianWall,
            totalWall,
            skillMetrics.Recall,
            skillMetrics.Precision,
            subagentMetrics.Recall,
            subagentMetrics.Precision,
            modePassAtK);
    }

    public static string FormatRatioAsPercentOrNa(double? ratio, CultureInfo? culture = null) =>
        ratio is null
            ? "N/A"
            : $"{(ratio.Value * 100).ToString("F1", culture ?? CultureInfo.InvariantCulture)}%";

    public static string RenderResultsMarkdown(
        IReadOnlyList<TaskRunResult> results,
        string host,
        string mode,
        int trials = 1)
    {
        var inv = CultureInfo.InvariantCulture;
        var effectiveTrials = Math.Max(1, trials);
        var lines = new List<string>
        {
            effectiveTrials > 1
                ? $"# Subcore Eval Results ({host} / {mode} / {effectiveTrials} trials)"
                : $"# Subcore Eval Results ({host} / {mode})",
            "",
        };

        if (mode == "compare")
        {
            var withSum = SummarizeMode(results.Where(r => r.Mode == "with-subcore").ToList(), effectiveTrials);
            var withoutSum = SummarizeMode(results.Where(r => r.Mode == "without-subcore").ToList(), effectiveTrials);

            lines.AddRange(
            [
                "## Comparison Summary (`with-subcore` vs `without-subcore`)",
                "",
                "| Metric | with-subcore | without-subcore |",
                "| --- | --- | --- |",
                $"| Pass Rate | {withSum.PassedTasks}/{withSum.TotalTasks} ({(withSum.PassRate * 100).ToString("F1", inv)}%) | {withoutSum.PassedTasks}/{withoutSum.TotalTasks} ({(withoutSum.PassRate * 100).ToString("F1", inv)}%) |",
                $"| Infra / Timeout / 429 Errors (excluded) | {withSum.InfraErrorTasks} | {withoutSum.InfraErrorTasks} |",
                $"| Skipped Tasks (excluded) | {withSum.SkippedTasks} | {withoutSum.SkippedTasks} |",
                $"| Input Tokens | {withSum.InputTokens.ToString("N0", inv)} | {withoutSum.InputTokens.ToString("N0", inv)} |",
                $"| Cache Read Tokens | {withSum.CacheReadTokens.ToString("N0", inv)} | {withoutSum.CacheReadTokens.ToString("N0", inv)} |",
                $"| Output Tokens | {withSum.OutputTokens.ToString("N0", inv)} | {withoutSum.OutputTokens.ToString("N0", inv)} |",
                $"| Median Tool Calls | {withSum.MedianToolCalls.ToString("F1", inv)} | {withoutSum.MedianToolCalls.ToString("F1", inv)} |",
                $"| Total Wall Time (s) | {withSum.TotalWallSeconds.ToString("F2", inv)} | {withoutSum.TotalWallSeconds.ToString("F2", inv)} |",
                $"| Median Wall Time (s) | {withSum.MedianWallSeconds.ToString("F2", inv)} | {withoutSum.MedianWallSeconds.ToString("F2", inv)} |",
                $"| Skill Trigger Recall | {FormatRatioAsPercentOrNa(withSum.SkillRecall, inv)} | {FormatRatioAsPercentOrNa(withoutSum.SkillRecall, inv)} |",
                $"| Skill Trigger Precision | {FormatRatioAsPercentOrNa(withSum.SkillPrecision, inv)} | {FormatRatioAsPercentOrNa(withoutSum.SkillPrecision, inv)} |",
                $"| Subagent Trigger Recall | {FormatRatioAsPercentOrNa(withSum.SubagentRecall, inv)} | {FormatRatioAsPercentOrNa(withoutSum.SubagentRecall, inv)} |",
                $"| Subagent Trigger Precision | {FormatRatioAsPercentOrNa(withSum.SubagentPrecision, inv)} | {FormatRatioAsPercentOrNa(withoutSum.SubagentPrecision, inv)} |",
            ]);

            if (effectiveTrials > 1 && withSum.PassAtK is not null && withoutSum.PassAtK is not null)
            {
                foreach (var k in SelectPassAtKValues(effectiveTrials))
                {
                    var key = $"pass@{k}";
                    withSum.PassAtK.TryGetValue(key, out var wv);
                    withoutSum.PassAtK.TryGetValue(key, out var wov);
                    lines.Add($"| {key} | {FormatRatioAsPercentOrNa(wv, inv)} | {FormatRatioAsPercentOrNa(wov, inv)} |");
                }
            }

            lines.Add("");
        }
        else
        {
            var summary = SummarizeMode(results, effectiveTrials);
            lines.AddRange(
            [
                "## Summary",
                "",
                $"- **Pass Rate:** {summary.PassedTasks}/{summary.TotalTasks} ({(summary.PassRate * 100).ToString("F1", inv)}%)",
                $"- **Infra / Timeout / 429 Errors (excluded):** {summary.InfraErrorTasks}",
                $"- **Skipped Tasks (excluded):** {summary.SkippedTasks}",
                $"- **Input Tokens:** {summary.InputTokens.ToString("N0", inv)}",
                $"- **Cache Read Tokens:** {summary.CacheReadTokens.ToString("N0", inv)}",
                $"- **Output Tokens:** {summary.OutputTokens.ToString("N0", inv)}",
                $"- **Median Tool Calls:** {summary.MedianToolCalls.ToString("F1", inv)}",
                $"- **Total Wall Time:** {summary.TotalWallSeconds.ToString("F2", inv)}s (median {summary.MedianWallSeconds.ToString("F2", inv)}s)",
                $"- **Skill Trigger Recall / Precision:** {FormatRatioAsPercentOrNa(summary.SkillRecall, inv)} / {FormatRatioAsPercentOrNa(summary.SkillPrecision, inv)}",
                $"- **Subagent Trigger Recall / Precision:** {FormatRatioAsPercentOrNa(summary.SubagentRecall, inv)} / {FormatRatioAsPercentOrNa(summary.SubagentPrecision, inv)}",
            ]);

            if (effectiveTrials > 1 && summary.PassAtK is not null)
            {
                var parts = SelectPassAtKValues(effectiveTrials)
                    .Select(k =>
                    {
                        var key = $"pass@{k}";
                        summary.PassAtK.TryGetValue(key, out var v);
                        return $"{key}={FormatRatioAsPercentOrNa(v, inv)}";
                    });
                lines.Add($"- **pass@k:** {string.Join(", ", parts)}");
            }

            lines.Add("");
        }

        if (effectiveTrials > 1)
        {
            var ks = SelectPassAtKValues(effectiveTrials);
            var perTask = SummarizePerTaskTrials(results, effectiveTrials);
            var kHeaders = string.Join(" | ", ks.Select(k => $"pass@{k}"));
            var kSeps = string.Join(" | ", ks.Select(_ => "---"));

            lines.AddRange(
            [
                "## Per-Task Trial Summary",
                "",
                $"| Task | Mode | Passed / Scored | Infra Errors | Skipped | {kHeaders} |",
                $"| --- | --- | --- | --- | --- | {kSeps} |",
            ]);

            foreach (var row in perTask)
            {
                var kVals = string.Join(" | ", ks.Select(k =>
                {
                    row.PassAtK.TryGetValue($"pass@{k}", out var v);
                    return FormatRatioAsPercentOrNa(v, inv);
                }));
                lines.Add($"| {row.TaskId} | {row.Mode} | {row.Passed}/{row.TrialsScored} | {row.InfraErrors} | {row.Skipped} | {kVals} |");
            }

            lines.Add("");
        }

        if (effectiveTrials > 1)
        {
            lines.AddRange(
            [
                "## Per-Task Results",
                "",
                "| Task | Mode | Trial | Status | Wall (s) | Tokens (in/cache/out) | Tool Calls | Skill Status | Triggered Skills | Expected Skills |",
                "| --- | --- | --- | --- | --- | --- | --- | --- | --- | --- |",
            ]);
        }
        else
        {
            lines.AddRange(
            [
                "## Per-Task Results",
                "",
                "| Task | Mode | Pass | Wall (s) | Tokens (in/cache/out) | Tool Calls | Skill Status | Triggered Skills | Expected Skills |",
                "| --- | --- | --- | --- | --- | --- | --- | --- | --- |",
            ]);
        }

        foreach (var r in results)
        {
            var statusStr = r.Skipped
                ? "SKIPPED"
                : r.InfraError
                    ? "INFRA_ERROR"
                    : r.Pass ? "PASS" : "FAIL";
            var tokStr = $"{r.InputTokens}/{r.CacheReadTokens}/{r.OutputTokens}";
            var trigSkills = r.TriggeredSkills.Count > 0 ? string.Join(", ", r.TriggeredSkills) : "-";
            var expSkills = r.ExpectedSkills.Count > 0 ? string.Join(", ", r.ExpectedSkills) : "-";

            if (effectiveTrials > 1)
            {
                lines.Add(
                    $"| {r.TaskId} | {r.Mode} | {r.Trial} | {statusStr} | {r.WallSeconds.ToString("F2", inv)} | {tokStr} | {r.ToolCalls.Total} | {r.SkillMatchStatus} | {trigSkills} | {expSkills} |");
            }
            else
            {
                lines.Add(
                    $"| {r.TaskId} | {r.Mode} | {statusStr} | {r.WallSeconds.ToString("F2", inv)} | {tokStr} | {r.ToolCalls.Total} | {r.SkillMatchStatus} | {trigSkills} | {expSkills} |");
            }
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

    public static bool ModeRequiresGlobalStateSerialization(string host) =>
        NormalizeHostName(host) == "antigravity-cli";

    public static bool IsRimWorld17Installed(string? gameDirOverride = null)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(gameDirOverride))
            {
                GameInstall.Validate(gameDirOverride, "--game-dir");
                return true;
            }

            var hostEnv = HostEnvironment.Current;
            var config = SubcoreConfig.Load(SubcoreConfig.FilePath(hostEnv));
            var resolver = new PathResolver(hostEnv, config, new PathOverrides());
            var resolved = resolver.GameDir();
            GameInstall.Validate(resolved.Path, resolved.Source);
            return true;
        }
        catch (SubcoreException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    public static void RunModeWithGlobalPluginState(
        string host,
        string mode,
        Action runMode,
        GlobalPluginStateHooks? hooks = null)
    {
        ArgumentNullException.ThrowIfNull(runMode);
        if (!ModeRequiresGlobalStateSerialization(host))
        {
            runMode();
            return;
        }

        var effectiveHooks = hooks ?? new GlobalPluginStateHooks(
            IsAgySubcoreEnabled,
            enabled => RunQuickCommand("agy", ["plugin", enabled ? "enable" : "disable", "subcore"], 30_000));

        lock (AgyPluginStateLock)
        {
            var originallyEnabled = effectiveHooks.IsEnabled();
            var desiredEnabled = mode == "with-subcore";
            var changed = originallyEnabled != desiredEnabled;

            if (changed)
                effectiveHooks.SetEnabled(desiredEnabled);

            try
            {
                runMode();
            }
            finally
            {
                if (changed)
                    effectiveHooks.SetEnabled(originallyEnabled);
            }
        }
    }

    public static TaskRunResult CreateSkippedResult(
        EvalTaskSpec task,
        string host,
        string mode,
        string reason,
        int trial = 1) =>
        new(
            task.Id,
            task.Category,
            task.Title,
            NormalizeHostName(host),
            mode,
            Pass: false,
            WallSeconds: 0.0,
            InputTokens: 0,
            OutputTokens: 0,
            CacheReadTokens: 0,
            TotalTokens: 0,
            ToolCalls: new ToolCallSummary(0, new Dictionary<string, int>(StringComparer.Ordinal)),
            TriggeredSkills: [],
            ExpectedSkills: task.ExpectedSkills,
            TriggeredSubagents: [],
            ExpectedSubagents: task.ExpectedSubagents,
            SkillMatchStatus: "skipped",
            VerifierChecks: [new VerifierCheck("skipped", true, reason)],
            Error: null,
            InfraError: false,
            Skipped: true,
            SkipReason: reason,
            Trial: trial);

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
        string? worktree = null,
        int trial = 1,
        int totalTrials = 1,
        bool manageGlobalPluginState = true,
        GlobalPluginStateHooks? pluginStateHooks = null)
    {
        var normalizedHost = NormalizeHostName(host);
        var transcriptDir = Path.Combine(outputDir, "transcripts");
        Directory.CreateDirectory(transcriptDir);
        var transcriptName = totalTrials > 1
            ? $"{task.Id}__{mode}__trial{trial}.jsonl"
            : $"{task.Id}__{mode}.jsonl";
        var transcriptPath = Path.Combine(transcriptDir, transcriptName);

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
                    void ExecuteHostCli()
                    {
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
                            else if (exitCode != 0 && IsInfrastructureError(stderr, rawOutput))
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
                    }

                    if (manageGlobalPluginState && ModeRequiresGlobalStateSerialization(normalizedHost))
                        RunModeWithGlobalPluginState(normalizedHost, mode, ExecuteHostCli, pluginStateHooks);
                    else
                        ExecuteHostCli();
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

            var infraError = IsInfrastructureError(errorMsg, rawOutput);
            if (infraError && errorMsg is null)
                errorMsg = "Infrastructure/quota/rate-limit error detected in transcript.";

            if (errorMsg is null)
            {
                var verification = TaskVerifier.VerifyTask(task.Id, verifyDir, subcoreBin);
                passed = verification.Passed;
                verifierChecks = verification.Checks;
            }
            else
            {
                passed = false;
                verifierChecks = [new VerifierCheck(infraError ? "infra_error" : "host_execution", false, errorMsg)];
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
                errorMsg,
                InfraError: infraError,
                Skipped: false,
                SkipReason: null,
                Trial: trial);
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
        string? worktree = null,
        int trials = 1,
        bool includeGame = false,
        Func<bool>? isGameInstalled = null,
        GlobalPluginStateHooks? pluginStateHooks = null,
        Func<EvalTaskSpec, string, int, TaskRunResult>? taskExecutor = null)
    {
        if (trials < 1)
            throw new ArgumentOutOfRangeException(nameof(trials), trials, "Trials must be at least 1.");

        var normalizedHost = NormalizeHostName(host);
        Directory.CreateDirectory(outputDir);
        string[] modes = mode == "compare" ? ["with-subcore", "without-subcore"] : [mode];

        var hasGameTasks = tasks.Any(t => t.RequiresGame);
        var gameAvailable = !hasGameTasks
            || normalizedHost == "mock"
            || (includeGame && (isGameInstalled ?? (() => IsRimWorld17Installed()))());

        var jobs = new List<(EvalTaskSpec Task, string Mode, int Trial, string? SkipReason)>();
        var announcedSkips = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in tasks)
        {
            string? skipReason = null;
            if (t.RequiresGame)
            {
                if (!includeGame)
                    skipReason = $"Skipped '{t.Id}': requires a RimWorld 1.7 install (pass --include-game to run live-game tasks).";
                else if (!gameAvailable)
                    skipReason = $"Skipped '{t.Id}': requires a RimWorld 1.7 install, but no valid game install was detected.";
            }

            if (skipReason is not null && announcedSkips.Add(t.Id))
                Console.Error.WriteLine(skipReason);

            foreach (var m in modes)
            {
                for (var trial = 1; trial <= trials; trial++)
                    jobs.Add((t, m, trial, skipReason));
            }
        }

        var ordered = new TaskRunResult[jobs.Count];
        var workers = Math.Max(1, maxParallel);
        var serializeModes = ModeRequiresGlobalStateSerialization(normalizedHost);

        TaskRunResult ExecuteJob(int idx)
        {
            var job = jobs[idx];
            if (job.SkipReason is not null)
                return CreateSkippedResult(job.Task, normalizedHost, job.Mode, job.SkipReason, job.Trial);

            if (taskExecutor is not null)
                return taskExecutor(job.Task, job.Mode, job.Trial);

            return RunSingleTask(
                job.Task,
                normalizedHost,
                job.Mode,
                tasksFilePath,
                repoRoot,
                outputDir,
                subcoreBin,
                provider,
                model,
                worktree,
                trial: job.Trial,
                totalTrials: trials,
                manageGlobalPluginState: !serializeModes,
                pluginStateHooks: pluginStateHooks);
        }

        if (serializeModes)
        {
            // Execute modes sequentially so global host state (e.g. agy plugin enable/disable)
            // never races across with-subcore and without-subcore, and always restore original state.
            foreach (var currentMode in modes)
            {
                var modeIndices = Enumerable.Range(0, jobs.Count)
                    .Where(i => jobs[i].Mode == currentMode)
                    .ToList();
                var hasRunnable = modeIndices.Any(i => jobs[i].SkipReason is null);

                void RunBatch()
                {
                    if (workers == 1)
                    {
                        foreach (var idx in modeIndices)
                            ordered[idx] = ExecuteJob(idx);
                    }
                    else
                    {
                        Parallel.ForEach(
                            modeIndices,
                            new ParallelOptions { MaxDegreeOfParallelism = workers },
                            idx => ordered[idx] = ExecuteJob(idx));
                    }
                }

                if (hasRunnable)
                    RunModeWithGlobalPluginState(normalizedHost, currentMode, RunBatch, pluginStateHooks);
                else
                    RunBatch();
            }
        }
        else if (workers == 1)
        {
            for (var i = 0; i < jobs.Count; i++)
                ordered[i] = ExecuteJob(i);
        }
        else
        {
            Parallel.For(
                0,
                jobs.Count,
                new ParallelOptions { MaxDegreeOfParallelism = workers },
                i => ordered[i] = ExecuteJob(i));
        }

        var resultsJsonPath = Path.Combine(outputDir, "results.json");
        var resultsMdPath = Path.Combine(outputDir, "results.md");

        object summaryObj = mode == "compare"
            ? new Dictionary<string, ModeSummary>
            {
                ["with-subcore"] = SummarizeMode(ordered.Where(r => r.Mode == "with-subcore").ToList(), trials),
                ["without-subcore"] = SummarizeMode(ordered.Where(r => r.Mode == "without-subcore").ToList(), trials),
            }
            : SummarizeMode(ordered, trials);

        var jsonPayload = new Dictionary<string, object?>
        {
            ["schema_version"] = 1,
            ["generated_at"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            ["host"] = normalizedHost,
            ["mode"] = mode,
            ["trials"] = trials,
            ["summary"] = summaryObj,
            ["results"] = ordered,
        };

        if (trials > 1)
            jsonPayload["per_task_trials"] = SummarizePerTaskTrials(ordered, trials);

        File.WriteAllText(resultsJsonPath, JsonSerializer.Serialize(jsonPayload, JsonOptions) + "\n", Utf8NoBom);
        File.WriteAllText(resultsMdPath, RenderResultsMarkdown(ordered, normalizedHost, mode, trials), Utf8NoBom);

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
