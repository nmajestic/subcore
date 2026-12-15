using System.Runtime.Versioning;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Cli.Commands;
using Subcore.Core.Configuration;
using Subcore.Core.HotReload;
using Subcore.Core.Launch;
using Subcore.Core.Link;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
[Platform("Linux")]
public class DeployWatchHotReloadTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() =>
        _temp = Directory.CreateTempSubdirectory("subcore-deploy-watch-hotreload-").FullName;

    [TearDown]
    public void TearDown() =>
        Directory.Delete(_temp, recursive: true);

    [Test]
    public async Task TryHotReloadChangesAsync_valid_xml_edit_sends_reload_xml_rpc_and_returns_ok()
    {
        var modRoot = CreateTestMod("test.hotreload", """
            <Defs>
              <ThingDef>
                <defName>SampleThing</defName>
                <label>Sample V1</label>
              </ThingDef>
            </Defs>
            """);
        var deployedDir = Path.Combine(_temp, "deployed", "test.hotreload");
        Directory.CreateDirectory(deployedDir);

        var state = new HotReloadWatchState
        {
            PreviousDefs = XmlHotReloader.SnapshotModDefs(modRoot),
        };

        // Edit the XML while keeping the same defName.
        File.WriteAllText(
            Path.Combine(modRoot, "Defs", "Things.xml"),
            """
            <Defs>
              <ThingDef>
                <defName>SampleThing</defName>
                <label>Sample V2</label>
              </ThingDef>
            </Defs>
            """);

        var recordedMethods = new List<string>();
        var socketPath = CreateSocketPath();
        using var transport = CreateMockTransport(socketPath, (req, _) =>
        {
            recordedMethods.Add(req.Method);
            if (req.Method == LinkMethods.ReloadXml)
            {
                return Task.FromResult<object?>(new
                {
                    ok = true,
                    reloaded = true,
                    restart_required = false,
                    elapsed_seconds = 0.05,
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

        await using var client = await LinkClient.ConnectAsync(socketPath);
        var mod = ModRepo.Open(modRoot);

        var result = await DeployCommand.TryHotReloadChangesAsync(
            mod,
            deployedDir,
            ["Defs/Things.xml"],
            client,
            state);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Ok, Is.True);
            Assert.That(result.RestartRequired, Is.False);
            Assert.That(recordedMethods, Does.Contain(LinkMethods.ReloadXml));
            Assert.That(File.Exists(Path.Combine(deployedDir, "Defs", "Things.xml")), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(deployedDir, "Defs", "Things.xml")), Does.Contain("Sample V2"));
        }
    }

    [Test]
    public async Task TryHotReloadChangesAsync_broken_xml_blocks_reload_before_rpc()
    {
        var modRoot = CreateTestMod("test.hotreload.broken", """
            <Defs>
              <ThingDef>
                <defName>SampleThing</defName>
              </ThingDef>
            </Defs>
            """);
        var deployedDir = Path.Combine(_temp, "deployed", "test.hotreload.broken");
        Directory.CreateDirectory(deployedDir);

        var state = new HotReloadWatchState
        {
            PreviousDefs = XmlHotReloader.SnapshotModDefs(modRoot),
        };

        // Write malformed XML.
        File.WriteAllText(Path.Combine(modRoot, "Defs", "Things.xml"), "<Defs><ThingDef><broken></Defs>");

        var reloadRpcCalled = false;
        var socketPath = CreateSocketPath();
        using var transport = CreateMockTransport(socketPath, (req, _) =>
        {
            if (req.Method == LinkMethods.ReloadXml)
                reloadRpcCalled = true;
            return Task.FromResult<object?>(null);
        });
        transport.Start();

        await using var client = await LinkClient.ConnectAsync(socketPath);
        var mod = ModRepo.Open(modRoot);

        var result = await DeployCommand.TryHotReloadChangesAsync(
            mod,
            deployedDir,
            ["Defs/Things.xml"],
            client,
            state);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Ok, Is.False);
            Assert.That(result.RestartRequired, Is.False);
            Assert.That(result.Errors, Is.Not.Empty);
            Assert.That(reloadRpcCalled, Is.False);
            Assert.That(File.Exists(Path.Combine(deployedDir, "Defs", "Things.xml")), Is.False);
        }
    }

    [Test]
    public async Task TryHotReloadChangesAsync_removed_def_reports_restart_required()
    {
        var modRoot = CreateTestMod("test.hotreload.removed", """
            <Defs>
              <ThingDef>
                <defName>SampleThing</defName>
              </ThingDef>
            </Defs>
            """);
        var deployedDir = Path.Combine(_temp, "deployed", "test.hotreload.removed");
        Directory.CreateDirectory(deployedDir);

        var state = new HotReloadWatchState
        {
            PreviousDefs = XmlHotReloader.SnapshotModDefs(modRoot),
        };

        // Remove SampleThing from the XML.
        File.WriteAllText(Path.Combine(modRoot, "Defs", "Things.xml"), "<Defs></Defs>");

        var reloadRpcCalled = false;
        var socketPath = CreateSocketPath();
        using var transport = CreateMockTransport(socketPath, (req, _) =>
        {
            if (req.Method == LinkMethods.ReloadXml)
                reloadRpcCalled = true;
            return Task.FromResult<object?>(null);
        });
        transport.Start();

        await using var client = await LinkClient.ConnectAsync(socketPath);
        var mod = ModRepo.Open(modRoot);

        var result = await DeployCommand.TryHotReloadChangesAsync(
            mod,
            deployedDir,
            ["Defs/Things.xml"],
            client,
            state);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result, Is.Not.Null);
            Assert.That(result!.Ok, Is.False);
            Assert.That(result.RestartRequired, Is.True);
            Assert.That(result.RestartReasons, Is.Not.Empty);
            Assert.That(result.Summary, Does.Contain("restart required").IgnoreCase);
            Assert.That(reloadRpcCalled, Is.False);
        }
    }

    [Test]
    public void HarmonyCommand_conflicts_runtime_json_returns_live_conflict_report()
    {
        var harmonyCmd = HarmonyCommand.Create();
        var conflictsSub = harmonyCmd.Subcommands.First(c => c.Name == "conflicts");
        Assert.That(conflictsSub.Options.Select(o => o.Name), Does.Contain("--runtime"));
        Assert.That(conflictsSub.Options.Select(o => o.Name), Does.Contain("--profile"));

        using var game = new FakeGame();
        var mod = ModRepo.Open(game.WriteMod("repo"));
        game.WriteMod("game/Mods/test.mod");
        game.Does(FakeGame.Ready);

        var config = new SubcoreConfig();
        var launcher = new GameLauncher(game.Host, config, new PathResolver(game.Host, config, new PathOverrides(GameDir: game.Folder)), _ => { });
        var launched = launcher.Launch(mod, new LaunchOptions(), CancellationToken.None);
        Assert.That(launched.SocketPath, Is.Not.Null.And.Not.Empty);

        using var transport = CreateMockTransport(launched.SocketPath!, (req, _) =>
        {
            if (req.Method == LinkMethods.HarmonyPatches)
            {
                return Task.FromResult<object?>(new
                {
                    harmony_loaded = true,
                    harmony_version = "2.3.3.0",
                    total_methods = 1,
                    total_patches = 2,
                    methods = new object[]
                    {
                        new
                        {
                            target_method = "RimWorld.Pawn_MoodTracker.MoodTrackerTick",
                            target_assembly = "Assembly-CSharp",
                            patches = new object[]
                            {
                                new
                                {
                                    kind = "Prefix",
                                    owner = "author.my.mod",
                                    mod_package_id = "author.my.mod",
                                    assembly_name = "MyMod",
                                    patch_class = "MyMod.MoodPatch",
                                    patch_method = "Prefix",
                                    priority = 400,
                                    index = 0,
                                    before = Array.Empty<string>(),
                                    after = Array.Empty<string>(),
                                    unchecked_reference_binding = false,
                                    infix_target = (string?)null,
                                },
                                new
                                {
                                    kind = "Transpiler",
                                    owner = "other.mod",
                                    mod_package_id = "other.mod",
                                    assembly_name = "OtherMod",
                                    patch_class = "OtherMod.MoodTranspiler",
                                    patch_method = "Transpile",
                                    priority = 400,
                                    index = 1,
                                    before = Array.Empty<string>(),
                                    after = Array.Empty<string>(),
                                    unchecked_reference_binding = false,
                                    infix_target = (string?)null,
                                },
                            },
                        },
                    },
                });
            }

            return Task.FromResult<object?>(null);
        });
        transport.Start();

        var (exitCode, output) = Cli.Run(game.Temp, "harmony", "conflicts", "author.my.mod", "--runtime", "--profile", "default", "--json");

        Assert.That(exitCode, Is.EqualTo(0), output);
        using var doc = JsonDocument.Parse(output);
        var root = doc.RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("build_key").GetString(), Is.EqualTo("runtime"));
            Assert.That(root.GetProperty("target_mod").GetString(), Is.EqualTo("author.my.mod"));
            Assert.That(root.GetProperty("conflicting_method_count").GetInt32(), Is.EqualTo(1));
            Assert.That(root.GetProperty("conflicts").GetArrayLength(), Is.EqualTo(1));
            Assert.That(root.GetProperty("conflicts")[0].GetProperty("target_display").GetString(),
                Is.EqualTo("RimWorld.Pawn_MoodTracker.MoodTrackerTick"));
        }
    }

    private string CreateTestMod(string packageId, string thingsXml)
    {
        var modRoot = Path.Combine(_temp, "mods-src", packageId);
        Directory.CreateDirectory(Path.Combine(modRoot, "About"));
        Directory.CreateDirectory(Path.Combine(modRoot, "Defs"));

        File.WriteAllText(
            Path.Combine(modRoot, "About", "About.xml"),
            $"<ModMetaData><packageId>{packageId}</packageId><name>{packageId}</name></ModMetaData>");
        File.WriteAllText(Path.Combine(modRoot, "Defs", "Things.xml"), thingsXml);
        return modRoot;
    }

    private string CreateSocketPath()
    {
        var host = new HostEnvironment(_temp, name => name == "XDG_RUNTIME_DIR" ? _temp : null);
        return LinkSocketPaths.CreateSocketPath(host, "default");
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
                    ActiveMods: ["ludeon.rimworld"],
                    Methods: [LinkMethods.ReloadXml, LinkMethods.ReloadCSharp, LinkMethods.HarmonyPatches]);
            }

            return await handler(req, ct).ConfigureAwait(false);
        });
    }
}
