using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Patching;

namespace Subcore.Tests;

public class RuntimeHarmonyConflictsTests
{
    [Test]
    public void ParseSnapshot_parses_all_seven_patch_kinds_and_harmony_not_loaded()
    {
        using var notLoadedDoc = JsonDocument.Parse("""
            {
              "harmony_loaded": false,
              "total_methods": 0,
              "methods": [],
              "note": "Harmony is not loaded in this game session."
            }
            """);

        var notLoaded = RuntimeHarmonyConflicts.ParseSnapshot(notLoadedDoc.RootElement);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(notLoaded.HarmonyLoaded, Is.False);
            Assert.That(notLoaded.TotalMethods, Is.EqualTo(0));
            Assert.That(notLoaded.Methods, Is.Empty);
            Assert.That(notLoaded.Note, Is.EqualTo("Harmony is not loaded in this game session."));
        }

        var notLoadedReport = RuntimeHarmonyConflicts.Analyze(notLoaded, "author.mymod");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(notLoadedReport.Ok, Is.False);
            Assert.That(notLoadedReport.BuildKey, Is.EqualTo("runtime"));
            Assert.That(notLoadedReport.Error, Is.EqualTo("Harmony is not loaded in this game session."));
            Assert.That(HarmonyConflictDetector.FormatReport(notLoadedReport), Does.Contain("Error: Harmony is not loaded"));
        }

        using var loadedDoc = JsonDocument.Parse("""
            {
              "harmony_loaded": true,
              "harmony_version": "3.0.0.0",
              "total_methods": 1,
              "total_patches": 7,
              "methods": [
                {
                  "target_method": "RimWorld.Pawn_NeedsTracker.NeedsTrackerTick()",
                  "target_assembly": "Assembly-CSharp",
                  "patches": [
                    {
                      "kind": "Prefix",
                      "owner": "owner.a",
                      "mod_package_id": "author.moda",
                      "assembly_name": "ModA",
                      "patch_class": "ModA.Patches",
                      "patch_method": "Prefix",
                      "priority": 400,
                      "index": 0,
                      "before": ["owner.b"],
                      "after": [],
                      "unchecked_reference_binding": false,
                      "infix_target": null
                    },
                    {
                      "kind": "Postfix",
                      "owner": "owner.b",
                      "mod_package_id": "author.modb",
                      "assembly_name": "ModB",
                      "patch_class": "ModB.Patches",
                      "patch_method": "Postfix",
                      "priority": 600,
                      "index": 0,
                      "before": [],
                      "after": ["owner.a"],
                      "unchecked_reference_binding": true,
                      "infix_target": null
                    },
                    {
                      "kind": "Transpiler",
                      "owner": "owner.a",
                      "mod_package_id": "author.moda",
                      "assembly_name": "ModA",
                      "patch_class": "ModA.Patches",
                      "patch_method": "Transpiler",
                      "priority": 400,
                      "index": 0,
                      "before": [],
                      "after": [],
                      "unchecked_reference_binding": false,
                      "infix_target": null
                    },
                    {
                      "kind": "Finalizer",
                      "owner": "owner.c",
                      "mod_package_id": "author.modc",
                      "assembly_name": "ModC",
                      "patch_class": "ModC.Patches",
                      "patch_method": "Finalizer",
                      "priority": 400,
                      "index": 0,
                      "before": [],
                      "after": [],
                      "unchecked_reference_binding": false,
                      "infix_target": null
                    },
                    {
                      "kind": "InnerPrefix",
                      "owner": "owner.a",
                      "mod_package_id": "author.moda",
                      "assembly_name": "ModA",
                      "patch_class": "ModA.InfixPatches",
                      "patch_method": "InnerPre",
                      "priority": 400,
                      "index": 0,
                      "before": [],
                      "after": [],
                      "unchecked_reference_binding": false,
                      "infix_target": "FieldRead:Verse.Pawn.health"
                    },
                    {
                      "kind": "InnerPostfix",
                      "owner": "owner.b",
                      "mod_package_id": "author.modb",
                      "assembly_name": "ModB",
                      "patch_class": "ModB.InfixPatches",
                      "patch_method": "InnerPost",
                      "priority": 400,
                      "index": 1,
                      "before": [],
                      "after": [],
                      "unchecked_reference_binding": false,
                      "infix_target": "FieldRead:Verse.Pawn.health"
                    },
                    {
                      "kind": "InnerFinalizer",
                      "owner": "owner.c",
                      "mod_package_id": "author.modc",
                      "assembly_name": "ModC",
                      "patch_class": "ModC.InfixPatches",
                      "patch_method": "InnerFin",
                      "priority": 400,
                      "index": 0,
                      "before": [],
                      "after": [],
                      "unchecked_reference_binding": false,
                      "infix_target": "Verse.Log.Message(System.String)"
                    }
                  ]
                }
              ]
            }
            """);

        var snapshot = RuntimeHarmonyConflicts.ParseSnapshot(loadedDoc.RootElement);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(snapshot.HarmonyLoaded, Is.True);
            Assert.That(snapshot.HarmonyVersion, Is.EqualTo("3.0.0.0"));
            Assert.That(snapshot.TotalMethods, Is.EqualTo(1));
            Assert.That(snapshot.TotalPatches, Is.EqualTo(7));
            Assert.That(snapshot.Methods[0].Patches.Select(p => p.Kind), Is.EqualTo(new[]
            {
                "Prefix", "Postfix", "Transpiler", "Finalizer",
                "InnerPrefix", "InnerPostfix", "InnerFinalizer"
            }));
            Assert.That(snapshot.Methods[0].Patches[1].UncheckedReferenceBinding, Is.True);
            Assert.That(snapshot.Methods[0].Patches[4].InfixTarget, Is.EqualTo("FieldRead:Verse.Pawn.health"));
        }
    }

    [Test]
    public void Analyze_single_mod_excludes_self_only_and_flags_risks_and_infix_inner_target()
    {
        var snapshot = new RuntimePatchSnapshot(
            HarmonyLoaded: true,
            HarmonyVersion: "3.0.0.0",
            TotalMethods: 3,
            TotalPatches: 7,
            Methods:
            [
                new RuntimePatchedMethodDto(
                    "Verse.Pawn.Tick()",
                    "Assembly-CSharp",
                    [
                        new RuntimePatchEntryDto("Transpiler", "owner.target", "author.target", "TargetMod", "TargetMod.TickPatch", "Transpile", 400, 0, [], [], false, null),
                        new RuntimePatchEntryDto("Transpiler", "owner.other1", "author.other1", "OtherMod1", "OtherMod1.TickPatch", "Transpile", 400, 1, [], [], false, null),
                        new RuntimePatchEntryDto("Postfix", "owner.other2", "author.other2", "OtherMod2", "OtherMod2.TickPatch", "Post", 400, 0, [], [], true, null),
                    ]),
                new RuntimePatchedMethodDto(
                    "Verse.Pawn.Kill()",
                    "Assembly-CSharp",
                    [
                        new RuntimePatchEntryDto("InnerPrefix", "owner.target", "author.target", "TargetMod", "TargetMod.KillInfix", "Pre", 400, 0, [], [], false, "FieldRead:Verse.Pawn.health"),
                        new RuntimePatchEntryDto("InnerPostfix", "owner.other1", "author.other1", "OtherMod1", "OtherMod1.KillInfix", "Post", 400, 1, [], [], false, "FieldRead:Verse.Pawn.health"),
                    ]),
                new RuntimePatchedMethodDto(
                    "Verse.Pawn.SelfOnlyMethod()",
                    "Assembly-CSharp",
                    [
                        new RuntimePatchEntryDto("Prefix", "owner.target", "author.target", "TargetMod", "TargetMod.SelfPatch", "Pre1", 400, 0, [], [], false, null),
                        new RuntimePatchEntryDto("Postfix", "owner.target", "author.target", "TargetMod", "TargetMod.SelfPatch", "Post1", 400, 0, [], [], false, null),
                    ]),
            ],
            Note: null);

        var report = RuntimeHarmonyConflicts.Analyze(snapshot, "author.target");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True);
            Assert.That(report.BuildKey, Is.EqualTo("runtime"));
            Assert.That(report.AllMode, Is.False);
            Assert.That(report.TargetMod, Is.EqualTo("author.target"));
            Assert.That(report.TargetModPatchCount, Is.EqualTo(4));
            // Verse.Pawn.Tick() + Verse.Pawn.Kill() + infix:FieldRead:Verse.Pawn.health (SelfOnlyMethod excluded)
            Assert.That(report.ConflictingMethodCount, Is.EqualTo(3));
            Assert.That(report.HighRiskCount, Is.EqualTo(1));
        }

        var tickConflict = report.Conflicts.Single(c => c.TargetKey == "Verse.Pawn.Tick()");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(tickConflict.Risks.Any(r => r.Kind == ConflictRiskKinds.MultipleTranspilers && r.Severity == "high"), Is.True);
            Assert.That(tickConflict.Risks.Any(r => r.Kind == ConflictRiskKinds.UncheckedReferenceBinding && r.Severity == "medium"), Is.True);
        }

        var infixConflict = report.Conflicts.SingleOrDefault(c => c.TargetKey == "infix:FieldRead:Verse.Pawn.health");
        Assert.That(infixConflict, Is.Not.Null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(infixConflict!.ModPatches, Has.Count.EqualTo(1));
            Assert.That(infixConflict.ModPatches[0].IsInfixInnerTarget, Is.True);
            Assert.That(infixConflict.OtherPatches, Has.Count.EqualTo(1));
            Assert.That(infixConflict.OtherPatches[0].IsInfixInnerTarget, Is.True);
        }

        var formatted = HarmonyConflictDetector.FormatReport(report);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(formatted, Does.Contain("Harmony conflicts for author.target"));
            Assert.That(formatted, Does.Contain("Verse.Pawn.Tick()"));
            Assert.That(formatted, Does.Contain("[infix: FieldRead:Verse.Pawn.health]"));
            Assert.That(formatted, Does.Not.Contain("SelfOnlyMethod"));
        }
    }

    [Test]
    public void Analyze_all_mode_ranks_hot_methods_and_formats_report()
    {
        var snapshot = new RuntimePatchSnapshot(
            HarmonyLoaded: true,
            HarmonyVersion: "3.0.0.0",
            TotalMethods: 2,
            TotalPatches: 5,
            Methods:
            [
                new RuntimePatchedMethodDto(
                    "Verse.Map.MapUpdate()",
                    "Assembly-CSharp",
                    [
                        new RuntimePatchEntryDto("Postfix", "o1", "author.mod1", "Mod1", "Mod1.Patch", "Post", 400, 0, [], [], false, null),
                        new RuntimePatchEntryDto("Postfix", "o2", "author.mod2", "Mod2", "Mod2.Patch", "Post", 400, 1, [], [], false, null),
                    ]),
                new RuntimePatchedMethodDto(
                    "Verse.Pawn.Tick()",
                    "Assembly-CSharp",
                    [
                        new RuntimePatchEntryDto("Transpiler", "o1", "author.mod1", "Mod1", "Mod1.Patch", "Transpile", 400, 0, [], [], false, null),
                        new RuntimePatchEntryDto("Transpiler", "o2", "author.mod2", "Mod2", "Mod2.Patch", "Transpile", 400, 1, [], [], false, null),
                        new RuntimePatchEntryDto("Prefix", "o3", "author.mod3", "Mod3", "Mod3.Patch", "Pre", 400, 2, [], [], true, null),
                    ]),
            ],
            Note: null);

        var report = RuntimeHarmonyConflicts.Analyze(snapshot, targetModPackageId: null, allMode: true, limit: 1);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True);
            Assert.That(report.AllMode, Is.True);
            Assert.That(report.BuildKey, Is.EqualTo("runtime"));
            Assert.That(report.InstalledModsScanned, Is.EqualTo(3));
            Assert.That(report.ConflictingMethodCount, Is.EqualTo(2));
            Assert.That(report.HighRiskCount, Is.EqualTo(1));
            Assert.That(report.LeftOut, Is.EqualTo(1));
            Assert.That(report.HotMethods, Has.Count.EqualTo(1));
            Assert.That(report.HotMethods[0].TargetKey, Is.EqualTo("Verse.Pawn.Tick()"));
            Assert.That(report.HotMethods[0].ModCount, Is.EqualTo(3));
            Assert.That(report.HotMethods[0].TranspilerCount, Is.EqualTo(2));
        }

        var formatted = HarmonyConflictDetector.FormatReport(report);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(formatted, Does.Contain("Most-patched methods across 3 installed mod(s)"));
            Assert.That(formatted, Does.Contain("Verse.Pawn.Tick() (3 mod(s), 3 patch(es)) [HIGH RISK: multiple_transpilers, unchecked_reference_binding]"));
            Assert.That(formatted, Does.Contain("... 1 more method(s) omitted."));
        }
    }
}
