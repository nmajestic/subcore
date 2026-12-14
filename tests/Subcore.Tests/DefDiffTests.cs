using NUnit.Framework;
using Subcore.Core.Defs;
using Subcore.Core.Diff;

namespace Subcore.Tests;

public class DefDiffTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"subcore-defdiff-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void Diff_detects_added_removed_modified_via_dlc_patch_and_parent_changed_defs()
    {
        var v1 = CreateSnapshot(
            "build-v1",
            sources:
            [
                MakeSource("ludeon.rimworld", "Core", "core", 0),
                MakeSource("ludeon.rimworld.royalty", "Royalty", "dlc", 1)
            ],
            defs:
            [
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Bases.xml", 1,
                    "ThingDef", null, "BaseItemA", null, true,
                    """
                    <ThingDef Name="BaseItemA" Abstract="True">
                      <statBases>
                        <Mass>1.0</Mass>
                      </statBases>
                    </ThingDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Bases.xml", 10,
                    "ThingDef", null, "BaseItemB", null, true,
                    """
                    <ThingDef Name="BaseItemB" Abstract="True">
                      <statBases>
                        <Mass>2.0</Mass>
                      </statBases>
                    </ThingDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Items.xml", 1,
                    "ThingDef", "RemovedSword", null, "BaseItemA", false,
                    """
                    <ThingDef ParentName="BaseItemA">
                      <defName>RemovedSword</defName>
                      <label>removed sword</label>
                    </ThingDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Items.xml", 10,
                    "ThingDef", "PatchedArmor", null, "BaseItemA", false,
                    """
                    <ThingDef ParentName="BaseItemA">
                      <defName>PatchedArmor</defName>
                      <label>patched armor</label>
                      <statBases>
                        <MarketValue>100</MarketValue>
                      </statBases>
                    </ThingDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Items.xml", 25,
                    "ThingDef", "ReparentedHelmet", null, "BaseItemA", false,
                    """
                    <ThingDef ParentName="BaseItemA">
                      <defName>ReparentedHelmet</defName>
                      <label>reparented helmet</label>
                    </ThingDef>
                    """)
            ],
            patches: []);

        var v2 = CreateSnapshot(
            "build-v2",
            sources:
            [
                MakeSource("ludeon.rimworld", "Core", "core", 0),
                MakeSource("ludeon.rimworld.royalty", "Royalty", "dlc", 1)
            ],
            defs:
            [
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Bases.xml", 1,
                    "ThingDef", null, "BaseItemA", null, true,
                    """
                    <ThingDef Name="BaseItemA" Abstract="True">
                      <statBases>
                        <Mass>1.0</Mass>
                      </statBases>
                    </ThingDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Bases.xml", 10,
                    "ThingDef", null, "BaseItemB", null, true,
                    """
                    <ThingDef Name="BaseItemB" Abstract="True">
                      <statBases>
                        <Mass>2.0</Mass>
                      </statBases>
                    </ThingDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Items.xml", 1,
                    "RecipeDef", "AddedRecipe", null, null, false,
                    """
                    <RecipeDef>
                      <defName>AddedRecipe</defName>
                      <label>added recipe</label>
                    </RecipeDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Items.xml", 10,
                    "ThingDef", "PatchedArmor", null, "BaseItemA", false,
                    """
                    <ThingDef ParentName="BaseItemA">
                      <defName>PatchedArmor</defName>
                      <label>patched armor</label>
                      <statBases>
                        <MarketValue>100</MarketValue>
                      </statBases>
                    </ThingDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Items.xml", 25,
                    "ThingDef", "ReparentedHelmet", null, "BaseItemB", false,
                    """
                    <ThingDef ParentName="BaseItemB">
                      <defName>ReparentedHelmet</defName>
                      <label>reparented helmet</label>
                    </ThingDef>
                    """)
            ],
            patches:
            [
                new DefPatchFileRow(
                    "ludeon.rimworld.royalty|Patches/ArmorPatch.xml",
                    "ludeon.rimworld.royalty",
                    "Royalty",
                    "Patches/ArmorPatch.xml",
                    "/fake/Patches/ArmorPatch.xml",
                    """
                    <Patch>
                      <Operation Class="PatchOperationReplace">
                        <xpath>Defs/ThingDef[defName="PatchedArmor"]/statBases/MarketValue</xpath>
                        <value>
                          <MarketValue>150</MarketValue>
                        </value>
                      </Operation>
                    </Patch>
                    """)
            ]);

        var result = DefDiffService.Diff(v1, v2, new DefDiffRequest(IncludeDetails: true));

        Assert.That(result.Ok, Is.True);
        Assert.That(result.OldBuildKey, Is.EqualTo("build-v1"));
        Assert.That(result.NewBuildKey, Is.EqualTo("build-v2"));
        Assert.That(result.TotalAdded, Is.EqualTo(1));
        Assert.That(result.TotalRemoved, Is.EqualTo(1));
        Assert.That(result.TotalModified, Is.EqualTo(2));
        Assert.That(result.TotalXPathImpacts, Is.EqualTo(1));

        var added = result.Changes.Single(c => c.Kind == DefChangeKind.Added);
        Assert.That(added.DefType, Is.EqualTo("RecipeDef"));
        Assert.That(added.DefName, Is.EqualTo("AddedRecipe"));

        var removed = result.Changes.Single(c => c.Kind == DefChangeKind.Removed);
        Assert.That(removed.DefType, Is.EqualTo("ThingDef"));
        Assert.That(removed.DefName, Is.EqualTo("RemovedSword"));

        var patched = result.Changes.Single(c => c.DefName == "PatchedArmor");
        Assert.That(patched.Kind, Is.EqualTo(DefChangeKind.Modified));
        Assert.That(patched.ParentChanged, Is.False);
        Assert.That(patched.FieldChanges, Has.Count.EqualTo(1));
        Assert.That(patched.FieldChanges[0].FieldPath, Is.EqualTo("statBases/MarketValue"));
        Assert.That(patched.FieldChanges[0].OldValue, Is.EqualTo("100"));
        Assert.That(patched.FieldChanges[0].NewValue, Is.EqualTo("150"));

        var reparented = result.Changes.Single(c => c.DefName == "ReparentedHelmet");
        Assert.That(reparented.ParentChanged, Is.True);
        Assert.That(reparented.OldParentName, Is.EqualTo("BaseItemA"));
        Assert.That(reparented.NewParentName, Is.EqualTo("BaseItemB"));
        Assert.That(reparented.XPathImpactNotes, Has.Some.Contains("ParentName changed from 'BaseItemA' to 'BaseItemB'"));
        Assert.That(reparented.FieldChanges, Has.Some.Matches<DefFieldChange>(f =>
            f.FieldPath == "statBases/Mass" && f.OldValue == "1.0" && f.NewValue == "2.0"));
    }

    [Test]
    public void Diff_flags_field_moved_from_child_to_parent_even_with_identical_final_value()
    {
        var v1 = CreateSnapshot(
            "build-v1",
            sources: [MakeSource("ludeon.rimworld", "Core", "core", 0)],
            defs:
            [
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Base.xml", 1,
                    "ThingDef", null, "BaseWeapon", null, true,
                    """
                    <ThingDef Name="BaseWeapon" Abstract="True">
                      <techLevel>Industrial</techLevel>
                    </ThingDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Weapons.xml", 1,
                    "ThingDef", "AssaultRifle", null, "BaseWeapon", false,
                    """
                    <ThingDef ParentName="BaseWeapon">
                      <defName>AssaultRifle</defName>
                      <label>assault rifle</label>
                      <statBases>
                        <MarketValue>500</MarketValue>
                      </statBases>
                    </ThingDef>
                    """)
            ],
            patches: []);

        var v2 = CreateSnapshot(
            "build-v2",
            sources: [MakeSource("ludeon.rimworld", "Core", "core", 0)],
            defs:
            [
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Base.xml", 1,
                    "ThingDef", null, "BaseWeapon", null, true,
                    """
                    <ThingDef Name="BaseWeapon" Abstract="True">
                      <techLevel>Industrial</techLevel>
                      <statBases>
                        <MarketValue>500</MarketValue>
                      </statBases>
                    </ThingDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Weapons.xml", 1,
                    "ThingDef", "AssaultRifle", null, "BaseWeapon", false,
                    """
                    <ThingDef ParentName="BaseWeapon">
                      <defName>AssaultRifle</defName>
                      <label>assault rifle</label>
                    </ThingDef>
                    """)
            ],
            patches: []);

        var result = DefDiffService.Diff(v1, v2, new DefDiffRequest(IncludeDetails: true));

        Assert.That(result.Ok, Is.True);
        var rifle = result.Changes.Single(c => c.DefName == "AssaultRifle");
        Assert.That(rifle.Kind, Is.EqualTo(DefChangeKind.Modified));

        var movedField = rifle.FieldChanges.Single(f => f.FieldPath == "statBases/MarketValue");
        Assert.That(movedField.OldValue, Is.EqualTo("500"));
        Assert.That(movedField.NewValue, Is.EqualTo("500"));
        Assert.That(movedField.MovedBetweenParentAndChild, Is.True);
        Assert.That(movedField.MoveNote, Does.Contain("BaseWeapon"));

        Assert.That(rifle.XPathImpactNotes, Is.Not.Empty);
        Assert.That(rifle.XPathImpactNotes[0], Does.Contain("Defs/ThingDef[defName=\"AssaultRifle\"]/statBases/MarketValue"));

        var typeSummary = result.ByDefType.Single(t => t.DefType == "ThingDef");
        Assert.That(typeSummary.HierarchyMoves, Is.EqualTo(1));
    }

    [Test]
    public void Diff_produces_zero_changes_when_unchanged_def_moves_between_xml_files()
    {
        var v1 = CreateSnapshot(
            "build-v1",
            sources: [MakeSource("ludeon.rimworld", "Core", "core", 0)],
            defs:
            [
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/FileA.xml", 1,
                    "ThingDef", "Steel", null, null, false,
                    """
                    <ThingDef>
                      <defName>Steel</defName>
                      <label>steel</label>
                      <statBases>
                        <MarketValue>1.9</MarketValue>
                      </statBases>
                    </ThingDef>
                    """)
            ],
            patches: []);

        var v2 = CreateSnapshot(
            "build-v2",
            sources: [MakeSource("ludeon.rimworld", "Core", "core", 0)],
            defs:
            [
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Subdir/FileB.xml", 42,
                    "ThingDef", "Steel", null, null, false,
                    """
                    <ThingDef>
                      <defName>Steel</defName>
                      <label>steel</label>
                      <statBases>
                        <MarketValue>1.9</MarketValue>
                      </statBases>
                    </ThingDef>
                    """)
            ],
            patches: []);

        var result = DefDiffService.Diff(v1, v2, new DefDiffRequest(IncludeDetails: true));

        Assert.That(result.Ok, Is.True);
        Assert.That(result.TotalAdded, Is.EqualTo(0));
        Assert.That(result.TotalRemoved, Is.EqualTo(0));
        Assert.That(result.TotalModified, Is.EqualTo(0));
        Assert.That(result.TotalXPathImpacts, Is.EqualTo(0));
        Assert.That(result.ByDefType, Is.Empty);
        Assert.That(result.Changes, Is.Empty);
    }

    [Test]
    public void Diff_supports_summary_filters_limits_and_FormatReport()
    {
        var v1 = CreateSnapshot(
            "build-v1",
            sources: [MakeSource("ludeon.rimworld", "Core", "core", 0)],
            defs:
            [
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Things.xml", 1,
                    "ThingDef", "AlphaThing", null, null, false,
                    "<ThingDef><defName>AlphaThing</defName><label>alpha</label></ThingDef>"),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Things.xml", 10,
                    "ThingDef", "BetaThing", null, null, false,
                    "<ThingDef><defName>BetaThing</defName><label>beta</label></ThingDef>")
            ],
            patches: []);

        var v2 = CreateSnapshot(
            "build-v2",
            sources: [MakeSource("ludeon.rimworld", "Core", "core", 0)],
            defs:
            [
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Things.xml", 1,
                    "ThingDef", "AlphaThing", null, null, false,
                    "<ThingDef><defName>AlphaThing</defName><label>alpha v2</label></ThingDef>"),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Things.xml", 10,
                    "ThingDef", "BetaThing", null, null, false,
                    "<ThingDef><defName>BetaThing</defName><label>beta v2</label></ThingDef>"),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Recipes.xml", 1,
                    "RecipeDef", "GammaRecipe", null, null, false,
                    "<RecipeDef><defName>GammaRecipe</defName><label>gamma</label></RecipeDef>")
            ],
            patches: []);

        var summaryOnly = DefDiffService.Diff(v1, v2, new DefDiffRequest(IncludeDetails: false));
        Assert.That(summaryOnly.Ok, Is.True);
        Assert.That(summaryOnly.TotalAdded, Is.EqualTo(1));
        Assert.That(summaryOnly.TotalModified, Is.EqualTo(2));
        Assert.That(summaryOnly.ByDefType, Has.Count.EqualTo(2));
        Assert.That(summaryOnly.Changes, Is.Empty);
        Assert.That(summaryOnly.LeftOut, Is.EqualTo(3));

        var summaryText = DefDiffService.FormatReport(summaryOnly);
        Assert.That(summaryText, Does.Contain("By DefType:"));
        Assert.That(summaryText, Does.Contain("ThingDef: +0 -0 ~2"));
        Assert.That(summaryText, Does.Contain("RecipeDef: +1 -0 ~0"));
        Assert.That(summaryText, Does.Not.Contain("Details:"));

        var filteredByTypeAndName = DefDiffService.Diff(
            v1,
            v2,
            new DefDiffRequest(DefTypeFilter: "ThingDef", DefNameFilter: "Alpha", IncludeDetails: true, Limit: 10));
        Assert.That(filteredByTypeAndName.TotalModified, Is.EqualTo(1));
        Assert.That(filteredByTypeAndName.TotalAdded, Is.EqualTo(0));
        Assert.That(filteredByTypeAndName.Changes, Has.Count.EqualTo(1));
        Assert.That(filteredByTypeAndName.Changes[0].DefName, Is.EqualTo("AlphaThing"));

        var limited = DefDiffService.Diff(
            v1,
            v2,
            new DefDiffRequest(DefTypeFilter: "ThingDef", IncludeDetails: true, Limit: 1));
        Assert.That(limited.Changes, Has.Count.EqualTo(1));
        Assert.That(limited.LeftOut, Is.EqualTo(1));
        Assert.That(limited.Hint, Is.Not.Null);

        var detailedText = DefDiffService.FormatReport(limited);
        Assert.That(detailedText, Does.Contain("By DefType:"));
        Assert.That(detailedText, Does.Contain("Details:"));
        Assert.That(detailedText, Does.Contain("label: alpha -> alpha v2"));
        Assert.That(detailedText, Does.Contain("... 1 more change(s) omitted."));
    }

    private DefDatabaseHandle CreateSnapshot(
        string buildKey,
        IReadOnlyList<DefSourceRow> sources,
        IReadOnlyList<RawDefRow> defs,
        IReadOnlyList<DefPatchFileRow> patches)
    {
        var dbPath = Path.Combine(_tempDir, $"{buildKey}.defs.db");
        using var conn = DefDatabaseSchema.Open(dbPath);
        DefDatabaseSchema.Initialize(conn);

        foreach (var source in sources)
        {
            var sourceDefs = defs.Where(d => string.Equals(d.ModPackageId, source.ModPackageId, StringComparison.OrdinalIgnoreCase));
            var sourcePatches = patches.Where(p => string.Equals(p.ModPackageId, source.ModPackageId, StringComparison.OrdinalIgnoreCase));
            DefDatabaseSchema.InsertSourceBatch(conn, source, sourceDefs, sourcePatches, [], []);
        }

        return new DefDatabaseHandle(buildKey, dbPath, null, sources);
    }

    private static DefSourceRow MakeSource(string packageId, string modName, string sourceKind, int loadOrder)
    {
        return new DefSourceRow(
            packageId,
            modName,
            sourceKind,
            $"/fake/{packageId}",
            loadOrder,
            "hash",
            DateTimeOffset.UtcNow);
    }

    private static RawDefRow MakeDef(
        string modPackageId,
        string modName,
        string sourceFile,
        int startLine,
        string defType,
        string? defName,
        string? xmlName,
        string? parentName,
        bool isAbstract,
        string rawXml)
    {
        return new RawDefRow(
            $"{modPackageId}|{sourceFile}|{startLine}|{defType}|{defName ?? xmlName ?? "unknown"}",
            defType,
            defName,
            xmlName,
            parentName,
            isAbstract,
            null,
            null,
            null,
            null,
            modPackageId,
            modName,
            sourceFile,
            $"/fake/{modPackageId}/{sourceFile}",
            startLine,
            startLine + 5,
            rawXml);
    }
}
