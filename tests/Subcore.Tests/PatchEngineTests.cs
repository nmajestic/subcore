using System.Xml.Linq;
using NUnit.Framework;
using Subcore.Core.Defs;

namespace Subcore.Tests;

public class PatchEngineTests
{
    private readonly PatchEngine _engine = new();

    [Test]
    public void DryRun_handles_add_replace_remove_insert_setname_attributes_and_add_mod_extension()
    {
        var defsDoc = XDocument.Parse("""
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef ParentName="ResourceBase">
                <defName>Test_Item</defName>
                <label>test item</label>
                <statBases>
                  <MarketValue>10</MarketValue>
                  <Mass>1.5</Mass>
                </statBases>
                <thingCategories>
                  <li>Manufactured</li>
                </thingCategories>
              </ThingDef>
            </Defs>
            """);
        defsDoc.Root!.Elements().First().AddAnnotation("test.mod|Defs/Items.xml|3|ThingDef|Test_Item");

        var patchXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <Patch>
              <Operation Class="Verse.PatchOperationAdd">
                <xpath>Defs/ThingDef[defName="Test_Item"]/thingCategories</xpath>
                <order>Prepend</order>
                <value>
                  <li>ResourcesRaw</li>
                </value>
              </Operation>
              <Operation Class="PatchOperationReplace">
                <xpath>Defs/ThingDef[defName="Test_Item"]/statBases/MarketValue</xpath>
                <value>
                  <MarketValue>25</MarketValue>
                </value>
              </Operation>
              <Operation Class="PatchOperationRemove">
                <xpath>Defs/ThingDef[defName="Test_Item"]/statBases/Mass</xpath>
              </Operation>
              <Operation Class="PatchOperationInsert">
                <xpath>Defs/ThingDef[defName="Test_Item"]/label</xpath>
                <order>Append</order>
                <value>
                  <description>Inserted description.</description>
                </value>
              </Operation>
              <Operation Class="PatchOperationSetName">
                <xpath>Defs/ThingDef[defName="Test_Item"]/description</xpath>
                <name>customDescription</name>
              </Operation>
              <Operation Class="PatchOperationAttributeAdd">
                <xpath>Defs/ThingDef[defName="Test_Item"]</xpath>
                <attribute>Abstract</attribute>
                <value>False</value>
              </Operation>
              <Operation Class="PatchOperationAttributeSet">
                <xpath>Defs/ThingDef[defName="Test_Item"]</xpath>
                <attribute>ParentName</attribute>
                <value>UpdatedBase</value>
              </Operation>
              <Operation Class="PatchOperationAttributeRemove">
                <xpath>Defs/ThingDef[defName="Test_Item"]</xpath>
                <attribute>Abstract</attribute>
              </Operation>
              <Operation Class="RimWorld.PatchOperationAddModExtension">
                <xpath>Defs/ThingDef[defName="Test_Item"]</xpath>
                <value>
                  <li Class="TestMod.CustomExtension">
                    <power>42</power>
                  </li>
                </value>
              </Operation>
            </Patch>
            """;

        var patchRow = MakePatchRow("author.testmod", "Test Mod", "Patches/AllOps.xml", patchXml);
        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ludeon.rimworld", "author.testmod" };
        var activeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Core", "Test Mod" };

        var report = _engine.DryRun(defsDoc, [], [patchRow], "author.testmod", activeIds, activeNames);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True);
            Assert.That(report.FilesTested, Is.EqualTo(1));
            Assert.That(report.TotalOperations, Is.EqualTo(9));
            Assert.That(report.SucceededOperations, Is.EqualTo(9));
            Assert.That(report.FailedOperations, Is.EqualTo(0));
            Assert.That(report.Files[0].Operations.All(o => o.Status == PatchOperationStatus.Succeeded), Is.True);
            Assert.That(report.Files[0].Operations[1].BeforeSnippet, Does.Contain("<MarketValue>10</MarketValue>"));
            Assert.That(report.Files[0].Operations[1].AfterSnippet, Does.Contain("<MarketValue>25</MarketValue>"));
        }

        var patched = _engine.ApplyPatches(defsDoc, [patchRow], activeIds, activeNames, out var notes);
        var thingDef = patched.Root!.Element("ThingDef")!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(defsDoc.Root!.Element("ThingDef")!.Element("statBases")!.Element("MarketValue")!.Value, Is.EqualTo("10"));
            Assert.That(thingDef.Annotation<string>(), Is.EqualTo("test.mod|Defs/Items.xml|3|ThingDef|Test_Item"));
            Assert.That(thingDef.Element("thingCategories")!.Elements("li").Select(e => e.Value), Is.EqualTo(new[] { "ResourcesRaw", "Manufactured" }));
            Assert.That(thingDef.Element("statBases")!.Element("MarketValue")!.Value, Is.EqualTo("25"));
            Assert.That(thingDef.Element("statBases")!.Element("Mass"), Is.Null);
            Assert.That(thingDef.Element("customDescription")?.Value, Is.EqualTo("Inserted description."));
            Assert.That(thingDef.Attribute("ParentName")?.Value, Is.EqualTo("UpdatedBase"));
            Assert.That(thingDef.Attribute("Abstract"), Is.Null);
            Assert.That(thingDef.Element("modExtensions")?.Element("li")?.Element("power")?.Value, Is.EqualTo("42"));
            Assert.That(notes.Count, Is.EqualTo(9));
        }
    }

    [Test]
    public void DryRun_handles_sequence_conditional_test_success_modes_and_zero_match_warnings()
    {
        var defsDoc = XDocument.Parse("""
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef>
                <defName>TargetDef</defName>
                <label>original</label>
              </ThingDef>
            </Defs>
            """);

        var patchXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <Patch>
              <Operation Class="PatchOperationTest">
                <xpath>Defs/ThingDef[defName="TargetDef"]</xpath>
              </Operation>
              <Operation Class="PatchOperationConditional">
                <xpath>Defs/ThingDef[defName="MissingDef"]</xpath>
                <match Class="PatchOperationReplace">
                  <xpath>Defs/ThingDef[defName="TargetDef"]/label</xpath>
                  <value><label>from-match</label></value>
                </match>
                <nomatch Class="PatchOperationReplace">
                  <xpath>Defs/ThingDef[defName="TargetDef"]/label</xpath>
                  <value><label>from-nomatch</label></value>
                </nomatch>
              </Operation>
              <Operation Class="PatchOperationSequence">
                <operations>
                  <li Class="PatchOperationAdd">
                    <xpath>Defs/ThingDef[defName="TargetDef"]</xpath>
                    <value><description>seq-added</description></value>
                  </li>
                  <li Class="PatchOperationRemove">
                    <xpath>Defs/ThingDef[defName="NonExistent"]</xpath>
                  </li>
                </operations>
              </Operation>
              <Operation Class="PatchOperationRemove">
                <xpath>Defs/ThingDef[defName="NonExistent"]</xpath>
                <success>Always</success>
              </Operation>
              <Operation Class="PatchOperationTest">
                <xpath>Defs/ThingDef[defName="NonExistent"]</xpath>
                <success>Invert</success>
              </Operation>
              <Operation Class="PatchOperationTest">
                <xpath>Defs/ThingDef[defName="TargetDef"]</xpath>
                <success>Never</success>
              </Operation>
              <Operation Class="PatchOperationAdd" MayRequire="some.missing.dlc">
                <xpath>Defs/ThingDef[defName="TargetDef"]</xpath>
                <value><techLevel>Spacer</techLevel></value>
              </Operation>
            </Patch>
            """;

        var patchRow = MakePatchRow("author.testmod", "Test Mod", "Patches/Flow.xml", patchXml);
        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ludeon.rimworld", "author.testmod" };
        var activeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Core", "Test Mod" };

        var report = _engine.DryRun(defsDoc, [], [patchRow], "author.testmod", activeIds, activeNames);
        var ops = report.Files[0].Operations;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(ops[0].Status, Is.EqualTo(PatchOperationStatus.Succeeded));
            Assert.That(ops[0].MatchedCount, Is.EqualTo(1));
            Assert.That(ops[1].Status, Is.EqualTo(PatchOperationStatus.Succeeded));
            Assert.That(ops[1].Warnings, Is.Empty);
            Assert.That(ops[1].Children, Has.Count.EqualTo(1));
            Assert.That(ops[1].Children![0].AfterSnippet, Does.Contain("<label>from-nomatch</label>"));
            Assert.That(ops[2].Status, Is.EqualTo(PatchOperationStatus.Failed));
            Assert.That(ops[2].Children, Has.Count.EqualTo(2));
            Assert.That(ops[2].Children![1].Warnings, Has.Some.Contains("XPath matched 0 nodes"));
            Assert.That(ops[3].Status, Is.EqualTo(PatchOperationStatus.Succeeded));
            Assert.That(ops[3].SuccessMode, Is.EqualTo("Always"));
            Assert.That(ops[3].Warnings, Has.Some.Contains("XPath matched 0 nodes"));
            Assert.That(ops[4].Status, Is.EqualTo(PatchOperationStatus.Succeeded));
            Assert.That(ops[4].SuccessMode, Is.EqualTo("Invert"));
            Assert.That(ops[5].Status, Is.EqualTo(PatchOperationStatus.Failed));
            Assert.That(ops[5].SuccessMode, Is.EqualTo("Never"));
            Assert.That(ops[6].Status, Is.EqualTo(PatchOperationStatus.Skipped));
            Assert.That(ops[6].Warnings, Has.Some.Contains("MayRequire"));
        }
    }

    [Test]
    public void DryRun_findmod_matches_display_name_not_package_id_and_skips_unsupported_custom_ops()
    {
        var defsDoc = XDocument.Parse("""
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef>
                <defName>FindModTarget</defName>
                <label>initial</label>
              </ThingDef>
            </Defs>
            """);

        var patchXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <Patch>
              <Operation Class="PatchOperationFindMod">
                <mods>
                  <li>My Cool Mod</li>
                </mods>
                <match Class="PatchOperationReplace">
                  <xpath>Defs/ThingDef[defName="FindModTarget"]/label</xpath>
                  <value><label>matched-by-name</label></value>
                </match>
              </Operation>
              <Operation Class="PatchOperationFindMod">
                <mods>
                  <li>author.mycoolmod</li>
                </mods>
                <match Class="PatchOperationReplace">
                  <xpath>Defs/ThingDef[defName="FindModTarget"]/label</xpath>
                  <value><label>should-not-match-packageid</label></value>
                </match>
              </Operation>
              <Operation Class="AlienRace.PatchOperationCustomThing">
                <xpath>Defs/ThingDef[defName="FindModTarget"]</xpath>
              </Operation>
            </Patch>
            """;

        var patchRow = MakePatchRow("author.testmod", "Test Mod", "Patches/FindMod.xml", patchXml);
        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ludeon.rimworld",
            "author.mycoolmod",
            "author.testmod",
        };
        var activeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Core",
            "My Cool Mod",
            "Test Mod",
        };

        var report = _engine.DryRun(defsDoc, [], [patchRow], "author.testmod", activeIds, activeNames);
        var ops = report.Files[0].Operations;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True);
            Assert.That(report.UnsupportedOperations, Is.EqualTo(1));
            Assert.That(ops[0].Status, Is.EqualTo(PatchOperationStatus.Succeeded));
            Assert.That(ops[0].Children![0].AfterSnippet, Does.Contain("<label>matched-by-name</label>"));
            Assert.That(ops[1].Status, Is.EqualTo(PatchOperationStatus.Succeeded));
            Assert.That(ops[1].Children, Is.Empty);
            Assert.That(ops[1].Warnings, Has.Some.Contains("matches an active packageId"));
            Assert.That(ops[1].Warnings, Has.Some.Contains("not active in load order"));
            Assert.That(ops[2].Status, Is.EqualTo(PatchOperationStatus.Unsupported));
            Assert.That(ops[2].Warnings, Has.Some.Contains("Unsupported custom PatchOperation 'AlienRace.PatchOperationCustomThing' skipped."));
        }
    }

    [Test]
    public void DryRun_runs_fixture_xmlonly_widget_patch_with_before_after_diff_and_provenance()
    {
        var itemsPath = Path.Combine(Repo.Fixtures, "XmlOnly", "Common", "Defs", "Items.xml");
        var widgetPatchPath = Path.Combine(Repo.Fixtures, "XmlOnly", "Common", "Patches", "Widget.xml");

        var defsDoc = XDocument.Load(itemsPath);
        const string defKey = "subcore.fixture.xmlonly|Common/Defs/Items.xml|3|ThingDef|SubcoreFixture_Widget";
        defsDoc.Root!.Elements().First().AddAnnotation(defKey);

        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ludeon.rimworld",
            "subcore.fixture.xmlonly",
        };
        var activeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Core",
            "Subcore XmlOnly Fixture",
        };

        var report = _engine.DryRunSingleFile(
            defsDoc,
            [],
            widgetPatchPath,
            "subcore.fixture.xmlonly",
            "Subcore XmlOnly Fixture",
            activeIds,
            activeNames);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True);
            Assert.That(report.FilesTested, Is.EqualTo(1));
            Assert.That(report.TotalOperations, Is.EqualTo(1));
            Assert.That(report.SucceededOperations, Is.EqualTo(1));
            var op = report.Files[0].Operations[0];
            Assert.That(op.Status, Is.EqualTo(PatchOperationStatus.Succeeded));
            Assert.That(op.MatchedCount, Is.EqualTo(1));
            Assert.That(op.BeforeSnippet, Does.Contain("<MarketValue>1</MarketValue>"));
            Assert.That(op.AfterSnippet, Does.Contain("<MarketValue>2</MarketValue>"));
            Assert.That(op.AffectedDefKeys, Is.EqualTo(new[] { defKey }));
        }

        var patchRow = MakePatchRow(
            "subcore.fixture.xmlonly",
            "Subcore XmlOnly Fixture",
            "Common/Patches/Widget.xml",
            File.ReadAllText(widgetPatchPath));

        var patchedDoc = _engine.ApplyPatches(defsDoc, [patchRow], activeIds, activeNames, out var appliedNotes);
        var marketValueEl = patchedDoc.Root!.Element("ThingDef")!.Element("statBases")!.Element("MarketValue")!;
        var note = marketValueEl.Annotation<AppliedPatchNote>();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(marketValueEl.Value, Is.EqualTo("2"));
            Assert.That(note, Is.Not.Null);
            Assert.That(note!.ModPackageId, Is.EqualTo("subcore.fixture.xmlonly"));
            Assert.That(note.OperationType, Is.EqualTo("PatchOperationReplace"));
            Assert.That(note.AffectedDefKeys, Is.EqualTo(new[] { defKey }));
            Assert.That(appliedNotes, Has.Count.EqualTo(1));
        }
    }

    private static DefPatchFileRow MakePatchRow(string packageId, string modName, string sourceFile, string rawXml)
    {
        return new DefPatchFileRow(
            $"{packageId}|{sourceFile}",
            packageId,
            modName,
            sourceFile,
            sourceFile,
            rawXml);
    }
}
