using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Index;
using Subcore.Core.Launch;
using Subcore.Core.Lint;
using Subcore.Core.Logs;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
public class PreflightAndCursorsTests
{
    private const string HarmonyStubsSource = """
        using System;

        namespace HarmonyLib
        {
            public enum MethodType
            {
                Normal = 0,
                Getter = 1,
                Setter = 2,
                Constructor = 3,
                StaticConstructor = 4,
                Enumerator = 5,
                Async = 6
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Delegate, AllowMultiple = true)]
            public class HarmonyPatch : Attribute
            {
                public Type? declaringType { get; set; }
                public string? methodName { get; set; }
                public MethodType? methodType { get; set; }
                public Type[]? argumentTypes { get; set; }

                public HarmonyPatch(Type declaringType, string methodName)
                {
                    this.declaringType = declaringType;
                    this.methodName = methodName;
                }
            }

            [AttributeUsage(AttributeTargets.Method)]
            public class HarmonyPostfix : Attribute { }
        }
        """;

    private string _rootTempDir = null!;
    private string _syntheticGameDll = null!;
    private string _cleanHarmonyModDll = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _rootTempDir = Directory.CreateTempSubdirectory("subcore-preflight-cursors-").FullName;

        _syntheticGameDll = CompileAssembly(
            "Assembly-CSharp",
            "1.7.9901.1",
            """
            namespace Verse
            {
                public class Def
                {
                    public string defName = "Unnamed";
                    public string label = string.Empty;
                }

                public class ThingDef : Def
                {
                    public float baseMass = 1f;
                }

                public class ThingComp
                {
                    public virtual void CompTick() { }
                    public virtual void CompTickRare() { }
                }

                public class CompCustom : ThingComp
                {
                    public int counter;

                    public override void CompTick()
                    {
                        counter++;
                    }
                }

                public class JobDriver
                {
                    public virtual bool TryMakePreToilReservations(bool errorOnFailed) => true;
                    public void Cleanup() { }
                }

                public class MathUtil
                {
                    public static int Add(int a, int b) => a + b;
                }

                public class Pawn
                {
                    public ThingDef? def;
                    private readonly CompCustom _comp = new();

                    public void Tick()
                    {
                        _comp.CompTick();
                        var sum = MathUtil.Add(1, 2);
                        if (sum > 0 && def is not null)
                            _comp.counter += sum;
                    }

                    public void Destroy() { }
                    public void Kill() { }
                }
            }
            """);

        _cleanHarmonyModDll = CompileAssembly(
            "CleanMod",
            "1.0.0.0",
            HarmonyStubsSource + """

            namespace CleanMod
            {
                [HarmonyLib.HarmonyPatch(typeof(Verse.Pawn), nameof(Verse.Pawn.Tick))]
                public static class PawnTickPatch
                {
                    [HarmonyLib.HarmonyPostfix]
                    public static void Postfix() { }
                }
            }
            """,
            referenceDlls: [_syntheticGameDll]);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (Directory.Exists(_rootTempDir))
            Directory.Delete(_rootTempDir, recursive: true);
    }

    [Test]
    public void PreflightService_clean_xml_csharp_and_harmony_collapses_passing_sections()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp);
            var modDir = CreateCleanMod(temp, includeHarmonyDll: true);
            var (defHandle, sourceHandle) = PrepareHandles(temp, gameDir, modDir);

            var report = PreflightService.Run(modDir, new PreflightOptions(
                GameDir: gameDir,
                SourceIndex: sourceHandle,
                DefDatabase: defHandle,
                IncludeMods: true,
                IncludeConflicts: true));

            var text = PreflightService.FormatReport(report);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(report.Ok, Is.True, text);
                Assert.That(report.ErrorCount, Is.EqualTo(0), text);
                Assert.That(report.WarningCount, Is.EqualTo(0), text);
                Assert.That(report.Issues, Is.Empty, text);
                Assert.That(report.LeftOut, Is.EqualTo(0));
                Assert.That(report.StatusLine, Does.Contain("defs: ok"));
                Assert.That(report.StatusLine, Does.Contain("patches: ok (1 ops)"));
                Assert.That(report.StatusLine, Does.Contain("harmony: ok (1 patch)"));
                Assert.That(report.StatusLine, Does.Contain("conflicts: ok"));
                Assert.That(report.StatusLine, Does.Contain("lint: ok"));
                Assert.That(text, Is.EqualTo(report.StatusLine), "Passing preflight must collapse into a single status line.");
                Assert.That(text, Does.Not.Contain("\n"));
            }
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    [Test]
    public void PreflightService_reports_broken_defs_and_patches_with_file_line_and_bounds_output()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp);
            var modDir = CreateBrokenMod(temp);
            var (defHandle, sourceHandle) = PrepareHandles(temp, gameDir, modDir);

            var report = PreflightService.Run(modDir, new PreflightOptions(
                GameDir: gameDir,
                SourceIndex: sourceHandle,
                DefDatabase: defHandle,
                IncludeMods: true));

            var text = PreflightService.FormatReport(report);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(report.Ok, Is.False, text);
                Assert.That(report.ErrorCount, Is.GreaterThanOrEqualTo(2), text);
                Assert.That(report.WarningCount, Is.GreaterThanOrEqualTo(1), text);
                Assert.That(report.Sections.Single(s => s.Name == "defs").Status, Is.EqualTo("fail"));
                Assert.That(report.Sections.Single(s => s.Name == "patches").Status, Is.EqualTo("fail"));
                Assert.That(report.Sections.Single(s => s.Name == "harmony").Status, Is.EqualTo("ok"));
                Assert.That(report.StatusLine, Does.Contain("harmony: ok (1 patch)"));
                Assert.That(report.Issues.Any(i => i.Section == "harmony"), Is.False, "Passing harmony section should not emit detail lines.");
                Assert.That(report.Issues.Any(i => i.Section == "defs" && i.File == "1.7/Defs/Broken.xml" && i.Line > 0), Is.True, text);
                Assert.That(report.Issues.Any(i => i.Section == "patches" && i.File == "1.7/Patches/BrokenPatch.xml"), Is.True, text);
                Assert.That(text, Does.Contain("1.7/Defs/Broken.xml:"));
                Assert.That(text, Does.Contain("1.7/Patches/BrokenPatch.xml"));
            }

            var capped = PreflightService.Run(modDir, new PreflightOptions(
                GameDir: gameDir,
                SourceIndex: sourceHandle,
                DefDatabase: defHandle,
                IncludeMods: true,
                MaxIssues: 2));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(capped.Issues, Has.Count.EqualTo(2));
                Assert.That(capped.LeftOut, Is.EqualTo(capped.TotalIssues - 2));
                Assert.That(capped.LeftOut, Is.GreaterThan(0));
                Assert.That(PreflightService.FormatReport(capped), Does.Contain("more issue(s) omitted"));
            }
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    [Test]
    public async Task Preflight_cli_and_mcp_verify_work_end_to_end()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp);
            var cleanMod = CreateCleanMod(temp, includeHarmonyDll: true);
            var brokenMod = CreateBrokenMod(temp);
            var home = Path.Combine(temp, "home");
            Directory.CreateDirectory(home);

            var cleanCli = Cli.Run(home, "check", cleanMod, "--preflight", "--game-dir", gameDir, "--json");
            Assert.That(cleanCli.ExitCode, Is.EqualTo(0), cleanCli.Output);
            using (var doc = JsonDocument.Parse(cleanCli.Output))
            {
                var root = doc.RootElement;
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(root.GetProperty("ok").GetBoolean(), Is.True, cleanCli.Output);
                    Assert.That(root.GetProperty("status_line").GetString(), Does.Contain("defs: ok").And.Contain("patches: ok (1 ops)").And.Contain("harmony: ok (1 patch)"));
                    Assert.That(root.GetProperty("error_count").GetInt32(), Is.EqualTo(0));
                }
            }

            var brokenCli = Cli.Run(home, "check", brokenMod, "--preflight", "--game-dir", gameDir, "--json");
            Assert.That(brokenCli.ExitCode, Is.Not.EqualTo(0), brokenCli.Output);
            using (var doc = JsonDocument.Parse(brokenCli.Output))
            {
                var root = doc.RootElement;
                using (Assert.EnterMultipleScope())
                {
                    Assert.That(root.GetProperty("ok").GetBoolean(), Is.False, brokenCli.Output);
                    Assert.That(root.GetProperty("error_count").GetInt32(), Is.GreaterThanOrEqualTo(2));
                    Assert.That(root.GetProperty("issues").GetArrayLength(), Is.GreaterThanOrEqualTo(2));
                }
            }

            await using var client = await ConnectMcpAsync(temp, gameDir);

            var cleanMcp = await CallJsonAsync(client, "subcore_verify", new Dictionary<string, object?>
            {
                ["action"] = "preflight",
                ["mod"] = cleanMod,
                ["include_conflicts"] = true,
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(cleanMcp.GetProperty("ok").GetBoolean(), Is.True, cleanMcp.ToString());
                Assert.That(cleanMcp.GetProperty("action").GetString(), Is.EqualTo("preflight"));
                Assert.That(cleanMcp.GetProperty("status_line").GetString(), Does.Contain("defs: ok").And.Contain("conflicts: ok"));
                Assert.That(cleanMcp.TryGetProperty("issues", out _), Is.False, "Clean preflight should omit issues array.");
            }

            var brokenMcp = await CallJsonAsync(client, "subcore_verify", new Dictionary<string, object?>
            {
                ["action"] = "preflight",
                ["mod"] = brokenMod,
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(brokenMcp.GetProperty("ok").GetBoolean(), Is.False, brokenMcp.ToString());
                Assert.That(brokenMcp.GetProperty("action").GetString(), Is.EqualTo("preflight"));
                Assert.That(brokenMcp.GetProperty("error_count").GetInt32(), Is.GreaterThanOrEqualTo(2));
                Assert.That(brokenMcp.GetProperty("issues").GetArrayLength(), Is.GreaterThanOrEqualTo(2));
            }
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    [Test]
    public void RunLog_cursors_emit_deltas_and_reset_on_new_run_or_truncation()
    {
        var temp = CreateTempDir();
        try
        {
            var host = new HostEnvironment(temp, _ => null);
            var profile = TestProfile.Open(host);
            Directory.CreateDirectory(Path.GetDirectoryName(profile.PlayerLog)!);
            SaveLogRun(profile);

            var initialLog = """
                === Waylith log ===
                Started:   2030-01-02 10:00:00.000 +00:00
                Version:   1.7.0.0
                Process:   pid 4242

                2030-01-02 10:00:01.000  INFO [Verse] Boot complete
                2030-01-02 10:00:02.000 ERROR [Verse] [test.mod] First error
                2030-01-02 10:00:03.000  WARN [Verse] [test.mod] First warning
                """;
            File.WriteAllText(profile.PlayerLog, initialLog + "\n");

            var first = RunLog.Open(profile).Read();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(first.Cursor, Is.Not.Null.And.StartsWith("v1:"));
                Assert.That(first.NewEntriesOnly, Is.False);
                Assert.That(first.CursorReset, Is.False);
                Assert.That(first.Items.Where(i => i.IsProblem).Count(), Is.EqualTo(2));
            }

            // Reading again with the same cursor and no new lines yields an empty delta.
            var unchanged = RunLog.Open(profile).Read(first.Cursor);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(unchanged.NewEntriesOnly, Is.True);
                Assert.That(unchanged.CursorReset, Is.False);
                Assert.That(unchanged.Items, Is.Empty);
                Assert.That(unchanged.Cursor, Is.EqualTo(first.Cursor));
            }

            // Append a new error and verify only the newly added entry is returned, with canonical item numbering.
            File.AppendAllText(profile.PlayerLog, "2030-01-02 10:00:05.000 ERROR [Verse] [test.mod] Second error after action\n");
            var delta = RunLog.Open(profile).Read(first.Cursor);
            var fullAfterAppend = RunLog.Open(profile).Read();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(delta.NewEntriesOnly, Is.True);
                Assert.That(delta.CursorReset, Is.False);
                Assert.That(delta.Cursor, Is.Not.EqualTo(first.Cursor));
                Assert.That(delta.Items, Has.Count.EqualTo(1));
                Assert.That(delta.Items[0].Message, Does.Contain("Second error after action"));
                Assert.That(delta.Items[0].Number, Is.EqualTo(3));
                Assert.That(fullAfterAppend.Find(delta.Items[0].Number).Message, Does.Contain("Second error after action"));
            }

            // Simulate a game restart (new Started timestamp & pid) -> transparent fallback with cursor_reset=true.
            var restartedLog = """
                === Waylith log ===
                Started:   2030-01-03 11:00:00.000 +00:00
                Version:   1.7.0.0
                Process:   pid 9999

                2030-01-03 11:00:01.000 ERROR [Verse] [test.mod] Fresh run error
                2030-01-03 11:00:02.000  INFO Log closed.
                """;
            File.WriteAllText(profile.PlayerLog, restartedLog + "\n");

            var afterRestart = RunLog.Open(profile).Read(delta.Cursor);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(afterRestart.CursorReset, Is.True);
                Assert.That(afterRestart.NewEntriesOnly, Is.False);
                Assert.That(afterRestart.Cursor, Is.Not.Null.And.Not.EqualTo(delta.Cursor));
                Assert.That(afterRestart.Items.Any(i => i.Message.Contains("Fresh run error")), Is.True);
                Assert.That(afterRestart.Items.Any(i => i.Message.Contains("Second error after action")), Is.False);
            }

            // Simulate a truncated/smaller file with same header -> transparent reset.
            File.WriteAllText(profile.PlayerLog, """
                === Waylith log ===
                Started:   2030-01-03 11:00:00.000 +00:00
                Version:   1.7.0.0
                Process:   pid 9999

                2030-01-03 11:00:01.000  INFO Log closed.
                """);
            var afterTruncate = RunLog.Open(profile).Read(afterRestart.Cursor);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(afterTruncate.CursorReset, Is.True);
                Assert.That(afterTruncate.NewEntriesOnly, Is.False);
            }
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    [Test]
    public void Preflight_surfaces_skip_reason_warnings_when_index_or_def_init_fails()
    {
        var temp = CreateTempDir();
        try
        {
            var modDir = CreateCleanMod(temp, includeHarmonyDll: false);
            var report = PreflightService.Run(modDir, new PreflightOptions(
                DefSkipReason: "Def cache locked",
                IndexSkipReason: "Decompiler failed"));

            using (Assert.EnterMultipleScope())
            {
                Assert.That(report.WarningCount, Is.GreaterThanOrEqualTo(3));
                Assert.That(report.Issues.Any(i => i.Code == "preflight_defs_skipped" && i.Message.Contains("Def cache locked")), Is.True);
                Assert.That(report.Issues.Any(i => i.Code == "preflight_patches_skipped" && i.Message.Contains("Def cache locked")), Is.True);
                Assert.That(report.Issues.Any(i => i.Code == "preflight_harmony_skipped" && i.Message.Contains("Decompiler failed")), Is.True);
            }
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    [Test]
    public async Task Log_cli_and_mcp_include_cursor_and_handle_since_delta_and_reset()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp);
            var home = Path.Combine(temp, "home");
            Directory.CreateDirectory(home);

            var host = new HostEnvironment(home, name => name is "XDG_CONFIG_HOME" or "XDG_CACHE_HOME" or "XDG_RUNTIME_DIR" ? Path.Combine(home, ".state") : null);
            var profile = TestProfile.Open(host);
            Directory.CreateDirectory(Path.GetDirectoryName(profile.PlayerLog)!);
            SaveLogRun(profile);

            var header = """
                Started:   2030-01-02 10:00:00.000 +00:00
                Process:   pid 5150

                """;
            File.WriteAllText(profile.PlayerLog, header + "2030-01-02 10:00:01.000 ERROR [Verse] [test.mod] Initial failure\n");

            // CLI: initial read always emits cursor.
            var cliInitial = RunCliWithEnv(home, Path.Combine(home, ".state"), "log", "--json");
            using var cliInitialDoc = JsonDocument.Parse(cliInitial.Output);
            var cliCursor1 = cliInitialDoc.RootElement.GetProperty("cursor").GetString();
            Assert.That(cliCursor1, Is.Not.Null.And.StartsWith("v1:"));

            File.AppendAllText(profile.PlayerLog, "2030-01-02 10:00:02.000 ERROR [Verse] [test.mod] Follow-up failure\n");

            var cliDelta = RunCliWithEnv(home, Path.Combine(home, ".state"), "log", "--since", cliCursor1!, "--json");
            using var cliDeltaDoc = JsonDocument.Parse(cliDelta.Output);
            using (Assert.EnterMultipleScope())
            {
                Assert.That(cliDeltaDoc.RootElement.GetProperty("new_entries_only").GetBoolean(), Is.True, cliDelta.Output);
                Assert.That(cliDeltaDoc.RootElement.TryGetProperty("cursor_reset", out _), Is.False, cliDelta.Output);
                var items = cliDeltaDoc.RootElement.GetProperty("items");
                Assert.That(items.GetArrayLength(), Is.EqualTo(1), cliDelta.Output);
                Assert.That(items[0].GetProperty("message").GetString(), Does.Contain("Follow-up failure"));
            }

            // MCP: verify subcore_log emits cursor, returns delta with since, and resets on new run.
            var mcpProfile = TestProfile.Open(new HostEnvironment(
                temp,
                name => name switch
                {
                    "XDG_CONFIG_HOME" => Path.Combine(temp, "config"),
                    "XDG_CACHE_HOME" => Path.Combine(temp, "cache"),
                    "XDG_RUNTIME_DIR" => Path.Combine(temp, "runtime"),
                    _ => null,
                }));
            Directory.CreateDirectory(Path.GetDirectoryName(mcpProfile.PlayerLog)!);
            SaveLogRun(mcpProfile);
            File.WriteAllText(mcpProfile.PlayerLog, header + "2030-01-02 10:00:01.000 ERROR [Verse] [test.mod] First MCP error\n");

            await using var client = await ConnectMcpAsync(temp, gameDir);

            var mcpInitial = await CallJsonAsync(client, "subcore_log");
            var mcpCursor1 = mcpInitial.GetProperty("cursor").GetString();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(mcpCursor1, Is.Not.Null.And.StartsWith("v1:"), mcpInitial.ToString());
                Assert.That(mcpInitial.GetProperty("items").GetArrayLength(), Is.EqualTo(1));
            }

            File.AppendAllText(mcpProfile.PlayerLog, "2030-01-02 10:00:03.000  WARN [Verse] [test.mod] Delta warning\n");

            var mcpDelta = await CallJsonAsync(client, "subcore_log", new Dictionary<string, object?>
            {
                ["since"] = mcpCursor1,
            });
            var mcpCursor2 = mcpDelta.GetProperty("cursor").GetString();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(mcpDelta.GetProperty("ok").GetBoolean(), Is.True, mcpDelta.ToString());
                Assert.That(mcpDelta.GetProperty("new_entries_only").GetBoolean(), Is.True, mcpDelta.ToString());
                Assert.That(mcpCursor2, Is.Not.EqualTo(mcpCursor1));
                Assert.That(mcpDelta.GetProperty("items").GetArrayLength(), Is.EqualTo(1));
                Assert.That(mcpDelta.GetProperty("items")[0].GetProperty("message").GetString(), Does.Contain("Delta warning"));
            }

            // Restart game log -> cursor_reset: true.
            File.WriteAllText(mcpProfile.PlayerLog, """
                Started:   2030-01-04 08:00:00.000 +00:00
                Process:   pid 6262

                2030-01-04 08:00:01.000 ERROR [Verse] [test.mod] Rebooted run error
                """);

            var mcpReset = await CallJsonAsync(client, "subcore_log", new Dictionary<string, object?>
            {
                ["since"] = mcpCursor2,
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(mcpReset.GetProperty("cursor_reset").GetBoolean(), Is.True, mcpReset.ToString());
                Assert.That(mcpReset.TryGetProperty("new_entries_only", out _), Is.False, mcpReset.ToString());
                Assert.That(mcpReset.GetProperty("items").GetArrayLength(), Is.EqualTo(1));
                Assert.That(mcpReset.GetProperty("items")[0].GetProperty("message").GetString(), Does.Contain("Rebooted run error"));
            }
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    [Test]
    public async Task Batched_src_queries_handle_csv_targets_shared_limit_and_preserve_signature_commas()
    {
        // Unit-test top-level comma splitting directly first.
        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                SymbolQueryService.SplitBatchTargets("Pawn,ThingComp,JobDriver"),
                Is.EqualTo(new[] { "Pawn", "ThingComp", "JobDriver" }));
            Assert.That(
                SymbolQueryService.SplitBatchTargets("Verse.MathUtil.Add(int,int)"),
                Is.EqualTo(new[] { "Verse.MathUtil.Add(int,int)" }));
            Assert.That(
                SymbolQueryService.SplitBatchTargets("M:Verse.MathUtil.Add(System.Int32,System.Int32)"),
                Is.EqualTo(new[] { "M:Verse.MathUtil.Add(System.Int32,System.Int32)" }));
            Assert.That(
                SymbolQueryService.SplitBatchTargets("Dictionary<string,int>,List<string>"),
                Is.EqualTo(new[] { "Dictionary<string,int>", "List<string>" }));
            Assert.That(
                SymbolQueryService.SplitBatchTargets("Verse.MathUtil.Add(int, int), Verse.Pawn.Tick()"),
                Is.EqualTo(new[] { "Verse.MathUtil.Add(int, int)", "Verse.Pawn.Tick()" }));
        }

        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp);
            var home = Path.Combine(temp, "home");
            Directory.CreateDirectory(home);

            await using var client = await ConnectMcpAsync(temp, gameDir);

            // Batched type query with shared cap.
            var batchType = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "type",
                ["target"] = "Verse.Pawn,Verse.ThingComp,Verse.JobDriver",
                ["limit"] = 4,
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(batchType.GetProperty("ok").GetBoolean(), Is.True, batchType.ToString());
                var batches = batchType.GetProperty("batches");
                Assert.That(batches.GetArrayLength(), Is.EqualTo(3), batchType.ToString());
                Assert.That(batches[0].GetProperty("full_name").GetString(), Is.EqualTo("Verse.Pawn"));
                Assert.That(batches[1].GetProperty("full_name").GetString(), Is.EqualTo("Verse.ThingComp"));
                Assert.That(batches[2].GetProperty("full_name").GetString(), Is.EqualTo("Verse.JobDriver"));
                var returnedMembers = batches.EnumerateArray().Sum(b => b.GetProperty("members").GetArrayLength());
                Assert.That(returnedMembers, Is.LessThanOrEqualTo(4), "Shared limit must cap total members across batches.");
            }

            // Batched find query.
            var batchFind = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "find",
                ["target"] = "Pawn,ThingComp,JobDriver",
                ["limit"] = 6,
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(batchFind.GetProperty("ok").GetBoolean(), Is.True, batchFind.ToString());
                var batches = batchFind.GetProperty("batches");
                Assert.That(batches.GetArrayLength(), Is.EqualTo(3), batchFind.ToString());
                var returnedResults = batches.EnumerateArray().Sum(b => b.GetProperty("results").GetArrayLength());
                Assert.That(returnedResults, Is.LessThanOrEqualTo(6));
            }

            // Batched refs query.
            var batchRefs = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "refs",
                ["target"] = "Verse.CompCustom.counter,Verse.ThingDef",
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(batchRefs.GetProperty("ok").GetBoolean(), Is.True, batchRefs.ToString());
                var batches = batchRefs.GetProperty("batches");
                Assert.That(batches.GetArrayLength(), Is.EqualTo(2), batchRefs.ToString());
                Assert.That(batches[0].GetProperty("results").GetArrayLength(), Is.GreaterThanOrEqualTo(1));
                Assert.That(batches[1].GetProperty("results").GetArrayLength(), Is.GreaterThanOrEqualTo(1));
            }

            // Method signature with comma MUST NOT be split into batches!
            var sigFind = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "find",
                ["target"] = "M:Verse.MathUtil.Add(System.Int32,System.Int32)",
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(sigFind.GetProperty("ok").GetBoolean(), Is.True, sigFind.ToString());
                Assert.That(sigFind.TryGetProperty("batches", out _), Is.False, "Method signature commas must not trigger batching.");
                Assert.That(sigFind.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("Add")), Is.True, sigFind.ToString());
            }

            // Single-target query preserves backwards-compatible shape (no batches property).
            var singleType = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "type",
                ["target"] = "Verse.Pawn",
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(singleType.GetProperty("ok").GetBoolean(), Is.True, singleType.ToString());
                Assert.That(singleType.TryGetProperty("batches", out _), Is.False);
                Assert.That(singleType.GetProperty("full_name").GetString(), Is.EqualTo("Verse.Pawn"));
            }

            // CLI batched query (--json and human text).
            var cliBatch = Cli.Run(home, "src", "type", "Verse.Pawn,Verse.ThingComp", "--game-dir", gameDir, "--json");
            Assert.That(cliBatch.ExitCode, Is.EqualTo(0), cliBatch.Output);
            using (var doc = JsonDocument.Parse(cliBatch.Output))
            {
                Assert.That(doc.RootElement.GetProperty("ok").GetBoolean(), Is.True, cliBatch.Output);
                Assert.That(doc.RootElement.GetProperty("batches").GetArrayLength(), Is.EqualTo(2), cliBatch.Output);
            }

            var cliText = Cli.Run(home, "src", "type", "Verse.Pawn,Verse.ThingComp", "--game-dir", gameDir);
            Assert.That(cliText.ExitCode, Is.EqualTo(0), cliText.Output);
            Assert.That(cliText.Output, Does.Contain("=== Verse.Pawn ===").And.Contain("=== Verse.ThingComp ==="));
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    private string CreateFakeGameInstall(string tempRoot)
    {
        var gameDir = Path.Combine(tempRoot, "game");
        Directory.CreateDirectory(Path.Combine(gameDir, "Data", "Core", "About"));
        Directory.CreateDirectory(Path.Combine(gameDir, "Data", "Core", "Defs"));
        Directory.CreateDirectory(Path.Combine(gameDir, "Mods"));

        File.WriteAllText(Path.Combine(gameDir, "Version.txt"), "1.7.9901 rev1");
        File.Copy(_syntheticGameDll, Path.Combine(gameDir, "Assembly-CSharp.dll"), overwrite: true);
        File.WriteAllText(
            Path.Combine(gameDir, "Data", "Core", "About", "About.xml"),
            "<ModMetaData><packageId>Ludeon.RimWorld</packageId><name>Core</name></ModMetaData>");
        File.WriteAllText(
            Path.Combine(gameDir, "Data", "Core", "Defs", "Things.xml"),
            """
            <?xml version="1.0" encoding="utf-8" ?>
            <Defs>
              <ThingDef>
                <defName>CoreSteel</defName>
                <label>steel</label>
                <baseMass>0.5</baseMass>
              </ThingDef>
            </Defs>
            """);
        return gameDir;
    }

    private string CreateCleanMod(string tempRoot, bool includeHarmonyDll)
    {
        var modDir = Path.Combine(tempRoot, "clean-mod");
        Directory.CreateDirectory(Path.Combine(modDir, "About"));
        Directory.CreateDirectory(Path.Combine(modDir, "1.7", "Defs"));
        Directory.CreateDirectory(Path.Combine(modDir, "1.7", "Patches"));

        File.WriteAllText(Path.Combine(modDir, "About", "About.xml"), """
            <?xml version="1.0" encoding="utf-8" ?>
            <ModMetaData>
              <packageId>tester.cleanmod</packageId>
              <name>Clean Mod</name>
              <author>Tester</author>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
              <description>A clean RimWorld 1.7 test mod.</description>
            </ModMetaData>
            """);

        File.WriteAllText(Path.Combine(modDir, "1.7", "Defs", "Items.xml"), """
            <?xml version="1.0" encoding="utf-8" ?>
            <Defs>
              <ThingDef>
                <defName>CleanMod_Alloy</defName>
                <label>alloy</label>
                <baseMass>1.2</baseMass>
              </ThingDef>
            </Defs>
            """);

        File.WriteAllText(Path.Combine(modDir, "1.7", "Patches", "CorePatch.xml"), """
            <?xml version="1.0" encoding="utf-8" ?>
            <Patch>
              <Operation Class="PatchOperationReplace">
                <xpath>Defs/ThingDef[defName="CoreSteel"]/label</xpath>
                <value>
                  <label>refined steel</label>
                </value>
              </Operation>
            </Patch>
            """);

        if (includeHarmonyDll)
        {
            var asmDir = Path.Combine(modDir, "1.7", "Assemblies");
            Directory.CreateDirectory(asmDir);
            File.Copy(_cleanHarmonyModDll, Path.Combine(asmDir, "CleanMod.dll"), overwrite: true);
        }

        return modDir;
    }

    private string CreateBrokenMod(string tempRoot)
    {
        var modDir = Path.Combine(tempRoot, "broken-mod");
        Directory.CreateDirectory(Path.Combine(modDir, "About"));
        Directory.CreateDirectory(Path.Combine(modDir, "1.7", "Defs"));
        Directory.CreateDirectory(Path.Combine(modDir, "1.7", "Patches"));
        Directory.CreateDirectory(Path.Combine(modDir, "1.7", "Assemblies"));

        File.WriteAllText(Path.Combine(modDir, "About", "About.xml"), """
            <?xml version="1.0" encoding="utf-8" ?>
            <ModMetaData>
              <packageId>tester.brokenmod</packageId>
              <name>Broken Mod</name>
              <author>Tester</author>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
              <description>TODO replace me</description>
            </ModMetaData>
            """);

        File.WriteAllText(Path.Combine(modDir, "1.7", "Defs", "Broken.xml"), """
            <?xml version="1.0" encoding="utf-8" ?>
            <Defs>
              <ThingDef>
                <defName>BrokenMod_Widget</defName>
                <label>broken widget</label>
                <bogusNonexistentField>42</bogusNonexistentField>
              </ThingDef>
            </Defs>
            """);

        File.WriteAllText(Path.Combine(modDir, "1.7", "Patches", "BrokenPatch.xml"), """
            <?xml version="1.0" encoding="utf-8" ?>
            <Patch>
              <Operation Class="PatchOperationReplace">
                <xpath>Defs/ThingDef[defName="DoesNotExistAtAll"]/label</xpath>
                <value>
                  <label>never matches</label>
                </value>
              </Operation>
            </Patch>
            """);

        File.Copy(_cleanHarmonyModDll, Path.Combine(modDir, "1.7", "Assemblies", "CleanMod.dll"), overwrite: true);
        return modDir;
    }

    private static (DefDatabaseHandle Defs, SourceIndexHandle Source) PrepareHandles(
        string tempRoot,
        string gameDir,
        string modDir)
    {
        var host = new HostEnvironment(
            tempRoot,
            name => name is "XDG_CACHE_HOME" or "XDG_CONFIG_HOME" or "XDG_RUNTIME_DIR" ? Path.Combine(tempRoot, "xdg") : null);
        var overrides = new PathOverrides(GameDir: gameDir, ModsDir: Path.Combine(gameDir, "Mods"));
        var config = new SubcoreConfig();

        var sourceHandle = new IndexManager(host, config, overrides).EnsureReady(includeMods: true);
        var defHandle = new DefDatabaseManager(host, config, overrides).EnsureReady(includeMods: true, extraModPaths: [modDir]);
        return (defHandle, sourceHandle);
    }

    private static void SaveLogRun(TestProfile profile, string mod = "test.mod")
    {
        new TestRun(mod, [new LogMod(mod, "Test Mod", profile.Root)]).Save(profile);
        File.SetLastWriteTimeUtc(TestRun.FilePath(profile), new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
    }

    private static (int ExitCode, string Output) RunCliWithEnv(string home, string xdgDir, params string[] args)
    {
        var cliDll = Path.Combine(AppContext.BaseDirectory, "subcore.dll");
        var psi = new ProcessStartInfo("dotnet", [cliDll, .. args])
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.Environment["HOME"] = home;
        psi.Environment["XDG_CONFIG_HOME"] = xdgDir;
        psi.Environment["XDG_CACHE_HOME"] = xdgDir;
        psi.Environment["XDG_RUNTIME_DIR"] = xdgDir;

        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        return (proc.ExitCode, string.IsNullOrEmpty(stderr) ? stdout : $"{stdout}\n{stderr}");
    }

    private static async Task<JsonElement> CallJsonAsync(
        McpClient client,
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null)
    {
        var result = await client.CallToolAsync(toolName, arguments);
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static Task<McpClient> ConnectMcpAsync(string tempRoot, string gameDir)
    {
        var projectsDir = Directory.CreateDirectory(Path.Combine(tempRoot, "projects")).FullName;
        var serverDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "subcore-preflight-test",
            Command = "dotnet",
            Arguments = [serverDll],
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["HOME"] = tempRoot,
                ["XDG_CONFIG_HOME"] = Path.Combine(tempRoot, "config"),
                ["XDG_CACHE_HOME"] = Path.Combine(tempRoot, "cache"),
                ["XDG_RUNTIME_DIR"] = Path.Combine(tempRoot, "runtime"),
                ["SUBCORE_GAME_DIR"] = gameDir,
                ["SUBCORE_MODS_DIR"] = Path.Combine(gameDir, "Mods"),
                ["SUBCORE_PROJECTS_DIR"] = projectsDir,
            },
        });
        return McpClient.CreateAsync(transport);
    }

    private string CompileAssembly(
        string assemblyName,
        string version,
        string sourceCode,
        IReadOnlyList<string>? referenceDlls = null)
    {
        var projDir = Path.Combine(_rootTempDir, $"proj-{assemblyName}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(projDir);
        var referencesXml = referenceDlls is { Count: > 0 }
            ? "<ItemGroup>" + string.Concat(referenceDlls.Select(r => $"<Reference Include=\"{Path.GetFileNameWithoutExtension(r)}\"><HintPath>{r}</HintPath><Private>false</Private></Reference>")) + "</ItemGroup>"
            : string.Empty;

        File.WriteAllText(
            Path.Combine(projDir, $"{assemblyName}.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <AssemblyVersion>{version}</AssemblyVersion>
              </PropertyGroup>
              {referencesXml}
            </Project>
            """);
        File.WriteAllText(Path.Combine(projDir, "Synthetic.cs"), sourceCode);

        var psi = new ProcessStartInfo("dotnet", ["build", "-c", "Release"])
        {
            WorkingDirectory = projDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.That(proc.ExitCode, Is.EqualTo(0), $"Synthetic build failed:\n{stdout}\n{stderr}");

        var dllPath = Path.Combine(projDir, "bin", "Release", "net10.0", $"{assemblyName}.dll");
        Assert.That(File.Exists(dllPath), Is.True);
        return dllPath;
    }

    private static string CreateTempDir() =>
        Directory.CreateTempSubdirectory("subcore-preflight-case-").FullName;

    private static void CleanupDir(string dir)
    {
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
    }
}
