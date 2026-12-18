using System.CommandLine;
using System.Text.Json;
using System.Xml.Linq;
using NUnit.Framework;
using Subcore.Cli.Commands;
using Subcore.Core;
using Subcore.Core.Lint;

namespace Subcore.Tests;

[NonParallelizable]
public class SemanticLintTests
{
    private static readonly string[] RoslynRuleCodes =
    [
        "per_tick_allocation",
        "missing_expose_data_field",
        "defof_missing_init",
        "defof_non_static_field",
        "harmony_non_static_patch",
        "harmony_parameterless_patchall",
        "harmony_invalid_instance_param",
        "hardcoded_ui_string",
    ];

    private string _tempRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _tempRoot = Directory.CreateTempSubdirectory("subcore-semantic-lint-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [TestCase("XmlOnly")]
    [TestCase("CSharp")]
    [TestCase("Harmony")]
    [TestCase("MultiProject")]
    [TestCase("Storyteller")]
    public void All_five_clean_fixtures_have_zero_errors_and_zero_roslyn_false_positives(string fixtureName)
    {
        var modRoot = Path.Combine(Repo.Fixtures, fixtureName);
        var report = ModLinter.Lint(modRoot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True, () => ModLinter.FormatReport(report));
            Assert.That(report.ErrorCount, Is.EqualTo(0), () => ModLinter.FormatReport(report));
            Assert.That(report.Issues.Where(i => RoslynRuleCodes.Contains(i.Code)), Is.Empty, () => ModLinter.FormatReport(report));
            Assert.That(
                report.Issues.Where(i => i.Area is "csharp" or "performance" or "harmony" or "translations"),
                Is.Empty,
                () => ModLinter.FormatReport(report));
        }
    }

    [Test]
    public void Eval_perf_antipattern_triggers_per_tick_allocation()
    {
        var evalMod = Path.Combine(Repo.Root, "evals", "repos", "perf-antipattern");
        var report = ModLinter.Lint(evalMod);

        var perfIssues = report.Issues.Where(i => i.Code == "per_tick_allocation").ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(perfIssues, Has.Count.GreaterThanOrEqualTo(1), () => ModLinter.FormatReport(report));
            Assert.That(perfIssues[0].Area, Is.EqualTo("performance"));
            Assert.That(perfIssues[0].File, Is.EqualTo("Source/PerfAntipattern/Comp_AreaScanner.cs"));
            Assert.That(perfIssues[0].Line, Is.GreaterThan(0));
            Assert.That(perfIssues[0].FixHint, Is.Not.Null.And.Not.Empty);
        }
    }

    [Test]
    public void Per_tick_allocations_detected_in_tick_methods_and_ignored_when_guarded_or_excluded()
    {
        var modRoot = CreateValidMod("PerTickMod");
        WriteFile(modRoot, "Source/PerTickMod/BadTickers.cs", """
            using System.Collections.Generic;
            using System.Linq;
            using Verse;

            namespace PerTickMod;

            public class BadComp : ThingComp
            {
                private string prefix = "item_";

                public override void CompTick()
                {
                    var filtered = parent.Map.listerThings.AllThings.Where(t => t.Spawned).ToList();
                    var mapped = filtered.Select(t => t.def).ToArray();
                    var ordered = filtered.OrderBy(t => t.thingIDNumber);
                    var scratch = new List<Thing>();
                    List<int> implicitList = new();
                    var label = prefix + parent.thingIDNumber;
                    var combined = "";
                    combined += "x";
                }

                public void Tick()
                {
                    var items = new List<string>();
                }

                public void TickRare()
                {
                    var arr = new int[0].ToArray();
                }

                public void MapComponentTick()
                {
                    var list = new int[0].ToList();
                }

                public void GameComponentTick()
                {
                    var list = new int[0].Where(x => x > 0);
                }

                public void WorldComponentTick()
                {
                    var list = new int[0].Select(x => x);
                }
            }

            public class CleanComp : ThingComp
            {
                public override void CompTick()
                {
                    if (parent.IsHashIntervalTick(250))
                    {
                        var okList = new List<Thing>();
                        var okLinq = okList.Where(t => t != null).ToList();
                    }

                    // Compile-time constant string concatenation does not allocate at runtime.
                    const string constMsg = "hello" + " world";
                    var folded = "const_" + "folded";
                }

                public void Tick()
                {
                    if (!parent.Spawned || !parent.IsHashIntervalTick(60))
                        return;

                    var throttled = new List<int>().OrderBy(x => x).ToArray();
                }

                public void NotATickMethod()
                {
                    var fine = new List<int>().Where(x => x > 0).ToList();
                }
            }
            """);

        WriteFile(modRoot, "Source/PerTickMod/bin/Release/Generated.cs", """
            public class BinClass { public void Tick() { var x = new System.Collections.Generic.List<int>(); } }
            """);
        WriteFile(modRoot, "Source/PerTickMod/obj/Debug/Generated.cs", """
            public class ObjClass { public void Tick() { var x = new System.Collections.Generic.List<int>(); } }
            """);
        WriteFile(modRoot, "Source/Tests/TickTests.cs", """
            public class TestClass { public void Tick() { var x = new System.Collections.Generic.List<int>(); } }
            """);

        var report = ModLinter.Lint(modRoot);
        var perfIssues = report.Issues.Where(i => i.Code == "per_tick_allocation").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(perfIssues.All(i => i.File == "Source/PerTickMod/BadTickers.cs"), Is.True, () => ModLinter.FormatReport(report));
            Assert.That(perfIssues.Any(i => i.Message.Contains("CompTick()")), Is.True);
            Assert.That(perfIssues.Any(i => i.Message.Contains("Tick()")), Is.True);
            Assert.That(perfIssues.Any(i => i.Message.Contains("TickRare()")), Is.True);
            Assert.That(perfIssues.Any(i => i.Message.Contains("MapComponentTick()")), Is.True);
            Assert.That(perfIssues.Any(i => i.Message.Contains("GameComponentTick()")), Is.True);
            Assert.That(perfIssues.Any(i => i.Message.Contains("WorldComponentTick()")), Is.True);
            Assert.That(perfIssues.All(i => i.Line < 50), Is.True, () => ModLinter.FormatReport(report));
        }
    }

    [Test]
    public void Missing_expose_data_field_detects_unscribed_mutable_fields_only()
    {
        var modRoot = CreateValidMod("ExposeMod");
        WriteFile(modRoot, "Source/ExposeMod/SaveData.cs", """
            using Verse;

            namespace ExposeMod;

            public class MySaveData : IExposable
            {
                private int scribedCount;
                private int forgottenCount;
                private static int staticCache;
                private readonly int readonlyId = 42;
                private const int ConstVersion = 1;

                [Unsaved]
                private string runtimeCache = "";

                public void ExposeData()
                {
                    Scribe_Values.Look(ref scribedCount, "scribedCount");
                }
            }

            public class MySettings : ModSettings
            {
                public bool enabled;
                public float missedMultiplier = 1f;

                public override void ExposeData()
                {
                    base.ExposeData();
                    Scribe_Values.Look(ref this.enabled, "enabled");
                }
            }

            public class PlainHelper
            {
                public int notExposable;
            }
            """);

        var report = ModLinter.Lint(modRoot);
        var exposeIssues = report.Issues.Where(i => i.Code == "missing_expose_data_field").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exposeIssues, Has.Count.EqualTo(2), () => ModLinter.FormatReport(report));
            Assert.That(exposeIssues.Select(i => i.Message), Has.One.Contains("forgottenCount").And.One.Contains("missedMultiplier"));
            Assert.That(exposeIssues.All(i => i.Severity == LintSeverity.Warning && i.Area == "csharp"), Is.True);
        }
    }

    [Test]
    public void DefOf_hygiene_flags_missing_init_and_non_static_fields_while_allowing_valid_defof()
    {
        var modRoot = CreateValidMod("DefOfMod");
        WriteFile(modRoot, "Source/DefOfMod/Defs.cs", """
            using RimWorld;
            using Verse;

            namespace DefOfMod;

            [DefOf]
            public class BrokenDefOf
            {
                public ThingDef? InstanceField;
                public static ThingDef? StaticField;
            }

            [DefOf]
            public static class MissingInitCallDefOf
            {
                public static ThingDef? SomeDef;

                static MissingInitCallDefOf()
                {
                }
            }

            [DefOf]
            public static class CleanDefOf
            {
                public static ThingDef? GoodDef;
                public const string Tag = "ok";

                static CleanDefOf()
                {
                    DefOfHelper.EnsureInitializedInCtor(typeof(CleanDefOf));
                }
            }
            """);

        var report = ModLinter.Lint(modRoot);
        var missingInit = report.Issues.Where(i => i.Code == "defof_missing_init").ToList();
        var nonStatic = report.Issues.Where(i => i.Code == "defof_non_static_field").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(missingInit, Has.Count.EqualTo(2), () => ModLinter.FormatReport(report));
            Assert.That(missingInit.Select(i => i.Message), Has.One.Contains("BrokenDefOf").And.One.Contains("MissingInitCallDefOf"));
            Assert.That(missingInit.Select(i => i.Message), Has.None.Contains("CleanDefOf"));

            Assert.That(nonStatic, Has.Count.EqualTo(1), () => ModLinter.FormatReport(report));
            Assert.That(nonStatic[0].Message, Does.Contain("InstanceField"));
            Assert.That(nonStatic[0].Area, Is.EqualTo("csharp"));
        }
    }

    [Test]
    public void Harmony3_footguns_flagged_and_valid_harmony3_patterns_clean()
    {
        var modRoot = CreateValidMod("HarmonyMod");
        WriteFile(modRoot, "Source/HarmonyMod/Patches.cs", """
            using System.Reflection;
            using HarmonyLib;
            using Verse;

            namespace HarmonyMod;

            public class Bootstrap
            {
                public void BadInit()
                {
                    var h = new Harmony("test.harmony");
                    h.PatchAll();
                }

                public void GoodInit()
                {
                    new Harmony("test.harmony").PatchAll(typeof(Bootstrap).Assembly);
                }
            }

            [HarmonyPatch(typeof(Pawn), "Tick")]
            public class BadPatch
            {
                public void Prefix(ref MethodBase __originalMethod, ref Pawn __instance)
                {
                }

                public void Postfix(ref object[] __args)
                {
                }
            }

            [HarmonyPatch(typeof(IntVec3), "ToString")]
            public static class GoodPatch
            {
                public static bool Prefix(ref IntVec3 __instance, MethodBase __originalMethod, out bool __state)
                {
                    __state = true;
                    return true;
                }

                public static void Postfix(ref string __result, bool __state)
                {
                }
            }
            """);

        var report = ModLinter.Lint(modRoot);
        var nonStatic = report.Issues.Where(i => i.Code == "harmony_non_static_patch").ToList();
        var patchAll = report.Issues.Where(i => i.Code == "harmony_parameterless_patchall").ToList();
        var invalidParam = report.Issues.Where(i => i.Code == "harmony_invalid_instance_param").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(nonStatic, Has.Count.EqualTo(2), () => ModLinter.FormatReport(report));
            Assert.That(nonStatic.All(i => i.Area == "harmony" && i.Severity == LintSeverity.Error), Is.True);

            Assert.That(patchAll, Has.Count.EqualTo(1), () => ModLinter.FormatReport(report));
            Assert.That(patchAll[0].Area, Is.EqualTo("harmony"));

            Assert.That(invalidParam, Has.Count.EqualTo(3), () => ModLinter.FormatReport(report));
            Assert.That(invalidParam.Select(i => i.Message),
                Has.One.Contains("__originalMethod").And.One.Contains("__args").And.One.Contains("__instance"));
            Assert.That(invalidParam.Select(i => i.Message), Has.None.Contains("GoodPatch"));
        }
    }

    [Test]
    public void Hardcoded_ui_strings_flagged_while_translated_and_short_literals_ignored()
    {
        var modRoot = CreateValidMod("UiMod");
        WriteFile(modRoot, "Source/UiMod/UiCalls.cs", """
            using System;
            using RimWorld;
            using UnityEngine;
            using Verse;

            namespace UiMod;

            public static class UiCalls
            {
                public static void Bad(Rect rect, LetterDef def)
                {
                    Messages.Message("Enemy raid spotted", MessageTypeDefOf.NeutralEvent);
                    Widgets.ButtonText(rect, "Confirm Action");
                    _ = new FloatMenuOption("Open Settings", () => { });
                    Find.LetterStack.ReceiveLetter("Alert Title", "Alert Body Text", def);
                }

                public static void Clean(Rect rect, LetterDef def)
                {
                    Messages.Message("UiMod_RaidSpotted".Translate(), MessageTypeDefOf.NeutralEvent);
                    Widgets.ButtonText(rect, "OK");
                    Widgets.ButtonText(rect, "12345");
                    Widgets.ButtonText(rect, "UiMod_Confirm".Translate());
                    _ = new FloatMenuOption("UiMod_Settings".Translate(), () => { });
                    Find.LetterStack.ReceiveLetter("UiMod_Title".Translate(), "UiMod_Body".Translate(), def);
                    Log.Message("Plain debug log message");
                }
            }
            """);
        WriteFile(modRoot, "1.7/Languages/English/Keyed/Keys.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <LanguageData>
              <UiMod_RaidSpotted>Enemy raid spotted</UiMod_RaidSpotted>
              <UiMod_Confirm>Confirm</UiMod_Confirm>
              <UiMod_Settings>Settings</UiMod_Settings>
              <UiMod_Title>Title</UiMod_Title>
              <UiMod_Body>Body</UiMod_Body>
            </LanguageData>
            """);

        var report = ModLinter.Lint(modRoot);
        var uiIssues = report.Issues.Where(i => i.Code == "hardcoded_ui_string").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(uiIssues, Has.Count.EqualTo(4), () => ModLinter.FormatReport(report));
            Assert.That(uiIssues.All(i => i.Area == "translations" && i.Severity == LintSeverity.Warning), Is.True);
            Assert.That(uiIssues.Select(i => i.Message),
                Has.One.Contains("Messages.Message")
                .And.One.Contains("Widgets.ButtonText")
                .And.One.Contains("FloatMenuOption")
                .And.One.Contains("ReceiveLetter"));
        }

        var formattedLines = ModLinter.FormatReport(report).Split('\n');
        var diagLines = formattedLines.Where(l => l.StartsWith("  WARN ", StringComparison.Ordinal) || l.StartsWith("  ERROR ", StringComparison.Ordinal)).ToList();
        Assert.That(diagLines, Has.Count.EqualTo(4));
        foreach (var line in diagLines)
        {
            Assert.That(line, Does.Match(@"^  (ERROR|WARN) [a-z0-9_]+ \([^:]+:\d+\): .+\. Fix: .+$"));
        }
    }

    [Test]
    public void Lint_fix_applies_all_safe_fixes_preserves_bin_obj_and_is_idempotent()
    {
        var modRoot = Path.Combine(_tempRoot, "FixableMod");
        WriteFile(modRoot, "About/About.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>tester.fixablemod</packageId>
              <name>Fixable Mod</name>
              <author>Tester</author>
              <supportedVersions>
                <li>1.6</li>
              </supportedVersions>
              <description>A mod missing 1.7 metadata, LoadFolders v1.7, and a translation key.</description>
            </ModMetaData>
            """);
        WriteFile(modRoot, "LoadFolders.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <loadFolders>
              <v1.6>
                <li>/</li>
              </v1.6>
            </loadFolders>
            """);
        WriteFile(modRoot, "1.7/Assemblies/FixableMod.dll", "fake-dll");
        WriteFile(modRoot, "1.7/Assemblies/FixableMod.pdb", "fake-pdb");
        WriteFile(modRoot, "Source/FixableMod/bin/Release/FixableMod.pdb", "keep-bin-pdb");
        WriteFile(modRoot, "Source/FixableMod/obj/Release/FixableMod.pdb", "keep-obj-pdb");
        WriteFile(modRoot, "Languages/English/Keyed/Existing.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <LanguageData>
              <FixableMod_Existing>Already here</FixableMod_Existing>
            </LanguageData>
            """);
        WriteFile(modRoot, "Source/FixableMod/Mod.cs", """
            using Verse;

            namespace FixableMod;

            public static class Mod
            {
                public static void Init()
                {
                    _ = "FixableMod_Existing".Translate();
                    _ = "FixableMod_MissingGreeting".Translate();
                    _ = "not a valid xml key!".Translate();
                }
            }
            """);

        var cliRes = InvokeLintCli("lint", modRoot, "--fix", "--json");
        Assert.That(cliRes.ExitCode, Is.EqualTo(0), cliRes.StdOut + cliRes.StdErr);

        var json = JsonDocument.Parse(cliRes.StdOut).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(json.GetProperty("command").GetString(), Is.EqualTo("lint"));
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("initial_error_count").GetInt32(), Is.EqualTo(1));
            Assert.That(json.GetProperty("error_count").GetInt32(), Is.EqualTo(0));
            Assert.That(json.GetProperty("initial_warning_count").GetInt32(), Is.GreaterThan(json.GetProperty("warning_count").GetInt32()));
            Assert.That(json.GetProperty("applied_fix_count").GetInt32(), Is.EqualTo(4));
        }

        var aboutDoc = XDocument.Load(Path.Combine(modRoot, "About", "About.xml"));
        var versions = aboutDoc.Root!.Element("supportedVersions")!.Elements("li").Select(e => e.Value.Trim()).ToList();
        Assert.That(versions, Does.Contain("1.6").And.Contain("1.7"));

        var loadFoldersDoc = XDocument.Load(Path.Combine(modRoot, "LoadFolders.xml"));
        var v17 = loadFoldersDoc.Root!.Element("v1.7");
        Assert.That(v17, Is.Not.Null);
        Assert.That(v17!.Elements("li").Select(e => e.Value.Trim()), Does.Contain("1.7"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(File.Exists(Path.Combine(modRoot, "1.7", "Assemblies", "FixableMod.pdb")), Is.False);
            Assert.That(File.Exists(Path.Combine(modRoot, "1.7", "Assemblies", "FixableMod.dll")), Is.True);
            Assert.That(File.Exists(Path.Combine(modRoot, "Source", "FixableMod", "bin", "Release", "FixableMod.pdb")), Is.True);
            Assert.That(File.Exists(Path.Combine(modRoot, "Source", "FixableMod", "obj", "Release", "FixableMod.pdb")), Is.True);
        }

        var autoGenPath = Path.Combine(modRoot, "1.7", "Languages", "English", "Keyed", "AutoGenerated.xml");
        Assert.That(File.Exists(autoGenPath), Is.True);
        var autoGenDoc = XDocument.Load(autoGenPath);
        var scaffoldedKeys = autoGenDoc.Root!.Elements().Select(e => e.Name.LocalName).ToList();
        Assert.That(scaffoldedKeys, Is.EqualTo(new[] { "FixableMod_MissingGreeting" }));

        var secondRun = ModLintFixer.Fix(modRoot);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(secondRun.AppliedFixes, Is.Empty);
            Assert.That(secondRun.RemainingReport.Ok, Is.True);
            Assert.That(secondRun.RemainingReport.ErrorCount, Is.EqualTo(0));
            Assert.That(secondRun.RemainingReport.Issues.Any(i => i.Code == "missing_supported_version_1_7"), Is.False);
            Assert.That(secondRun.RemainingReport.Issues.Any(i => i.Code == "missing_v1_7_load_folder"), Is.False);
            Assert.That(secondRun.RemainingReport.Issues.Any(i => i.Code == "debug_symbol_file"), Is.False);
            Assert.That(secondRun.RemainingReport.Issues.Any(i => i.Message.Contains("FixableMod_MissingGreeting")), Is.False);
        }
    }

    [Test]
    public void Lint_fix_text_mode_and_only_filter_report_delta()
    {
        var modRoot = Path.Combine(_tempRoot, "TextFixMod");
        WriteFile(modRoot, "About/About.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>tester.textfix</packageId>
              <name>Text Fix Mod</name>
              <author>Tester</author>
              <supportedVersions>
                <li>1.6</li>
              </supportedVersions>
              <description>Clean description.</description>
            </ModMetaData>
            """);
        WriteFile(modRoot, "1.7/Assemblies/TextFixMod.pdb", "pdb");

        var res = InvokeLintCli("lint", modRoot, "--only", "about", "--fix");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(res.ExitCode, Is.EqualTo(0), res.StdOut + res.StdErr);
            Assert.That(res.StdOut, Does.Contain("Applied 1 auto-fix(es):"));
            Assert.That(res.StdOut, Does.Contain("Delta: errors 1 -> 0, warnings 0 -> 0"));
            Assert.That(res.StdOut, Does.Contain("Lint PASSED: tester.textfix"));
            Assert.That(File.Exists(Path.Combine(modRoot, "1.7", "Assemblies", "TextFixMod.pdb")), Is.True);
        }
    }

    [Test]
    public void Exposable_ThingComp_PostExposeData_and_MapComponent_detect_unscribed_fields()
    {
        var modRoot = CreateValidMod("ExposableTypesMod");
        WriteFile(modRoot, "Source/ExposableTypesMod/Comps.cs", """
            using Verse;

            namespace ExposableTypesMod;

            public class Comp_WithSave : ThingComp
            {
                private int savedCharge;
                private int forgottenCooldown;
                [Unsaved]
                private int cachedTick;

                public override void PostExposeData()
                {
                    base.PostExposeData();
                    Scribe_Values.Look(ref savedCharge, "savedCharge");
                }
            }

            public class Comp_WithoutSave : ThingComp
            {
                private int transientState;
            }

            public class TrackerMapComponent : MapComponent
            {
                private int trackedCount;
                private bool missedFlag;

                public TrackerMapComponent(Map map) : base(map) { }

                public override void ExposeData()
                {
                    base.ExposeData();
                    Scribe_Values.Look(ref trackedCount, "trackedCount");
                }
            }
            """);

        var report = ModLinter.Lint(modRoot);
        var exposeIssues = report.Issues.Where(i => i.Code == "missing_expose_data_field").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exposeIssues, Has.Count.EqualTo(2), () => ModLinter.FormatReport(report));
            Assert.That(
                exposeIssues.Select(i => i.Message),
                Has.One.Contains("forgottenCooldown").And.One.Contains("in PostExposeData()"));
            Assert.That(
                exposeIssues.Select(i => i.Message),
                Has.One.Contains("missedFlag").And.One.Contains("in ExposeData()"));
            Assert.That(exposeIssues.Select(i => i.Message), Has.None.Contains("transientState"));
        }
    }

    [TestCase("WorldComponent")]
    [TestCase("RimWorld.Planet.WorldComponent")]
    public void WorldComponent_unscribed_field_is_found_for_short_and_full_base_names(string baseName)
    {
        var modRoot = CreateValidMod("WorldComponentMod");
        WriteFile(modRoot, "Source/WorldComponentMod/Tracker.cs", $$"""
            using RimWorld.Planet;
            using Verse;

            namespace WorldComponentMod;

            public class Tracker : {{baseName}}
            {
                private int saved;
                private int forgotten;

                public Tracker(World world) : base(world) { }

                public override void ExposeData()
                {
                    Scribe_Values.Look(ref saved, "saved");
                }
            }
            """);

        var report = ModLinter.Lint(modRoot);

        Assert.That(
            report.Issues.Where(i => i.Code == "missing_expose_data_field").Select(i => i.Message),
            Has.Exactly(1).Contains("forgotten"),
            () => ModLinter.FormatReport(report));
    }

    [Test]
    public void Scoped_PatchAll_helper_does_not_suppress_real_harmony_PatchAll()
    {
        var modRoot = CreateValidMod("ScopedPatchAllMod");
        WriteFile(modRoot, "Source/ScopedPatchAllMod/PatchSetup.cs", """
            using HarmonyLib;

            namespace ScopedPatchAllMod;

            public class PatchHelper
            {
                public static void PatchAll()
                {
                    var h = new Harmony("scoped.good");
                    h.PatchAll(typeof(PatchHelper).Assembly);
                }

                public static void RunStaticHelper()
                {
                    PatchAll();
                }
            }

            public class InstancePatchHelper
            {
                public void PatchAll()
                {
                }

                public void RunInstanceHelper()
                {
                    PatchAll();
                    this.PatchAll();
                }
            }

            public class RealBugBootstrap
            {
                public void Init()
                {
                    PatchHelper.PatchAll();
                    var helper = new InstancePatchHelper();
                    helper.PatchAll();

                    var harmony = new Harmony("scoped.bad");
                    harmony.PatchAll();
                }
            }
            """);

        var report = ModLinter.Lint(modRoot);
        var patchAllIssues = report.Issues.Where(i => i.Code == "harmony_parameterless_patchall").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(patchAllIssues, Has.Count.EqualTo(1), () => ModLinter.FormatReport(report));
            Assert.That(patchAllIssues[0].Severity, Is.EqualTo(LintSeverity.Error));
            Assert.That(patchAllIssues[0].Area, Is.EqualTo("harmony"));
        }
    }

    [Test]
    public void TicksGame_modulo_guard_avoids_false_positive_while_CompTickRare_and_interpolated_strings_flagged()
    {
        var modRoot = CreateValidMod("TickThrottleMod");
        WriteFile(modRoot, "Source/TickThrottleMod/Tickers.cs", """
            using System.Collections.Generic;
            using Verse;

            namespace TickThrottleMod;

            public class ThrottledComp : ThingComp
            {
                public override void CompTick()
                {
                    if (Find.TickManager.TicksGame % 60 == 0)
                    {
                        var okList = new List<int>();
                        var okText = $"tick {parent.thingIDNumber}";
                    }

                    // Non-interpolated $"..." is folded at compile time.
                    var constText = $"constant";
                }

                public void Tick()
                {
                    if (Find.TickManager.TicksGame % 60 != 0)
                        return;

                    var okList = new List<string>();
                    var okText = $"throttled {okList.Count}";
                }
            }

            public class UnthrottledComp : ThingComp
            {
                public override void CompTickRare()
                {
                    var rareList = new List<int>();
                }

                public override void CompTick()
                {
                    var msg = $"tick {parent.thingIDNumber}";
                }
            }
            """);

        var report = ModLinter.Lint(modRoot);
        var perfIssues = report.Issues.Where(i => i.Code == "per_tick_allocation").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(perfIssues, Has.Count.EqualTo(2), () => ModLinter.FormatReport(report));
            Assert.That(perfIssues.Select(i => i.Message), Has.One.Contains("CompTickRare()"));
            Assert.That(perfIssues.Select(i => i.Message), Has.One.Contains("string interpolation").And.One.Contains("CompTick()"));
        }
    }

    [Test]
    public void Cross_namespace_same_simple_name_avoids_false_positives_and_false_negatives()
    {
        var modRoot = CreateValidMod("NamespaceCollisionMod");
        WriteFile(modRoot, "Source/NamespaceCollisionMod/Alpha.cs", """
            using HarmonyLib;
            using Verse;

            namespace NamespaceCollisionMod.Alpha;

            public class SharedBase : IExposable
            {
                public virtual void ExposeData()
                {
                }
            }

            public class PatchRunner : Harmony
            {
                public PatchRunner(string id) : base(id)
                {
                }
            }

            public class TargetType
            {
            }

            public class IntVec3
            {
            }
            """);

        WriteFile(modRoot, "Source/NamespaceCollisionMod/Beta.cs", """
            using HarmonyLib;

            namespace NamespaceCollisionMod.Beta;

            public class SharedBase
            {
            }

            public class PlainChild : SharedBase
            {
                private int notExposableField;

                public void ExposeData()
                {
                }
            }

            public class PatchRunner
            {
                public void PatchAll()
                {
                }
            }

            public class NonHarmonyCaller
            {
                public void Run()
                {
                    var runner = new PatchRunner();
                    runner.PatchAll();
                    new PatchRunner().PatchAll();
                }
            }

            public struct TargetType
            {
            }

            [HarmonyPatch(typeof(TargetType), "Run")]
            public static class StructTargetPatch
            {
                public static void Prefix(ref TargetType __instance)
                {
                }
            }
            """);

        WriteFile(modRoot, "Source/NamespaceCollisionMod/Gamma.cs", """
            using HarmonyLib;
            using Verse;
            using AlphaBase = NamespaceCollisionMod.Alpha.SharedBase;
            using AlphaNs = NamespaceCollisionMod.Alpha;

            namespace NamespaceCollisionMod.Gamma;

            public class AliasedExposableChild : AlphaBase
            {
                private int missedAliasedField;

                public override void ExposeData()
                {
                    base.ExposeData();
                }
            }

            public class RealHarmonyCaller
            {
                public void Run()
                {
                    var runner = new AlphaNs.PatchRunner("gamma.harmony");
                    runner.PatchAll();
                }
            }

            [HarmonyPatch(typeof(AlphaNs.TargetType), "Run")]
            public static class RefTargetPatch
            {
                public static void Prefix(ref AlphaNs.TargetType __instance)
                {
                }
            }

            [HarmonyPatch(typeof(IntVec3), "ToString")]
            public static class VerseIntVec3Patch
            {
                public static void Prefix(ref IntVec3 __instance)
                {
                }
            }
            """);

        var report = ModLinter.Lint(modRoot);
        var exposeIssues = report.Issues.Where(i => i.Code == "missing_expose_data_field").ToList();
        var patchAllIssues = report.Issues.Where(i => i.Code == "harmony_parameterless_patchall").ToList();
        var instanceIssues = report.Issues.Where(i => i.Code == "harmony_invalid_instance_param").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exposeIssues, Has.Count.EqualTo(1), () => ModLinter.FormatReport(report));
            Assert.That(exposeIssues[0].Message, Does.Contain("missedAliasedField"));
            Assert.That(exposeIssues[0].Message, Does.Not.Contain("notExposableField"));

            Assert.That(patchAllIssues, Has.Count.EqualTo(1), () => ModLinter.FormatReport(report));
            Assert.That(patchAllIssues[0].File, Is.EqualTo("Source/NamespaceCollisionMod/Gamma.cs"));

            Assert.That(instanceIssues, Has.Count.EqualTo(1), () => ModLinter.FormatReport(report));
            Assert.That(instanceIssues[0].Message, Does.Contain("RefTargetPatch"));
            Assert.That(instanceIssues[0].Message, Does.Not.Contain("StructTargetPatch"));
            Assert.That(instanceIssues[0].Message, Does.Not.Contain("VerseIntVec3Patch"));
        }
    }

    [Test]
    public void Project_file_usings_resolve_base_classes_from_other_namespaces()
    {
        var modRoot = CreateValidMod("ProjectUsingsMod");
        WriteFile(modRoot, "Source/ProjectUsingsMod/ProjectUsingsMod.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <ItemGroup>
                <Using Include="ProjectUsingsMod.Core" />
                <Using Include="ProjectUsingsMod.Core.AliasedBase" Alias="ShortBase" />
              </ItemGroup>
            </Project>
            """);
        WriteFile(modRoot, "Source/ProjectUsingsMod/Bases.cs", """
            namespace ProjectUsingsMod.Core;

            public abstract class SavedBase : Verse.IExposable
            {
                public virtual void ExposeData() { }
            }

            public abstract class AliasedBase : Verse.IExposable
            {
                public virtual void ExposeData() { }
            }
            """);
        WriteFile(modRoot, "Source/ProjectUsingsMod/Derived.cs", """
            namespace ProjectUsingsMod.Features;

            public class Imported : SavedBase
            {
                private int missedImported;
                public override void ExposeData() { }
            }

            public class Aliased : ShortBase
            {
                private int missedAliased;
                public override void ExposeData() { }
            }
            """);

        var messages = ModLinter.Lint(modRoot).Issues
            .Where(i => i.Code == "missing_expose_data_field")
            .Select(i => i.Message)
            .ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(messages, Has.Some.Contains("missedImported"));
            Assert.That(messages, Has.Some.Contains("missedAliased"));
        }
    }

    [Test]
    public void Nested_base_classes_inherited_by_the_outer_class_are_resolved()
    {
        var modRoot = CreateValidMod("InheritedNestedMod");
        WriteFile(modRoot, "Source/InheritedNestedMod/Types.cs", """
            namespace InheritedNestedMod.Features
            {
                public class Holder : InheritedNestedMod.Core.HolderBase
                {
                    public class Saved : SavedBase
                    {
                        private int missedInherited;
                        public override void ExposeData() { }
                    }
                }

                public class Outside : Holder.SavedBase
                {
                    private int missedQualified;
                    public override void ExposeData() { }
                }
            }

            namespace InheritedNestedMod.Core
            {
                public class HolderBase
                {
                    public abstract class SavedBase : Verse.IExposable
                    {
                        public virtual void ExposeData() { }
                    }
                }
            }
            """);

        var messages = ModLinter.Lint(modRoot).Issues
            .Where(i => i.Code == "missing_expose_data_field")
            .Select(i => i.Message)
            .ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(messages, Has.Some.Contains("missedInherited"));
            Assert.That(messages, Has.Some.Contains("missedQualified"));
        }
    }

    [Test]
    public void Partial_and_nested_classes_resolve_bases_within_their_namespace_and_enclosing_types()
    {
        var modRoot = CreateValidMod("PartialNestedMod");
        WriteFile(modRoot, "Source/PartialNestedMod/PartA1.cs", """
            using Verse;

            namespace PartialNestedMod.Alpha;

            public partial class SplitData : IExposable
            {
                private int savedVal;
            }

            public partial class Outer
            {
                public class InnerBase : IExposable
                {
                    public virtual void ExposeData()
                    {
                    }
                }
            }
            """);

        WriteFile(modRoot, "Source/PartialNestedMod/PartA2.cs", """
            namespace PartialNestedMod.Alpha;

            public partial class SplitData
            {
                private int missedSplitField;

                public void ExposeData()
                {
                    Scribe_Values.Look(ref savedVal, "savedVal");
                }
            }

            public partial class Outer
            {
                public class NestedDerived : InnerBase
                {
                    private int missedNestedField;

                    public override void ExposeData()
                    {
                    }
                }
            }

            public class SiblingDerived : Outer.InnerBase
            {
                private int missedSiblingField;

                public override void ExposeData()
                {
                }
            }
            """);

        WriteFile(modRoot, "Source/PartialNestedMod/PartB.cs", """
            namespace PartialNestedMod.Beta;

            public partial class SplitData
            {
                private int ignoredSplitField;

                public void ExposeData()
                {
                }
            }

            public class Outer
            {
                public class InnerBase
                {
                }

                public class NestedDerived : InnerBase
                {
                    private int ignoredNestedField;

                    public void ExposeData()
                    {
                    }
                }
            }

            public class SiblingDerived : Outer.InnerBase
            {
                private int ignoredSiblingField;

                public void ExposeData()
                {
                }
            }
            """);

        var report = ModLinter.Lint(modRoot);
        var exposeIssues = report.Issues.Where(i => i.Code == "missing_expose_data_field").ToList();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exposeIssues, Has.Count.EqualTo(3), () => ModLinter.FormatReport(report));
            Assert.That(exposeIssues.Select(i => i.Message),
                Has.One.Contains("missedSplitField")
                .And.One.Contains("missedNestedField")
                .And.One.Contains("missedSiblingField"));
            Assert.That(exposeIssues.Select(i => i.File), Has.None.EqualTo("Source/PartialNestedMod/PartB.cs"));
        }
    }

    private string CreateValidMod(string name)
    {
        var modRoot = Path.Combine(_tempRoot, name);
        WriteFile(modRoot, "About/About.xml", $"""
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>tester.{name.ToLowerInvariant()}</packageId>
              <name>{name}</name>
              <author>Tester</author>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
              <description>Clean synthetic test mod.</description>
            </ModMetaData>
            """);
        WriteFile(modRoot, "LoadFolders.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <loadFolders>
              <v1.7>
                <li>1.7</li>
              </v1.7>
            </loadFolders>
            """);
        Directory.CreateDirectory(Path.Combine(modRoot, "1.7"));
        return modRoot;
    }

    private static void WriteFile(string root, string relPath, string content)
    {
        var full = Path.Combine(root, relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private static (int ExitCode, string StdOut, string StdErr) InvokeLintCli(params string[] args)
    {
        var root = new RootCommand("Test root");
        var globalOptions = typeof(LintCommand).Assembly.GetType("Subcore.Cli.GlobalOptions")
            ?? throw new InvalidOperationException("Could not locate Subcore.Cli.GlobalOptions.");
        globalOptions.GetMethod("AddTo")!.Invoke(null, [root]);
        root.Subcommands.Add(LintCommand.Create());

        var origOut = Console.Out;
        var origErr = Console.Error;
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();
        Console.SetOut(outWriter);
        Console.SetError(errWriter);

        try
        {
            var parseResult = root.Parse(args);
            try
            {
                var exitCode = parseResult.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
                return (exitCode, outWriter.ToString(), errWriter.ToString());
            }
            catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
            {
                var errJson = JsonSerializer.Serialize(new { ok = false, error = ex.Message });
                return (1, outWriter.GetStringBuilder().Length > 0 ? outWriter.ToString() : errJson, errWriter.ToString());
            }
        }
        finally
        {
            Console.SetOut(origOut);
            Console.SetError(origErr);
        }
    }
}
