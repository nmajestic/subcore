using System.Diagnostics;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Index;
using Subcore.Core.Lint;

namespace Subcore.Tests;

public class ModCompatTests
{
    private string _tempRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _tempRoot = Directory.CreateTempSubdirectory("subcore-compat-test-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [Test]
    public void LoadFolders_resolves_IfModActive_IfModNotActive_and_missing_folders_across_profiles()
    {
        var modRoot = Path.Combine(_tempRoot, "ConditionalMod");
        WriteAbout(modRoot, "test.condmod", "Conditional Mod");
        WriteFile(modRoot, "LoadFolders.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <loadFolders>
              <v1.7>
                <li>Common</li>
                <li IfModActive="ludeon.rimworld.biotech,ludeon.rimworld.ideology">Compat/DlcAny</li>
                <li IfModNotActive="ludeon.rimworld.royalty,ludeon.rimworld.biotech">Compat/CoreFallback</li>
                <li IfModActive="custom.expansion">Compat/CustomMod</li>
                <li IfModActive="custom.missingdir">Compat/MissingBranch</li>
              </v1.7>
            </loadFolders>
            """);

        WriteFile(modRoot, "Common/Defs/Base.xml", """
            <Defs>
              <ThingDef>
                <defName>Cond_BaseItem</defName>
                <label>base item</label>
              </ThingDef>
            </Defs>
            """);
        WriteFile(modRoot, "Compat/DlcAny/Defs/Dlc.xml", """
            <Defs>
              <ThingDef>
                <defName>Cond_DlcItem</defName>
                <label>dlc item</label>
              </ThingDef>
            </Defs>
            """);
        WriteFile(modRoot, "Compat/CoreFallback/Defs/Fallback.xml", """
            <Defs>
              <ThingDef>
                <defName>Cond_FallbackItem</defName>
                <label>fallback item</label>
              </ThingDef>
            </Defs>
            """);
        WriteFile(modRoot, "Compat/CustomMod/Defs/Custom.xml", """
            <Defs>
              <ThingDef>
                <defName>Cond_CustomItem</defName>
                <label>custom item</label>
              </ThingDef>
            </Defs>
            """);

        var config = new SubcoreConfig
        {
            Profiles = new Dictionary<string, ProfileConfig>
            {
                ["custom-ok"] = new ProfileConfig { Mods = ["custom.expansion"] },
                ["custom-broken"] = new ProfileConfig { Mods = ["custom.missingdir"] },
            },
        };

        var report = ModCompatService.Analyze(modRoot, new ModCompatOptions(
            Profiles: ["core-only", "all-dlc", "custom-ok", "custom-broken"],
            Config: config));

        var byName = report.Profiles.ToDictionary(p => p.Profile, StringComparer.OrdinalIgnoreCase);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(report.ProfileCount, Is.EqualTo(4));

            // core-only loads Common + Compat/CoreFallback (neither Royalty nor Biotech active)
            Assert.That(byName["core-only"].Ok, Is.True);
            Assert.That(byName["core-only"].ActiveFolders, Is.EqualTo(new[] { "Common", "Compat/CoreFallback" }));
            Assert.That(byName["core-only"].ActiveDefCount, Is.EqualTo(2));

            // all-dlc loads Common + Compat/DlcAny (IfModNotActive excluded)
            Assert.That(byName["all-dlc"].Ok, Is.True);
            Assert.That(byName["all-dlc"].ActiveFolders, Is.EqualTo(new[] { "Common", "Compat/DlcAny" }));
            Assert.That(byName["all-dlc"].ActiveDefCount, Is.EqualTo(2));

            // custom-ok loads Common + Compat/CoreFallback + Compat/CustomMod
            Assert.That(byName["custom-ok"].Ok, Is.True);
            Assert.That(byName["custom-ok"].ActiveFolders, Is.EqualTo(new[] { "Common", "Compat/CoreFallback", "Compat/CustomMod" }));
            Assert.That(byName["custom-ok"].ActiveDefCount, Is.EqualTo(3));

            // custom-broken triggers Compat/MissingBranch which does not exist on disk
            Assert.That(byName["custom-broken"].Ok, Is.False);
            Assert.That(byName["custom-broken"].LayoutErrorCount, Is.EqualTo(1));

            var missingIssue = report.Issues.Single(i => i.Code == "missing_load_folder");
            Assert.That(missingIssue.Area, Is.EqualTo("layout"));
            Assert.That(missingIssue.Severity, Is.EqualTo(LintSeverity.Error));
            Assert.That(missingIssue.File, Is.EqualTo("LoadFolders.xml"));
            Assert.That(missingIssue.Profiles, Is.EqualTo(new[] { "custom-broken" }));
        }
    }

    [Test]
    public void MayRequire_def_filtering_and_missing_parent_cross_ref_detection_across_profiles()
    {
        var modRoot = Path.Combine(_tempRoot, "MayRequireMod");
        WriteAbout(modRoot, "test.mayreq", "MayRequire Mod");
        WriteFile(modRoot, "Defs/Items.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef Name="BioOnlyParent" Abstract="True" MayRequire="ludeon.rimworld.biotech">
                <label>biotech parent</label>
              </ThingDef>

              <ThingDef ParentName="BioOnlyParent" MayRequire="ludeon.rimworld.biotech">
                <defName>GuardedBioChild</defName>
                <label>guarded biotech child</label>
              </ThingDef>

              <ThingDef ParentName="BioOnlyParent">
                <defName>UnguardedBioChild</defName>
                <label>unguarded biotech child</label>
              </ThingDef>

              <ThingDef MayRequireAnyOf="ludeon.rimworld.royalty,ludeon.rimworld.ideology">
                <defName>RoyaltyOrIdeoItem</defName>
                <label>royalty or ideo item</label>
              </ThingDef>

              <ThingDef>
                <defName>UnguardedCrossRefItem</defName>
                <label>cross ref item</label>
                <costList>
                  <GuardedBioChild>2</GuardedBioChild>
                  <RoyaltyOrIdeoItem MayRequireAnyOf="ludeon.rimworld.royalty,ludeon.rimworld.ideology">1</RoyaltyOrIdeoItem>
                </costList>
              </ThingDef>
            </Defs>
            """);

        var report = ModCompatService.Analyze(modRoot, new ModCompatOptions(
            Profiles: ["core-only", "all-dlc"]));

        var core = report.Profiles.Single(p => p.Profile == "core-only");
        var allDlc = report.Profiles.Single(p => p.Profile == "all-dlc");

        using (Assert.EnterMultipleScope())
        {
            // Under core-only: BioOnlyParent, GuardedBioChild, RoyaltyOrIdeoItem are gated (3 gated, 2 active)
            Assert.That(core.ActiveDefCount, Is.EqualTo(2));
            Assert.That(core.GatedDefCount, Is.EqualTo(3));
            Assert.That(core.Ok, Is.False);

            // Under all-dlc: all 5 defs are active and valid!
            Assert.That(allDlc.ActiveDefCount, Is.EqualTo(5));
            Assert.That(allDlc.GatedDefCount, Is.EqualTo(0));
            Assert.That(allDlc.Ok, Is.True);

            // UnguardedBioChild fails missing_parent ONLY under core-only
            var missingParent = report.Issues.Single(i => i.Code == "missing_parent");
            Assert.That(missingParent.Profiles, Is.EqualTo(new[] { "core-only" }));
            Assert.That(missingParent.Message, Does.Contain("BioOnlyParent"));

            // UnguardedCrossRefItem flags GuardedBioChild ONLY under core-only, and does NOT flag the guarded RoyaltyOrIdeoItem
            var crossRefIssues = report.Issues.Where(i => i.Code == "missing_cross_ref").ToList();
            Assert.That(crossRefIssues, Has.Count.EqualTo(1));
            Assert.That(crossRefIssues[0].Profiles, Is.EqualTo(new[] { "core-only" }));
            Assert.That(crossRefIssues[0].Message, Does.Contain("GuardedBioChild"));
        }
    }

    [Test]
    public void PatchOperationFindMod_broken_xpath_and_silent_noop_detection_across_profiles()
    {
        var modRoot = Path.Combine(_tempRoot, "PatchMod");
        WriteAbout(modRoot, "test.patchmod", "Patch Mod");
        WriteFile(modRoot, "Defs/Items.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef>
                <defName>PatchMod_Item</defName>
                <label>original</label>
              </ThingDef>
              <ThingDef MayRequire="ludeon.rimworld.royalty">
                <defName>PatchMod_RoyaltyItem</defName>
                <label>royalty original</label>
              </ThingDef>
            </Defs>
            """);

        WriteFile(modRoot, "Patches/CompatPatches.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Patch>
              <!-- Active in all profiles: valid patch -->
              <Operation Class="PatchOperationReplace">
                <xpath>Defs/ThingDef[defName="PatchMod_Item"]/label</xpath>
                <value><label>patched</label></value>
              </Operation>

              <!-- Only runs when Royalty is active (FindMod matches display name "Royalty") -->
              <Operation Class="PatchOperationFindMod">
                <mods>
                  <li>Royalty</li>
                </mods>
                <match Class="PatchOperationSequence">
                  <operations>
                    <li Class="PatchOperationReplace">
                      <xpath>Defs/ThingDef[defName="PatchMod_RoyaltyItem"]/label</xpath>
                      <value><label>royalty patched</label></value>
                    </li>
                    <li Class="PatchOperationAdd">
                      <xpath>Defs/ThingDef[defName="DoesNotExistInRoyalty"]/comps</xpath>
                      <success>Always</success>
                      <value><li><compClass>FakeComp</compClass></li></value>
                    </li>
                  </operations>
                </match>
              </Operation>

              <!-- Only runs when Biotech is active (MayRequire), targets non-existent path with Normal mode -->
              <Operation Class="PatchOperationReplace" MayRequire="ludeon.rimworld.biotech">
                <xpath>Defs/ThingDef[defName="MissingBiotechTarget"]/label</xpath>
                <value><label>never hits</label></value>
              </Operation>

              <!-- Mistakenly passes packageId instead of display name to PatchOperationFindMod -->
              <Operation Class="PatchOperationFindMod">
                <mods>
                  <li>ludeon.rimworld.ideology</li>
                </mods>
                <match Class="PatchOperationReplace">
                  <xpath>Defs/ThingDef[defName="PatchMod_Item"]/label</xpath>
                  <value><label>never runs</label></value>
                </match>
              </Operation>

              <!-- Broken XPath syntax guarded by Harmony -->
              <Operation Class="PatchOperationAdd" MayRequire="brrainz.harmony">
                <xpath>Defs/ThingDef[broken(</xpath>
                <value><test>1</test></value>
              </Operation>
            </Patch>
            """);

        var report = ModCompatService.Analyze(modRoot, new ModCompatOptions(
            Profiles: ["core-only", "all-dlc", "harmony"]));

        var core = report.Profiles.Single(p => p.Profile == "core-only");
        var allDlc = report.Profiles.Single(p => p.Profile == "all-dlc");
        var harmony = report.Profiles.Single(p => p.Profile == "harmony");

        using (Assert.EnterMultipleScope())
        {
            // core-only: only the valid base patch runs; DLC/Harmony patches are cleanly skipped/inactive
            Assert.That(core.Ok, Is.True);
            Assert.That(core.ErrorCount, Is.EqualTo(0));
            Assert.That(core.WarningCount, Is.EqualTo(0));

            // all-dlc: missing biotech target fails; silent no-op and findmod_uses_package_id warn
            Assert.That(allDlc.Ok, Is.False);
            Assert.That(allDlc.PatchErrorCount, Is.EqualTo(1));
            Assert.That(allDlc.WarningCount, Is.EqualTo(2));

            // harmony: additionally hits broken XPath syntax
            Assert.That(harmony.Ok, Is.False);
            Assert.That(harmony.PatchErrorCount, Is.EqualTo(2));

            var silentNoop = report.Issues.Single(i => i.Code == "patch_silent_noop");
            Assert.That(silentNoop.Severity, Is.EqualTo(LintSeverity.Warning));
            Assert.That(silentNoop.Profiles, Is.EqualTo(new[] { "all-dlc", "harmony" }));
            Assert.That(silentNoop.Message, Does.Contain("DoesNotExistInRoyalty"));

            var noMatch = report.Issues.Single(i => i.Code == "patch_xpath_no_match");
            Assert.That(noMatch.Severity, Is.EqualTo(LintSeverity.Error));
            Assert.That(noMatch.Profiles, Is.EqualTo(new[] { "all-dlc", "harmony" }));

            var findModPkgId = report.Issues.Single(i => i.Code == "findmod_uses_package_id");
            Assert.That(findModPkgId.Severity, Is.EqualTo(LintSeverity.Warning));
            Assert.That(findModPkgId.Profiles, Is.EqualTo(new[] { "all-dlc", "harmony" }));

            var brokenXpath = report.Issues.Single(i => i.Code == "broken_xpath");
            Assert.That(brokenXpath.Severity, Is.EqualTo(LintSeverity.Error));
            Assert.That(brokenXpath.Profiles, Is.EqualTo(new[] { "harmony" }));
        }
    }

    [Test]
    public void Deduplicates_shared_diagnostics_and_formats_compact_status_matrix()
    {
        var modRoot = Path.Combine(_tempRoot, "SharedIssueMod");
        WriteAbout(modRoot, "test.shared", "Shared Issue Mod");
        WriteFile(modRoot, "Defs/Shared.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef>
                <label>missing defName in every profile</label>
              </ThingDef>
            </Defs>
            """);
        WriteFile(modRoot, "Patches/Shared.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Patch>
              <Operation Class="PatchOperationAdd">
                <xpath>Defs/ThingDef[defName="NoSuchThing"]/comps</xpath>
                <success>Always</success>
                <value><li><compClass>X</compClass></li></value>
              </Operation>
            </Patch>
            """);

        var report = ModCompatService.Analyze(modRoot, new ModCompatOptions(
            Profiles: ["core-only", "all-dlc", "harmony"]));
        var formatted = ModCompatService.FormatReport(report);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(report.ProfileCount, Is.EqualTo(3));

            // 1 error + 1 warning shared across all 3 profiles -> only 2 unique issues total (NOT 6!)
            Assert.That(report.ErrorCount, Is.EqualTo(1));
            Assert.That(report.WarningCount, Is.EqualTo(1));
            Assert.That(report.Issues, Has.Count.EqualTo(2));

            Assert.That(report.Issues[0].Severity, Is.EqualTo(LintSeverity.Error));
            Assert.That(report.Issues[0].Code, Is.EqualTo("missing_def_name"));
            Assert.That(report.Issues[0].Profiles, Is.EqualTo(new[] { "core-only", "all-dlc", "harmony" }));

            Assert.That(report.Issues[1].Severity, Is.EqualTo(LintSeverity.Warning));
            Assert.That(report.Issues[1].Code, Is.EqualTo("patch_silent_noop"));
            Assert.That(report.Issues[1].Profiles, Is.EqualTo(new[] { "core-only", "all-dlc", "harmony" }));

            // Verify crisp matrix table header and 1-line-per-profile rows
            Assert.That(formatted, Does.Contain("Compat FAILED: test.shared (3 profiles, 1 unique error, 1 unique warning)"));
            Assert.That(formatted, Does.Contain("| profile"));
            Assert.That(formatted, Does.Contain("| defs"));
            Assert.That(formatted, Does.Contain("| patches"));
            Assert.That(formatted, Does.Contain("| harmony"));
            Assert.That(formatted, Does.Contain("| warnings |"));
            Assert.That(formatted, Does.Contain("| core-only |"));
            Assert.That(formatted, Does.Contain("| all-dlc   |"));
            Assert.That(formatted, Does.Contain("| harmony   |"));

            // Findings appear once with combined profile list, never duplicated per profile
            Assert.That(formatted, Does.Contain("Findings (2 unique):"));
            Assert.That(formatted, Does.Contain("ERROR [core-only, all-dlc, harmony] defs/missing_def_name"));
            Assert.That(formatted, Does.Contain("WARN [core-only, all-dlc, harmony] patches/patch_silent_noop"));
            Assert.That(CountOccurrences(formatted, "missing_def_name"), Is.EqualTo(1));
            Assert.That(CountOccurrences(formatted, "patch_silent_noop"), Is.EqualTo(1));
        }
    }

    [Test]
    public void Base_defs_filtering_catches_missing_dlc_parent_in_core_only_but_passes_in_all_dlc()
    {
        var modRoot = Path.Combine(_tempRoot, "DlcParentMod");
        WriteAbout(modRoot, "test.dlcparent", "DLC Parent Mod");
        WriteFile(modRoot, "Defs/MyWeapon.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef ParentName="CoreBase">
                <defName>MyCoreWeapon</defName>
                <label>core weapon</label>
              </ThingDef>
              <ThingDef ParentName="RoyaltyBase">
                <defName>MyRoyaltyWeapon</defName>
                <label>royalty weapon without MayRequire</label>
              </ThingDef>
            </Defs>
            """);

        var baseDefs = new List<RawDefRow>
        {
            MakeBaseDef(ModCompatService.CorePackageId, "Core", "ThingDef", null, "CoreBase", isAbstract: true),
            MakeBaseDef(ModCompatService.RoyaltyPackageId, "Royalty", "ThingDef", null, "RoyaltyBase", isAbstract: true),
        };

        var report = ModCompatService.Analyze(modRoot, new ModCompatOptions(
            Profiles: ["core-only", "all-dlc"],
            ExtraBaseDefs: baseDefs));

        var core = report.Profiles.Single(p => p.Profile == "core-only");
        var allDlc = report.Profiles.Single(p => p.Profile == "all-dlc");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(core.Ok, Is.False);
            Assert.That(allDlc.Ok, Is.True);
            Assert.That(report.Issues, Has.Count.EqualTo(1));
            Assert.That(report.Issues[0].Code, Is.EqualTo("missing_parent"));
            Assert.That(report.Issues[0].Message, Does.Contain("RoyaltyBase"));
            Assert.That(report.Issues[0].Profiles, Is.EqualTo(new[] { "core-only" }));
        }
    }

    [Test]
    public void Unknown_profile_throws_SubcoreException_listing_available_profiles()
    {
        var modRoot = Path.Combine(_tempRoot, "SimpleMod");
        WriteAbout(modRoot, "test.simple", "Simple Mod");

        var ex = Assert.Throws<SubcoreException>(() =>
            ModCompatService.Analyze(modRoot, new ModCompatOptions(Profiles: ["does-not-exist"])));

        Assert.That(ex!.Message, Does.Contain("does-not-exist").And.Contain("core-only").And.Contain("all-dlc").And.Contain("harmony"));
    }

    [Test]
    public void Valid_XmlOnly_fixture_passes_across_all_built_in_profiles()
    {
        var modRoot = Path.Combine(Repo.Fixtures, "XmlOnly");
        var report = ModCompatService.Analyze(modRoot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True, () => ModCompatService.FormatReport(report));
            Assert.That(report.ErrorCount, Is.EqualTo(0));
            Assert.That(report.WarningCount, Is.EqualTo(0));
            Assert.That(report.Profiles.Select(p => p.Profile), Is.EqualTo(new[] { "core-only", "all-dlc", "harmony" }));
        }
    }

    [Test]
    public void Cli_compat_json_and_strict_end_to_end()
    {
        var home = Path.Combine(_tempRoot, "xdg-home");
        Directory.CreateDirectory(home);

        var configPath = Path.Combine(home, "subcore", "config.json");
        new SubcoreConfig
        {
            Profiles = new Dictionary<string, ProfileConfig>
            {
                ["custom-dlc"] = new ProfileConfig { Mods = [ModCompatService.RoyaltyPackageId] },
            },
        }.Save(configPath);

        var modRoot = Path.Combine(_tempRoot, "CliCompatMod");
        WriteAbout(modRoot, "test.clicompat", "CLI Compat Mod");
        WriteFile(modRoot, "Defs/Items.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef>
                <defName>CliMod_Item</defName>
                <label>item</label>
              </ThingDef>
            </Defs>
            """);
        WriteFile(modRoot, "Patches/Optional.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Patch>
              <Operation Class="PatchOperationFindMod">
                <mods><li>Royalty</li></mods>
                <match Class="PatchOperationAdd">
                  <xpath>Defs/ThingDef[defName="MissingInRoyalty"]/comps</xpath>
                  <success>Always</success>
                  <value><li><compClass>X</compClass></li></value>
                </match>
              </Operation>
            </Patch>
            """);

        // Normal run with --json: 0 errors, 1 warning deduplicated across all-dlc and custom-dlc -> exit 0
        var (exitCode, output) = Cli.Run(home, "compat", modRoot, "--profiles", "core-only,all-dlc,custom-dlc", "--json");
        Assert.That(exitCode, Is.EqualTo(0), output);

        using var doc = JsonDocument.Parse(output);
        var root = doc.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("command").GetString(), Is.EqualTo("compat"));
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("package_id").GetString(), Is.EqualTo("test.clicompat"));
            Assert.That(root.GetProperty("profile_count").GetInt32(), Is.EqualTo(3));
            Assert.That(root.GetProperty("error_count").GetInt32(), Is.EqualTo(0));
            Assert.That(root.GetProperty("warning_count").GetInt32(), Is.EqualTo(1));

            var profiles = root.GetProperty("profiles");
            Assert.That(profiles.GetArrayLength(), Is.EqualTo(3));

            var issues = root.GetProperty("issues");
            Assert.That(issues.GetArrayLength(), Is.EqualTo(1));
            Assert.That(issues[0].GetProperty("code").GetString(), Is.EqualTo("patch_silent_noop"));
            var affectedProfiles = issues[0].GetProperty("profiles").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.That(affectedProfiles, Is.EqualTo(new[] { "all-dlc", "custom-dlc" }));
        }

        // Strict run with --json: fails with exit 1 due to the warning
        var (strictExit, strictOutput) = Cli.Run(home, "compat", modRoot, "--profiles", "core-only,all-dlc", "--strict", "--json");
        using var strictDoc = JsonDocument.Parse(strictOutput);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(strictExit, Is.EqualTo(1));
            Assert.That(strictDoc.RootElement.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(strictDoc.RootElement.GetProperty("error").GetString(), Does.Contain("--strict"));
        }
    }

    [Test]
    public void Static_harmony_checks_and_conflicts_scope_to_profile_active_mods()
    {
        var harmonyDll = CompileAssembly("0Harmony", """
            using System;
            namespace HarmonyLib
            {
                [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
                public class HarmonyPatch : Attribute
                {
                    public HarmonyPatch(Type declaringType, string methodName) { }
                }
            }
            """);

        var gameDll = CompileAssembly("Assembly-CSharp", """
            namespace RimWorld
            {
                public class TargetActor
                {
                    public int Compute(int x) => x + 1;
                }
            }
            """);

        var targetModDll = CompileAssembly("CompatTargetMod", """
            using HarmonyLib;
            using RimWorld;
            namespace CompatTarget
            {
                [HarmonyPatch(typeof(TargetActor), nameof(TargetActor.Compute))]
                public static class TargetPatch
                {
                    public static void Postfix(ref int __result) { __result += 10; }
                }
            }
            """, references: [harmonyDll, gameDll]);

        var rivalModDll = CompileAssembly("RivalMod", """
            using HarmonyLib;
            using RimWorld;
            namespace Rival
            {
                [HarmonyPatch(typeof(TargetActor), nameof(TargetActor.Compute))]
                public static class RivalPatch
                {
                    public static bool Prefix(ref int __result) { __result = 0; return false; }
                }
            }
            """, references: [harmonyDll, gameDll]);

        var symbolsDbPath = Path.Combine(_tempRoot, "symbols.db");
        using (var db = SymbolGraphSchema.Open(symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(db);
            IlIndexer.IndexAssembly(gameDll, db);
        }

        var modsDbPath = Path.Combine(_tempRoot, "mods-symbols.db");
        using (var modsDb = SymbolGraphSchema.Open(modsDbPath))
        {
            SymbolGraphSchema.Initialize(modsDb);
            IlIndexer.IndexAssembly(
                rivalModDll,
                modsDb,
                additionalSearchDirs: [Path.GetDirectoryName(gameDll)!, Path.GetDirectoryName(rivalModDll)!],
                modPackageId: "rival.mod");
        }

        var sourceIndex = new SourceIndexHandle("test-build", symbolsDbPath, _tempRoot, modsDbPath, null);

        var modRoot = Path.Combine(_tempRoot, "HarmonyCompatMod");
        WriteAbout(modRoot, "test.harmonycompat", "Harmony Compat Mod");
        var modAssembliesDir = Path.Combine(modRoot, "1.7", "Assemblies");
        Directory.CreateDirectory(modAssembliesDir);
        File.Copy(targetModDll, Path.Combine(modAssembliesDir, Path.GetFileName(targetModDll)));

        var config = new SubcoreConfig
        {
            Profiles = new Dictionary<string, ProfileConfig>
            {
                ["with-rival"] = new ProfileConfig { Mods = [ModCompatService.HarmonyPackageId, "rival.mod"] },
            },
        };

        var report = ModCompatService.Analyze(modRoot, new ModCompatOptions(
            Profiles: ["core-only", "harmony", "with-rival"],
            Config: config,
            SourceIndex: sourceIndex));

        var byName = report.Profiles.ToDictionary(p => p.Profile, StringComparer.OrdinalIgnoreCase);
        var formatted = ModCompatService.FormatReport(report);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True);
            Assert.That(byName["core-only"].HarmonyChecked, Is.True);
            Assert.That(byName["core-only"].HarmonyPatchCount, Is.EqualTo(1));
            Assert.That(byName["core-only"].HarmonyConflictCount, Is.EqualTo(0));

            Assert.That(byName["harmony"].HarmonyChecked, Is.True);
            Assert.That(byName["harmony"].HarmonyConflictCount, Is.EqualTo(0));

            Assert.That(byName["with-rival"].HarmonyChecked, Is.True);
            Assert.That(byName["with-rival"].HarmonyConflictCount, Is.EqualTo(1));

            var conflict = report.Issues.Single(i => i.Area == "harmony" && i.Code == "harmony_high_risk_conflict");
            Assert.That(conflict.Profiles, Is.EqualTo(new[] { "with-rival" }));
            Assert.That(conflict.Message, Does.Contain("rival.mod").And.Contain("TargetActor.Compute"));
            Assert.That(formatted, Does.Contain("warn (1)"));
        }
    }

    [Test]
    public void LoadFolders_rejects_drive_rooted_drive_relative_and_symlink_traversal()
    {
        var modRoot = Path.Combine(_tempRoot, "TraversalMod");
        var outsideDir = Path.Combine(_tempRoot, "OutsideTarget");
        Directory.CreateDirectory(outsideDir);
        WriteAbout(modRoot, "test.traversal", "Traversal Mod");
        Directory.CreateDirectory(Path.Combine(modRoot, "Common"));

        var symlinkCreated = false;
        var symlinkPath = Path.Combine(modRoot, "LinkedOut");
        try
        {
            Directory.CreateSymbolicLink(symlinkPath, outsideDir);
            symlinkCreated = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // Symlink creation may require elevation on Windows; still test textual path escapes.
        }

        var symlinkEntry = symlinkCreated ? "\n    <li>LinkedOut</li>" : string.Empty;
        WriteFile(modRoot, "LoadFolders.xml", $"""
            <?xml version="1.0" encoding="utf-8"?>
            <loadFolders>
              <v1.7>
                <li>/</li>
                <li>Common</li>
                <li>C:\Windows\System32</li>
                <li>D:OtherMod</li>
                <li>/etc/passwd</li>
                <li>\\server\share</li>
                <li>../OutsideTarget</li>{symlinkEntry}
              </v1.7>
            </loadFolders>
            """);

        var compatReport = ModCompatService.Analyze(modRoot, new ModCompatOptions(Profiles: ["core-only"]));
        var lintReport = ModLinter.Lint(modRoot);

        var compatTraversals = compatReport.Issues.Where(i => i.Code == "load_folder_traversal").ToList();
        var lintTraversals = lintReport.Issues.Where(i => i.Code == "load_folder_traversal").ToList();
        var expectedCount = symlinkCreated ? 6 : 5;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(compatReport.Ok, Is.False);
            Assert.That(compatTraversals, Has.Count.EqualTo(expectedCount), () => ModCompatService.FormatReport(compatReport));
            Assert.That(compatTraversals.Select(i => i.Message), Has.One.Contains(@"C:\Windows\System32"));
            Assert.That(compatTraversals.Select(i => i.Message), Has.One.Contains("D:OtherMod"));
            Assert.That(compatTraversals.Select(i => i.Message), Has.One.Contains("/etc/passwd"));
            Assert.That(compatTraversals.Select(i => i.Message), Has.One.Contains(@"\\server\share"));
            Assert.That(compatTraversals.Select(i => i.Message), Has.One.Contains("../OutsideTarget"));
            Assert.That(compatReport.Profiles.Single().ActiveFolders, Is.EqualTo(new[] { "/", "Common" }));

            Assert.That(lintReport.Ok, Is.False);
            Assert.That(lintTraversals, Has.Count.EqualTo(expectedCount), () => ModLinter.FormatReport(lintReport));
            Assert.That(lintTraversals.Select(i => i.Message), Has.One.Contains(@"C:\Windows\System32"));
            Assert.That(lintTraversals.Select(i => i.Message), Has.One.Contains("D:OtherMod"));

            if (symlinkCreated)
            {
                Assert.That(compatTraversals.Select(i => i.Message), Has.One.Contains("LinkedOut"));
                Assert.That(lintTraversals.Select(i => i.Message), Has.One.Contains("LinkedOut"));
            }
        }
    }

    private string CompileAssembly(
        string assemblyName,
        string sourceCode,
        IEnumerable<string>? references = null)
    {
        var projectDir = Path.Combine(_tempRoot, "build-" + assemblyName);
        Directory.CreateDirectory(projectDir);

        var refXml = string.Empty;
        if (references is not null)
        {
            var items = string.Join(
                Environment.NewLine,
                references.Select(r => $"    <Reference Include=\"{Path.GetFileNameWithoutExtension(r)}\"><HintPath>{r}</HintPath></Reference>"));
            refXml = $"  <ItemGroup>{Environment.NewLine}{items}{Environment.NewLine}  </ItemGroup>{Environment.NewLine}";
        }

        var csproj = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>{assemblyName}</AssemblyName>
                <ImplicitUsings>disable</ImplicitUsings>
                <Nullable>disable</Nullable>
              </PropertyGroup>
            {refXml}</Project>
            """;

        File.WriteAllText(Path.Combine(projectDir, $"{assemblyName}.csproj"), csproj);
        File.WriteAllText(Path.Combine(projectDir, "Code.cs"), sourceCode);

        var psi = new ProcessStartInfo("dotnet", $"build {assemblyName}.csproj -c Release --nologo -v q")
        {
            WorkingDirectory = projectDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();

        Assert.That(proc.ExitCode, Is.EqualTo(0), $"dotnet build failed for {assemblyName}:{Environment.NewLine}{stdout}{Environment.NewLine}{stderr}");
        return Path.Combine(projectDir, "bin", "Release", "net10.0", $"{assemblyName}.dll");
    }

    private static void WriteAbout(string modRoot, string packageId, string name)
    {
        WriteFile(modRoot, "About/About.xml", $"""
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>{packageId}</packageId>
              <name>{name}</name>
              <author>TestAuthor</author>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
              <description>Test mod.</description>
            </ModMetaData>
            """);
    }

    private static void WriteFile(string root, string relPath, string content)
    {
        var full = Path.Combine(root, relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private static RawDefRow MakeBaseDef(
        string modPackageId,
        string modName,
        string defType,
        string? defName,
        string? xmlName,
        bool isAbstract = false)
    {
        var attrs = new List<string>();
        if (!string.IsNullOrWhiteSpace(xmlName))
            attrs.Add($"Name=\"{xmlName}\"");
        if (isAbstract)
            attrs.Add("Abstract=\"True\"");
        var attrStr = attrs.Count > 0 ? " " + string.Join(' ', attrs) : string.Empty;
        var defNameXml = !string.IsNullOrWhiteSpace(defName) ? $"<defName>{defName}</defName>" : string.Empty;
        var rawXml = $"<{defType}{attrStr}>{defNameXml}</{defType}>";

        return new RawDefRow(
            Key: $"{modPackageId}|Defs/Base.xml|1|{defType}|{defName ?? xmlName ?? "0"}",
            DefType: defType,
            DefName: defName,
            XmlName: xmlName,
            ParentName: null,
            IsAbstract: isAbstract,
            ClassAttr: null,
            MayRequire: null,
            MayRequireAnyOf: null,
            Label: null,
            ModPackageId: modPackageId,
            ModName: modName,
            SourceFile: "Defs/Base.xml",
            FullFilePath: "Defs/Base.xml",
            StartLine: 1,
            EndLine: 1,
            RawXml: rawXml);
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var idx = 0;
        while ((idx = text.IndexOf(value, idx, StringComparison.Ordinal)) >= 0)
        {
            count++;
            idx += value.Length;
        }
        return count;
    }
}
