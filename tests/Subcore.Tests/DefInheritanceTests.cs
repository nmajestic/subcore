using System.Xml.Linq;
using NUnit.Framework;
using Subcore.Core.Defs;

namespace Subcore.Tests;

public class DefInheritanceTests
{
    [Test]
    public void ResolveAll_merges_three_level_chain_lists_keyed_nodes_and_inherit_false()
    {
        var rawDefs = new List<RawDefRow>
        {
            MakeDef(
                key: "ludeon.rimworld|Defs/Base.xml|1|ThingDef|GrandBase",
                defType: "ThingDef",
                defName: null,
                xmlName: "GrandBase",
                parentName: null,
                isAbstract: true,
                classAttr: "ThingWithComps",
                modPackageId: "ludeon.rimworld",
                modName: "Core",
                sourceFile: "Defs/Base.xml",
                startLine: 1,
                rawXml: """
                    <ThingDef Name="GrandBase" Abstract="True" Class="ThingWithComps">
                      <thingClass>ThingWithComps</thingClass>
                      <statBases>
                        <MaxHitPoints>100</MaxHitPoints>
                        <MarketValue>10</MarketValue>
                      </statBases>
                      <thingCategories>
                        <li>ResourcesRaw</li>
                      </thingCategories>
                      <comps>
                        <li Class="CompProperties_Forbiddable" />
                      </comps>
                    </ThingDef>
                    """),
            MakeDef(
                key: "ludeon.rimworld.royalty|Defs/Mid.xml|10|ThingDef|MidBase",
                defType: "ThingDef",
                defName: null,
                xmlName: "MidBase",
                parentName: "GrandBase",
                isAbstract: true,
                classAttr: null,
                modPackageId: "ludeon.rimworld.royalty",
                modName: "Royalty",
                sourceFile: "Defs/Mid.xml",
                startLine: 10,
                rawXml: """
                    <ThingDef Name="MidBase" ParentName="GrandBase" Abstract="True">
                      <statBases>
                        <MarketValue>25</MarketValue>
                        <Mass>1.5</Mass>
                      </statBases>
                      <thingCategories>
                        <li>Manufactured</li>
                      </thingCategories>
                      <costList>
                        <Steel>10</Steel>
                      </costList>
                    </ThingDef>
                    """),
            MakeDef(
                key: "my.mod|Defs/Items.xml|20|ThingDef|MyWidget",
                defType: "ThingDef",
                defName: "MyWidget",
                xmlName: null,
                parentName: "MidBase",
                isAbstract: false,
                classAttr: null,
                modPackageId: "my.mod",
                modName: "My Mod",
                sourceFile: "Defs/Items.xml",
                startLine: 20,
                rawXml: """
                    <ThingDef ParentName="MidBase">
                      <defName>MyWidget</defName>
                      <label>my widget</label>
                      <statBases>
                        <MarketValue>50</MarketValue>
                      </statBases>
                      <costList Inherit="False">
                        <Gold>2</Gold>
                      </costList>
                      <comps>
                        <li Class="CompProperties_Power">
                          <compClass>CompPowerTrader</compClass>
                        </li>
                      </comps>
                    </ThingDef>
                    """)
        };

        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ludeon.rimworld",
            "ludeon.rimworld.royalty",
            "my.mod"
        };

        var resolved = DefInheritanceResolver.ResolveAll(
            rawDefs,
            [],
            activeIds,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Core", "Royalty", "My Mod" });

        var widget = resolved.Single(d => d.DefName == "MyWidget");
        Assert.That(widget.Warnings, Is.Empty);
        Assert.That(widget.InheritanceChain, Is.EqualTo(new[] { "GrandBase", "MidBase" }));
        Assert.That(widget.ClassAttr, Is.EqualTo("ThingWithComps"));
        Assert.That(widget.FinalXml.Attribute("Name"), Is.Null);
        Assert.That(widget.FinalXml.Attribute("ParentName"), Is.Null);
        Assert.That(widget.FinalXml.Attribute("Abstract"), Is.Null);
        Assert.That(widget.FinalXml.Attribute("Class")?.Value, Is.EqualTo("ThingWithComps"));

        Assert.That(widget.FinalXml.Element("label")?.Value, Is.EqualTo("my widget"));
        Assert.That(widget.FinalXml.Element("thingClass")?.Value, Is.EqualTo("ThingWithComps"));

        var statBases = widget.FinalXml.Element("statBases")!;
        Assert.That(statBases.Element("MaxHitPoints")?.Value, Is.EqualTo("100"));
        Assert.That(statBases.Element("Mass")?.Value, Is.EqualTo("1.5"));
        Assert.That(statBases.Element("MarketValue")?.Value, Is.EqualTo("50"));

        var categories = widget.FinalXml.Element("thingCategories")!.Elements("li").Select(e => e.Value).ToList();
        Assert.That(categories, Is.EqualTo(new[] { "ResourcesRaw", "Manufactured" }));

        var costList = widget.FinalXml.Element("costList")!;
        Assert.That(costList.Attribute("Inherit"), Is.Null);
        Assert.That(costList.Element("Steel"), Is.Null);
        Assert.That(costList.Element("Gold")?.Value, Is.EqualTo("2"));

        var comps = widget.FinalXml.Element("comps")!.Elements("li").ToList();
        Assert.That(comps, Has.Count.EqualTo(2));
        Assert.That(comps[0].Attribute("Class")?.Value, Is.EqualTo("CompProperties_Forbiddable"));
        Assert.That(comps[1].Attribute("Class")?.Value, Is.EqualTo("CompProperties_Power"));
        Assert.That(comps[1].Element("compClass")?.Value, Is.EqualTo("CompPowerTrader"));
    }

    [Test]
    public void ResolveAll_filters_may_require_and_may_require_any_of_on_defs_and_fields()
    {
        var rawDefs = new List<RawDefRow>
        {
            MakeDef(
                key: "my.mod|Defs/Items.xml|1|ThingDef|ActiveItem",
                defType: "ThingDef",
                defName: "ActiveItem",
                xmlName: null,
                parentName: null,
                isAbstract: false,
                classAttr: null,
                modPackageId: "my.mod",
                modName: "My Mod",
                sourceFile: "Defs/Items.xml",
                startLine: 1,
                rawXml: """
                    <ThingDef MayRequire="ludeon.rimworld,ludeon.rimworld.biotech">
                      <defName>ActiveItem</defName>
                      <label>active item</label>
                      <keepField MayRequireAnyOf="ludeon.rimworld.ideology,ludeon.rimworld.biotech">yes</keepField>
                      <dropField MayRequire="ludeon.rimworld.royalty">no</dropField>
                      <dropAnyField MayRequireAnyOf="ludeon.rimworld.royalty,ludeon.rimworld.anomaly">no</dropAnyField>
                    </ThingDef>
                    """),
            MakeDef(
                key: "my.mod|Defs/Items.xml|10|ThingDef|DroppedDef",
                defType: "ThingDef",
                defName: "DroppedDef",
                xmlName: null,
                parentName: null,
                isAbstract: false,
                classAttr: null,
                modPackageId: "my.mod",
                modName: "My Mod",
                sourceFile: "Defs/Items.xml",
                startLine: 10,
                rawXml: """
                    <ThingDef MayRequire="ludeon.rimworld,ludeon.rimworld.royalty">
                      <defName>DroppedDef</defName>
                      <label>dropped</label>
                    </ThingDef>
                    """)
        };

        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Ludeon.RimWorld",
            "Ludeon.RimWorld.Biotech",
            "my.mod"
        };

        var resolved = DefInheritanceResolver.ResolveAll(
            rawDefs,
            [],
            activeIds,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Core", "Biotech", "My Mod" });

        Assert.That(resolved, Has.Count.EqualTo(1));
        var active = resolved[0];
        Assert.That(active.DefName, Is.EqualTo("ActiveItem"));
        Assert.That(active.FinalXml.Element("keepField")?.Value, Is.EqualTo("yes"));
        Assert.That(active.FinalXml.Element("dropField"), Is.Null);
        Assert.That(active.FinalXml.Element("dropAnyField"), Is.Null);
    }

    [Test]
    public void ResolveAll_applies_patches_before_inheritance_distinguishes_as_written_vs_as_loaded_and_tracks_provenance()
    {
        var rawDefs = new List<RawDefRow>
        {
            MakeDef(
                key: "ludeon.rimworld|Defs/Base.xml|1|ThingDef|ResourceBase",
                defType: "ThingDef",
                defName: null,
                xmlName: "ResourceBase",
                parentName: null,
                isAbstract: true,
                classAttr: null,
                modPackageId: "ludeon.rimworld",
                modName: "Core",
                sourceFile: "Defs/Base.xml",
                startLine: 1,
                rawXml: """
                    <ThingDef Name="ResourceBase" Abstract="True">
                      <stackLimit>75</stackLimit>
                      <statBases>
                        <MarketValue>1.0</MarketValue>
                      </statBases>
                    </ThingDef>
                    """),
            MakeDef(
                key: "ludeon.rimworld|Defs/Items.xml|10|ThingDef|Steel",
                defType: "ThingDef",
                defName: "Steel",
                xmlName: null,
                parentName: "ResourceBase",
                isAbstract: false,
                classAttr: null,
                modPackageId: "ludeon.rimworld",
                modName: "Core",
                sourceFile: "Defs/Items.xml",
                startLine: 10,
                rawXml: """
                    <ThingDef ParentName="ResourceBase">
                      <defName>Steel</defName>
                      <label>steel</label>
                    </ThingDef>
                    """)
        };

        var patchFiles = new List<DefPatchFileRow>
        {
            new(
                "ludeon.rimworld.royalty|Patches/Official.xml",
                "ludeon.rimworld.royalty",
                "Royalty",
                "Patches/Official.xml",
                "/game/Data/Royalty/Patches/Official.xml",
                "<Patch />"),
            new(
                "my.mod|Patches/Widget.xml",
                "my.mod",
                "MyMod",
                "Patches/Widget.xml",
                "/mods/MyMod/Patches/Widget.xml",
                "<Patch />")
        };

        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ludeon.rimworld",
            "ludeon.rimworld.royalty",
            "my.mod"
        };
        var activeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Core",
            "Royalty",
            "MyMod"
        };
        var applicator = new MockPatchApplicator();

        var rawResult = DefInheritanceResolver.ResolveAll(
            rawDefs, patchFiles, activeIds, activeNames, DefResolutionMode.Raw, applicator);
        var rawSteel = rawResult.Single(d => d.DefName == "Steel");
        Assert.That(rawSteel.InheritanceChain, Is.Empty);
        Assert.That(rawSteel.FinalXml.Element("stackLimit"), Is.Null);
        Assert.That(rawSteel.Provenance.All(p => p.OriginKind == "self"), Is.True);

        var asWrittenResult = DefInheritanceResolver.ResolveAll(
            rawDefs, patchFiles, activeIds, activeNames, DefResolutionMode.AsWritten, applicator);
        var writtenSteel = asWrittenResult.Single(d => d.DefName == "Steel");
        Assert.That(writtenSteel.FinalXml.Element("stackLimit")?.Value, Is.EqualTo("100"));
        Assert.That(writtenSteel.FinalXml.Element("statBases")?.Element("MarketValue")?.Value, Is.EqualTo("1.0"));

        var asLoadedResult = DefInheritanceResolver.ResolveAll(
            rawDefs, patchFiles, activeIds, activeNames, DefResolutionMode.AsLoaded, applicator);
        var loadedSteel = asLoadedResult.Single(d => d.DefName == "Steel");
        Assert.That(loadedSteel.FinalXml.Element("stackLimit")?.Value, Is.EqualTo("100"));
        Assert.That(loadedSteel.FinalXml.Element("statBases")?.Element("MarketValue")?.Value, Is.EqualTo("3.5"));

        var labelProv = loadedSteel.Provenance.Single(p => p.FieldPath == "label");
        Assert.That(labelProv.OriginKind, Is.EqualTo("self"));
        Assert.That(labelProv.ValuePreview, Is.EqualTo("steel"));

        var stackProv = loadedSteel.Provenance.Single(p => p.FieldPath == "stackLimit");
        Assert.That(stackProv.OriginKind, Is.EqualTo("patch"));
        Assert.That(stackProv.SourceLabel, Is.EqualTo("patch Royalty (Patches/Official.xml op #1)"));
        Assert.That(stackProv.ValuePreview, Is.EqualTo("100"));

        var mvProv = loadedSteel.Provenance.Single(p => p.FieldPath == "statBases/MarketValue");
        Assert.That(mvProv.OriginKind, Is.EqualTo("patch"));
        Assert.That(mvProv.SourceLabel, Is.EqualTo("patch MyMod (Patches/Widget.xml op #1)"));
        Assert.That(mvProv.ValuePreview, Is.EqualTo("3.5"));
    }

    [Test]
    public void ResolveAll_handles_missing_and_circular_parents_gracefully()
    {
        var rawDefs = new List<RawDefRow>
        {
            MakeDef(
                key: "my.mod|Defs/Bad.xml|1|ThingDef|MissingParentChild",
                defType: "ThingDef",
                defName: "MissingParentChild",
                xmlName: null,
                parentName: "DoesNotExist",
                isAbstract: false,
                classAttr: null,
                modPackageId: "my.mod",
                modName: "My Mod",
                sourceFile: "Defs/Bad.xml",
                startLine: 1,
                rawXml: """
                    <ThingDef ParentName="DoesNotExist">
                      <defName>MissingParentChild</defName>
                      <label>orphan</label>
                    </ThingDef>
                    """),
            MakeDef(
                key: "my.mod|Defs/Bad.xml|10|ThingDef|CycleA",
                defType: "ThingDef",
                defName: "CycleA",
                xmlName: "CycleA",
                parentName: "CycleB",
                isAbstract: false,
                classAttr: null,
                modPackageId: "my.mod",
                modName: "My Mod",
                sourceFile: "Defs/Bad.xml",
                startLine: 10,
                rawXml: """
                    <ThingDef Name="CycleA" ParentName="CycleB">
                      <defName>CycleA</defName>
                    </ThingDef>
                    """),
            MakeDef(
                key: "my.mod|Defs/Bad.xml|20|ThingDef|CycleB",
                defType: "ThingDef",
                defName: "CycleB",
                xmlName: "CycleB",
                parentName: "CycleA",
                isAbstract: false,
                classAttr: null,
                modPackageId: "my.mod",
                modName: "My Mod",
                sourceFile: "Defs/Bad.xml",
                startLine: 20,
                rawXml: """
                    <ThingDef Name="CycleB" ParentName="CycleA">
                      <defName>CycleB</defName>
                    </ThingDef>
                    """)
        };

        var activeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "my.mod" };
        var resolved = DefInheritanceResolver.ResolveAll(
            rawDefs,
            [],
            activeIds,
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "My Mod" });

        var missing = resolved.Single(d => d.DefName == "MissingParentChild");
        Assert.That(missing.FinalXml.Element("label")?.Value, Is.EqualTo("orphan"));
        Assert.That(missing.Warnings, Has.Some.Contains("ParentName 'DoesNotExist' not found."));

        var cycleA = resolved.Single(d => d.DefName == "CycleA");
        Assert.That(cycleA.Warnings, Has.Some.Contains("Circular ParentName inheritance detected involving 'CycleA'."));
    }

    private static RawDefRow MakeDef(
        string key,
        string defType,
        string? defName,
        string? xmlName,
        string? parentName,
        bool isAbstract,
        string? classAttr,
        string modPackageId,
        string modName,
        string sourceFile,
        int startLine,
        string rawXml)
    {
        return new RawDefRow(
            key,
            defType,
            defName,
            xmlName,
            parentName,
            isAbstract,
            classAttr,
            null,
            null,
            null,
            modPackageId,
            modName,
            sourceFile,
            $"/mods/{modPackageId}/{sourceFile}",
            startLine,
            startLine + 5,
            rawXml);
    }

    private sealed class MockPatchApplicator : IPatchApplicator
    {
        public XDocument ApplyPatches(
            XDocument rawDefsDocument,
            IReadOnlyList<DefPatchFileRow> patchFiles,
            IReadOnlySet<string> activePackageIds,
            IReadOnlySet<string> activeModNames,
            out IReadOnlyList<AppliedPatchNote> appliedNotes)
        {
            var doc = rawDefsDocument;
            var notes = new List<AppliedPatchNote>();

            foreach (var patch in patchFiles)
            {
                var resourceBase = doc.Root?.Elements()
                    .FirstOrDefault(e => e.Attribute("Name")?.Value == "ResourceBase");
                if (resourceBase is null)
                    continue;

                var defKey = resourceBase.Annotation<string>() ?? "unknown";

                if (patch.ModPackageId == "ludeon.rimworld.royalty")
                {
                    var stackLimit = resourceBase.Element("stackLimit");
                    if (stackLimit is not null)
                    {
                        stackLimit.Value = "100";
                        var note = new AppliedPatchNote(
                            patch.ModPackageId,
                            patch.ModName,
                            patch.SourceFile,
                            1,
                            "PatchOperationReplace",
                            "Defs/ThingDef[@Name='ResourceBase']/stackLimit",
                            [defKey]);
                        stackLimit.AddAnnotation(note);
                        notes.Add(note);
                    }
                }
                else if (patch.ModPackageId == "my.mod")
                {
                    var marketValue = resourceBase.Element("statBases")?.Element("MarketValue");
                    if (marketValue is not null)
                    {
                        marketValue.Value = "3.5";
                        var note = new AppliedPatchNote(
                            patch.ModPackageId,
                            patch.ModName,
                            patch.SourceFile,
                            1,
                            "PatchOperationReplace",
                            "Defs/ThingDef[@Name='ResourceBase']/statBases/MarketValue",
                            [defKey]);
                        marketValue.AddAnnotation(note);
                        notes.Add(note);
                    }
                }
            }

            appliedNotes = notes;
            return doc;
        }
    }
}
