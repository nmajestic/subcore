using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;
using Subcore.Core.Logs;
using Subcore.Core.Saves;
using Subcore.Mcp.Tools;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
public class SaveForensicsTests
{
    private FakeGame _game = null!;
    private string _savesDir = null!;

    [SetUp]
    public void SetUp()
    {
        _game = new FakeGame();
        _savesDir = Directory.CreateDirectory(Path.Combine(_game.Temp, "fixtures")).FullName;
    }

    [TearDown]
    public void TearDown() => _game.Dispose();

    [Test]
    public void Inspect_valid_save_extracts_metadata_and_reports_no_issues()
    {
        var savePath = WriteSave("valid.rws", """
            <?xml version="1.0" encoding="utf-8"?>
            <savegame>
              <meta>
                <gameVersion>1.7.5028 rev893</gameVersion>
                <modIds>
                  <li>ludeon.rimworld</li>
                  <li>author.coolmod</li>
                </modIds>
                <modSteamIds>
                  <li>0</li>
                  <li>123456789</li>
                </modSteamIds>
                <modNames>
                  <li>Core</li>
                  <li>Cool Mod</li>
                </modNames>
              </meta>
              <game>
                <components>
                  <li Class="RimWorld.GameComponent_OnetimeNotification" />
                </components>
                <world>
                  <factionManager>
                    <allFactions>
                      <li>
                        <loadID>1</loadID>
                        <def>PlayerColony</def>
                      </li>
                    </allFactions>
                  </factionManager>
                </world>
                <maps>
                  <li>
                    <uniqueID>0</uniqueID>
                    <components>
                      <li Class="CoolMod.MapComp_Tracker" />
                    </components>
                    <things>
                      <thing Class="Pawn">
                        <def>Human</def>
                        <id>Human10</id>
                        <faction>Faction_1</faction>
                        <healthTracker>
                          <hediffSet>
                            <hediffs>
                              <li Class="Hediff_Injury">
                                <def>Cut</def>
                              </li>
                            </hediffs>
                          </hediffSet>
                        </healthTracker>
                      </thing>
                      <thing Class="ThingWithComps">
                        <def>Bed</def>
                        <id>Bed22</id>
                        <stuff>Steel</stuff>
                        <owner>Thing_Human10</owner>
                        <comps>
                          <li Class="CompQuality" />
                        </comps>
                      </thing>
                    </things>
                  </li>
                </maps>
              </game>
            </savegame>
            """);

        var report = SaveInspector.Inspect(
            savePath,
            new SaveInspectOptions
            {
                InstalledMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "ludeon.rimworld",
                    "author.coolmod",
                },
                KnownDefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "PlayerColony",
                    "Human",
                    "Cut",
                    "Bed",
                    "Steel",
                },
            });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True);
            Assert.That(report.GameVersion, Is.EqualTo("1.7.5028 rev893"));
            Assert.That(report.TotalModCount, Is.EqualTo(2));
            Assert.That(report.Mods, Has.Count.EqualTo(2));
            Assert.That(report.Mods[0].PackageId, Is.EqualTo("ludeon.rimworld"));
            Assert.That(report.Mods[0].LoadOrderIndex, Is.EqualTo(0));
            Assert.That(report.Mods[1].PackageId, Is.EqualTo("author.coolmod"));
            Assert.That(report.Mods[1].Name, Is.EqualTo("Cool Mod"));
            Assert.That(report.Mods[1].SteamId, Is.EqualTo("123456789"));
            Assert.That(report.MissingLocalMods, Is.Empty);
            Assert.That(report.MissingDefs, Is.Empty);
            Assert.That(report.BrokenScribeRefs, Is.Empty);
            Assert.That(report.OrphanedNodes, Is.Empty);
            Assert.That(report.Truncated, Is.False);
        }
    }

    [Test]
    public void Inspect_detects_missing_defs_and_missing_local_mods_against_game_catalog()
    {
        _game.Write("game/Data/Core/Defs/CoreDefs.xml", """
            <Defs>
              <ThingDef><defName>Human</defName></ThingDef>
              <ThingDef><defName>Steel</defName></ThingDef>
              <FactionDef><defName>PlayerColony</defName></FactionDef>
            </Defs>
            """);

        var savePath = WriteSave("missing-defs.rws", """
            <savegame>
              <meta>
                <gameVersion>1.7.5028 rev893</gameVersion>
                <modIds>
                  <li>ludeon.rimworld</li>
                  <li>author.removedmod</li>
                </modIds>
                <modNames>
                  <li>Core</li>
                  <li>Removed Mod</li>
                </modNames>
              </meta>
              <game>
                <maps>
                  <li>
                    <things>
                      <thing Class="ThingWithComps">
                        <def>RemovedMod_PlasmaRifle</def>
                        <id>RemovedMod_PlasmaRifle5</id>
                        <stuff>Steel</stuff>
                      </thing>
                      <thing Class="ThingWithComps">
                        <def>RemovedMod_PlasmaRifle</def>
                        <id>RemovedMod_PlasmaRifle6</id>
                        <stuff>UnobtainiumAlloy</stuff>
                      </thing>
                    </things>
                  </li>
                </maps>
              </game>
            </savegame>
            """);

        var report = SaveInspector.Inspect(savePath, new SaveInspectOptions { GameDir = _game.Folder });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(report.MissingLocalMods, Is.EqualTo(new[] { "author.removedmod" }));
            Assert.That(report.MissingDefs.Select(d => d.DefName), Does.Contain("RemovedMod_PlasmaRifle"));
            Assert.That(report.MissingDefs.Select(d => d.DefName), Does.Contain("UnobtainiumAlloy"));
            Assert.That(report.MissingDefs.First(d => d.DefName == "RemovedMod_PlasmaRifle").Occurrences, Is.EqualTo(2));
            Assert.That(report.MissingDefs.Select(d => d.DefName), Does.Not.Contain("Steel"));
        }
    }

    [Test]
    public void Inspect_detects_orphaned_comps_hediffs_and_components()
    {
        var savePath = WriteSave("orphans.rws", """
            <savegame>
              <meta>
                <gameVersion>1.7.5028 rev893</gameVersion>
                <modIds>
                  <li>ludeon.rimworld</li>
                  <li>author.vanished</li>
                </modIds>
                <modNames>
                  <li>Core</li>
                  <li>Vanished</li>
                </modNames>
              </meta>
              <game>
                <components>
                  <li Class="Vanished.GameComp_GlobalState" />
                  <li IsNull="True" />
                </components>
                <maps>
                  <li>
                    <components>
                      <li Class="Vanished.MapComp_Grid" />
                    </components>
                    <things>
                      <thing Class="Pawn">
                        <def>Human</def>
                        <id>Human1</id>
                        <comps>
                          <li Class="Vanished.Comp_EnergyShield" />
                        </comps>
                        <healthTracker>
                          <hediffSet>
                            <hediffs>
                              <li Class="Vanished.Hediff_CyberHeart">
                                <def>Vanished_CyberHeart</def>
                              </li>
                              <li Class="Hediff_Injury">
                                <def>Cut</def>
                              </li>
                            </hediffs>
                          </hediffSet>
                        </healthTracker>
                      </thing>
                    </things>
                  </li>
                </maps>
              </game>
            </savegame>
            """);

        var report = SaveInspector.Inspect(
            savePath,
            new SaveInspectOptions
            {
                InstalledMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ludeon.rimworld" },
                KnownDefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Human", "Cut" },
            });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(report.OrphanedNodes.Any(o => o.ClassName == "<null>" && o.Category == "gameComponent"), Is.True);
            Assert.That(report.OrphanedNodes.Any(o => o.ClassName == "Vanished.GameComp_GlobalState" && o.Category == "gameComponent"), Is.True);
            Assert.That(report.OrphanedNodes.Any(o => o.ClassName == "Vanished.MapComp_Grid" && o.Category == "mapComponent"), Is.True);
            Assert.That(report.OrphanedNodes.Any(o => o.ClassName == "Vanished.Comp_EnergyShield" && o.Category == "comp"), Is.True);
            Assert.That(report.OrphanedNodes.Any(o => o.ClassName == "Vanished.Hediff_CyberHeart" && o.Category == "hediff"), Is.True);
            Assert.That(report.OrphanedNodes.Any(o => o.ClassName == "Hediff_Injury"), Is.False);
        }
    }

    [Test]
    public void Inspect_detects_broken_and_dangling_scribe_references()
    {
        var savePath = WriteSave("broken-refs.rws", """
            <savegame>
              <meta>
                <gameVersion>1.7.5028 rev893</gameVersion>
                <modIds><li>ludeon.rimworld</li></modIds>
                <modNames><li>Core</li></modNames>
              </meta>
              <game>
                <world>
                  <factionManager>
                    <allFactions>
                      <li>
                        <loadID>1</loadID>
                        <def>PlayerColony</def>
                      </li>
                    </allFactions>
                  </factionManager>
                </world>
                <maps>
                  <li>
                    <things>
                      <thing Class="Pawn">
                        <def>Human</def>
                        <id>Human1</id>
                        <faction>Faction_1</faction>
                      </thing>
                      <thing Class="ThingWithComps">
                        <def>Bed</def>
                        <id>Bed1</id>
                        <faction>Faction_999</faction>
                        <owner>Thing_Human999</owner>
                        <boundPawn>Pawn_404</boundPawn>
                        <badNullRef>Thing_null</badNullRef>
                      </thing>
                    </things>
                    <lordManager>
                      <lords>
                        <li>
                          <ownedPawns>
                            <li>Thing_Human1</li>
                            <li>null</li>
                            <li IsNull="True" />
                          </ownedPawns>
                        </li>
                      </lords>
                    </lordManager>
                  </li>
                </maps>
              </game>
            </savegame>
            """);

        var report = SaveInspector.Inspect(savePath);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(report.BrokenScribeRefs.Any(r => r.RefId == "Faction_999" && r.Kind == "dangling_ref"), Is.True);
            Assert.That(report.BrokenScribeRefs.Any(r => r.RefId == "Thing_Human999" && r.Kind == "dangling_ref"), Is.True);
            Assert.That(report.BrokenScribeRefs.Any(r => r.RefId == "Pawn_404" && r.Kind == "dangling_ref"), Is.True);
            Assert.That(report.BrokenScribeRefs.Any(r => r.RefId == "Thing_null" && r.Kind == "null_ref"), Is.True);
            Assert.That(report.BrokenScribeRefs.Any(r => r.RefId == "null" && r.Kind == "null_ref" && r.Occurrences == 2), Is.True);
            // Valid references must NOT be flagged.
            Assert.That(report.BrokenScribeRefs.Any(r => r.RefId == "Faction_1"), Is.False);
            Assert.That(report.BrokenScribeRefs.Any(r => r.RefId == "Thing_Human1"), Is.False);
        }
    }

    [Test]
    public void Inspect_supports_mod_filtering_and_tracks_filtered_count()
    {
        var savePath = WriteSave("mod-filter.rws", """
            <savegame>
              <meta>
                <gameVersion>1.7.5028 rev893</gameVersion>
                <modIds>
                  <li>ludeon.rimworld</li>
                  <li>author.alphamod</li>
                  <li>author.betamod</li>
                </modIds>
                <modNames>
                  <li>Core</li>
                  <li>Alpha Mod</li>
                  <li>Beta Mod</li>
                </modNames>
              </meta>
              <game>
                <maps>
                  <li>
                    <components>
                      <li Class="AlphaMod.MapComp_Alpha" />
                      <li Class="BetaMod.MapComp_Beta" />
                    </components>
                    <things>
                      <thing Class="ThingWithComps">
                        <def>AlphaMod_Item</def>
                        <id>AlphaMod_Item1</id>
                      </thing>
                      <thing Class="ThingWithComps">
                        <def>BetaMod_Item</def>
                        <id>BetaMod_Item1</id>
                      </thing>
                    </things>
                  </li>
                </maps>
              </game>
            </savegame>
            """);

        var report = SaveInspector.Inspect(
            savePath,
            new SaveInspectOptions
            {
                ModFilter = "author.alphamod",
                InstalledMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ludeon.rimworld" },
                KnownDefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Human" },
            });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(report.ModFilter, Is.EqualTo("author.alphamod"));
            Assert.That(report.MissingLocalMods, Is.EqualTo(new[] { "author.alphamod" }));
            Assert.That(report.MissingDefs.Select(d => d.DefName), Is.EqualTo(new[] { "AlphaMod_Item" }));
            Assert.That(report.OrphanedNodes.Select(o => o.ClassName), Is.EqualTo(new[] { "AlphaMod.MapComp_Alpha" }));
            // BetaMod's missing mod + missing def + orphaned component were filtered out (3 items).
            Assert.That(report.ModFilteredCount, Is.EqualTo(3));
        }
    }

    [Test]
    public void Inspect_streams_multi_megabyte_save_and_caps_json_strictly_under_4kb()
    {
        var largePath = Path.Combine(_savesDir, "large.rws");
        using (var writer = new StreamWriter(largePath, append: false, new UTF8Encoding(false)))
        {
            writer.WriteLine("""<?xml version="1.0" encoding="utf-8"?>""");
            writer.WriteLine("<savegame>");
            writer.WriteLine("  <meta>");
            writer.WriteLine("    <gameVersion>1.7.5028 rev893</gameVersion>");
            writer.WriteLine("    <modIds>");
            writer.WriteLine("      <li>ludeon.rimworld</li>");
            for (var m = 1; m <= 80; m++)
                writer.WriteLine($"      <li>author.missingmod{m:D3}</li>");
            writer.WriteLine("    </modIds>");
            writer.WriteLine("    <modNames>");
            writer.WriteLine("      <li>Core</li>");
            for (var m = 1; m <= 80; m++)
                writer.WriteLine($"      <li>Missing Mod {m:D3}</li>");
            writer.WriteLine("    </modNames>");
            writer.WriteLine("  </meta>");
            writer.WriteLine("  <game>");
            writer.WriteLine("    <maps><li>");

            // Write ~3 MB of base64 grid blobs to simulate real RimWorld map grids.
            var blobChunk = new string('A', 4096);
            writer.Write("      <topGrid>");
            for (var b = 0; b < 768; b++)
                writer.Write(blobChunk);
            writer.WriteLine("</topGrid>");

            writer.WriteLine("      <things>");
            for (var i = 0; i < 6000; i++)
            {
                var defIdx = i % 120;
                writer.WriteLine(
                    $"        <thing Class=\"ThingWithComps\"><def>Missing_Def_{defIdx:D3}</def><id>ThingItem{i}</id><owner>Thing_Dangling_{defIdx:D3}</owner></thing>");
            }

            writer.WriteLine("      </things>");
            writer.WriteLine("    </li></maps>");
            writer.WriteLine("  </game>");
            writer.WriteLine("</savegame>");
        }

        Assert.That(new FileInfo(largePath).Length, Is.GreaterThan(3 * 1024 * 1024));

        var report = SaveInspector.Inspect(
            largePath,
            new SaveInspectOptions
            {
                InstalledMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ludeon.rimworld" },
                KnownDefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Human" },
            });

        var mcpJson = SaveMcpAdapter.InspectJson(largePath);
        var reportJsonBytes = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(report, SaveMcpAdapter.CompactJsonOptions));
        var mcpJsonBytes = Encoding.UTF8.GetByteCount(mcpJson);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(report.FileSizeBytes, Is.GreaterThan(3 * 1024 * 1024));
            Assert.That(report.TotalModCount, Is.EqualTo(81));
            Assert.That(report.Truncated, Is.True);
            Assert.That(report.LeftOut.Total, Is.GreaterThan(0));
            Assert.That(reportJsonBytes, Is.LessThan(4096), $"Compact report JSON was {reportJsonBytes} bytes.");
            Assert.That(mcpJsonBytes, Is.LessThan(4096), $"MCP adapter JSON was {mcpJsonBytes} bytes.");
        }
    }

    [Test]
    public void Inspect_rejects_xxe_and_dtd_declarations()
    {
        var xxePath = WriteSave("xxe.rws", """
            <?xml version="1.0" encoding="utf-8"?>
            <!DOCTYPE savegame [
              <!ENTITY xxe SYSTEM "file:///etc/passwd">
            ]>
            <savegame>
              <meta><gameVersion>&xxe;</gameVersion></meta>
            </savegame>
            """);

        var inspectEx = Assert.Throws<SubcoreException>(() => SaveInspector.Inspect(xxePath));
        var metaEx = Assert.Throws<SubcoreException>(() => SaveInspector.ReadMetadata(xxePath));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(inspectEx!.Message, Does.Contain("DTD").Or.Contain("XXE"));
            Assert.That(metaEx!.Message, Does.Contain("DTD").Or.Contain("XXE"));
        }
    }

    [Test]
    public async Task Replay_reports_missing_local_mods_upfront_without_touching_user_dirs()
    {
        var realSavesDir = Directory.CreateDirectory(
            Path.Combine(_game.Host.ConfigHome, "unity3d", "Ludeon Studios", "RimWorld by Ludeon Studios", "Saves")).FullName;
        var sentinelSave = Path.Combine(realSavesDir, "UserRealColony.rws");
        File.WriteAllText(sentinelSave, "<savegame><meta><gameVersion>real</gameVersion></meta></savegame>");

        var savePath = WriteSave("needs-mod.rws", """
            <savegame>
              <meta>
                <gameVersion>1.7.5028 rev893</gameVersion>
                <modIds>
                  <li>ludeon.rimworld</li>
                  <li>author.notinstalled</li>
                </modIds>
                <modNames>
                  <li>Core</li>
                  <li>Not Installed Mod</li>
                </modNames>
              </meta>
              <game />
            </savegame>
            """);

        var launcherCalled = false;
        var fakeLauncher = new FakeReplayLauncher(_ =>
        {
            launcherCalled = true;
            return new SaveReplayLaunchOutcome(1234, 0, null, []);
        });

        var service = CreateReplayService(fakeLauncher);
        var report = await service.ReplayAsync(savePath, new SaveReplayOptions { Profile = "missing-check" });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(launcherCalled, Is.False);
            Assert.That(report.MissingLocalMods, Is.EqualTo(new[] { "author.notinstalled" }));
            Assert.That(report.Error, Does.Contain("author.notinstalled"));
            Assert.That(Directory.Exists(Path.Combine(report.ProfileRoot, "unity3d")), Is.False);
            Assert.That(Directory.GetFiles(realSavesDir), Is.EqualTo(new[] { sentinelSave }));
            Assert.That(File.ReadAllText(sentinelSave), Does.Contain("real"));
        }
    }

    [Test]
    public async Task Replay_prepares_isolated_profile_copies_save_and_scrubs_run_log()
    {
        _game.WriteMod("game/Mods/MyMod", "author.mymod");

        var realConfigDir = Directory.CreateDirectory(
            Path.Combine(_game.Host.ConfigHome, "unity3d", "Ludeon Studios", "RimWorld by Ludeon Studios", "Config")).FullName;
        var realModsConfig = Path.Combine(realConfigDir, "ModsConfig.xml");
        File.WriteAllText(realModsConfig, "<ModsConfigData><activeMods><li>ludeon.rimworld</li></activeMods></ModsConfigData>");

        var savePath = WriteSave("Colony Alpha.rws", """
            <savegame>
              <meta>
                <gameVersion>1.7.5028 rev893</gameVersion>
                <modIds>
                  <li>ludeon.rimworld</li>
                  <li>author.mymod</li>
                </modIds>
                <modNames>
                  <li>Core</li>
                  <li>My Mod</li>
                </modNames>
              </meta>
              <game />
            </savegame>
            """);

        SaveReplayLaunchRequest? capturedRequest = null;
        var fakeLauncher = new FakeReplayLauncher(req =>
        {
            capturedRequest = req;
            var logsDir = Directory.CreateDirectory(Path.GetDirectoryName(req.Profile.PlayerLog)!).FullName;
            File.WriteAllText(
                Path.Combine(logsDir, "Player.log"),
                """
                Started:   2999-12-14 12:00:00.000 +00:00
                Process:   pid 9999

                2999-12-14 12:00:01.000  INFO [Verse] [Subcore Link] active-mods=ludeon.rimworld,author.mymod
                2999-12-14 12:00:02.000 ERROR [Verse] [author.mymod] Failed to resolve CrossRef on load
                2999-12-14 12:00:02.100 ERROR [Verse] [author.mymod] Failed to resolve CrossRef on load
                2999-12-14 12:00:02.200 ERROR [Verse] [author.mymod] Failed to resolve CrossRef on load
                2999-12-14 12:00:03.000  WARN [Verse] [author.mymod] Deprecated comp field ignored
                2999-12-14 12:00:04.000  INFO [Verse] [Subcore Link] map-ready
                """);
            var summary = RunLog.Open(req.Profile).Read();
            return new SaveReplayLaunchOutcome(9999, req.Options.Ticks, summary, []);
        });

        var service = CreateReplayService(fakeLauncher);
        var report = await service.ReplayAsync(
            savePath,
            new SaveReplayOptions
            {
                Profile = "replay-iso",
                Ticks = 600,
                Timeout = TimeSpan.FromSeconds(30),
            });

        var isolatedModsConfigPath = Path.Combine(
            capturedRequest!.Profile.DataFolder,
            "Config",
            "ModsConfig.xml");
        var isolatedModsConfig = XDocument.Load(isolatedModsConfigPath);
        var configuredMods = isolatedModsConfig.Root!
            .Element("activeMods")!
            .Elements("li")
            .Select(e => e.Value)
            .ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False, "Replay should report Ok=false when log errors were captured.");
            Assert.That(report.ProfileName, Is.EqualTo("replay-iso"));
            Assert.That(report.SaveName, Is.EqualTo("Colony_Alpha"));
            Assert.That(File.Exists(report.CopiedSavePath), Is.True);
            Assert.That(report.CopiedSavePath, Does.StartWith(capturedRequest.Profile.DataFolder));
            Assert.That(capturedRequest.LaunchArgs, Does.Not.Contain("-quicktest"));
            Assert.That(capturedRequest.LaunchArgs, Does.Contain("-NoCrashDialog"));
            Assert.That(capturedRequest.LaunchArgs, Does.Contain("-NoWindow"));
            Assert.That(capturedRequest.LaunchArgs, Does.Contain("-load=Colony_Alpha"));
            Assert.That(configuredMods, Does.Contain("ludeon.rimworld"));
            Assert.That(configuredMods, Does.Contain("author.mymod"));
            Assert.That(report.TicksRequested, Is.EqualTo(600));
            Assert.That(report.TicksAdvanced, Is.EqualTo(600));
            Assert.That(report.ErrorCount, Is.EqualTo(1));
            Assert.That(report.WarningCount, Is.EqualTo(1));
            Assert.That(report.Errors[0].Mod, Is.EqualTo("author.mymod"));
            Assert.That(report.Errors[0].Count, Is.EqualTo(3));
            // Real user ModsConfig.xml must be untouched.
            Assert.That(File.ReadAllText(realModsConfig), Does.Not.Contain("author.mymod"));
        }
    }

    [Test]
    public void Cli_save_inspect_json_returns_bounded_summary_end_to_end()
    {
        var savePath = WriteSave("cli-inspect.rws", """
            <savegame>
              <meta>
                <gameVersion>1.7.5028 rev893</gameVersion>
                <modIds>
                  <li>ludeon.rimworld</li>
                  <li>author.missing</li>
                </modIds>
                <modNames>
                  <li>Core</li>
                  <li>Missing Mod</li>
                </modNames>
              </meta>
              <game>
                <maps>
                  <li>
                    <components>
                      <li Class="Missing.MapComp_Leftover" />
                    </components>
                    <things>
                      <thing Class="ThingWithComps">
                        <def>Missing_Widget</def>
                        <id>Widget1</id>
                        <owner>Thing_Ghost42</owner>
                      </thing>
                    </things>
                  </li>
                </maps>
              </game>
            </savegame>
            """);

        var (exitCode, output) = Cli.Run(
            _game.Temp,
            "save", "inspect", savePath,
            "--game-dir", _game.Folder,
            "--limit", "10",
            "--json");

        var jsonBytes = Encoding.UTF8.GetByteCount(output.Trim());
        using var doc = JsonDocument.Parse(output);
        var root = doc.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(1));
            Assert.That(jsonBytes, Is.LessThan(4096));
            Assert.That(root.GetProperty("command").GetString(), Is.EqualTo("inspect"));
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(root.GetProperty("game_version").GetString(), Is.EqualTo("1.7.5028 rev893"));
            Assert.That(root.GetProperty("missing_local_mods")[0].GetString(), Is.EqualTo("author.missing"));
            Assert.That(root.GetProperty("broken_scribe_refs")[0].GetProperty("ref_id").GetString(), Is.EqualTo("Thing_Ghost42"));
            Assert.That(root.GetProperty("orphaned_nodes")[0].GetProperty("class_name").GetString(), Is.EqualTo("Missing.MapComp_Leftover"));
            Assert.That(root.GetProperty("left_out").GetProperty("mods").GetInt32(), Is.EqualTo(0));
        }
    }

    [Test]
    public void Cli_save_replay_dry_run_json_prepares_isolated_profile_end_to_end()
    {
        var savePath = WriteSave("cli-replay.rws", """
            <savegame>
              <meta>
                <gameVersion>1.7.5028 rev893</gameVersion>
                <modIds><li>ludeon.rimworld</li></modIds>
                <modNames><li>Core</li></modNames>
              </meta>
              <game />
            </savegame>
            """);

        var (exitCode, output) = Cli.Run(
            _game.Temp,
            "save", "replay", savePath,
            "--profile", "cli-dry-profile",
            "--ticks", "120",
            "--timeout", "30",
            "--dry-run",
            "--game-dir", _game.Folder,
            "--json");

        using var doc = JsonDocument.Parse(output);
        var root = doc.RootElement;
        var copiedPath = root.GetProperty("copied_save_path").GetString()!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(root.GetProperty("command").GetString(), Is.EqualTo("replay"));
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("dry_run").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("profile_name").GetString(), Is.EqualTo("cli-dry-profile"));
            Assert.That(root.GetProperty("ticks_requested").GetInt32(), Is.EqualTo(120));
            Assert.That(File.Exists(copiedPath), Is.True);
            Assert.That(
                root.GetProperty("launch_args").EnumerateArray().Select(e => e.GetString()).ToList(),
                Does.Not.Contain("-quicktest"));
        }
    }

    [Test]
    public void LogTool_save_file_enforces_extension_and_allowed_root_boundaries()
    {
        var mcpHome = Directory.CreateDirectory(Path.Combine(_game.Temp, "mcp-home")).FullName;
        var mcpConfig = Directory.CreateDirectory(Path.Combine(_game.Temp, "mcp-config")).FullName;
        var mcpCache = Directory.CreateDirectory(Path.Combine(_game.Temp, "mcp-cache")).FullName;
        var projectsDir = Directory.CreateDirectory(Path.Combine(_game.Temp, "mcp-projects")).FullName;
        var outsideDir = Directory.CreateDirectory(Path.Combine(_game.Temp, "mcp-outside")).FullName;

        var vars = new Dictionary<string, string>
        {
            ["XDG_CONFIG_HOME"] = mcpConfig,
            ["XDG_CACHE_HOME"] = mcpCache,
            ["SUBCORE_PROJECTS_DIR"] = projectsDir,
            ["SUBCORE_GAME_DIR"] = _game.Folder,
        };
        var host = new HostEnvironment(mcpHome, name => vars.GetValueOrDefault(name));

        const string minimalSave = """
            <savegame>
              <meta>
                <gameVersion>1.7.5028 rev893</gameVersion>
                <modIds><li>ludeon.rimworld</li></modIds>
                <modNames><li>Core</li></modNames>
              </meta>
              <game />
            </savegame>
            """;

        var projectSave = Path.Combine(projectsDir, "colony.rws");
        File.WriteAllText(projectSave, minimalSave, new UTF8Encoding(false));

        var rimWorldSavesDir = Directory.CreateDirectory(PlatformPaths.RimWorldSavesDir(host)).FullName;
        var oldBackupSave = Path.Combine(rimWorldSavesDir, "backup.rws.old");
        File.WriteAllText(oldBackupSave, minimalSave, new UTF8Encoding(false));

        var cachedSaveDir = Directory.CreateDirectory(Path.Combine(host.SubcoreCacheDir, "profiles", "replay")).FullName;
        var cachedSave = Path.Combine(cachedSaveDir, "cached.rws");
        File.WriteAllText(cachedSave, minimalSave, new UTF8Encoding(false));

        var outsideSave = Path.Combine(outsideDir, "outside.rws");
        File.WriteAllText(outsideSave, minimalSave, new UTF8Encoding(false));

        var wrongExtFile = Path.Combine(projectsDir, "not-a-save.xml");
        File.WriteAllText(wrongExtFile, minimalSave, new UTF8Encoding(false));

        var secretFile = Path.Combine(projectsDir, "secret.txt");
        File.WriteAllText(secretFile, "secret", new UTF8Encoding(false));

        var symlinkOutsideFile = Path.Combine(projectsDir, "escape-file.rws");
        File.CreateSymbolicLink(symlinkOutsideFile, outsideSave);

        var symlinkOutsideDir = Path.Combine(projectsDir, "escape-dir");
        Directory.CreateSymbolicLink(symlinkOutsideDir, outsideDir);

        var symlinkWrongExt = Path.Combine(projectsDir, "masked-secret.rws");
        File.CreateSymbolicLink(symlinkWrongExt, secretFile);

        var tool = new LogTool(host);

        using var wrongExtDoc = JsonDocument.Parse(tool.Log(save_file: wrongExtFile));
        using var symlinkWrongExtDoc = JsonDocument.Parse(tool.Log(save_file: symlinkWrongExt));
        using var outsideDoc = JsonDocument.Parse(tool.Log(save_file: outsideSave));
        using var symlinkOutsideFileDoc = JsonDocument.Parse(tool.Log(save_file: symlinkOutsideFile));
        using var symlinkOutsideDirDoc = JsonDocument.Parse(tool.Log(save_file: Path.Combine(symlinkOutsideDir, "outside.rws")));
        using var projectSaveDoc = JsonDocument.Parse(tool.Log(save_file: projectSave));
        using var oldBackupDoc = JsonDocument.Parse(tool.Log(save_file: oldBackupSave));
        using var cachedSaveDoc = JsonDocument.Parse(tool.Log(save_file: cachedSave));

        var allowOutsideVars = new Dictionary<string, string>(vars)
        {
            ["SUBCORE_ALLOW_OUTSIDE_PROJECTS"] = "1",
        };
        var allowOutsideTool = new LogTool(new HostEnvironment(mcpHome, name => allowOutsideVars.GetValueOrDefault(name)));
        using var allowedOutsideDoc = JsonDocument.Parse(allowOutsideTool.Log(save_file: outsideSave));
        using var allowedOutsideWrongExtDoc = JsonDocument.Parse(allowOutsideTool.Log(save_file: wrongExtFile));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(wrongExtDoc.RootElement.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(wrongExtDoc.RootElement.GetProperty("error").GetString(), Does.Contain(".rws"));

            Assert.That(symlinkWrongExtDoc.RootElement.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(symlinkWrongExtDoc.RootElement.GetProperty("error").GetString(), Does.Contain(".rws"));

            Assert.That(outsideDoc.RootElement.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(outsideDoc.RootElement.GetProperty("error").GetString(), Does.Contain("outside allowed roots"));

            Assert.That(symlinkOutsideFileDoc.RootElement.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(symlinkOutsideFileDoc.RootElement.GetProperty("error").GetString(), Does.Contain("outside allowed roots"));

            Assert.That(symlinkOutsideDirDoc.RootElement.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(symlinkOutsideDirDoc.RootElement.GetProperty("error").GetString(), Does.Contain("outside allowed roots"));

            Assert.That(projectSaveDoc.RootElement.GetProperty("ok").GetBoolean(), Is.True, projectSaveDoc.RootElement.ToString());
            Assert.That(oldBackupDoc.RootElement.GetProperty("ok").GetBoolean(), Is.True, oldBackupDoc.RootElement.ToString());
            Assert.That(cachedSaveDoc.RootElement.GetProperty("ok").GetBoolean(), Is.True, cachedSaveDoc.RootElement.ToString());

            Assert.That(allowedOutsideDoc.RootElement.GetProperty("ok").GetBoolean(), Is.True, allowedOutsideDoc.RootElement.ToString());
            Assert.That(allowedOutsideWrongExtDoc.RootElement.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(allowedOutsideWrongExtDoc.RootElement.GetProperty("error").GetString(), Does.Contain(".rws"));
        }
    }

    [Test]
    public void Replay_does_not_mutate_profile_when_profile_lock_is_already_held()
    {
        var savePath = WriteSave("locked.rws", """
            <savegame>
              <meta>
                <gameVersion>1.7.5028 rev893</gameVersion>
                <modIds><li>ludeon.rimworld</li></modIds>
                <modNames><li>Core</li></modNames>
              </meta>
              <game />
            </savegame>
            """);

        var profile = TestProfile.Open(_game.Host, "busy-profile");
        using var held = profile.TryLock();
        Assert.That(held, Is.Not.Null);

        var launcherCalled = false;
        var service = CreateReplayService(new FakeReplayLauncher(_ =>
        {
            launcherCalled = true;
            return new SaveReplayLaunchOutcome(1234, 0, null, []);
        }));

        var ex = Assert.ThrowsAsync<SubcoreException>(async () =>
            await service.ReplayAsync(savePath, new SaveReplayOptions { Profile = "busy-profile" }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex!.Message, Does.Contain("already in use"));
            Assert.That(launcherCalled, Is.False);
            Assert.That(Directory.Exists(profile.DataFolder), Is.False);
        }
    }

    [Test]
    public async Task Replay_cancellation_stops_game_process_and_cleans_up_socket_file()
    {
        var socketMarker = Path.Combine(_game.Temp, "socket-path.txt");
        _game.Does($"""
            printf '%s' "$SUBCORE_LINK_SOCKET" > "{socketMarker}"
            touch "$SUBCORE_LINK_SOCKET"
            exec sleep 60
            """);

        var savePath = WriteSave("cancel-test.rws", """
            <savegame>
              <meta>
                <gameVersion>1.7.5028 rev893</gameVersion>
                <modIds><li>ludeon.rimworld</li></modIds>
                <modNames><li>Core</li></modNames>
              </meta>
              <game />
            </savegame>
            """);

        var config = new SubcoreConfig();
        var paths = new PathResolver(_game.Host, config, new PathOverrides(GameDir: _game.Folder));
        var service = new SaveReplayService(_game.Host, paths);
        var profile = TestProfile.Open(_game.Host, "cancel-cleanup");

        using var cts = new CancellationTokenSource();
        var replayTask = service.ReplayAsync(
            savePath,
            new SaveReplayOptions
            {
                Profile = "cancel-cleanup",
                Timeout = TimeSpan.FromSeconds(30),
            },
            cts.Token);

        string? socketPath = null;
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromSeconds(10))
        {
            if (File.Exists(socketMarker))
            {
                var recorded = File.ReadAllText(socketMarker).Trim();
                if (!string.IsNullOrEmpty(recorded) && File.Exists(recorded) && profile.InUse)
                {
                    socketPath = recorded;
                    break;
                }
            }

            await Task.Delay(50);
        }

        Assert.That(socketPath, Is.Not.Null.And.Not.Empty, "Fake game did not start and create socket file in time.");

        await cts.CancelAsync();

        Assert.CatchAsync<OperationCanceledException>(async () => await replayTask);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(profile.InUse, Is.False, "Game process should be stopped in finally block on cancellation.");
            Assert.That(File.Exists(socketPath!), Is.False, "Socket file should be cleaned up in finally block on cancellation.");
        }
    }

    private SaveReplayService CreateReplayService(ISaveReplayLauncher launcher)
    {
        var config = new SubcoreConfig();
        var paths = new PathResolver(_game.Host, config, new PathOverrides(GameDir: _game.Folder));
        return new SaveReplayService(_game.Host, paths, launcher);
    }

    private string WriteSave(string fileName, string xml)
    {
        var path = Path.Combine(_savesDir, fileName);
        File.WriteAllText(path, xml.TrimStart(), new UTF8Encoding(false));
        return path;
    }

    private sealed class FakeReplayLauncher(Func<SaveReplayLaunchRequest, SaveReplayLaunchOutcome> run) : ISaveReplayLauncher
    {
        public Task<SaveReplayLaunchOutcome> RunAsync(SaveReplayLaunchRequest request, CancellationToken ct) =>
            Task.FromResult(run(request));
    }
}
