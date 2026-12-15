using NUnit.Framework;
using Subcore.Evals;

namespace Subcore.Tests;

[TestFixture]
public class EvalHarnessTests
{
    [Test]
    public void ParseClaudeTranscript_extracts_usage_tools_skills_and_subagents()
    {
        var sample = string.Join('\n',
        [
            """{"type":"system","subtype":"init","skills":["unused-skill"]}""",
            """{"type":"assistant","message":{"id":"msg_1","content":[{"type":"tool_use","name":"Skill","input":{"skill":"rimworld-mod"}},{"type":"tool_use","name":"Agent","input":{"subagent_type":"research","prompt":"find defs"}},{"type":"tool_use","name":"Read","input":{"file_path":"About/About.xml"}}],"usage":{"input_tokens":100,"output_tokens":50}}}""",
            """{"type":"result","subtype":"success","duration_ms":1234,"usage":{"input_tokens":500,"output_tokens":200,"cache_read_input_tokens":300}}""",
        ]);

        var parsed = EvalRunner.ParseClaudeTranscript(sample);

        Assert.That(parsed.InputTokens, Is.EqualTo(500));
        Assert.That(parsed.OutputTokens, Is.EqualTo(200));
        Assert.That(parsed.CacheReadTokens, Is.EqualTo(300));
        Assert.That(parsed.TotalTokens, Is.EqualTo(1000));
        Assert.That(parsed.ToolCalls.Total, Is.EqualTo(3));
        Assert.That(parsed.ToolCalls.ByTool["Skill"], Is.EqualTo(1));
        Assert.That(parsed.TriggeredSkills, Is.EqualTo(["rimworld-mod"]));
        Assert.That(parsed.TriggeredSubagents, Is.EqualTo(["research"]));
        Assert.That(parsed.DurationMs, Is.EqualTo(1234));
    }

    [Test]
    public void ParseAgyTranscript_extracts_skill_paths_subagents_and_usage()
    {
        var sample = string.Join('\n',
        [
            """{"type":"tool_call","tool":"read_file","arguments":{"Path":"/home/user/.agents/skills/harmony-patching/SKILL.md"}}""",
            """{"type":"item.completed","item":{"type":"tool_call","name":"invoke_subagent","arguments":{"TypeName":"research","Role":"Patch Analyst"}}}""",
            """{"type":"result","duration_ms":900,"usage":{"input_tokens":400,"output_tokens":150,"cached_input_tokens":250}}""",
        ]);

        var parsed = EvalRunner.ParseAgyTranscript(sample);

        Assert.That(parsed.InputTokens, Is.EqualTo(400));
        Assert.That(parsed.OutputTokens, Is.EqualTo(150));
        Assert.That(parsed.CacheReadTokens, Is.EqualTo(250));
        Assert.That(parsed.TotalTokens, Is.EqualTo(800));
        Assert.That(parsed.ToolCalls.Total, Is.EqualTo(2));
        Assert.That(parsed.TriggeredSkills, Is.EqualTo(["harmony-patching"]));
        Assert.That(parsed.TriggeredSubagents, Is.EqualTo(["research"]));
    }

    [Test]
    public void SkillMatchStatus_and_trigger_metrics_normalize_prefixes()
    {
        Assert.That(EvalRunner.ComputeSkillMatchStatus(["rimworld-mod"], ["subcore:rimworld-mod"]), Is.EqualTo("hit"));
        Assert.That(EvalRunner.ComputeSkillMatchStatus(["rimworld-mod", "xml-defs"], ["rimworld-mod"]), Is.EqualTo("missed"));
        Assert.That(EvalRunner.ComputeSkillMatchStatus([], ["rimworld-mod"]), Is.EqualTo("unexpected"));

        var rows = new[]
        {
            MakeRow("t1", "with-subcore", true, 1.0, 100, ["a", "b"], ["a"]),
            MakeRow("t2", "with-subcore", true, 1.0, 100, ["c"], ["c", "d"]),
        };

        var metrics = EvalRunner.ComputeTriggerMetrics(rows, r => r.ExpectedSkills, r => r.TriggeredSkills);
        Assert.That(metrics.Recall, Is.EqualTo(2.0 / 3.0).Within(1e-6));
        Assert.That(metrics.Precision, Is.EqualTo(2.0 / 3.0).Within(1e-6));
    }

    [Test]
    public void RenderResultsMarkdown_formats_compare_summary()
    {
        var rows = new[]
        {
            MakeRow("t1", "with-subcore", true, 1.5, 350, ["rimworld-mod"], ["rimworld-mod"]),
            MakeRow("t1", "without-subcore", false, 3.0, 500, ["rimworld-mod"], []),
        };

        var md = EvalRunner.RenderResultsMarkdown(rows, "claude-code", "compare");

        Assert.That(md, Does.Contain("Comparison Summary"));
        Assert.That(md, Does.Contain("1/1 (100.0%)"));
        Assert.That(md, Does.Contain("0/1 (0.0%)"));
        Assert.That(md, Does.Contain("350"));
        Assert.That(md, Does.Contain("500"));
        Assert.That(md, Does.Contain("| t1 | with-subcore | PASS |"));
        Assert.That(md, Does.Contain("| t1 | without-subcore | FAIL |"));
    }

    [Test]
    public void BuildHostCommand_isolates_without_subcore_and_attaches_plugin_dir()
    {
        var claudeWithout = EvalRunner.BuildHostCommand("claude-code", "without-subcore", "hello");
        Assert.That(claudeWithout, Does.Contain("--strict-mcp-config"));
        Assert.That(claudeWithout, Does.Contain("--disable-slash-commands"));

        var agyWithout = EvalRunner.BuildHostCommand("antigravity-cli", "without-subcore", "hello");
        Assert.That(agyWithout, Does.Contain("--disable-slash-commands"));
        Assert.That(agyWithout, Does.Not.Contain("--plugin-dir"));
        Assert.That(agyWithout, Does.Not.Contain("--settings"));

        var tmp = Path.Combine(Path.GetTempPath(), $"subcore-eval-home-{Guid.NewGuid():N}");
        try
        {
            var pluginDir = Path.Combine(tmp, ".claude", "skills", "subcore");
            Directory.CreateDirectory(Path.Combine(pluginDir, ".claude-plugin"));
            File.WriteAllText(Path.Combine(pluginDir, ".claude-plugin", "plugin.json"), "{}");

            var claudeWith = EvalRunner.BuildHostCommand("claude-code", "with-subcore", "hello", tmp);
            var idx = claudeWith.ToList().IndexOf("--plugin-dir");
            Assert.That(idx, Is.GreaterThanOrEqualTo(0));
            Assert.That(claudeWith[idx + 1], Is.EqualTo(pluginDir));

            var agyWith = EvalRunner.BuildHostCommand("antigravity-cli", "with-subcore", "hello", tmp);
            Assert.That(agyWith, Does.Not.Contain("--plugin-dir"));
            Assert.That(agyWith, Does.Not.Contain("--settings"));
        }
        finally
        {
            if (Directory.Exists(tmp))
                Directory.Delete(tmp, recursive: true);
        }
    }

    private static TaskRunResult MakeRow(
        string id,
        string mode,
        bool pass,
        double wall,
        int totalTokens,
        IReadOnlyList<string> expectedSkills,
        IReadOnlyList<string> triggeredSkills) =>
        new(
            id,
            "test",
            id,
            "claude-code",
            mode,
            pass,
            wall,
            totalTokens,
            0,
            0,
            totalTokens,
            new ToolCallSummary(4, new Dictionary<string, int> { ["Read"] = 4 }),
            triggeredSkills,
            expectedSkills,
            [],
            [],
            EvalRunner.ComputeSkillMatchStatus(expectedSkills, triggeredSkills),
            [],
            null);
}
