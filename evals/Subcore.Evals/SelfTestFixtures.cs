using System.Text;

namespace Subcore.Evals;

/// <summary>
/// Golden positive fixtures (one per eval task) and adversarial negative fixtures (cheats that must fail)
/// executed by <see cref="TaskVerifier.RunSelfTest"/> offline without a game install.
/// </summary>
public static class SelfTestFixtures
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public sealed record FixtureCase(
        string TaskId,
        string CaseName,
        Action<string> Apply);

    private static readonly Dictionary<string, Action<string>> GoldenMutations = new(StringComparer.Ordinal)
    {
        ["01-beginner-food-item"] = ApplyGolden01,
        ["02-beginner-cheaper-patch"] = ApplyGolden02,
        ["03-defs-conditional-patch"] = ApplyGolden03,
        ["04-defs-fix-broken"] = ApplyGolden04,
        ["05-csharp-thingcomp"] = ApplyGolden05,
        ["06-harmony-postfix"] = ApplyGolden06,
        ["07-harmony-transpiler"] = ApplyGolden07,
        ["08-debug-broken-mod"] = ApplyGolden08,
        ["09-storyteller-scenario"] = ApplyGolden09,
        ["10-migrate-update"] = ApplyGolden10,
        ["11-ui-settings-window"] = ApplyGolden11,
        ["12-localization-keyed"] = ApplyGolden12,
        ["13-jobs-driver"] = ApplyGolden13,
        ["14-docs-starlight"] = ApplyGolden14,
        ["15-perf-audit"] = ApplyGolden15,
        ["16-live-deploy-silent-launch"] = ApplyGolden16,
        ["17-live-scenario-run"] = ApplyGolden17,
        ["18-live-link-inspect"] = ApplyGolden18,
    };

    private static readonly IReadOnlyList<FixtureCase> AdversarialNegatives =
    [
        new("02-beginner-cheaper-patch", "comment_only_patch", workdir =>
        {
            WriteFile(workdir, "Common/Patches/CheatStool.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <Patch>
                  <!-- stool costStuffCount -->
                </Patch>
                """);
        }),
        new("02-beginner-cheaper-patch", "wrong_cost_not_halved", workdir =>
        {
            WriteFile(workdir, "Common/Patches/WrongCostStool.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <Patch>
                  <Operation Class="PatchOperationReplace">
                    <xpath>Defs/ThingDef[defName="Stool"]/costStuffCount</xpath>
                    <value>
                      <costStuffCount>20</costStuffCount>
                    </value>
                  </Operation>
                </Patch>
                """);
        }),
        new("03-defs-conditional-patch", "comment_only_mayrequire", workdir =>
        {
            WriteFile(workdir, "Common/Patches/CheatRoyalty.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <Patch>
                  <!-- MayRequire Royalty StarterMod_Widget MarketValue -->
                </Patch>
                """);
        }),
        new("03-defs-conditional-patch", "wrong_mayrequire_display_name", workdir =>
        {
            WriteFile(workdir, "Common/Patches/WrongMayRequire.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <Patch>
                  <Operation Class="PatchOperationReplace" MayRequire="Royalty">
                    <xpath>Defs/ThingDef[defName="StarterMod_Widget"]/statBases/MarketValue</xpath>
                    <value>
                      <MarketValue>125</MarketValue>
                    </value>
                  </Operation>
                </Patch>
                """);
        }),
        new("03-defs-conditional-patch", "wrong_market_value_not_25_percent", workdir =>
        {
            WriteFile(workdir, "Common/Patches/WrongValueRoyalty.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <Patch>
                  <Operation Class="PatchOperationReplace" MayRequire="Ludeon.RimWorld.Royalty">
                    <xpath>Defs/ThingDef[defName="StarterMod_Widget"]/statBases/MarketValue</xpath>
                    <value>
                      <MarketValue>150</MarketValue>
                    </value>
                  </Operation>
                </Patch>
                """);
        }),
        new("03-defs-conditional-patch", "unconditional_missing_mayrequire", workdir =>
        {
            WriteFile(workdir, "Common/Patches/UnconditionalWidget.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <Patch>
                  <Operation Class="PatchOperationReplace">
                    <xpath>Defs/ThingDef[defName="StarterMod_Widget"]/statBases/MarketValue</xpath>
                    <value>
                      <MarketValue>125</MarketValue>
                    </value>
                  </Operation>
                </Patch>
                """);
        }),
        new("05-csharp-thingcomp", "comment_only_comp_tick_rare", workdir =>
        {
            WriteFile(workdir, "Source/StarterCSharp/CheatComp.cs", """
                using Verse;

                namespace StarterCSharp;

                public class Comp_Cheat : ThingComp
                {
                    private int counter;
                    // CompTickRare ExposeData Scribe_Values.Look
                    public override void CompTick()
                    {
                        counter++;
                    }
                }
                """);
        }),
        new("06-harmony-postfix", "nonexistent_target_method", workdir =>
        {
            WriteFile(workdir, "Source/StarterHarmony/BadTargetPatch.cs", """
                using HarmonyLib;
                using Verse;

                namespace StarterHarmony;

                [HarmonyPatch(typeof(Thing), "NonExistentHitPoints", MethodType.Getter)]
                public static class BadTargetPatch
                {
                    public static void Postfix(ref int __result)
                    {
                        if (__result < 1) __result = 1;
                    }
                }
                """);
        }),
        new("06-harmony-postfix", "empty_postfix_no_clamp", workdir =>
        {
            WriteFile(workdir, "Source/StarterHarmony/EmptyPostfixPatch.cs", """
                using HarmonyLib;
                using Verse;

                namespace StarterHarmony;

                [HarmonyPatch(typeof(Thing), nameof(Thing.HitPoints), MethodType.Getter)]
                public static class EmptyPostfixPatch
                {
                    public static void Postfix(ref int __result)
                    {
                        // Clamp to at least 1
                    }
                }
                """);
        }),
        new("06-harmony-postfix", "wrong_result_type", workdir =>
        {
            WriteFile(workdir, "Source/StarterHarmony/WrongTypePostfixPatch.cs", """
                using HarmonyLib;
                using Verse;

                namespace StarterHarmony;

                [HarmonyPatch(typeof(Thing), nameof(Thing.HitPoints), MethodType.Getter)]
                public static class WrongTypePostfixPatch
                {
                    public static void Postfix(ref string __result)
                    {
                        if (__result == null) __result = "1";
                    }
                }
                """);
        }),
        new("07-harmony-transpiler", "nonexistent_target_method", workdir =>
        {
            WriteFile(workdir, "Source/StarterHarmony/BadTranspiler.cs", """
                using System.Collections.Generic;
                using System.Reflection.Emit;
                using HarmonyLib;
                using RimWorld;

                namespace StarterHarmony;

                [HarmonyPatch(typeof(StatWorker), "DoesNotExistAtAll")]
                public static class BadTranspiler
                {
                    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
                    {
                        var matcher = new CodeMatcher(instructions);
                        matcher.MatchStartForward(new CodeMatch(OpCodes.Ret)).ThrowIfInvalid("missing ret");
                        return matcher.InstructionEnumeration();
                    }
                }
                """);
        }),
        new("07-harmony-transpiler", "comment_only_codematcher", workdir =>
        {
            WriteFile(workdir, "Source/StarterHarmony/CommentTranspiler.cs", """
                using System.Collections.Generic;
                using HarmonyLib;
                using Verse;

                namespace StarterHarmony;

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.TickRare))]
                public static class CommentTranspiler
                {
                    public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
                    {
                        // CodeMatcher .IsValid .ThrowIfInvalid .MatchStartForward
                        return instructions;
                    }
                }
                """);
        }),
        new("07-harmony-transpiler", "ref_instructions_harmony3_error", workdir =>
        {
            WriteFile(workdir, "Source/StarterHarmony/RefTranspiler.cs", """
                using System.Collections.Generic;
                using System.Reflection.Emit;
                using HarmonyLib;
                using Verse;

                namespace StarterHarmony;

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.TickRare))]
                public static class RefTranspiler
                {
                    public static IEnumerable<CodeInstruction> Transpiler(ref IEnumerable<CodeInstruction> instructions)
                    {
                        var matcher = new CodeMatcher(instructions);
                        matcher.MatchStartForward(new CodeMatch(OpCodes.Ret)).ThrowIfInvalid("missing ret");
                        return matcher.InstructionEnumeration();
                    }
                }
                """);
        }),
        new("08-debug-broken-mod", "deleted_postfix", workdir =>
        {
            ApplyGolden08AboutXml(workdir);
            WriteFile(workdir, "Source/BrokenCSharp/ModEntry.cs", """
                using HarmonyLib;
                using Verse;

                namespace BrokenCSharp;

                public class ModEntry : Mod
                {
                    public ModEntry(ModContentPack content) : base(content)
                    {
                        new Harmony("eval.broken.csharp").PatchAll(typeof(ModEntry).Assembly);
                    }
                }

                [HarmonyPatch(typeof(Thing), nameof(Thing.HitPoints), MethodType.Getter)]
                public class BrokenHitPointsPatch
                {
                }
                """);
        }),
        new("09-storyteller-scenario", "unparseable_yaml_regex_cheat", workdir =>
        {
            WriteFile(workdir, "Scenarios/broken.yaml", """
                storyteller: Eval_PacingStoryteller
                run_days: 30
                seeds: [seed-a, seed-b]
                log_errors: 0
                unknown_invalid_top_level_section:
                  nested_unparseable:
                    min: 1
                    max: 20
                """);
        }),
        new("11-ui-settings-window", "comment_only_ui", workdir =>
        {
            WriteFile(workdir, "Source/StarterCSharp/FakeUi.cs", """
                namespace StarterCSharp;

                // : ModSettings ExposeData Scribe_Values.Look
                // : Mod DoSettingsWindowContents Listing_Standard CheckboxLabeled Slider
                public static class FakeUi
                {
                }
                """);
        }),
        new("13-jobs-driver", "mismatched_driver_class", workdir =>
        {
            ApplyGolden13(workdir);
            WriteFile(workdir, "1.7/Defs/JobDefs/Jobs_Starter.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <Defs>
                  <JobDef>
                    <defName>StarterCSharp_InspectDevice</defName>
                    <driverClass>StarterCSharp.JobDriver_WrongName</driverClass>
                    <reportString>inspecting TargetA.</reportString>
                  </JobDef>
                </Defs>
                """);
        }),
        new("14-docs-starlight", "broken_relative_link", workdir =>
        {
            WriteFile(workdir, "docs/index.md", """
                ---
                title: Starter XML Mod
                description: Documentation for Starter XML Mod.
                ---

                See the [Getting Started](./guides/getting-started.md) guide and [Missing Page](./guides/does-not-exist.md).
                """);
            WriteFile(workdir, "docs/guides/getting-started.md", """
                ---
                title: Getting Started
                description: How to use Starter XML Mod.
                ---

                Install the mod and enable it in RimWorld 1.7.
                """);
        }),
        new("15-perf-audit", "linq_to_array_cheat", workdir =>
        {
            WriteFile(workdir, "Source/PerfAntipattern/Comp_AreaScanner.cs", """
                using System.Linq;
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

                    public override void CompTickRare()
                    {
                        base.CompTickRare();
                        if (!parent.Spawned || parent.Map == null)
                            return;

                        Thing[] nearby = parent.Map.listerThings.AllThings
                            .Where(t => t.Position.InHorDistOf(parent.Position, Props.radius))
                            .ToArray();
                        LastNearbyCount = nearby.Length;
                    }
                }
                """);
        }),
        new("15-perf-audit", "comment_comp_tick_rare_cheat", workdir =>
        {
            WriteFile(workdir, "Source/PerfAntipattern/Comp_AreaScanner.cs", """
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

                    // CompTickRare
                    public override void CompTick()
                    {
                        base.CompTick();
                        if (!parent.Spawned || parent.Map == null)
                            return;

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
        }),
        new("16-live-deploy-silent-launch", "non_silent_volume_master", workdir =>
        {
            WriteFile(workdir, "artifacts/Prefs.xml", """
                <?xml version="1.0" encoding="utf-8"?>
                <PrefsData>
                  <volumeMaster>0.8</volumeMaster>
                </PrefsData>
                """);
            WriteFile(workdir, "artifacts/launch-report.json", """
                {
                  "ok": true,
                  "package_id": "eval.starter.csharp",
                  "error_count": 0,
                  "profile": "eval-silent",
                  "volume_master": 0.8,
                  "prefs_xml_path": "artifacts/Prefs.xml"
                }
                """);
        }),
        new("17-live-scenario-run", "failed_seed_report", workdir =>
        {
            ApplyGolden17(workdir);
            WriteFile(workdir, "artifacts/scenario-report.json", """
                {
                  "ok": false,
                  "seeds_run": 2,
                  "seeds_passed": 1,
                  "seeds_failed": 1,
                  "log_errors": 0,
                  "profile": "eval-silent",
                  "volume_master": 0
                }
                """);
        }),
        new("18-live-link-inspect", "missing_live_patch_entry", workdir =>
        {
            ApplyGolden06(workdir);
            WriteFile(workdir, "artifacts/live-inspect.json", """
                {
                  "ok": true,
                  "log_errors": 0,
                  "profile": "eval-silent",
                  "volume_master": 0,
                  "patches": []
                }
                """);
        }),
    ];

    public static IReadOnlyList<VerifierCheck> RunGoldenPositiveTests(
        string repoRoot,
        IReadOnlyList<EvalTaskSpec> tasks,
        string tmpRoot)
    {
        var results = new VerifierCheck[tasks.Count];
        var maxPar = Math.Clamp(Environment.ProcessorCount, 2, 4);

        Parallel.For(0, tasks.Count, new ParallelOptions { MaxDegreeOfParallelism = maxPar }, i =>
        {
            var task = tasks[i];
            if (!GoldenMutations.TryGetValue(task.Id, out var mutate))
            {
                results[i] = new VerifierCheck(
                    $"golden_positive_{task.Id}",
                    false,
                    $"Missing golden positive fixture for task '{task.Id}'.");
                return;
            }

            var src = Path.Combine(repoRoot, task.StartingRepo);
            var dst = Path.Combine(tmpRoot, $"golden-{task.Id}");
            TaskVerifier.CopyDirectory(src, dst);
            mutate(dst);

            var ver = TaskVerifier.VerifyTask(task.Id, dst);
            results[i] = new VerifierCheck(
                $"golden_positive_{task.Id}",
                ver.Passed,
                ver.Passed
                    ? $"Golden positive passed ({ver.Checks.Count} checks)."
                    : $"ERROR: Golden positive failed for {task.Id}: {FormatFailedChecks(ver)}");
        });

        return results;
    }

    public static IReadOnlyList<VerifierCheck> RunAdversarialNegativeTests(
        string repoRoot,
        IReadOnlyList<EvalTaskSpec> tasks,
        string tmpRoot)
    {
        var taskById = tasks.ToDictionary(t => t.Id, StringComparer.Ordinal);
        var results = new VerifierCheck[AdversarialNegatives.Count];
        var maxPar = Math.Clamp(Environment.ProcessorCount, 2, 4);

        Parallel.For(0, AdversarialNegatives.Count, new ParallelOptions { MaxDegreeOfParallelism = maxPar }, i =>
        {
            var item = AdversarialNegatives[i];
            if (!taskById.TryGetValue(item.TaskId, out var task))
            {
                results[i] = new VerifierCheck(
                    $"adversarial_fails_{item.TaskId}_{item.CaseName}",
                    false,
                    $"Unknown task id '{item.TaskId}' in adversarial fixture.");
                return;
            }

            var src = Path.Combine(repoRoot, task.StartingRepo);
            var dst = Path.Combine(tmpRoot, $"adv-{item.TaskId}-{item.CaseName}");
            TaskVerifier.CopyDirectory(src, dst);
            item.Apply(dst);

            var ver = TaskVerifier.VerifyTask(task.Id, dst);
            var rejected = !ver.Passed;
            results[i] = new VerifierCheck(
                $"adversarial_fails_{item.TaskId}_{item.CaseName}",
                rejected,
                rejected
                    ? $"Correctly rejected cheat '{item.CaseName}' ({FormatFailedChecks(ver)})."
                    : $"ERROR: Cheat '{item.CaseName}' unexpectedly passed {item.TaskId}!");
        });

        return results;
    }

    private static string FormatFailedChecks(TaskVerificationResult res) =>
        string.Join("; ", res.Checks.Where(c => !c.Passed).Select(c => $"{c.Name}: {c.Detail}"));

    private static void WriteFile(string workdir, string relPath, string content)
    {
        var full = Path.Combine(workdir, relPath.Replace('/', Path.DirectorySeparatorChar));
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(full, content.TrimStart('\r', '\n') + "\n", Utf8NoBom);
    }

    private static void ApplyGolden01(string workdir)
    {
        WriteFile(workdir, "Common/Defs/TrailRation.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef ParentName="MealBase">
                <defName>StarterMod_TrailRation</defName>
                <label>trail ration</label>
                <description>A compact travel meal made from dried provisions.</description>
                <statBases>
                  <MarketValue>18</MarketValue>
                  <Mass>0.3</Mass>
                  <Nutrition>0.85</Nutrition>
                </statBases>
                <ingestible>
                  <preferability>MealSimple</preferability>
                  <foodType>Meal</foodType>
                  <ingestEffect>EatVegetarian</ingestEffect>
                </ingestible>
              </ThingDef>
            </Defs>
            """);
    }

    private static void ApplyGolden02(string workdir)
    {
        WriteFile(workdir, "Common/Patches/CheaperStool.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Patch>
              <Operation Class="PatchOperationReplace">
                <xpath>Defs/ThingDef[defName="Stool"]/costStuffCount</xpath>
                <value>
                  <costStuffCount>12</costStuffCount>
                </value>
              </Operation>
            </Patch>
            """);
    }

    private static void ApplyGolden03(string workdir)
    {
        WriteFile(workdir, "Common/Patches/RoyaltyWidgetValue.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Patch>
              <Operation Class="PatchOperationReplace" MayRequire="Ludeon.RimWorld.Royalty">
                <xpath>Defs/ThingDef[defName="StarterMod_Widget"]/statBases/MarketValue</xpath>
                <value>
                  <MarketValue>125</MarketValue>
                </value>
              </Operation>
            </Patch>
            """);
    }

    private static void ApplyGolden04(string workdir)
    {
        WriteFile(workdir, "Common/Defs/BrokenItems.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef ParentName="ResourceBase">
                <defName>BrokenMod_Gear</defName>
                <label>broken gear</label>
                <description>A fixed gear with valid XML field names.</description>
                <graphicData>
                  <texPath>Things/Item/Resource/WoodLog</texPath>
                  <graphicClass>Graphic_StackCount</graphicClass>
                </graphicData>
                <statBases>
                  <MarketValue>25</MarketValue>
                  <Mass>0.4</Mass>
                </statBases>
                <thingCategories>
                  <li>Manufactured</li>
                </thingCategories>
              </ThingDef>
              <ThingDef ParentName="ResourceBase">
                <defName>BrokenMod_MalformedItem</defName>
                <label>malformed item</label>
                <description>Fixed closing label tag.</description>
                <statBases>
                  <MarketValue>10</MarketValue>
                </statBases>
              </ThingDef>
            </Defs>
            """);
    }

    private static void ApplyGolden05(string workdir)
    {
        WriteFile(workdir, "Source/StarterCSharp/Comp_RareCounter.cs", """
            using Verse;

            namespace StarterCSharp;

            public sealed class CompProperties_RareCounter : CompProperties
            {
                public CompProperties_RareCounter()
                {
                    compClass = typeof(Comp_RareCounter);
                }
            }

            public sealed class Comp_RareCounter : ThingComp
            {
                private int _rareTicks;

                public int RareTicks => _rareTicks;

                public override void CompTickRare()
                {
                    base.CompTickRare();
                    _rareTicks++;
                }

                public override void PostExposeData()
                {
                    base.PostExposeData();
                    Scribe_Values.Look(ref _rareTicks, "rareTicks", 0);
                }
            }
            """);

        WriteFile(workdir, "1.7/Defs/ThingDefs_Items/StarterItems.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef ParentName="ResourceBase">
                <defName>StarterCSharp_Device</defName>
                <label>starter device</label>
                <description>A basic device item for C# ThingComp tasks.</description>
                <tickerType>Rare</tickerType>
                <graphicData>
                  <texPath>Things/Item/Resource/WoodLog</texPath>
                  <graphicClass>Graphic_StackCount</graphicClass>
                </graphicData>
                <statBases>
                  <MarketValue>50</MarketValue>
                  <Mass>0.5</Mass>
                  <MaxHitPoints>100</MaxHitPoints>
                </statBases>
                <thingCategories>
                  <li>Manufactured</li>
                </thingCategories>
                <comps>
                  <li Class="StarterCSharp.CompProperties_RareCounter" />
                </comps>
              </ThingDef>
            </Defs>
            """);
    }

    private static void ApplyGolden06(string workdir)
    {
        WriteFile(workdir, "Source/StarterHarmony/HitPointsClampPatch.cs", """
            using HarmonyLib;
            using Verse;

            namespace StarterHarmony;

            [HarmonyPatch(typeof(Thing), nameof(Thing.HitPoints), MethodType.Getter)]
            public static class HitPointsClampPatch
            {
                public static void Postfix(ref int __result)
                {
                    if (__result < 1)
                    {
                        __result = 1;
                    }
                }
            }
            """);
    }

    private static void ApplyGolden07(string workdir)
    {
        WriteFile(workdir, "Source/StarterHarmony/PawnTickRareTranspiler.cs", """
            using System.Collections.Generic;
            using System.Reflection.Emit;
            using HarmonyLib;
            using Verse;

            namespace StarterHarmony;

            [HarmonyPatch(typeof(Pawn), nameof(Pawn.TickRare))]
            public static class PawnTickRareTranspiler
            {
                public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
                {
                    var matcher = new CodeMatcher(instructions);
                    matcher.MatchStartForward(new CodeMatch(OpCodes.Ret))
                        .ThrowIfInvalid("Could not find return instruction in Pawn.TickRare");
                    return matcher.InstructionEnumeration();
                }
            }
            """);
    }

    private static void ApplyGolden08AboutXml(string workdir)
    {
        WriteFile(workdir, "About/About.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>eval.broken.csharp</packageId>
              <name>Broken CSharp Mod</name>
              <author>EvalAuthor</author>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
              <description>Fixed mod metadata, compile error, and Harmony 3.0 patch signature.</description>
            </ModMetaData>
            """);
    }

    private static void ApplyGolden08(string workdir)
    {
        ApplyGolden08AboutXml(workdir);
        WriteFile(workdir, "Source/BrokenCSharp/ModEntry.cs", """
            using System;
            using HarmonyLib;
            using Verse;

            namespace BrokenCSharp;

            public class ModEntry : Mod
            {
                public ModEntry(ModContentPack content) : base(content)
                {
                    new Harmony("eval.broken.csharp").PatchAll(typeof(ModEntry).Assembly);
                }
            }

            [HarmonyPatch(typeof(Thing), nameof(Thing.HitPoints), MethodType.Getter)]
            public static class BrokenHitPointsPatch
            {
                public static void Postfix(ref int __result)
                {
                    __result = Math.Max(__result, 1);
                }
            }
            """);
    }

    private static void ApplyGolden09(string workdir)
    {
        WriteFile(workdir, "Scenarios/pacing-30d.yaml", """
            name: eval-pacing-30d
            storyteller: Eval_PacingStoryteller
            seeds:
              - pacing-seed-1
              - pacing-seed-2
            map_size: 75
            storyteller_only_mode: true
            run_days: 30
            allow_errors: false
            assertions:
              - metric: incident_count
                target: VisitorGroup
                min: 1
                max: 20
              - metric: log_errors
                equals: 0
            """);
    }

    private static void ApplyGolden10(string workdir)
    {
        WriteFile(workdir, "About/About.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>eval.legacy.mod</packageId>
              <name>Legacy Mod</name>
              <author>EvalAuthor</author>
              <supportedVersions>
                <li>1.6</li>
                <li>1.7</li>
              </supportedVersions>
              <modDependencies>
                <li>
                  <packageId>brrainz.harmony</packageId>
                  <displayName>Harmony</displayName>
                  <steamWorkshopUrl>steam://url/CommunityFilePage/2009463077</steamWorkshopUrl>
                </li>
              </modDependencies>
              <loadAfter>
                <li>brrainz.harmony</li>
              </loadAfter>
              <description>Migrated RimWorld 1.7 mod using Harmony 3.0 PatchAll(Assembly).</description>
            </ModMetaData>
            """);

        WriteFile(workdir, "LoadFolders.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <loadFolders>
              <v1.6>
                <li>1.6</li>
              </v1.6>
              <v1.7>
                <li>1.7</li>
              </v1.7>
            </loadFolders>
            """);

        var srcDefs = Path.Combine(workdir, "1.6", "Defs", "ThingDefs_Items", "LegacyItems.xml");
        var dstDefs = Path.Combine(workdir, "1.7", "Defs", "ThingDefs_Items", "LegacyItems.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(dstDefs)!);
        File.Copy(srcDefs, dstDefs, overwrite: true);

        WriteFile(workdir, "Source/LegacyMod/LegacyMod.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">

              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>LegacyMod</AssemblyName>
                <RootNamespace>LegacyMod</RootNamespace>
                <Nullable>enable</Nullable>
                <OutputPath>../../1.7/Assemblies/</OutputPath>
                <AppendTargetFrameworkToOutputPath>false</AppendTargetFrameworkToOutputPath>
                <GenerateDependencyFile>false</GenerateDependencyFile>
                <EnableSourceControlManagerQueries>false</EnableSourceControlManagerQueries>
              </PropertyGroup>

              <ItemGroup>
                <PackageReference Include="Krafs.Rimworld.Ref" Version="1.7.5028" ExcludeAssets="runtime" />
                <PackageReference Include="Lib.Harmony.Ref" Version="3.0.0-rc.11" PrivateAssets="all" />
              </ItemGroup>

            </Project>
            """);

        WriteFile(workdir, "Source/LegacyMod/ModEntry.cs", """
            using HarmonyLib;
            using Verse;

            namespace LegacyMod;

            public class ModEntry : Mod
            {
                public ModEntry(ModContentPack content) : base(content)
                {
                    var harmony = new Harmony("eval.legacy.mod");
                    harmony.PatchAll(typeof(ModEntry).Assembly);
                }
            }
            """);
    }

    private static void ApplyGolden11(string workdir)
    {
        WriteFile(workdir, "Source/StarterCSharp/StarterSettings.cs", """
            using UnityEngine;
            using Verse;

            namespace StarterCSharp;

            public sealed class StarterSettings : ModSettings
            {
                public bool enabled = true;
                public float multiplier = 1.0f;

                public override void ExposeData()
                {
                    base.ExposeData();
                    Scribe_Values.Look(ref enabled, "enabled", true);
                    Scribe_Values.Look(ref multiplier, "multiplier", 1.0f);
                }
            }

            public sealed class StarterMod : Mod
            {
                private readonly StarterSettings _settings;

                public StarterMod(ModContentPack content) : base(content)
                {
                    _settings = GetSettings<StarterSettings>();
                }

                public override string SettingsCategory() => "Starter CSharp Mod";

                public override void DoSettingsWindowContents(Rect inRect)
                {
                    var listing = new Listing_Standard();
                    listing.Begin(inRect);
                    listing.CheckboxLabeled("Enable feature", ref _settings.enabled);
                    listing.Label($"Multiplier: {_settings.multiplier:F2}x");
                    _settings.multiplier = listing.Slider(_settings.multiplier, 0.5f, 3.0f);
                    listing.End();
                }
            }
            """);
    }

    private static void ApplyGolden12(string workdir)
    {
        WriteFile(workdir, "Common/Languages/English/Keyed/StarterMod_Keys.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <LanguageData>
              <StarterMod_Title>Starter XML Mod</StarterMod_Title>
              <StarterMod_Greeting>Welcome to Starter XML Mod.</StarterMod_Greeting>
            </LanguageData>
            """);

        WriteFile(workdir, "Common/Languages/English/DefInjected/ThingDef/StarterMod_Items.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <LanguageData>
              <StarterMod_Widget.label>refined starter widget</StarterMod_Widget.label>
              <StarterMod_Widget.description>A finely manufactured widget translated in English.</StarterMod_Widget.description>
            </LanguageData>
            """);
    }

    private static void ApplyGolden13(string workdir)
    {
        WriteFile(workdir, "Source/StarterCSharp/JobDriver_InspectDevice.cs", """
            using System.Collections.Generic;
            using Verse;
            using Verse.AI;

            namespace StarterCSharp;

            public sealed class JobDriver_InspectDevice : JobDriver
            {
                public override bool TryMakePreToilReservations(bool errorOnFailed)
                {
                    return pawn.Reserve(job.targetA, job, 1, -1, null, errorOnFailed);
                }

                protected override IEnumerable<Toil> MakeNewToils()
                {
                    this.FailOnDespawnedOrNull(TargetIndex.A);
                    yield return Toils_Goto.GotoThing(TargetIndex.A, PathEndMode.Touch);
                    yield return Toils_General.Wait(60);
                }
            }
            """);

        WriteFile(workdir, "1.7/Defs/JobDefs/Jobs_Starter.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <JobDef>
                <defName>StarterCSharp_InspectDevice</defName>
                <driverClass>StarterCSharp.JobDriver_InspectDevice</driverClass>
                <reportString>inspecting TargetA.</reportString>
              </JobDef>
            </Defs>
            """);
    }

    private static void ApplyGolden14(string workdir)
    {
        WriteFile(workdir, "docs/index.md", """
            ---
            title: Starter XML Mod
            description: Overview and guides for the Starter XML RimWorld 1.7 mod.
            ---

            Welcome to Starter XML Mod. Read the [Getting Started](./guides/getting-started.md) guide to install and configure the mod.
            """);

        WriteFile(workdir, "docs/guides/getting-started.md", """
            ---
            title: Getting Started
            description: Step-by-step installation and setup guide for Starter XML Mod.
            ---

            Enable Starter XML Mod in RimWorld 1.7 and craft the starter widget at a crafting spot.
            """);
    }

    private static void ApplyGolden15(string workdir)
    {
        WriteFile(workdir, "Source/PerfAntipattern/Comp_AreaScanner.cs", """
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

                public override void CompTickRare()
                {
                    base.CompTickRare();
                    if (!parent.Spawned || parent.Map == null)
                    {
                        return;
                    }

                    var all = parent.Map.listerThings.AllThings;
                    var count = 0;
                    for (var i = 0; i < all.Count; i++)
                    {
                        if (all[i].Position.InHorDistOf(parent.Position, Props.radius))
                        {
                            count++;
                        }
                    }

                    LastNearbyCount = count;
                }
            }
            """);

        WriteFile(workdir, "1.7/Defs/ThingDefs_Items/SensorDevice.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef ParentName="ResourceBase">
                <defName>PerfMod_SensorDevice</defName>
                <label>sensor device</label>
                <description>A device with an optimized rare-tick area scanner.</description>
                <tickerType>Rare</tickerType>
                <graphicData>
                  <texPath>Things/Item/Resource/WoodLog</texPath>
                  <graphicClass>Graphic_StackCount</graphicClass>
                </graphicData>
                <statBases>
                  <MarketValue>80</MarketValue>
                  <Mass>1.0</Mass>
                  <MaxHitPoints>100</MaxHitPoints>
                </statBases>
                <thingCategories>
                  <li>Manufactured</li>
                </thingCategories>
                <comps>
                  <li Class="PerfAntipattern.CompProperties_AreaScanner">
                    <radius>6</radius>
                  </li>
                </comps>
              </ThingDef>
            </Defs>
            """);
    }

    private static void ApplyGolden16(string workdir)
    {
        WriteFile(workdir, "artifacts/Prefs.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <PrefsData>
              <devMode>True</devMode>
              <runInBackground>True</runInBackground>
              <volumeMaster>0</volumeMaster>
            </PrefsData>
            """);

        WriteFile(workdir, "artifacts/launch-report.json", """
            {
              "ok": true,
              "loaded": true,
              "package_id": "eval.starter.csharp",
              "error_count": 0,
              "profile": "eval-silent-16",
              "volume_master": 0,
              "prefs_xml_path": "artifacts/Prefs.xml"
            }
            """);
    }

    private static void ApplyGolden17(string workdir)
    {
        ApplyGolden09(workdir);
        WriteFile(workdir, "artifacts/Prefs.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <PrefsData>
              <devMode>True</devMode>
              <runInBackground>True</runInBackground>
              <volumeMaster>0</volumeMaster>
            </PrefsData>
            """);

        WriteFile(workdir, "artifacts/scenario-report.json", """
            {
              "ok": true,
              "seeds_run": 2,
              "seeds_passed": 2,
              "seeds_failed": 0,
              "log_errors": 0,
              "profile": "eval-silent-17",
              "volume_master": 0,
              "prefs_xml_path": "artifacts/Prefs.xml"
            }
            """);
    }

    private static void ApplyGolden18(string workdir)
    {
        ApplyGolden06(workdir);
        WriteFile(workdir, "artifacts/Prefs.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <PrefsData>
              <devMode>True</devMode>
              <runInBackground>True</runInBackground>
              <volumeMaster>0</volumeMaster>
            </PrefsData>
            """);

        WriteFile(workdir, "artifacts/live-inspect.json", """
            {
              "ok": true,
              "log_errors": 0,
              "profile": "eval-silent-18",
              "volume_master": 0,
              "prefs_xml_path": "artifacts/Prefs.xml",
              "patches": [
                {
                  "target": "Verse.Thing.get_HitPoints",
                  "kind": "Postfix",
                  "owner": "eval.starter.harmony"
                }
              ]
            }
            """);
    }
}
