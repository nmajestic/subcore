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

            // Already-rooted or extension-qualified commands are returned unchanged.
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
