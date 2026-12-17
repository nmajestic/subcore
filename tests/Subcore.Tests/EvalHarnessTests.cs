using System.Diagnostics;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Subcore.Core.Configuration;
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
            EvalRunner.DeleteDirectoryForce(tmp);
        }
    }

    [Test]
    public void BuildT3SettingsJson_configures_isolated_with_and_without_subcore()
    {
        var withJson = EvalRunner.BuildT3SettingsJson("with-subcore", "/opt/subcore/subcore-mcp");
        var withObj = JsonNode.Parse(withJson)!.AsObject();
        var subcore = withObj["mcpServers"]!["subcore"]!.AsObject();
        Assert.That(subcore["enabled"]!.GetValue<bool>(), Is.True);
        var transport = subcore["transport"]!.AsObject();
        Assert.That(transport["type"]!.GetValue<string>(), Is.EqualTo("stdio"));
        Assert.That(transport["command"]!.GetValue<string>(), Is.EqualTo("/opt/subcore/subcore-mcp"));
        Assert.That(transport["args"]!.AsArray(), Is.Empty);
        Assert.That(transport["env"]!.AsArray(), Is.Empty);
        var withDisabled = withObj["disabledAgentMcpServers"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.That(withDisabled, Does.Not.Contain("subcore"));

        var withoutJson = EvalRunner.BuildT3SettingsJson("without-subcore");
        var withoutObj = JsonNode.Parse(withoutJson)!.AsObject();
        Assert.That(withoutObj["mcpServers"]!.AsObject(), Is.Empty);
        var withoutDisabled = withoutObj["disabledAgentMcpServers"]!.AsArray().Select(n => n!.GetValue<string>()).ToList();
        Assert.That(withoutDisabled, Is.EqualTo(["subcore"]));

        var withEnvJson = EvalRunner.BuildT3SettingsJson(
            "with-subcore",
            "/opt/subcore/subcore-mcp",
            new Dictionary<string, string> { ["SUBCORE_ALLOW_OUTSIDE_PROJECTS"] = "1" });
        var withEnvObj = JsonNode.Parse(withEnvJson)!.AsObject();
        var envArr = withEnvObj["mcpServers"]!["subcore"]!["transport"]!["env"]!.AsArray();
        Assert.That(envArr.Count, Is.EqualTo(1));
        var envEntry = envArr[0]!.AsObject();
        Assert.That(envEntry["name"]!.GetValue<string>(), Is.EqualTo("SUBCORE_ALLOW_OUTSIDE_PROJECTS"));
        Assert.That(envEntry["value"]!.GetValue<string>(), Is.EqualTo("1"));
        Assert.That(envEntry["sensitive"]!.GetValue<bool>(), Is.False);
    }

    [Test]
    public void BuildT3ThreadStartCommand_constructs_flags_and_requires_provider_model_pair()
    {
        Assert.That(EvalRunner.NormalizeHostName("t3code"), Is.EqualTo("t3-code"));
        Assert.That(EvalRunner.NormalizeHostName("t3-code"), Is.EqualTo("t3-code"));

        var defaultCmd = EvalRunner.BuildHostCommand("t3code", "with-subcore", "fix bug", "/tmp/t3-base");
        Assert.That(defaultCmd, Is.EqualTo(
        [
            "t3",
            "thread",
            "start",
            "--base-dir",
            "/tmp/t3-base",
            "--wait",
            "--json",
            ".",
            "fix bug",
        ]));

        var fullCmd = EvalRunner.BuildT3ThreadStartCommand(
            "/tmp/workdir",
            "add item",
            "/tmp/t3-base",
            provider: "claudeAgent",
            model: "claude-sonnet-4-6",
            worktree: "main");
        Assert.That(fullCmd, Is.EqualTo(
        [
            "t3",
            "thread",
            "start",
            "--base-dir",
            "/tmp/t3-base",
            "--provider",
            "claudeAgent",
            "--model",
            "claude-sonnet-4-6",
            "--worktree",
            "main",
            "--wait",
            "--json",
            "/tmp/workdir",
            "add item",
        ]));

        Assert.Throws<ArgumentException>(() =>
            EvalRunner.BuildT3ThreadStartCommand("/tmp/workdir", "add item", "/tmp/t3-base", provider: "codex"));
        Assert.Throws<ArgumentException>(() =>
            EvalRunner.BuildT3ThreadStartCommand("/tmp/workdir", "add item", "/tmp/t3-base", model: "gpt-5"));
    }

    [Test]
    public void ParseT3Transcript_and_start_payload_handle_completed_failed_waiting_and_messages()
    {
        var completed = string.Join('\n',
        [
            """{"threadId":"th_100","runId":"run_1","status":"completed","reply":"Implemented.","error":null}""",
            """{"thread":{"id":"th_100"},"messages":[{"role":"user","runId":"run_1","text":"hi"},{"role":"assistant","runId":"run_1","text":"Implemented.","tool_calls":[{"name":"Skill","input":{"skill":"rimworld-mod"}},{"name":"delegate_task","input":{"TypeName":"research"}}]}],"usage":{"input_tokens":300,"output_tokens":120,"cache_read_input_tokens":80},"duration_ms":2500}""",
        ]);

        var startCompleted = EvalRunner.ParseT3StartPayload(completed);
        Assert.That(startCompleted.ThreadId, Is.EqualTo("th_100"));
        Assert.That(startCompleted.Status, Is.EqualTo("completed"));
        Assert.That(startCompleted.Reply, Is.EqualTo("Implemented."));
        Assert.That(startCompleted.Error, Is.Null);

        var parsed = EvalRunner.ParseT3Transcript(completed);
        Assert.That(parsed.InputTokens, Is.EqualTo(300));
        Assert.That(parsed.OutputTokens, Is.EqualTo(120));
        Assert.That(parsed.CacheReadTokens, Is.EqualTo(80));
        Assert.That(parsed.TotalTokens, Is.EqualTo(500));
        Assert.That(parsed.ToolCalls.Total, Is.EqualTo(2));
        Assert.That(parsed.TriggeredSkills, Is.EqualTo(["rimworld-mod"]));
        Assert.That(parsed.TriggeredSubagents, Is.EqualTo(["research"]));
        Assert.That(parsed.DurationMs, Is.EqualTo(2500));

        var failed = """{"threadId":"th_101","runId":"run_2","status":"failed","reply":null,"error":"Provider crashed"}""";
        var startFailed = EvalRunner.ParseT3StartPayload(failed);
        Assert.That(startFailed.Status, Is.EqualTo("failed"));
        Assert.That(startFailed.Error, Is.EqualTo("Provider crashed"));
        Assert.That(EvalRunner.ParseT3Transcript(failed).TotalTokens, Is.EqualTo(0));

        var waiting = """{"threadId":"th_102","runId":"run_3","status":"waiting_for_input","reply":"Which option?","error":null}""";
        var startWaiting = EvalRunner.ParseT3StartPayload(waiting);
        Assert.That(startWaiting.ThreadId, Is.EqualTo("th_102"));
        Assert.That(startWaiting.Status, Is.EqualTo("waiting_for_input"));
        Assert.That(startWaiting.Reply, Is.EqualTo("Which option?"));
    }

    [Test]
    public void NormalizeName_strips_colon_namespace_and_subcore_hyphen_prefix()
    {
        Assert.That(EvalRunner.NormalizeName("subcore:loop"), Is.EqualTo("loop"));
        Assert.That(EvalRunner.NormalizeName("subcore-loop"), Is.EqualTo("loop"));
        Assert.That(EvalRunner.NormalizeName("subcore-navigator"), Is.EqualTo("navigator"));
        Assert.That(EvalRunner.NormalizeName("SUBCORE-ModDev"), Is.EqualTo("ModDev"));
        Assert.That(EvalRunner.NormalizeName("rimworld-mod"), Is.EqualTo("rimworld-mod"));

        var status = EvalRunner.ComputeSkillMatchStatus(
            ["loop", "navigator"],
            ["subcore-loop", "subcore-navigator"]);
        Assert.That(status, Is.EqualTo("hit"));
    }

    [Test]
    public void TryExtractT3WorktreePath_reads_thread_worktreePath_and_falls_back_to_worktrees_dir()
    {
        var tmpBase = Path.Combine(Path.GetTempPath(), $"subcore_wt_test_{Guid.NewGuid():N}");
        try
        {
            var showWithPath = """{"thread":{"id":"th_1","worktreePath":"/tmp/custom-wt"}}""";
            Assert.That(EvalRunner.TryExtractT3WorktreePath(showWithPath, tmpBase), Is.EqualTo("/tmp/custom-wt"));

            var showWithWinPath = """{"thread":{"id":"th_1","worktreePath":"C:\\Users\\runner\\worktrees\\repo\\feat"}}""";
            Assert.That(
                EvalRunner.TryExtractT3WorktreePath(showWithWinPath, tmpBase),
                Is.EqualTo(@"C:\Users\runner\worktrees\repo\feat"));

            var singleWt = Path.Combine(tmpBase, "worktrees", "wt-1");
            Directory.CreateDirectory(singleWt);
            File.WriteAllText(Path.Combine(singleWt, ".git"), "gitdir: /tmp/repo/.git/worktrees/wt-1\n");
            Assert.That(EvalRunner.TryExtractT3WorktreePath("""{"thread":{"id":"th_1"}}""", tmpBase), Is.EqualTo(singleWt));

            var nestedBase = Path.Combine(tmpBase, "nested");
            var nestedWt = Path.Combine(nestedBase, "worktrees", "repo", "feat-branch");
            Directory.CreateDirectory(nestedWt);
            File.WriteAllText(Path.Combine(nestedWt, ".git"), "gitdir: /tmp/repo/.git/worktrees/feat-branch\n");
            Assert.That(EvalRunner.TryExtractT3WorktreePath(string.Empty, nestedBase), Is.EqualTo(nestedWt));

            var emptyContainerBase = Path.Combine(tmpBase, "empty-container");
            Directory.CreateDirectory(Path.Combine(emptyContainerBase, "worktrees", "repo"));
            Assert.That(EvalRunner.TryExtractT3WorktreePath(string.Empty, emptyContainerBase), Is.Null);

            var multiNestedBase = Path.Combine(tmpBase, "multi-nested");
            var multiNested1 = Path.Combine(multiNestedBase, "worktrees", "repo", "wt-a");
            var multiNested2 = Path.Combine(multiNestedBase, "worktrees", "repo", "wt-b");
            Directory.CreateDirectory(multiNested1);
            Directory.CreateDirectory(multiNested2);
            File.WriteAllText(Path.Combine(multiNested1, ".git"), "gitdir: /tmp/repo/.git/worktrees/wt-a\n");
            File.WriteAllText(Path.Combine(multiNested2, ".git"), "gitdir: /tmp/repo/.git/worktrees/wt-b\n");
            Assert.That(EvalRunner.TryExtractT3WorktreePath(string.Empty, multiNestedBase), Is.Null);

            var noGitNestedBase = Path.Combine(tmpBase, "no-git-nested");
            Directory.CreateDirectory(Path.Combine(noGitNestedBase, "worktrees", "repo", "plain-dir"));
            Assert.That(EvalRunner.TryExtractT3WorktreePath(string.Empty, noGitNestedBase), Is.Null);
        }
        finally
        {
            EvalRunner.DeleteDirectoryForce(tmpBase);
        }
    }

    [Test]
    public void EnsureGitRepoForWorktree_initializes_HEAD_and_branch_refs_cleanly()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"subcore_git_init_test_{Guid.NewGuid():N}");
        try
        {
            var headDir = Path.Combine(tmpRoot, "head-repo");
            Directory.CreateDirectory(headDir);
            Assert.That(EvalRunner.EnsureGitRepoForWorktree(headDir, "HEAD"), Is.Null);
            Assert.That(Directory.Exists(Path.Combine(headDir, ".git")), Is.True);
            Assert.That(GitVerifyHead(headDir), Is.True);

            var mainDir = Path.Combine(tmpRoot, "main-repo");
            Directory.CreateDirectory(mainDir);
            Assert.That(EvalRunner.EnsureGitRepoForWorktree(mainDir, "main"), Is.Null);
            Assert.That(Directory.Exists(Path.Combine(mainDir, ".git")), Is.True);
            Assert.That(GitVerifyHead(mainDir), Is.True);
        }
        finally
        {
            EvalRunner.DeleteDirectoryForce(tmpRoot);
        }
    }

    [Test]
    public void DeleteDirectoryForce_clears_readonly_attributes_and_deletes_tree()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"subcore_force_del_test_{Guid.NewGuid():N}");
        try
        {
            var objectsDir = Path.Combine(tmpRoot, ".git", "objects", "ab");
            Directory.CreateDirectory(objectsDir);
            var objFile = Path.Combine(objectsDir, "cdef1234567890");
            File.WriteAllText(objFile, "blob");
            File.SetAttributes(objFile, FileAttributes.ReadOnly);
            File.SetAttributes(objectsDir, FileAttributes.ReadOnly);

            EvalRunner.DeleteDirectoryForce(tmpRoot);
            Assert.That(Directory.Exists(tmpRoot), Is.False);
        }
        finally
        {
            EvalRunner.DeleteDirectoryForce(tmpRoot);
        }
    }

    [Test]
    public void ResolveCommand_resolves_windows_cmd_shim_via_pathext()
    {
        var tmpBin = Path.Combine(Path.GetTempPath(), $"subcore_resolve_cmd_test_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tmpBin);
            var t3Cmd = Path.Combine(tmpBin, "t3.cmd");
            File.WriteAllText(t3Cmd, "@echo off\r\n");

            var env = new Dictionary<string, string?>
            {
                ["PATH"] = tmpBin,
                ["PATHEXT"] = ".EXE;.CMD;.BAT",
            };
            var winHost = new HostEnvironment(
                @"C:\Users\runner",
                name => env.GetValueOrDefault(name))
            {
                IsWindows = true,
            };

            var resolved = EvalRunner.ResolveCommand("t3", winHost);
            Assert.That(resolved, Is.EqualTo(Path.GetFullPath(t3Cmd)));

            Assert.That(EvalRunner.ResolveCommand(t3Cmd, winHost), Is.EqualTo(t3Cmd));
            Assert.That(EvalRunner.ResolveCommand("git.exe", winHost), Is.EqualTo("git.exe"));
        }
        finally
        {
            EvalRunner.DeleteDirectoryForce(tmpBin);
        }
    }

    [Test]
    public void BuildT3ServeArguments_validates_port_range_and_omits_port_zero()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => EvalRunner.BuildT3ServeArguments("/tmp/t3-base", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => EvalRunner.BuildT3ServeArguments("/tmp/t3-base", -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => EvalRunner.BuildT3ServeArguments("/tmp/t3-base", 65536));

        var minArgs = EvalRunner.BuildT3ServeArguments("/tmp/t3-base", 1);
        Assert.That(minArgs, Is.EqualTo(["serve", "--base-dir", "/tmp/t3-base", "--port", "1", "--no-browser"]));

        var maxArgs = EvalRunner.BuildT3ServeArguments("/tmp/t3-base", 65535);
        Assert.That(maxArgs, Is.EqualTo(["serve", "--base-dir", "/tmp/t3-base", "--port", "65535", "--no-browser"]));
    }

    [Test]
    public void AllocateLoopbackPort_returns_valid_ephemeral_port()
    {
        var port = EvalRunner.AllocateLoopbackPort();
        Assert.That(port, Is.InRange(1, 65535));
    }

    [Test]
    [NonParallelizable]
    public void CreateT3ServeStartInfo_sets_base_dir_cwd_disables_auto_bootstrap_and_clears_t3code_port()
    {
        var originalT3Port = Environment.GetEnvironmentVariable("T3CODE_PORT");
        Environment.SetEnvironmentVariable("T3CODE_PORT", "43210");
        try
        {
            var psiWith = EvalRunner.CreateT3ServeStartInfo("t3", "/tmp/t3-base", 45123, allowOutsideProjects: true);
            Assert.That(psiWith.FileName, Is.EqualTo("t3"));
            Assert.That(psiWith.WorkingDirectory, Is.EqualTo("/tmp/t3-base"));
            Assert.That(psiWith.RedirectStandardOutput, Is.True);
            Assert.That(psiWith.RedirectStandardError, Is.True);
            Assert.That(psiWith.UseShellExecute, Is.False);
            Assert.That(psiWith.Environment["T3CODE_AUTO_BOOTSTRAP_PROJECT_FROM_CWD"], Is.EqualTo("false"));
            Assert.That(psiWith.Environment.ContainsKey("T3CODE_PORT"), Is.False);
            Assert.That(psiWith.Environment["SUBCORE_ALLOW_OUTSIDE_PROJECTS"], Is.EqualTo("1"));
            Assert.That(psiWith.ArgumentList, Is.EqualTo(["serve", "--base-dir", "/tmp/t3-base", "--port", "45123", "--no-browser"]));

            var psiWithout = EvalRunner.CreateT3ServeStartInfo("t3", "/tmp/t3-base", 45124, allowOutsideProjects: false);
            Assert.That(psiWithout.WorkingDirectory, Is.EqualTo("/tmp/t3-base"));
            Assert.That(psiWithout.Environment["T3CODE_AUTO_BOOTSTRAP_PROJECT_FROM_CWD"], Is.EqualTo("false"));
            Assert.That(psiWithout.Environment.ContainsKey("T3CODE_PORT"), Is.False);
            Assert.That(psiWithout.ArgumentList, Is.EqualTo(["serve", "--base-dir", "/tmp/t3-base", "--port", "45124", "--no-browser"]));
        }
        finally
        {
            Environment.SetEnvironmentVariable("T3CODE_PORT", originalT3Port);
        }
    }

    [Test]
    public void IsT3ProjectAddSatisfied_treats_already_exists_as_satisfied_and_fails_real_errors()
    {
        Assert.That(EvalRunner.IsT3ProjectAddSatisfied(0, string.Empty, string.Empty, timedOut: false), Is.True);
        Assert.That(EvalRunner.IsT3ProjectAddSatisfied(1, string.Empty, "ProjectAlreadyExistsError: project ALREADY EXISTS", timedOut: false), Is.True);
        Assert.That(EvalRunner.IsT3ProjectAddSatisfied(1, "Project already exists at /tmp/work", string.Empty, timedOut: false), Is.True);
        Assert.That(EvalRunner.IsT3ProjectAddSatisfied(1, string.Empty, "Permission denied", timedOut: false), Is.False);
        Assert.That(EvalRunner.IsT3ProjectAddSatisfied(0, "already exists", string.Empty, timedOut: true), Is.False);
    }

    [Test]
    public void ComputeTriggerMetrics_returns_null_on_zero_denominator_and_renders_NA_in_json_and_markdown()
    {
        var rows = new[]
        {
            MakeRow("t1", "without-subcore", false, 2.0, 200, ["patches"], [], expectedSubagents: ["reviewer"], triggeredSubagents: []),
        };

        var skillMetrics = EvalRunner.ComputeTriggerMetrics(rows, r => r.ExpectedSkills, r => r.TriggeredSkills);
        Assert.That(skillMetrics.Recall, Is.EqualTo(0.0));
        Assert.That(skillMetrics.Precision, Is.Null);

        var subagentMetrics = EvalRunner.ComputeTriggerMetrics(rows, r => r.ExpectedSubagents, r => r.TriggeredSubagents);
        Assert.That(subagentMetrics.Recall, Is.EqualTo(0.0));
        Assert.That(subagentMetrics.Precision, Is.Null);

        var emptyRows = new[]
        {
            MakeRow("t2", "without-subcore", true, 1.0, 100, [], [], expectedSubagents: [], triggeredSubagents: []),
        };
        var emptyMetrics = EvalRunner.ComputeTriggerMetrics(emptyRows, r => r.ExpectedSkills, r => r.TriggeredSkills);
        Assert.That(emptyMetrics.Recall, Is.Null);
        Assert.That(emptyMetrics.Precision, Is.Null);

        var summary = EvalRunner.SummarizeMode(rows);
        var json = System.Text.Json.JsonSerializer.Serialize(summary, EvalRunner.JsonOptions);
        var parsed = JsonNode.Parse(json)!.AsObject();
        Assert.That(parsed["skill_precision"]!.GetValue<string>(), Is.EqualTo("N/A"));
        Assert.That(parsed["subagent_precision"]!.GetValue<string>(), Is.EqualTo("N/A"));

        var md = EvalRunner.RenderResultsMarkdown(rows, "claude-code", "without-subcore");
        Assert.That(md, Does.Contain("Skill Trigger Recall / Precision:** 0.0% / N/A"));
        Assert.That(md, Does.Contain("Subagent Trigger Recall / Precision:** 0.0% / N/A"));
    }

    [Test]
    public void RenderResultsMarkdown_renders_subagent_metrics_and_broken_out_tokens()
    {
        var rows = new[]
        {
            MakeRow("t1", "with-subcore", true, 1.5, 400, ["harmony"], ["harmony"],
                outputTokens: 120, cacheReadTokens: 800,
                expectedSubagents: ["reviewer"], triggeredSubagents: ["reviewer"]),
            MakeRow("t1", "without-subcore", false, 3.0, 900, ["harmony"], [],
                outputTokens: 250, cacheReadTokens: 50,
                expectedSubagents: ["reviewer"], triggeredSubagents: []),
        };

        var md = EvalRunner.RenderResultsMarkdown(rows, "claude-code", "compare");

        Assert.That(md, Does.Contain("| Input Tokens | 400 | 900 |"));
        Assert.That(md, Does.Contain("| Cache Read Tokens | 800 | 50 |"));
        Assert.That(md, Does.Contain("| Output Tokens | 120 | 250 |"));
        Assert.That(md, Does.Contain("| Subagent Trigger Recall | 100.0% | 0.0% |"));
        Assert.That(md, Does.Contain("| Subagent Trigger Precision | 100.0% | N/A |"));
        Assert.That(md, Does.Contain("400/800/120"));
        Assert.That(md, Does.Contain("900/50/250"));
    }

    [Test]
    public void SummarizeMode_excludes_infra_errors_and_skipped_from_pass_rate_tokens_and_wall_time()
    {
        Assert.That(EvalRunner.IsInfrastructureError("Timed out after 300s"), Is.True);
        Assert.That(EvalRunner.IsInfrastructureError("API error: HTTP 429 Too Many Requests"), Is.True);
        Assert.That(EvalRunner.IsInfrastructureError("rate_limit_error: retry later"), Is.True);
        Assert.That(EvalRunner.IsInfrastructureError(null, """{"type":"result","is_error":true,"result":"429 rate limit exceeded"}"""), Is.True);
        Assert.That(EvalRunner.IsInfrastructureError(null, """{"type":"result","subtype":"success"}"""), Is.False);

        var rows = new[]
        {
            MakeRow("t1", "with-subcore", true, 2.0, 300, ["defs"], ["defs"], outputTokens: 100, cacheReadTokens: 50),
            MakeRow("t2", "with-subcore", false, 4.0, 500, ["patches"], ["patches"], outputTokens: 200, cacheReadTokens: 100),
            MakeRow("t3", "with-subcore", false, 300.0, 99999, ["harmony"], [], outputTokens: 9999, cacheReadTokens: 9999,
                error: "HTTP 429 rate limit", infraError: true),
            MakeRow("t4", "with-subcore", false, 0.0, 0, ["loop"], [], skipped: true, skipReason: "requires_game"),
        };

        var summary = EvalRunner.SummarizeMode(rows);

        Assert.That(summary.TotalTasks, Is.EqualTo(2));
        Assert.That(summary.PassedTasks, Is.EqualTo(1));
        Assert.That(summary.FailedTasks, Is.EqualTo(1));
        Assert.That(summary.InfraErrorTasks, Is.EqualTo(1));
        Assert.That(summary.SkippedTasks, Is.EqualTo(1));
        Assert.That(summary.PassRate, Is.EqualTo(0.5).Within(1e-6));
        Assert.That(summary.InputTokens, Is.EqualTo(800));
        Assert.That(summary.CacheReadTokens, Is.EqualTo(150));
        Assert.That(summary.OutputTokens, Is.EqualTo(300));
        Assert.That(summary.MedianWallSeconds, Is.EqualTo(3.0).Within(1e-6));
        Assert.That(summary.TotalWallSeconds, Is.EqualTo(6.0).Within(1e-6));
        Assert.That(summary.SkillRecall, Is.EqualTo(1.0).Within(1e-6));
    }

    [Test]
    public void RunSuite_serializes_antigravity_compare_modes_and_restores_global_state_even_on_failure()
    {
        var tmpOut = Path.Combine(Path.GetTempPath(), $"subcore_eval_agy_race_{Guid.NewGuid():N}");
        try
        {
            var pluginEnabled = true;
            var events = new List<string>();
            var eventsLock = new Lock();
            var hooks = new GlobalPluginStateHooks(
                IsEnabled: () =>
                {
                    lock (eventsLock)
                        return pluginEnabled;
                },
                SetEnabled: enabled =>
                {
                    lock (eventsLock)
                    {
                        pluginEnabled = enabled;
                        events.Add($"set:{enabled}");
                    }
                });

            var tasks = Enumerable.Range(1, 4)
                .Select(i => new EvalTaskSpec($"t{i}", "test", $"Task {i}", "evals/repos/starter-xml", "prompt", [], [], false, 60, $"t{i}"))
                .ToList();

            var observedStates = new System.Collections.Concurrent.ConcurrentBag<(string Mode, bool Enabled)>();

            EvalRunner.RunSuite(
                tasks,
                host: "antigravity-cli",
                mode: "compare",
                tasksFilePath: Path.Combine(Repo.Root, "evals", "tasks.json"),
                repoRoot: Repo.Root,
                outputDir: tmpOut,
                subcoreBin: null,
                maxParallel: 4,
                pluginStateHooks: hooks,
                taskExecutor: (task, mode, trial) =>
                {
                    Thread.Sleep(15);
                    bool stateNow;
                    lock (eventsLock)
                    {
                        stateNow = pluginEnabled;
                        events.Add($"run:{mode}:{task.Id}:{stateNow}");
                    }

                    observedStates.Add((mode, stateNow));
                    return MakeRow(task.Id, mode, true, 0.1, 100, [], [], trial: trial);
                });

            Assert.That(pluginEnabled, Is.True, "Original plugin state (enabled=true) must be restored.");
            Assert.That(observedStates.Where(x => x.Mode == "with-subcore").All(x => x.Enabled), Is.True,
                "All with-subcore tasks must observe pluginEnabled=true.");
            Assert.That(observedStates.Where(x => x.Mode == "without-subcore").All(x => !x.Enabled), Is.True,
                "All without-subcore tasks must observe pluginEnabled=false.");

            var firstDisableIdx = events.IndexOf("set:False");
            var lastWithRunIdx = events.FindLastIndex(e => e.StartsWith("run:with-subcore:", StringComparison.Ordinal));
            Assert.That(firstDisableIdx, Is.GreaterThan(lastWithRunIdx),
                "All with-subcore tasks must complete before global plugin is disabled.");

            // Verify restoration even when an exception is thrown during without-subcore.
            Assert.Throws<AggregateException>(() =>
            {
                EvalRunner.RunSuite(
                    tasks.Take(2).ToList(),
                    host: "antigravity-cli",
                    mode: "without-subcore",
                    tasksFilePath: Path.Combine(Repo.Root, "evals", "tasks.json"),
                    repoRoot: Repo.Root,
                    outputDir: tmpOut,
                    subcoreBin: null,
                    maxParallel: 2,
                    pluginStateHooks: hooks,
                    taskExecutor: (_, _, _) => throw new InvalidOperationException("simulated crash"));
            });
            Assert.That(pluginEnabled, Is.True, "Original plugin state must be restored even after failure.");

            // Verify originally-disabled state is restored to false after with-subcore.
            pluginEnabled = false;
            EvalRunner.RunSuite(
                tasks.Take(1).ToList(),
                host: "antigravity-cli",
                mode: "with-subcore",
                tasksFilePath: Path.Combine(Repo.Root, "evals", "tasks.json"),
                repoRoot: Repo.Root,
                outputDir: tmpOut,
                subcoreBin: null,
                maxParallel: 1,
                pluginStateHooks: hooks,
                taskExecutor: (task, mode, trial) =>
                {
                    Assert.That(pluginEnabled, Is.True);
                    return MakeRow(task.Id, mode, true, 0.1, 100, [], [], trial: trial);
                });
            Assert.That(pluginEnabled, Is.False, "Originally disabled plugin must be restored to disabled.");
        }
        finally
        {
            EvalRunner.DeleteDirectoryForce(tmpOut);
        }
    }

    [Test]
    public void MultiTrial_pass_at_k_and_n1_compatibility_work_correctly()
    {
        Assert.That(EvalRunner.ComputePassAtK(3, 0, 1), Is.EqualTo(0.0).Within(1e-9));
        Assert.That(EvalRunner.ComputePassAtK(3, 1, 1), Is.EqualTo(1.0 / 3.0).Within(1e-9));
        Assert.That(EvalRunner.ComputePassAtK(3, 1, 3), Is.EqualTo(1.0).Within(1e-9));
        Assert.That(EvalRunner.ComputePassAtK(5, 2, 2), Is.EqualTo(0.7).Within(1e-9));
        Assert.That(EvalRunner.ComputePassAtK(2, 1, 3), Is.Null);

        var tmpOut = Path.Combine(Path.GetTempPath(), $"subcore_eval_trials_{Guid.NewGuid():N}");
        try
        {
            var tasks = new[]
            {
                new EvalTaskSpec("t1", "test", "Task 1", "evals/repos/starter-xml", "prompt", ["defs"], [], false, 60, "t1"),
            };

            // N=3 trials: trial 1 & 3 pass, trial 2 fails -> 2/3 passed, pass@1=66.7%, pass@3=100.0%.
            var out3 = Path.Combine(tmpOut, "n3");
            var (json3Path, md3Path) = EvalRunner.RunSuite(
                tasks,
                host: "claude-code",
                mode: "with-subcore",
                tasksFilePath: Path.Combine(Repo.Root, "evals", "tasks.json"),
                repoRoot: Repo.Root,
                outputDir: out3,
                subcoreBin: null,
                maxParallel: 1,
                trials: 3,
                taskExecutor: (task, mode, trial) =>
                    MakeRow(task.Id, mode, pass: trial != 2, 1.0, 200, task.ExpectedSkills, task.ExpectedSkills, trial: trial));

            var json3 = JsonNode.Parse(File.ReadAllText(json3Path))!.AsObject();
            Assert.That(json3["trials"]!.GetValue<int>(), Is.EqualTo(3));
            var perTask3 = json3["per_task_trials"]!.AsArray();
            Assert.That(perTask3.Count, Is.EqualTo(1));
            Assert.That(perTask3[0]!["passed"]!.GetValue<int>(), Is.EqualTo(2));
            Assert.That(perTask3[0]!["trials_scored"]!.GetValue<int>(), Is.EqualTo(3));
            Assert.That(perTask3[0]!["pass_at_k"]!["pass@1"]!.GetValue<double>(), Is.EqualTo(2.0 / 3.0).Within(1e-6));
            Assert.That(perTask3[0]!["pass_at_k"]!["pass@3"]!.GetValue<double>(), Is.EqualTo(1.0).Within(1e-6));

            var md3 = File.ReadAllText(md3Path);
            Assert.That(md3, Does.Contain("Per-Task Trial Summary"));
            Assert.That(md3, Does.Contain("| t1 | with-subcore | 2/3 | 0 | 0 | 66.7% | 100.0% |"));

            // N=1 compatibility: omits per_task_trials and keeps single-trial table header.
            var out1 = Path.Combine(tmpOut, "n1");
            var (json1Path, md1Path) = EvalRunner.RunSuite(
                tasks,
                host: "claude-code",
                mode: "with-subcore",
                tasksFilePath: Path.Combine(Repo.Root, "evals", "tasks.json"),
                repoRoot: Repo.Root,
                outputDir: out1,
                subcoreBin: null,
                maxParallel: 1,
                trials: 1,
                taskExecutor: (task, mode, trial) =>
                    MakeRow(task.Id, mode, pass: true, 1.0, 200, task.ExpectedSkills, task.ExpectedSkills, trial: trial));

            var json1 = JsonNode.Parse(File.ReadAllText(json1Path))!.AsObject();
            Assert.That(json1["schema_version"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(json1.ContainsKey("per_task_trials"), Is.False);
            Assert.That(json1["results"]!.AsArray().Count, Is.EqualTo(1));
            var md1 = File.ReadAllText(md1Path);
            Assert.That(md1, Does.Contain("| Task | Mode | Pass |"));
            Assert.That(md1, Does.Contain("| t1 | with-subcore | PASS |"));
        }
        finally
        {
            EvalRunner.DeleteDirectoryForce(tmpOut);
        }
    }

    [Test]
    public void RunSuite_skips_requires_game_tasks_when_not_requested_or_game_missing()
    {
        var tmpOut = Path.Combine(Path.GetTempPath(), $"subcore_eval_game_skip_{Guid.NewGuid():N}");
        try
        {
            var tasks = new[]
            {
                new EvalTaskSpec("16-live-deploy-silent-launch", "live_game", "Live", "evals/repos/starter-csharp", "prompt", ["loop"], [], true, 300, "16-live-deploy-silent-launch"),
            };

            var executed = 0;
            var (jsonPathA, mdPathA) = EvalRunner.RunSuite(
                tasks,
                host: "claude-code",
                mode: "with-subcore",
                tasksFilePath: Path.Combine(Repo.Root, "evals", "tasks.json"),
                repoRoot: Repo.Root,
                outputDir: Path.Combine(tmpOut, "no-flag"),
                subcoreBin: null,
                maxParallel: 1,
                includeGame: false,
                isGameInstalled: () => true,
                taskExecutor: (_, _, _) =>
                {
                    executed++;
                    throw new AssertionException("Should not execute requires_game task when includeGame=false.");
                });

            Assert.That(executed, Is.EqualTo(0));
            var jsonA = JsonNode.Parse(File.ReadAllText(jsonPathA))!.AsObject();
            Assert.That(jsonA["results"]![0]!["skipped"]!.GetValue<bool>(), Is.True);
            Assert.That(jsonA["results"]![0]!["skip_reason"]!.GetValue<string>(), Does.Contain("--include-game"));
            Assert.That(jsonA["summary"]!["skipped_tasks"]!.GetValue<int>(), Is.EqualTo(1));
            Assert.That(jsonA["summary"]!["total_tasks"]!.GetValue<int>(), Is.EqualTo(0));
            Assert.That(File.ReadAllText(mdPathA), Does.Contain("SKIPPED"));

            var (jsonPathB, _) = EvalRunner.RunSuite(
                tasks,
                host: "claude-code",
                mode: "with-subcore",
                tasksFilePath: Path.Combine(Repo.Root, "evals", "tasks.json"),
                repoRoot: Repo.Root,
                outputDir: Path.Combine(tmpOut, "no-game"),
                subcoreBin: null,
                maxParallel: 1,
                includeGame: true,
                isGameInstalled: () => false,
                taskExecutor: (_, _, _) =>
                {
                    executed++;
                    throw new AssertionException("Should not execute requires_game task when game is not installed.");
                });

            Assert.That(executed, Is.EqualTo(0));
            var jsonB = JsonNode.Parse(File.ReadAllText(jsonPathB))!.AsObject();
            Assert.That(jsonB["results"]![0]!["skipped"]!.GetValue<bool>(), Is.True);
            Assert.That(jsonB["results"]![0]!["skip_reason"]!.GetValue<string>(), Does.Contain("no valid game install"));
        }
        finally
        {
            EvalRunner.DeleteDirectoryForce(tmpOut);
        }
    }

    [Test]
    public void TaskVerifier_accepts_alternative_valid_solutions_for_patches_and_perf()
    {
        var tmpRoot = Path.Combine(Path.GetTempPath(), $"subcore_eval_alt_solutions_{Guid.NewGuid():N}");
        try
        {
            // Alternative valid solution for task 02: ceiling half (13) inside PatchOperationSequence.
            var dir02 = Path.Combine(tmpRoot, "alt02");
            TaskVerifier.CopyDirectory(Path.Combine(Repo.Root, "evals", "repos", "starter-xml"), dir02);
            Directory.CreateDirectory(Path.Combine(dir02, "Common", "Patches"));
            File.WriteAllText(Path.Combine(dir02, "Common", "Patches", "StoolSeq.xml"), """
                <?xml version="1.0" encoding="utf-8"?>
                <Patch>
                  <Operation Class="PatchOperationSequence">
                    <operations>
                      <li Class="PatchOperationTest">
                        <xpath>Defs/ThingDef[defName="Stool"]/costStuffCount</xpath>
                      </li>
                      <li Class="PatchOperationReplace">
                        <xpath>Defs/ThingDef[defName="Stool"]/costStuffCount</xpath>
                        <value><costStuffCount>13</costStuffCount></value>
                      </li>
                    </operations>
                  </Operation>
                </Patch>
                """);
            var res02 = TaskVerifier.VerifyTask("02-beginner-cheaper-patch", dir02);
            Assert.That(res02.Passed, Is.True, string.Join("; ", res02.Checks.Where(c => !c.Passed).Select(c => c.Detail)));

            // Alternative valid solution for task 03: MayRequire on nested <li> in PatchOperationSequence (under 1.7/ with LoadFolders updated).
            var dir03 = Path.Combine(tmpRoot, "alt03");
            TaskVerifier.CopyDirectory(Path.Combine(Repo.Root, "evals", "repos", "starter-xml"), dir03);
            File.WriteAllText(Path.Combine(dir03, "LoadFolders.xml"), """
                <?xml version="1.0" encoding="utf-8"?>
                <loadFolders>
                  <v1.7>
                    <li>Common</li>
                    <li>1.7</li>
                  </v1.7>
                </loadFolders>
                """);
            Directory.CreateDirectory(Path.Combine(dir03, "1.7", "Patches"));
            File.WriteAllText(Path.Combine(dir03, "1.7", "Patches", "RoyaltySeq.xml"), """
                <?xml version="1.0" encoding="utf-8"?>
                <Patch>
                  <Operation Class="PatchOperationSequence">
                    <operations>
                      <li Class="PatchOperationReplace" MayRequire="Ludeon.RimWorld.Royalty">
                        <xpath>Defs/ThingDef[defName="StarterMod_Widget"]/statBases/MarketValue</xpath>
                        <value><MarketValue>125.0</MarketValue></value>
                      </li>
                    </operations>
                  </Operation>
                </Patch>
                """);
            var res03 = TaskVerifier.VerifyTask("03-defs-conditional-patch", dir03);
            Assert.That(res03.Passed, Is.True, string.Join("; ", res03.Checks.Where(c => !c.Passed).Select(c => c.Detail)));

            // Alternative valid solution for task 15: CompTick gated by IsHashIntervalTick + loop.
            var dir15 = Path.Combine(tmpRoot, "alt15");
            TaskVerifier.CopyDirectory(Path.Combine(Repo.Root, "evals", "repos", "perf-antipattern"), dir15);
            File.WriteAllText(Path.Combine(dir15, "Source", "PerfAntipattern", "Comp_AreaScanner.cs"), """
                using Verse;

                namespace PerfAntipattern;

                public sealed class CompProperties_AreaScanner : CompProperties
                {
                    public float radius = 6f;

                    public CompProperties_AreaScanner()
                    {
                        compClass = typeof(Comp_AreaScanner);
                    }
                }

                public sealed class Comp_AreaScanner : ThingComp
                {
                    private CompProperties_AreaScanner Props => (CompProperties_AreaScanner)props;

                    public int LastNearbyCount { get; private set; }

                    public override void CompTick()
                    {
                        base.CompTick();
                        if (!parent.IsHashIntervalTick(250) || !parent.Spawned || parent.Map == null)
                        {
                            return;
                        }

                        var all = parent.Map.listerThings.AllThings;
                        var count = 0;
                        for (var i = 0; i < all.Count; i++)
                        {
                            if (all[i].Position.InHorDistOf(parent.Position, Props.radius))
                                count++;
                        }

                        LastNearbyCount = count;
                    }
                }
                """);
            var res15 = TaskVerifier.VerifyTask("15-perf-audit", dir15);
            Assert.That(res15.Passed, Is.True, string.Join("; ", res15.Checks.Where(c => !c.Passed).Select(c => c.Detail)));
        }
        finally
        {
            EvalRunner.DeleteDirectoryForce(tmpRoot);
        }
    }

    private static bool GitVerifyHead(string workdir)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = workdir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        psi.ArgumentList.Add("rev-parse");
        psi.ArgumentList.Add("--verify");
        psi.ArgumentList.Add("HEAD");
        using var proc = Process.Start(psi);
        if (proc is null)
            return false;
        proc.WaitForExit(10000);
        return proc.ExitCode == 0;
    }

    private static TaskRunResult MakeRow(
        string id,
        string mode,
        bool pass,
        double wall,
        int inputTokens,
        IReadOnlyList<string> expectedSkills,
        IReadOnlyList<string> triggeredSkills,
        int outputTokens = 0,
        int cacheReadTokens = 0,
        IReadOnlyList<string>? expectedSubagents = null,
        IReadOnlyList<string>? triggeredSubagents = null,
        string? error = null,
        bool infraError = false,
        bool skipped = false,
        string? skipReason = null,
        int trial = 1) =>
        new(
            id,
            "test",
            id,
            "claude-code",
            mode,
            pass,
            wall,
            inputTokens,
            outputTokens,
            cacheReadTokens,
            inputTokens + outputTokens + cacheReadTokens,
            new ToolCallSummary(4, new Dictionary<string, int> { ["Read"] = 4 }),
            triggeredSkills,
            expectedSkills,
            triggeredSubagents ?? [],
            expectedSubagents ?? [],
            skipped ? "skipped" : EvalRunner.ComputeSkillMatchStatus(expectedSkills, triggeredSkills),
            [],
            error,
            infraError,
            skipped,
            skipReason,
            trial);
}
