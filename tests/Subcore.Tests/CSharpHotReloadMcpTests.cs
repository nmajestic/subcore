using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.HotReload;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
public class CSharpHotReloadMcpTests
{
    private FakeGame _game = null!;
    private string _modsDir = null!;
    private string _projectsDir = null!;
    private string _socketPath = null!;

    [SetUp]
    public void SetUp()
    {
        _game = new FakeGame();
        _modsDir = Directory.CreateDirectory(Path.Combine(_game.Folder, "Mods")).FullName;
        _projectsDir = Directory.CreateDirectory(Path.Combine(_game.Temp, "projects")).FullName;
        _socketPath = Path.Combine(_game.Temp, "link-hotreload.sock");
    }

    [TearDown]
    public void TearDown() => _game.Dispose();

    [Test]
    public async Task Coordinator_chained_csharp_hot_reload_emits_deltas_and_replays_across_fresh_coordinator()
    {
        const string v1 = """
            namespace HotMod;

            public class Calculator
            {
                public int Compute(int x) => x + 1;
            }
            """;
        const string v2 = """
            namespace HotMod;

            public class Calculator
            {
                public int Compute(int x) => x + 10;
            }
            """;
        const string v3 = """
            namespace HotMod;

            public class Calculator
            {
                public int Compute(int x) => (x + 10) * 3;
            }
            """;

        var fixture = CreateSyntheticCSharpMod("hotmod", "test.hotmod", "HotMod", v1);
        var host = CreateTestHost();
        var mod = ModRepo.Open(fixture.ModRoot);

        using var coordinator1 = new CSharpHotReloadCoordinator(_ => fixture.CompilerInputs);
        var baseline = coordinator1.CaptureSessionBaseline(
            host,
            mod,
            "default",
            Environment.ProcessId,
            _socketPath,
            fixture.ProjectPath,
            fixture.DllPath,
            fixture.PdbPath,
            fixture.CompilerInputs);

        // Baseline must live under the profile's cache dir, never inside the mod folder.
        Assert.That(baseline.BaselineDllPath, Does.Not.StartWith(fixture.ModRoot));
        Assert.That(baseline.BaselineDllPath, Does.StartWith(Path.Combine(host.CacheHome, "subcore", "profiles", "default", "hotreload")));

        var capabilitiesCalls = 0;
        var reloadCSharpCalls = new List<(string AssemblyName, string ExpectedMvid, byte[] Md, byte[] Il, byte[] Pdb, int Tokens)>();

        using var transport = CreateMockTransport(_socketPath, (req, _) =>
        {
            if (req.Method == LinkMethods.ReloadCapabilities)
            {
                capabilitiesCalls++;
                return Task.FromResult<object?>(new
                {
                    is_supported = true,
                    capabilities = new[] { "Baseline", "AddMethodToExistingType", "AddDefinitionToExistingType" },
                    harmony_regenerate_available = true,
                    loaded_assemblies = new[]
                    {
                        new { mod_package_id = "test.hotmod", name = "HotMod", mvid = baseline.Mvid.ToString("D") },
                    },
                });
            }

            if (req.Method == LinkMethods.ReloadCSharp)
            {
                var p = req.Params!.Value;
                var asmName = p.GetProperty("assembly_name").GetString()!;
                var mvid = p.GetProperty("expected_mvid").GetString()!;
                var md = Convert.FromBase64String(p.GetProperty("metadata_delta_base64").GetString()!);
                var il = Convert.FromBase64String(p.GetProperty("il_delta_base64").GetString()!);
                var pdb = Convert.FromBase64String(p.GetProperty("pdb_delta_base64").GetString()!);
                var tokens = p.GetProperty("updated_method_tokens").GetArrayLength();
                reloadCSharpCalls.Add((asmName, mvid, md, il, pdb, tokens));

                return Task.FromResult<object?>(new
                {
                    ok = true,
                    applied = true,
                    restart_required = false,
                    regenerated_patches = 1,
                    elapsed_ms = 4.2,
                    summary = $"Applied C# delta to '{asmName}' (1 Harmony patch(es) regenerated) in 4.2 ms.",
                    restart_reason = (string?)null,
                });
            }

            return Task.FromResult<object?>(null);
        });
        transport.Start();

        // Delta 1 via coordinator1.
        File.WriteAllText(fixture.SourcePath, v2, Encoding.UTF8);
        var result1 = await coordinator1.ReloadCSharpAsync(host, mod, "default", _socketPath);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result1.Ok, Is.True, result1.Error);
            Assert.That(result1.Reloaded, Is.True);
            Assert.That(result1.RestartRequired, Is.False);
            Assert.That(result1.UpdatedMethodsCount, Is.GreaterThanOrEqualTo(1));
            Assert.That(result1.RegeneratedPatches, Is.EqualTo(1));
            Assert.That(result1.RudeEdits, Is.Empty);
            Assert.That(capabilitiesCalls, Is.EqualTo(1));
            Assert.That(reloadCSharpCalls, Has.Count.EqualTo(1));
            Assert.That(reloadCSharpCalls[0].ExpectedMvid, Is.EqualTo(baseline.Mvid.ToString("D")));
            Assert.That(reloadCSharpCalls[0].Md, Is.Not.Empty);
            Assert.That(reloadCSharpCalls[0].Il, Is.Not.Empty);
            Assert.That(reloadCSharpCalls[0].Pdb, Is.Not.Empty);
        }

        // Delta 2 via a brand-new coordinator (simulates consecutive CLI process replaying persisted generations).
        File.WriteAllText(fixture.SourcePath, v3, Encoding.UTF8);
        using var coordinator2 = new CSharpHotReloadCoordinator(_ => fixture.CompilerInputs);
        var result2 = await coordinator2.ReloadCSharpAsync(host, mod, "default", _socketPath);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result2.Ok, Is.True, result2.Error);
            Assert.That(result2.Reloaded, Is.True);
            Assert.That(result2.RestartRequired, Is.False);
            Assert.That(result2.UpdatedMethodsCount, Is.GreaterThanOrEqualTo(1));
            Assert.That(reloadCSharpCalls, Has.Count.EqualTo(2));
            Assert.That(reloadCSharpCalls[1].Il, Is.Not.Empty);
        }

        // No-op call when sources are unchanged does not send another reload.csharp RPC.
        var noOp = await coordinator2.ReloadCSharpAsync(host, mod, "default", _socketPath);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(noOp.Ok, Is.True);
            Assert.That(noOp.Reloaded, Is.False);
            Assert.That(noOp.RestartRequired, Is.False);
            Assert.That(reloadCSharpCalls, Has.Count.EqualTo(2));
        }
    }

    [Test]
    public async Task Coordinator_mvid_mismatch_reports_restart_required_without_sending_reload_csharp()
    {
        const string v1 = """
            namespace MvidMod;

            public class Worker
            {
                public int Value() => 1;
            }
            """;
        const string v2 = """
            namespace MvidMod;

            public class Worker
            {
                public int Value() => 2;
            }
            """;

        var fixture = CreateSyntheticCSharpMod("mvidmod", "test.mvidmod", "MvidMod", v1);
        var host = CreateTestHost();
        var mod = ModRepo.Open(fixture.ModRoot);

        using var coordinator = new CSharpHotReloadCoordinator(_ => fixture.CompilerInputs);
        coordinator.CaptureSessionBaseline(
            host,
            mod,
            "default",
            Environment.ProcessId,
            _socketPath,
            fixture.ProjectPath,
            fixture.DllPath,
            fixture.PdbPath,
            fixture.CompilerInputs);

        var differentMvid = Guid.NewGuid();
        var reloadCalled = false;

        using var transport = CreateMockTransport(_socketPath, (req, _) =>
        {
            if (req.Method == LinkMethods.ReloadCapabilities)
            {
                return Task.FromResult<object?>(new
                {
                    is_supported = true,
                    capabilities = new[] { "Baseline" },
                    harmony_regenerate_available = true,
                    loaded_assemblies = new[]
                    {
                        new { mod_package_id = "test.mvidmod", name = "MvidMod", mvid = differentMvid.ToString("D") },
                    },
                });
            }

            if (req.Method == LinkMethods.ReloadCSharp)
                reloadCalled = true;

            return Task.FromResult<object?>(null);
        });
        transport.Start();

        File.WriteAllText(fixture.SourcePath, v2, Encoding.UTF8);
        var result = await coordinator.ReloadCSharpAsync(host, mod, "default", _socketPath);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Reloaded, Is.False);
            Assert.That(result.RestartRequired, Is.True);
            Assert.That(result.Error, Does.Contain("MVID mismatch"));
            Assert.That(reloadCalled, Is.False);
        }
    }

    [Test]
    public async Task Coordinator_rude_edit_and_harmony_signature_change_report_restart_required()
    {
        const string v1 = """
            using System;

            namespace RudeMod;

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
            public sealed class HarmonyPatchAttribute(string target) : Attribute
            {
                public string Target { get; } = target;
            }

            public class BaseA { }
            public class BaseB { }

            [HarmonyPatch("TargetA")]
            public class Patcher : BaseA
            {
                public static bool Prefix(int __result) => __result > 0;
            }
            """;

        const string changedBase = """
            using System;

            namespace RudeMod;

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
            public sealed class HarmonyPatchAttribute(string target) : Attribute
            {
                public string Target { get; } = target;
            }

            public class BaseA { }
            public class BaseB { }

            [HarmonyPatch("TargetA")]
            public class Patcher : BaseB
            {
                public static bool Prefix(int __result) => __result > 0;
            }
            """;

        const string changedHarmonyAttr = """
            using System;

            namespace RudeMod;

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
            public sealed class HarmonyPatchAttribute(string target) : Attribute
            {
                public string Target { get; } = target;
            }

            public class BaseA { }
            public class BaseB { }

            [HarmonyPatch("TargetB")]
            public class Patcher : BaseA
            {
                public static bool Prefix(int __result) => __result > 0;
            }
            """;

        var fixture = CreateSyntheticCSharpMod("rudemod", "test.rudemod", "RudeMod", v1);
        var host = CreateTestHost();
        var mod = ModRepo.Open(fixture.ModRoot);

        using var coordinator = new CSharpHotReloadCoordinator(_ => fixture.CompilerInputs);
        var baseline = coordinator.CaptureSessionBaseline(
            host,
            mod,
            "default",
            Environment.ProcessId,
            _socketPath,
            fixture.ProjectPath,
            fixture.DllPath,
            fixture.PdbPath,
            fixture.CompilerInputs);

        var reloadCalled = false;
        using var transport = CreateMockTransport(_socketPath, (req, _) =>
        {
            if (req.Method == LinkMethods.ReloadCapabilities)
            {
                return Task.FromResult<object?>(new
                {
                    is_supported = true,
                    capabilities = new[] { "Baseline" },
                    harmony_regenerate_available = true,
                    loaded_assemblies = new[]
                    {
                        new { mod_package_id = "test.rudemod", name = "RudeMod", mvid = baseline.Mvid.ToString("D") },
                    },
                });
            }

            if (req.Method == LinkMethods.ReloadCSharp)
                reloadCalled = true;

            return Task.FromResult<object?>(null);
        });
        transport.Start();

        // 1. Base type rude edit.
        File.WriteAllText(fixture.SourcePath, changedBase, Encoding.UTF8);
        var baseResult = await coordinator.ReloadCSharpAsync(host, mod, "default", _socketPath);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(baseResult.Ok, Is.False);
            Assert.That(baseResult.RestartRequired, Is.True);
            Assert.That(baseResult.RudeEdits, Has.Some.Contains("base type"));
            Assert.That(reloadCalled, Is.False);
        }

        // 2. Harmony attribute change.
        File.WriteAllText(fixture.SourcePath, changedHarmonyAttr, Encoding.UTF8);
        var harmonyResult = await coordinator.ReloadCSharpAsync(host, mod, "default", _socketPath);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(harmonyResult.Ok, Is.False);
            Assert.That(harmonyResult.RestartRequired, Is.True);
            Assert.That(harmonyResult.RudeEdits, Has.Some.Contains("Harmony"));
            Assert.That(reloadCalled, Is.False);
        }
    }

    [Test]
    public async Task SmartSync_dispatches_xml_and_textures_then_csharp_then_restart_fallback()
    {
        const string v1 = """
            namespace SyncMod;

            public class BaseA { }
            public class BaseB { }

            public class Logic : BaseA
            {
                public int Score() => 5;
            }
            """;
        const string v2 = """
            namespace SyncMod;

            public class BaseA { }
            public class BaseB { }

            public class Logic : BaseA
            {
                public int Score() => 25;
            }
            """;
        const string rudeV3 = """
            namespace SyncMod;

            public class BaseA { }
            public class BaseB { }

            public class Logic : BaseB
            {
                public int Score() => 25;
            }
            """;

        var fixture = CreateSyntheticCSharpMod("syncmod", "test.syncmod", "SyncMod", v1);
        Directory.CreateDirectory(Path.Combine(fixture.ModRoot, "Defs"));
        Directory.CreateDirectory(Path.Combine(fixture.ModRoot, "Textures", "Things"));
        var xmlPath = Path.Combine(fixture.ModRoot, "Defs", "Items.xml");
        var texPath = Path.Combine(fixture.ModRoot, "Textures", "Things", "Widget.png");
        File.WriteAllText(xmlPath, """
            <Defs>
              <ThingDef>
                <defName>SyncWidget</defName>
                <label>Widget V1</label>
              </ThingDef>
            </Defs>
            """, Encoding.UTF8);
        File.WriteAllBytes(texPath, [137, 80, 78, 71, 1, 2, 3, 4]);

        var host = CreateTestHost();
        var config = new SubcoreConfig();
        var paths = new PathResolver(host, config, new PathOverrides(GameDir: _game.Folder, ModsDir: _modsDir, ProjectsDir: _projectsDir));
        var mod = ModRepo.Open(fixture.ModRoot);
        var deployedDir = Path.Combine(_modsDir, mod.FolderName);
        Directory.CreateDirectory(deployedDir);

        using var coordinator = new CSharpHotReloadCoordinator(_ => fixture.CompilerInputs);
        var baseline = coordinator.CaptureSessionBaseline(
            host,
            mod,
            "default",
            Environment.ProcessId,
            _socketPath,
            fixture.ProjectPath,
            fixture.DllPath,
            fixture.PdbPath,
            fixture.CompilerInputs);
        SmartSyncService.SaveSyncMarker(host, mod, "default", Environment.ProcessId, _socketPath);

        // Verify sync marker is stored outside the mod folder.
        var markerPath = SmartSyncService.GetSyncMarkerPath(host, "default", fixture.ModRoot);
        Assert.That(File.Exists(markerPath), Is.True);
        Assert.That(markerPath, Does.Not.StartWith(fixture.ModRoot));

        var xmlRpcCount = 0;
        var csharpRpcCount = 0;
        var fallbackCalls = 0;
        List<string> lastFallbackReasons = [];

        using var transport = CreateMockTransport(_socketPath, (req, _) =>
        {
            if (req.Method == LinkMethods.ReloadXml)
            {
                xmlRpcCount++;
                return Task.FromResult<object?>(new
                {
                    ok = true,
                    reloaded = true,
                    restart_required = false,
                    elapsed_seconds = 0.04,
                    textures_replaced = 1,
                    new_defs_registered = 0,
                    restart_reasons = Array.Empty<string>(),
                    errors = Array.Empty<string>(),
                    summary = "Reloaded XML and 1 texture.",
                });
            }

            if (req.Method == LinkMethods.ReloadCapabilities)
            {
                return Task.FromResult<object?>(new
                {
                    is_supported = true,
                    capabilities = new[] { "Baseline" },
                    harmony_regenerate_available = true,
                    loaded_assemblies = new[]
                    {
                        new { mod_package_id = "test.syncmod", name = "SyncMod", mvid = baseline.Mvid.ToString("D") },
                    },
                });
            }

            if (req.Method == LinkMethods.ReloadCSharp)
            {
                csharpRpcCount++;
                return Task.FromResult<object?>(new
                {
                    ok = true,
                    applied = true,
                    restart_required = false,
                    regenerated_patches = 0,
                    elapsed_ms = 3.1,
                    summary = "Applied C# delta to 'SyncMod'.",
                    restart_reason = (string?)null,
                });
            }

            return Task.FromResult<object?>(null);
        });
        transport.Start();

        var service = new SmartSyncService(
            host,
            coordinator,
            config,
            paths,
            (_, _, reasons, _) =>
            {
                fallbackCalls++;
                lastFallbackReasons = [.. reasons];
                return Task.FromResult(new SmartSyncFallbackOutcome(Ok: true, Pid: 4242, SocketPath: _socketPath, Error: null));
            });

        // Phase A: XML + texture edit -> XML hot reload only.
        File.WriteAllText(xmlPath, """
            <Defs>
              <ThingDef>
                <defName>SyncWidget</defName>
                <label>Widget V2</label>
              </ThingDef>
            </Defs>
            """, Encoding.UTF8);
        File.WriteAllBytes(texPath, [137, 80, 78, 71, 9, 9, 9, 9]);

        var xmlSync = await service.SmartSyncAsync(mod, new SmartSyncOptions(Profile: "default", SocketPath: _socketPath));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(xmlSync.Ok, Is.True, xmlSync.Summary);
            Assert.That(xmlSync.Mode, Is.EqualTo("hot_reload"));
            Assert.That(xmlSync.HotReloaded, Is.True);
            Assert.That(xmlSync.RestartRequired, Is.False);
            Assert.That(xmlSync.ChangedXmlCount, Is.EqualTo(1));
            Assert.That(xmlSync.ChangedTextureCount, Is.EqualTo(1));
            Assert.That(xmlSync.ChangedCSharpCount, Is.EqualTo(0));
            Assert.That(xmlRpcCount, Is.EqualTo(1));
            Assert.That(csharpRpcCount, Is.EqualTo(0));
            Assert.That(fallbackCalls, Is.EqualTo(0));
            Assert.That(File.ReadAllText(Path.Combine(deployedDir, "Defs", "Items.xml")), Does.Contain("Widget V2"));
            Assert.That(File.Exists(Path.Combine(deployedDir, "Textures", "Things", "Widget.png")), Is.True);
        }

        // Phase B: C# method edit -> C# hot reload only.
        File.WriteAllText(fixture.SourcePath, v2, Encoding.UTF8);
        var csSync = await service.SmartSyncAsync(mod, new SmartSyncOptions(Profile: "default", SocketPath: _socketPath));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(csSync.Ok, Is.True, csSync.Summary);
            Assert.That(csSync.Mode, Is.EqualTo("hot_reload"));
            Assert.That(csSync.HotReloaded, Is.True);
            Assert.That(csSync.ChangedXmlCount, Is.EqualTo(0));
            Assert.That(csSync.ChangedCSharpCount, Is.EqualTo(1));
            Assert.That(csSync.UpdatedMethodsCount, Is.GreaterThanOrEqualTo(1));
            Assert.That(xmlRpcCount, Is.EqualTo(1));
            Assert.That(csharpRpcCount, Is.EqualTo(1));
            Assert.That(fallbackCalls, Is.EqualTo(0));
        }

        // Phase C: Rude edit with NoRestart=true -> reports restart_required without invoking fallback.
        File.WriteAllText(fixture.SourcePath, rudeV3, Encoding.UTF8);
        var noRestartSync = await service.SmartSyncAsync(mod, new SmartSyncOptions(Profile: "default", SocketPath: _socketPath, NoRestart: true));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(noRestartSync.Ok, Is.False);
            Assert.That(noRestartSync.Mode, Is.EqualTo("restart_required"));
            Assert.That(noRestartSync.RestartRequired, Is.True);
            Assert.That(noRestartSync.Restarted, Is.False);
            Assert.That(noRestartSync.RudeEdits, Has.Some.Contains("base type"));
            Assert.That(fallbackCalls, Is.EqualTo(0));
        }

        // Phase D: Rude edit with NoRestart=false -> triggers restart fallback cleanly.
        var fallbackSync = await service.SmartSyncAsync(mod, new SmartSyncOptions(Profile: "default", SocketPath: _socketPath, NoRestart: false));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(fallbackSync.Ok, Is.True, fallbackSync.Summary);
            Assert.That(fallbackSync.Mode, Is.EqualTo("restart_fallback"));
            Assert.That(fallbackSync.RestartRequired, Is.True);
            Assert.That(fallbackSync.Restarted, Is.True);
            Assert.That(fallbackSync.Pid, Is.EqualTo(4242));
            Assert.That(fallbackCalls, Is.EqualTo(1));
            Assert.That(lastFallbackReasons, Has.Some.Contains("base type"));
        }

        // Phase E: Cold game (no running game / no socket) -> falls back cleanly.
        var coldSync = await service.SmartSyncAsync(mod, new SmartSyncOptions(Profile: "default", SocketPath: null, NoRestart: false));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(coldSync.Ok, Is.True, coldSync.Summary);
            Assert.That(coldSync.Mode, Is.EqualTo("restart_fallback"));
            Assert.That(coldSync.Restarted, Is.True);
            Assert.That(fallbackCalls, Is.EqualTo(2));
        }
    }

    [Test]
    public void Cli_link_reload_csharp_and_deploy_hot_work_end_to_end()
    {
        const string v1 = """
            namespace CliHotMod;

            public class Counter
            {
                public int Next(int n) => n + 1;
            }
            """;
        const string v2 = """
            namespace CliHotMod;

            public class Counter
            {
                public int Next(int n) => n + 5;
            }
            """;

        var fixture = CreateSyntheticCSharpMod("clihot", "test.clihot", "CliHotMod", v1);
        Directory.CreateDirectory(Path.Combine(fixture.ModRoot, "Defs"));
        var xmlPath = Path.Combine(fixture.ModRoot, "Defs", "Things.xml");
        File.WriteAllText(xmlPath, """
            <Defs>
              <ThingDef>
                <defName>CliThing</defName>
                <label>V1</label>
              </ThingDef>
            </Defs>
            """, Encoding.UTF8);

        var host = CreateTestHost();
        var mod = ModRepo.Open(fixture.ModRoot);
        var baseline = CSharpHotReloadCoordinator.Shared.CaptureSessionBaseline(
            host,
            mod,
            "default",
            Environment.ProcessId,
            _socketPath,
            fixture.ProjectPath,
            fixture.DllPath,
            fixture.PdbPath,
            fixture.CompilerInputs);
        SmartSyncService.SaveSyncMarker(host, mod, "default", Environment.ProcessId, _socketPath);

        using var transport = CreateMockTransport(_socketPath, (req, _) =>
        {
            if (req.Method == LinkMethods.ReloadCapabilities)
            {
                return Task.FromResult<object?>(new
                {
                    is_supported = true,
                    capabilities = new[] { "Baseline" },
                    harmony_regenerate_available = true,
                    loaded_assemblies = new[]
                    {
                        new { mod_package_id = "test.clihot", name = "CliHotMod", mvid = baseline.Mvid.ToString("D") },
                    },
                });
            }

            if (req.Method == LinkMethods.ReloadCSharp)
            {
                return Task.FromResult<object?>(new
                {
                    ok = true,
                    applied = true,
                    restart_required = false,
                    regenerated_patches = 0,
                    elapsed_ms = 2.0,
                    summary = "Applied C# delta to 'CliHotMod'.",
                    restart_reason = (string?)null,
                });
            }

            if (req.Method == LinkMethods.ReloadXml)
            {
                return Task.FromResult<object?>(new
                {
                    ok = true,
                    reloaded = true,
                    restart_required = false,
                    elapsed_seconds = 0.03,
                    textures_replaced = 0,
                    new_defs_registered = 0,
                    restart_reasons = Array.Empty<string>(),
                    errors = Array.Empty<string>(),
                    summary = "Reloaded 1 XML file.",
                });
            }

            return Task.FromResult<object?>(null);
        });
        transport.Start();

        // 1. CLI: subcore link reload-csharp
        File.WriteAllText(fixture.SourcePath, v2, Encoding.UTF8);
        var (reloadExit, reloadOut) = Cli.Run(
            _game.Temp,
            "link",
            "reload-csharp",
            fixture.ModRoot,
            "--socket",
            _socketPath,
            "--profile",
            "default",
            "--json");

        Assert.That(reloadExit, Is.EqualTo(0), reloadOut);
        using (var doc = JsonDocument.Parse(reloadOut))
        {
            var root = doc.RootElement;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(root.GetProperty("ok").GetBoolean(), Is.True, reloadOut);
                Assert.That(root.GetProperty("reloaded").GetBoolean(), Is.True);
                Assert.That(root.GetProperty("restart_required").GetBoolean(), Is.False);
                Assert.That(root.GetProperty("updated_methods_count").GetInt32(), Is.GreaterThanOrEqualTo(1));
            }
        }

        // 2. CLI: subcore deploy --hot (XML change hot-reloaded)
        File.WriteAllText(xmlPath, """
            <Defs>
              <ThingDef>
                <defName>CliThing</defName>
                <label>V2</label>
              </ThingDef>
            </Defs>
            """, Encoding.UTF8);

        var (hotExit, hotOut) = Cli.Run(
            _game.Temp,
            "deploy",
            fixture.ModRoot,
            "--hot",
            "--socket",
            _socketPath,
            "--profile",
            "default",
            "--mods-dir",
            _modsDir,
            "--json");

        Assert.That(hotExit, Is.EqualTo(0), hotOut);
        using (var doc = JsonDocument.Parse(hotOut))
        {
            var root = doc.RootElement;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(root.GetProperty("ok").GetBoolean(), Is.True, hotOut);
                Assert.That(root.GetProperty("mode").GetString(), Is.EqualTo("hot_reload"));
                Assert.That(root.GetProperty("hot_reloaded").GetBoolean(), Is.True);
                Assert.That(root.GetProperty("changed_xml_count").GetInt32(), Is.EqualTo(1));
            }
        }

        // 3. CLI: subcore deploy --hot --no-restart with no running game reports restart_required.
        var (coldExit, coldOut) = Cli.Run(
            _game.Temp,
            "deploy",
            fixture.ModRoot,
            "--hot",
            "--no-restart",
            "--profile",
            "coldprofile",
            "--mods-dir",
            _modsDir,
            "--json");

        Assert.That(coldExit, Is.EqualTo(1), coldOut);
        using (var doc = JsonDocument.Parse(coldOut))
        {
            var root = doc.RootElement;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(root.GetProperty("ok").GetBoolean(), Is.False, coldOut);
                Assert.That(root.GetProperty("mode").GetString(), Is.EqualTo("restart_required"));
                Assert.That(root.GetProperty("restart_required").GetBoolean(), Is.True);
            }
        }
    }

    [Test]
    public async Task Mcp_link_act_reload_csharp_and_dev_sync_round_trip_via_stdio()
    {
        const string v1 = """
            namespace McpHotMod;

            public class BaseA { }
            public class BaseB { }

            public class Meter : BaseA
            {
                public int Read() => 10;
            }
            """;
        const string v2 = """
            namespace McpHotMod;

            public class BaseA { }
            public class BaseB { }

            public class Meter : BaseA
            {
                public int Read() => 20;
            }
            """;
        const string v3 = """
            namespace McpHotMod;

            public class BaseA { }
            public class BaseB { }

            public class Meter : BaseA
            {
                public int Read() => 30;
            }
            """;
        const string rudeV4 = """
            namespace McpHotMod;

            public class BaseA { }
            public class BaseB { }

            public class Meter : BaseB
            {
                public int Read() => 30;
            }
            """;

        var fixture = CreateSyntheticCSharpMod("mcphot", "test.mcphot", "McpHotMod", v1);
        Directory.CreateDirectory(Path.Combine(fixture.ModRoot, "Defs"));
        var xmlPath = Path.Combine(fixture.ModRoot, "Defs", "Things.xml");
        File.WriteAllText(xmlPath, """
            <Defs>
              <ThingDef>
                <defName>McpThing</defName>
                <label>V1</label>
              </ThingDef>
            </Defs>
            """, Encoding.UTF8);

        var host = CreateTestHost();
        var mod = ModRepo.Open(fixture.ModRoot);
        var baseline = CSharpHotReloadCoordinator.Shared.CaptureSessionBaseline(
            host,
            mod,
            "default",
            Environment.ProcessId,
            _socketPath,
            fixture.ProjectPath,
            fixture.DllPath,
            fixture.PdbPath,
            fixture.CompilerInputs);
        SmartSyncService.SaveSyncMarker(host, mod, "default", Environment.ProcessId, _socketPath);

        using var transport = CreateMockTransport(_socketPath, (req, _) =>
        {
            if (req.Method == LinkMethods.ReloadCapabilities)
            {
                return Task.FromResult<object?>(new
                {
                    is_supported = true,
                    capabilities = new[] { "Baseline" },
                    harmony_regenerate_available = true,
                    loaded_assemblies = new[]
                    {
                        new { mod_package_id = "test.mcphot", name = "McpHotMod", mvid = baseline.Mvid.ToString("D") },
                    },
                });
            }

            if (req.Method == LinkMethods.ReloadCSharp)
            {
                return Task.FromResult<object?>(new
                {
                    ok = true,
                    applied = true,
                    restart_required = false,
                    regenerated_patches = 0,
                    elapsed_ms = 1.9,
                    summary = "Applied C# delta to 'McpHotMod'.",
                    restart_reason = (string?)null,
                });
            }

            if (req.Method == LinkMethods.ReloadXml)
            {
                return Task.FromResult<object?>(new
                {
                    ok = true,
                    reloaded = true,
                    restart_required = false,
                    elapsed_seconds = 0.02,
                    textures_replaced = 0,
                    new_defs_registered = 0,
                    restart_reasons = Array.Empty<string>(),
                    errors = Array.Empty<string>(),
                    summary = "Reloaded 1 XML file.",
                });
            }

            return Task.FromResult<object?>(null);
        });
        transport.Start();

        await using var client = await ConnectMcpAsync();

        // 1. First C# delta via subcore_link_act(action="reload_csharp").
        File.WriteAllText(fixture.SourcePath, v2, Encoding.UTF8);
        var act1 = await CallJsonAsync(client, "subcore_link_act", new Dictionary<string, object?>
        {
            ["action"] = "reload_csharp",
            ["mod"] = fixture.ModRoot,
            ["profile"] = "default",
            ["socket"] = _socketPath,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(act1.GetProperty("ok").GetBoolean(), Is.True, act1.ToString());
            Assert.That(act1.GetProperty("action").GetString(), Is.EqualTo("reload_csharp"));
            Assert.That(act1.GetProperty("reloaded").GetBoolean(), Is.True);
            Assert.That(act1.GetProperty("restart_required").GetBoolean(), Is.False);
            Assert.That(act1.GetProperty("updated_methods_count").GetInt32(), Is.GreaterThanOrEqualTo(1));
        }

        // 2. Chained second C# delta in the same MCP server session.
        File.WriteAllText(fixture.SourcePath, v3, Encoding.UTF8);
        var act2 = await CallJsonAsync(client, "subcore_link_act", new Dictionary<string, object?>
        {
            ["action"] = "reload_csharp",
            ["mod"] = fixture.ModRoot,
            ["profile"] = "default",
            ["socket"] = _socketPath,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(act2.GetProperty("ok").GetBoolean(), Is.True, act2.ToString());
            Assert.That(act2.GetProperty("reloaded").GetBoolean(), Is.True);
            Assert.That(act2.GetProperty("updated_methods_count").GetInt32(), Is.GreaterThanOrEqualTo(1));
        }

        // 3. XML edit via subcore_dev(action="sync").
        File.WriteAllText(xmlPath, """
            <Defs>
              <ThingDef>
                <defName>McpThing</defName>
                <label>V2</label>
              </ThingDef>
            </Defs>
            """, Encoding.UTF8);
        var syncXml = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "sync",
            ["mod"] = fixture.ModRoot,
            ["profile"] = "default",
            ["socket"] = _socketPath,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncXml.GetProperty("ok").GetBoolean(), Is.True, syncXml.ToString());
            Assert.That(syncXml.GetProperty("action").GetString(), Is.EqualTo("sync"));
            Assert.That(syncXml.GetProperty("mode").GetString(), Is.EqualTo("hot_reload"));
            Assert.That(syncXml.GetProperty("hot_reloaded").GetBoolean(), Is.True);
            Assert.That(syncXml.GetProperty("changed_xml_count").GetInt32(), Is.EqualTo(1));
        }

        // 4. Rude edit via subcore_dev(action="sync", no_restart=true) -> restart_required.
        File.WriteAllText(fixture.SourcePath, rudeV4, Encoding.UTF8);
        var syncRude = await CallJsonAsync(client, "subcore_dev", new Dictionary<string, object?>
        {
            ["action"] = "sync",
            ["mod"] = fixture.ModRoot,
            ["profile"] = "default",
            ["socket"] = _socketPath,
            ["no_restart"] = true,
        });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncRude.GetProperty("ok").GetBoolean(), Is.False, syncRude.ToString());
            Assert.That(syncRude.GetProperty("mode").GetString(), Is.EqualTo("restart_required"));
            Assert.That(syncRude.GetProperty("restart_required").GetBoolean(), Is.True);
            Assert.That(syncRude.GetProperty("rude_edits").GetArrayLength(), Is.GreaterThanOrEqualTo(1));
        }
    }

    [Test]
    public async Task Mcp_link_act_reload_csharp_rejects_mod_outside_projects_root()
    {
        var outsideDir = Path.Combine(_game.Temp, "outside-mod");
        Directory.CreateDirectory(Path.Combine(outsideDir, "About"));
        File.WriteAllText(Path.Combine(outsideDir, "About", "About.xml"), """
            <ModMetaData>
              <name>Outside Mod</name>
              <author>Test</author>
              <packageId>test.outside</packageId>
              <supportedVersions><li>1.7</li></supportedVersions>
            </ModMetaData>
            """, Encoding.UTF8);

        await using var client = await ConnectMcpAsync();
        var result = await CallJsonAsync(client, "subcore_link_act", new Dictionary<string, object?>
        {
            ["action"] = "reload_csharp",
            ["mod"] = outsideDir,
            ["socket"] = _socketPath,
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.GetProperty("ok").GetBoolean(), Is.False, result.ToString());
            Assert.That(result.GetProperty("error").GetString(), Does.Contain("projects").IgnoreCase);
        }
    }

    [Test]
    public void ParseCscCommandLineArgs_handles_quoted_csc_path_and_extracts_all_inputs()
    {
        var projectDir = Path.Combine(_projectsDir, "quoted-csc");
        var diagLine =
            """  "/usr/share/dotnet/sdk/10.0.100/Roslyn/bincore/csc.dll" /noconfig /unsafe+ /langversion:12.0 /define:TRACE;DEBUG /reference:"/opt/game/Assembly-CSharp.dll" /reference:"/opt/game/With Space/UnityEngine.dll" "Source/Mod Main.cs" Source/Other.cs""";

        var inputs = CSharpHotReloadSession.ParseCscCommandLineArgs(diagLine, projectDir);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(inputs.CompilationOptions.AllowUnsafe, Is.True);
            Assert.That(inputs.ParseOptions.PreprocessorSymbolNames, Does.Contain("TRACE"));
            Assert.That(inputs.ParseOptions.PreprocessorSymbolNames, Does.Contain("DEBUG"));
            Assert.That(inputs.ReferencePaths, Has.Count.EqualTo(2));
            Assert.That(inputs.ReferencePaths, Does.Contain(Path.GetFullPath("/opt/game/Assembly-CSharp.dll", projectDir)));
            Assert.That(inputs.ReferencePaths, Does.Contain(Path.GetFullPath("/opt/game/With Space/UnityEngine.dll", projectDir)));
            Assert.That(inputs.SourceFiles, Has.Count.EqualTo(2));
            Assert.That(inputs.SourceFiles, Does.Contain(Path.GetFullPath("Source/Mod Main.cs", projectDir)));
        }
    }

    [Test]
    public async Task ReloadCSharp_returns_structured_error_when_compiler_input_extraction_fails()
    {
        const string v1 = "namespace FailExtract; public class C { public int X() => 1; }";
        const string v2 = "namespace FailExtract; public class C { public int X() => 2; }";

        var fixture = CreateSyntheticCSharpMod("failextract", "test.failextract", "FailExtract", v1);
        var host = CreateTestHost();
        var mod = ModRepo.Open(fixture.ModRoot);

        using var coordinator = new CSharpHotReloadCoordinator(_ => throw new SubcoreException("Simulated MSBuild failure."));
        var baseline = coordinator.CaptureSessionBaseline(
            host,
            mod,
            "default",
            Environment.ProcessId,
            _socketPath,
            fixture.ProjectPath,
            fixture.DllPath,
            fixture.PdbPath,
            compilerInputs: null);

        using var transport = CreateMockTransport(_socketPath, (req, _) =>
        {
            if (req.Method == LinkMethods.ReloadCapabilities)
            {
                return Task.FromResult<object?>(new
                {
                    is_supported = true,
                    capabilities = new[] { "Baseline" },
                    harmony_regenerate_available = true,
                    loaded_assemblies = new[]
                    {
                        new { mod_package_id = "test.failextract", name = "FailExtract", mvid = baseline.Mvid.ToString("D") },
                    },
                });
            }

            return Task.FromResult<object?>(null);
        });
        transport.Start();

        File.WriteAllText(fixture.SourcePath, v2, Encoding.UTF8);
        var result = await coordinator.ReloadCSharpAsync(host, mod, "default", _socketPath);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.RestartRequired, Is.True);
            Assert.That(result.Error, Does.Contain("Simulated MSBuild failure."));
        }
    }

    [Test]
    public void EmitDelta_handles_ref_overloads_conversion_operators_and_explicit_property_getters()
    {
        const string v1 = """
            namespace OverloadMod;

            public sealed class ValueBox
            {
                private int _v;

                public int Value
                {
                    get { return _v + 1; }
                    set { _v = value; }
                }

                public int Compute(int x) => x + 1;
                public int Compute(ref int x) => x + 2;

                public static implicit operator int(ValueBox box) => box._v;
                public static implicit operator string(ValueBox box) => box._v.ToString();
            }
            """;

        const string v2 = """
            namespace OverloadMod;

            public sealed class ValueBox
            {
                private int _v;

                public int Value
                {
                    get { return _v + 10; }
                    set { _v = value; }
                }

                public int Compute(int x) => x + 1;
                public int Compute(ref int x) => x + 20;

                public static implicit operator int(ValueBox box) => box._v;
                public static implicit operator string(ValueBox box) => box._v.ToString();
            }
            """;

        var fixture = CreateSyntheticCSharpMod("overloads", "test.overloads", "OverloadMod", v1);
        using var session = new CSharpHotReloadSession();
        session.CaptureBaselineFromContents(
            fixture.ProjectPath,
            fixture.DllPath,
            fixture.PdbPath,
            Path.Combine(_game.Temp, "baseline-overloads"),
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { [fixture.SourcePath] = v1 },
            fixture.CompilerInputs.ReferencePaths,
            fixture.CompilerInputs.ParseOptions,
            fixture.CompilerInputs.CompilationOptions);

        var delta = session.EmitDelta(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [fixture.SourcePath] = v2,
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(delta.Ok, Is.True, delta.Error);
            Assert.That(delta.RestartRequired, Is.False);
            Assert.That(delta.UpdatedMethodTokens, Has.Count.EqualTo(2));
        }
    }

    private sealed record SyntheticModFixture(
        string ModRoot,
        string ProjectPath,
        string SourcePath,
        string DllPath,
        string PdbPath,
        CSharpCompilerInputs CompilerInputs);

    private SyntheticModFixture CreateSyntheticCSharpMod(string folderName, string packageId, string assemblyName, string sourceText)
    {
        var modRoot = Path.Combine(_projectsDir, folderName);
        var aboutDir = Path.Combine(modRoot, "About");
        var sourceDir = Path.Combine(modRoot, "Source", assemblyName);
        var outDir = Path.Combine(modRoot, "1.7", "Assemblies");
        Directory.CreateDirectory(aboutDir);
        Directory.CreateDirectory(sourceDir);
        Directory.CreateDirectory(outDir);

        File.WriteAllText(
            Path.Combine(aboutDir, "About.xml"),
            $"<ModMetaData><packageId>{packageId}</packageId><name>{assemblyName}</name></ModMetaData>",
            Encoding.UTF8);

        var projectPath = Path.Combine(sourceDir, $"{assemblyName}.csproj");
        var sourcePath = Path.Combine(sourceDir, "Code.cs");
        var dllPath = Path.Combine(outDir, $"{assemblyName}.dll");
        var pdbPath = Path.Combine(outDir, $"{assemblyName}.pdb");

        File.WriteAllText(
            projectPath,
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>{assemblyName}</AssemblyName>
              </PropertyGroup>
            </Project>
            """,
            Encoding.UTF8);
        File.WriteAllText(sourcePath, sourceText, Encoding.UTF8);

        var refs = GetCoreRuntimeReferences();
        var parseOptions = CSharpParseOptions.Default;
        var compilationOptions = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Debug);

        var syntaxTree = CSharpSyntaxTree.ParseText(sourceText, parseOptions, path: sourcePath, encoding: Encoding.UTF8);
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [syntaxTree],
            refs.Select(static path => MetadataReference.CreateFromFile(path)),
            compilationOptions);

        using (var dllStream = File.Create(dllPath))
        using (var pdbStream = File.Create(pdbPath))
        {
            var emit = compilation.Emit(
                dllStream,
                pdbStream,
                options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
            Assert.That(emit.Success, Is.True, string.Join(Environment.NewLine, emit.Diagnostics));
        }

        var inputs = new CSharpCompilerInputs([sourcePath], refs, parseOptions, compilationOptions);
        return new SyntheticModFixture(modRoot, projectPath, sourcePath, dllPath, pdbPath, inputs);
    }

    private HostEnvironment CreateTestHost() => new(_game.Temp, name => name switch
    {
        "XDG_CONFIG_HOME" => Path.Combine(_game.Temp, "config"),
        "XDG_CACHE_HOME" => _game.Temp,
        "XDG_RUNTIME_DIR" => _game.Temp,
        "SUBCORE_GAME_DIR" => _game.Folder,
        "SUBCORE_MODS_DIR" => _modsDir,
        "SUBCORE_PROJECTS_DIR" => _projectsDir,
        _ => null,
    });

    private static IReadOnlyList<string> GetCoreRuntimeReferences()
    {
        var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        if (string.IsNullOrWhiteSpace(tpa))
            return [typeof(object).Assembly.Location];

        return tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static LinkSocketTransport CreateMockTransport(
        string socketPath,
        Func<LinkRpcRequest, CancellationToken, Task<object?>> handler)
    {
        return new LinkSocketTransport(socketPath, async (req, ct) =>
        {
            if (req.Method == LinkMethods.Handshake)
            {
                return new LinkHandshakeResult(
                    ProtocolVersion: LinkMarkers.ProtocolVersion,
                    LinkVersion: LinkMarkers.LinkVersion,
                    GameVersion: "1.7.5028 rev893",
                    Pid: Environment.ProcessId,
                    ProgramState: "Playing",
                    HarmonyLoaded: true,
                    ActiveMods: ["ludeon.rimworld", LinkMarkers.PackageId],
                    Methods: [LinkMethods.ReloadXml, LinkMethods.ReloadCSharp, LinkMethods.ReloadCapabilities]);
            }

            return await handler(req, ct).ConfigureAwait(false);
        });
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

    private Task<McpClient> ConnectMcpAsync()
    {
        var serverDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "subcore-hotreload-test",
            Command = "dotnet",
            Arguments = [serverDll],
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["HOME"] = _game.Temp,
                ["XDG_CONFIG_HOME"] = Path.Combine(_game.Temp, "config"),
                ["XDG_CACHE_HOME"] = _game.Temp,
                ["XDG_RUNTIME_DIR"] = _game.Temp,
                ["SUBCORE_GAME_DIR"] = _game.Folder,
                ["SUBCORE_MODS_DIR"] = _modsDir,
                ["SUBCORE_PROJECTS_DIR"] = _projectsDir,
            },
        });
        return McpClient.CreateAsync(transport);
    }
}
