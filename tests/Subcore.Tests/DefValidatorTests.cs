using System.Diagnostics;
using System.Xml.Linq;
using NUnit.Framework;
using Subcore.Core.Defs;
using Subcore.Core.Index;

namespace Subcore.Tests;

public class DefValidatorTests
{
    private string _tempDir = null!;
    private SourceIndexHandle _handle = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-def-validator-test-").FullName;
        var source = """
            using System;
            using System.Collections.Generic;
            using System.Xml;

            namespace Verse
            {
                [AttributeUsage(AttributeTargets.Field, AllowMultiple = true)]
                public sealed class LoadAliasAttribute : Attribute
                {
                    public string alias;
                    public LoadAliasAttribute(string alias) { this.alias = alias; }
                }

                [AttributeUsage(AttributeTargets.Field)]
                public sealed class UnsavedAttribute : Attribute { }

                [AttributeUsage(AttributeTargets.Field)]
                public sealed class NoTranslateAttribute : Attribute { }

                [AttributeUsage(AttributeTargets.Field)]
                public sealed class MustTranslateAttribute : Attribute { }

                public enum Tradeability
                {
                    None,
                    Sellable,
                    Buyable,
                    All
                }

                [Flags]
                public enum FoodTypeFlags
                {
                    None = 0,
                    Vegetable = 1,
                    Meat = 2,
                    Corpse = 4,
                    Seed = 8
                }

                public class ThingDefCountClass
                {
                    public ThingDef thingDef;
                    public int count = 1;

                    public void LoadDataFromXmlCustom(XmlNode xmlRoot) { }
                }

                public class Def
                {
                    [NoTranslate]
                    public string defName;

                    [MustTranslate]
                    public string label = "defaultLabel";

                    [MustTranslate]
                    public string description;

                    [Unsaved]
                    public int shortHash;
                }

                public class GraphicData
                {
                    public string texPath;
                    public Type graphicClass;
                }

                public class ThingCategoryDef : Def
                {
                }

                public abstract class BuildableDef : Def
                {
                    public GraphicData graphicData;
                }

                public class TerrainDef : BuildableDef
                {
                    public bool passable = true;
                }

                public class ThingDef : BuildableDef
                {
                    [LoadAlias("oldMass")]
                    public float mass = 1.5f;

                    public int hitPoints = 100;

                    public bool stackable = true;

                    public Tradeability tradeability = Tradeability.All;

                    public FoodTypeFlags foodType = FoodTypeFlags.None;

                    public List<ThingDefCountClass> costList = new List<ThingDefCountClass>();

                    public List<RimWorld.StatModifier> statBases = new List<RimWorld.StatModifier>();

                    public List<ThingCategoryDef> thingCategories = new List<ThingCategoryDef>();

                    public List<CompProperties> comps = new List<CompProperties>();

                    public ThingDef linkedDef;

                    public BuildableDef buildableRef;

                    public List<BuildableDef> buildables = new List<BuildableDef>();

                    public Type thingClass;
                }

                public class SongDef : Def
                {
                    public string clipPath;
                }

                public class RecipeDef : Def
                {
                    public float workAmount = 100f;
                    public List<ThingDef> fixedIngredientFilterDefs = new List<ThingDef>();
                }

                public class CompProperties
                {
                    public Type compClass;
                }
            }

            namespace RimWorld
            {
                using Verse;

                public class StatModifier
                {
                    public void LoadDataFromXmlCustom(XmlNode xmlRoot) { }
                }

                public class CompProperties_Power : CompProperties
                {
                    public float basePowerConsumption = 100f;
                }
            }
            """;

        var dllPath = CompileAssembly("SyntheticValidatorRimWorld", source);
        var symbolsDbPath = Path.Combine(_tempDir, "symbols.db");
        using (var db = SymbolGraphSchema.Open(symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(db);
            IlIndexer.IndexAssembly(dllPath, db);
        }

        _handle = new SourceIndexHandle(
            "synthetic-validator-build",
            symbolsDbPath,
            Path.Combine(_tempDir, "source"),
            null,
            null);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void Validate_reports_zero_issues_on_clean_defs_including_load_alias_flags_enum_and_custom_xml()
    {
        using var mapper = new DefFieldMapper(_handle);
        var activePkgs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ludeon.rimworld",
            "test.cleanmod"
        };

        var defs = new List<RawDefRow>
        {
            MakeRawDef(
                "ludeon.rimworld",
                "Defs/Core.xml",
                1,
                """
                <ThingDef Name="BaseItem" Abstract="True">
                  <stackable>true</stackable>
                  <tradeability>All</tradeability>
                </ThingDef>
                """),
            MakeRawDef(
                "ludeon.rimworld",
                "Defs/Core.xml",
                6,
                """
                <ThingDef ParentName="BaseItem">
                  <defName>Steel</defName>
                  <label>steel</label>
                  <mass>0.5</mass>
                </ThingDef>
                """),
            MakeRawDef(
                "test.cleanmod",
                "Defs/CleanItems.xml",
                10,
                """
                <ThingDef ParentName="BaseItem">
                  <defName>Clean_Widget</defName>
                  <label>clean widget</label>
                  <oldMass>2.25</oldMass>
                  <hitPoints>150</hitPoints>
                  <stackable>false</stackable>
                  <tradeability>Sellable</tradeability>
                  <foodType>Vegetable, Meat</foodType>
                  <linkedDef>Steel</linkedDef>
                  <costList>
                    <Steel>50</Steel>
                  </costList>
                  <statBases>
                    <MarketValue>120</MarketValue>
                  </statBases>
                  <comps>
                    <li Class="CompProperties_Power">
                      <basePowerConsumption>250</basePowerConsumption>
                    </li>
                  </comps>
                </ThingDef>
                """)
        };

        var report = DefValidator.Validate(defs, mapper, activePkgs, targetModPackageId: "test.cleanmod");

        Assert.That(report.Ok, Is.True, DefValidator.FormatReport(report));
        Assert.That(report.DefsChecked, Is.EqualTo(1));
        Assert.That(report.ErrorCount, Is.EqualTo(0));
        Assert.That(report.WarningCount, Is.EqualTo(0));
        Assert.That(report.Files, Is.Empty);
    }

    [Test]
    public void Validate_catches_unknown_field_with_did_you_mean_wrong_types_and_bad_enum()
    {
        using var mapper = new DefFieldMapper(_handle);
        var activePkgs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ludeon.rimworld",
            "test.badmod"
        };

        var defs = new List<RawDefRow>
        {
            MakeRawDef(
                "test.badmod",
                "Defs/BrokenFields.xml",
                20,
                """
                <ThingDef>
                  <defName>Bad_Item</defName>
                  <label>bad item</label>
                  <hitPoint>not_an_int</hitPoint>
                  <hitPoints>abc</hitPoints>
                  <stackable>maybe</stackable>
                  <mass>not_a_float</mass>
                  <tradeability>Selleble</tradeability>
                  <foodType>Vegetable, Cheese</foodType>
                  <shortHash>123</shortHash>
                  <comps>
                    <li Class="CompProperties_Power">
                      <basePowerConsumtion>50</basePowerConsumtion>
                    </li>
                  </comps>
                </ThingDef>
                """)
        };

        var report = DefValidator.Validate(defs, mapper, activePkgs, targetModPackageId: "test.badmod");

        Assert.That(report.Ok, Is.False);
        Assert.That(report.Files, Has.Count.EqualTo(1));

        var file = report.Files[0];
        Assert.That(file.File, Is.EqualTo("Defs/BrokenFields.xml"));

        var unknownHitPoint = file.Errors.FirstOrDefault(e => e.Code == "unknown_field" && e.Message.Contains("hitPoint"));
        Assert.That(unknownHitPoint, Is.Not.Null);
        Assert.That(unknownHitPoint!.Line, Is.EqualTo(23));
        Assert.That(unknownHitPoint.Fix, Does.Contain("hitPoints"));

        var unknownNested = file.Errors.FirstOrDefault(e => e.Code == "unknown_field" && e.Message.Contains("basePowerConsumtion"));
        Assert.That(unknownNested, Is.Not.Null);
        Assert.That(unknownNested!.Fix, Does.Contain("basePowerConsumption"));

        Assert.That(file.Errors.Count(e => e.Code == "invalid_value"), Is.EqualTo(3));

        var badTradeability = file.Errors.FirstOrDefault(e => e.Code == "invalid_enum" && e.Message.Contains("Selleble"));
        Assert.That(badTradeability, Is.Not.Null);
        Assert.That(badTradeability!.Fix, Does.Contain("Sellable"));

        var badFood = file.Errors.FirstOrDefault(e => e.Code == "invalid_enum" && e.Message.Contains("Cheese"));
        Assert.That(badFood, Is.Not.Null);

        var unsavedWarn = file.Warnings.FirstOrDefault(w => w.Code == "unsaved_field");
        Assert.That(unsavedWarn, Is.Not.Null);
        Assert.That(unsavedWarn!.Message, Does.Contain("shortHash"));
    }

    [Test]
    public void Validate_catches_missing_def_ref_respects_may_require_and_scopes_duplicate_def_names_per_root_type()
    {
        using var mapper = new DefFieldMapper(_handle);
        var activePkgs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ludeon.rimworld",
            "test.refmod"
        };

        var defs = new List<RawDefRow>
        {
            MakeRawDef(
                "ludeon.rimworld",
                "Defs/Core.xml",
                1,
                """
                <ThingDef>
                  <defName>Steel</defName>
                  <label>steel</label>
                </ThingDef>
                """),
            MakeRawDef(
                "test.refmod",
                "Defs/Refs.xml",
                5,
                """
                <ThingDef>
                  <defName>SharedName</defName>
                  <label>thing one</label>
                  <linkedDef>Steal</linkedDef>
                  <linkedDef MayRequire="other.inactive.mod">MissingInactiveModDef</linkedDef>
                </ThingDef>
                """),
            MakeRawDef(
                "test.refmod",
                "Defs/Recipes.xml",
                1,
                """
                <RecipeDef>
                  <defName>SharedName</defName>
                  <label>recipe with same defName as ThingDef</label>
                  <fixedIngredientFilterDefs>
                    <li>Steel</li>
                    <li>MissingListDef</li>
                    <li MayRequire="other.inactive.mod">AlsoInactive</li>
                  </fixedIngredientFilterDefs>
                </RecipeDef>
                """),
            MakeRawDef(
                "test.refmod",
                "Defs/DuplicateThings.xml",
                12,
                """
                <ThingDef>
                  <defName>SharedName</defName>
                  <label>duplicate thing</label>
                </ThingDef>
                """)
        };

        var report = DefValidator.Validate(defs, mapper, activePkgs, targetModPackageId: "test.refmod");

        Assert.That(report.Ok, Is.False);

        var allErrors = report.Files.SelectMany(f => f.Errors).ToList();

        // Missing defRef with suggestion ("Steal" -> "Steel") and missing list DefRef
        var stealErr = allErrors.FirstOrDefault(e => e.Code == "missing_def_ref" && e.Message.Contains("Steal"));
        Assert.That(stealErr, Is.Not.Null);
        Assert.That(stealErr!.Fix, Does.Contain("Steel"));

        Assert.That(allErrors.Any(e => e.Code == "missing_def_ref" && e.Message.Contains("MissingListDef")), Is.True);

        // MayRequire for inactive mod must NOT produce errors
        Assert.That(allErrors.Any(e => e.Message.Contains("MissingInactiveModDef")), Is.False);
        Assert.That(allErrors.Any(e => e.Message.Contains("AlsoInactive")), Is.False);

        // Duplicate defName is flagged on ThingDef files, NOT on RecipeDef (different root Def type)
        var dupErrors = allErrors.Where(e => e.Code == "duplicate_def_name").ToList();
        Assert.That(dupErrors, Has.Count.EqualTo(2));
        Assert.That(dupErrors.Any(e => e.File == "Defs/Recipes.xml"), Is.False);
    }

    [Test]
    public void Validate_catches_missing_def_name_missing_parent_and_undeclared_dlc_dependency_warning()
    {
        using var mapper = new DefFieldMapper(_handle);
        var activePkgs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ludeon.rimworld",
            "ludeon.rimworld.biotech",
            "test.dlcconsumer"
        };

        var defs = new List<RawDefRow>
        {
            MakeRawDef(
                "ludeon.rimworld.biotech",
                "Defs/Biotech.xml",
                1,
                """
                <ThingDef Name="BiotechBase" Abstract="True">
                  <stackable>false</stackable>
                </ThingDef>
                """),
            MakeRawDef(
                "ludeon.rimworld.biotech",
                "Defs/Biotech.xml",
                6,
                """
                <ThingDef ParentName="BiotechBase">
                  <defName>MechlordSuit</defName>
                  <label>mechlord suit</label>
                </ThingDef>
                """),
            MakeRawDef(
                "test.dlcconsumer",
                "Defs/ModDefs.xml",
                3,
                """
                <ThingDef ParentName="BiotechBaze">
                  <label>missing defName and typo parent</label>
                </ThingDef>
                """),
            MakeRawDef(
                "test.dlcconsumer",
                "Defs/ModDefs.xml",
                10,
                """
                <ThingDef ParentName="BiotechBase">
                  <defName>Mod_BiotechChild</defName>
                  <label>uses biotech parent and ref without MayRequire</label>
                  <linkedDef>MechlordSuit</linkedDef>
                </ThingDef>
                """),
            MakeRawDef(
                "test.dlcconsumer",
                "Defs/ModDefs.xml",
                18,
                """
                <ThingDef ParentName="BiotechBase" MayRequire="Ludeon.RimWorld.Biotech">
                  <defName>Mod_GuardedBiotechChild</defName>
                  <label>properly guarded</label>
                  <linkedDef>MechlordSuit</linkedDef>
                </ThingDef>
                """)
        };

        var report = DefValidator.Validate(defs, mapper, activePkgs, targetModPackageId: "test.dlcconsumer");

        Assert.That(report.Ok, Is.False);
        Assert.That(report.Files, Has.Count.EqualTo(1));

        var file = report.Files[0];
        Assert.That(file.Errors.Any(e => e.Code == "missing_def_name" && e.Line == 3), Is.True);

        var missingParent = file.Errors.FirstOrDefault(e => e.Code == "missing_parent");
        Assert.That(missingParent, Is.Not.Null);
        Assert.That(missingParent!.Fix, Does.Contain("BiotechBase"));

        // Unguarded Mod_BiotechChild should emit undeclared_dlc_dep warnings; guarded Mod_GuardedBiotechChild should not
        var dlcWarnings = file.Warnings.Where(w => w.Code == "undeclared_dlc_dep").ToList();
        Assert.That(dlcWarnings, Has.Count.EqualTo(2));
        Assert.That(dlcWarnings.All(w => w.DefName == "Mod_BiotechChild"), Is.True);

        // Now pass biotech as a declared dependency -> zero DLC warnings
        var declaredDeps = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ludeon.rimworld.biotech" };
        var reportWithDep = DefValidator.Validate(
            defs,
            mapper,
            activePkgs,
            targetModPackageId: "test.dlcconsumer",
            declaredDependencies: declaredDeps);

        var warningsWithDep = reportWithDep.Files.SelectMany(f => f.Warnings).Where(w => w.Code == "undeclared_dlc_dep").ToList();
        Assert.That(warningsWithDep, Is.Empty);
    }

    [Test]
    public void Validate_accepts_abstract_base_def_refs_implied_defs_and_songdef_clippath_while_still_catching_fake_implied_refs()
    {
        using var mapper = new DefFieldMapper(_handle);
        var activePkgs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ludeon.rimworld",
            "ludeon.rimworld.ideology",
            "test.edgecases"
        };

        var loadOrder = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["ludeon.rimworld"] = 0,
            ["ludeon.rimworld.ideology"] = 1,
            ["test.edgecases"] = 2
        };

        var defs = new List<RawDefRow>
        {
            MakeRawDef(
                "ludeon.rimworld",
                "Defs/Core.xml",
                1,
                """
                <ThingDef>
                  <defName>Human</defName>
                  <label>human</label>
                </ThingDef>
                """),
            MakeRawDef(
                "ludeon.rimworld",
                "Defs/Core.xml",
                10,
                """
                <ThingDef>
                  <defName>Steel</defName>
                  <label>steel</label>
                </ThingDef>
                """),
            MakeRawDef(
                "ludeon.rimworld",
                "Defs/Core.xml",
                18,
                """
                <ThingDef>
                  <defName>Granite</defName>
                  <label>granite</label>
                </ThingDef>
                """),
            MakeRawDef(
                "ludeon.rimworld",
                "Defs/Core.xml",
                26,
                """
                <TerrainDef>
                  <defName>Bridge</defName>
                  <label>bridge</label>
                </TerrainDef>
                """),
            MakeRawDef(
                "ludeon.rimworld",
                "Defs/Core.xml",
                34,
                """
                <ThingDef>
                  <defName>SharedOverrideDef</defName>
                  <label>core version</label>
                </ThingDef>
                """),
            MakeRawDef(
                "ludeon.rimworld",
                "Defs/CoreAbstract.xml",
                1,
                """
                <ThingDef Name="CoreSharedBase" Abstract="True" ParentName="DlcBase">
                  <linkedDef>DlcOnlyItem</linkedDef>
                </ThingDef>
                """),
            MakeRawDef(
                "ludeon.rimworld.ideology",
                "Defs/Ideology.xml",
                1,
                """
                <ThingDef Name="DlcBase" Abstract="True">
                  <stackable>false</stackable>
                </ThingDef>
                """),
            MakeRawDef(
                "ludeon.rimworld.ideology",
                "Defs/Ideology.xml",
                8,
                """
                <ThingDef>
                  <defName>DlcOnlyItem</defName>
                  <label>dlc only</label>
                </ThingDef>
                """),
            MakeRawDef(
                "ludeon.rimworld.ideology",
                "Defs/Ideology.xml",
                15,
                """
                <ThingDef>
                  <defName>SharedOverrideDef</defName>
                  <label>ideology override</label>
                </ThingDef>
                """),
            MakeRawDef(
                "test.edgecases",
                "Defs/ValidEdgeCases.xml",
                1,
                """
                <ThingDef>
                  <defName>EdgeCase_Valid</defName>
                  <label>valid edge cases</label>
                  <buildableRef>Bridge</buildableRef>
                  <buildables>
                    <li>Steel</li>
                    <li>Bridge</li>
                    <li>Blueprint_Install_Steel</li>
                    <li>FlagstoneGranite</li>
                    <li>Granite_Rough</li>
                  </buildables>
                  <linkedDef>Meat_Human</linkedDef>
                </ThingDef>
                """),
            MakeRawDef(
                "test.edgecases",
                "Defs/Songs.xml",
                1,
                """
                <SongDef>
                  <clipPath>Music/MainTheme</clipPath>
                </SongDef>
                """),
            MakeRawDef(
                "test.edgecases",
                "Defs/InvalidEdgeCases.xml",
                1,
                """
                <ThingDef>
                  <label>missing defName on ThingDef</label>
                  <linkedDef>Meat_NonExistent</linkedDef>
                  <buildableRef>FlagstoneNonExistent</buildableRef>
                </ThingDef>
                """)
        };

        // Core should have zero errors and zero undeclared_dlc_dep warnings for CoreSharedBase or SharedOverrideDef
        var coreReport = DefValidator.Validate(
            defs,
            mapper,
            activePkgs,
            targetModPackageId: "ludeon.rimworld",
            loadOrderByPackageId: loadOrder);

        Assert.That(coreReport.Ok, Is.True, DefValidator.FormatReport(coreReport));
        Assert.That(coreReport.WarningCount, Is.EqualTo(0));

        // Target mod should pass BuildableDef (ThingDef + TerrainDef), Meat_Human, FlagstoneGranite,
        // Blueprint_Install_Steel, Granite_Rough, and SongDef with <clipPath>, while still catching
        // Meat_NonExistent, FlagstoneNonExistent, and missing <defName> on ThingDef.
        var modReport = DefValidator.Validate(
            defs,
            mapper,
            activePkgs,
            targetModPackageId: "test.edgecases",
            loadOrderByPackageId: loadOrder);

        Assert.That(modReport.Ok, Is.False);
        var modErrors = modReport.Files.SelectMany(f => f.Errors).ToList();

        Assert.That(modErrors.Any(e => e.File == "Defs/ValidEdgeCases.xml"), Is.False);
        Assert.That(modErrors.Any(e => e.File == "Defs/Songs.xml"), Is.False);
        Assert.That(modErrors.Any(e => e.Code == "missing_def_name" && e.File == "Defs/InvalidEdgeCases.xml"), Is.True);
        Assert.That(modErrors.Any(e => e.Code == "missing_def_ref" && e.Message.Contains("Meat_NonExistent")), Is.True);
        Assert.That(modErrors.Any(e => e.Code == "missing_def_ref" && e.Message.Contains("FlagstoneNonExistent")), Is.True);
    }

    [Test]
    public void CheckDefs_and_TestPatches_load_explicit_target_mod_under_no_mods()
    {
        var xmlOnlyRoot = Path.GetFullPath(Path.Combine(TestContext.CurrentContext.TestDirectory, "..", "..", "..", "..", "..", "fixtures", "XmlOnly"));
        Assert.That(Directory.Exists(xmlOnlyRoot), Is.True, $"Expected XmlOnly fixture at {xmlOnlyRoot}");

        var gameDbPath = Path.Combine(_tempDir, "game-defs-nomods.db");
        var coreSource = new DefSourceRow(
            "ludeon.rimworld",
            "Core",
            "core",
            Path.Combine(_tempDir, "Core"),
            0,
            "hash",
            DateTimeOffset.UtcNow);

        var coreDefs = new List<RawDefRow>
        {
            MakeRawDef(
                "ludeon.rimworld",
                "Defs/Core.xml",
                1,
                """
                <ThingDef Name="ResourceBase" Abstract="True">
                  <stackable>true</stackable>
                </ThingDef>
                """),
            MakeRawDef(
                "ludeon.rimworld",
                "Defs/Categories.xml",
                1,
                """
                <ThingCategoryDef>
                  <defName>Manufactured</defName>
                  <label>manufactured</label>
                </ThingCategoryDef>
                """)
        };

        using (var conn = DefDatabaseSchema.Open(gameDbPath))
        {
            DefDatabaseSchema.Initialize(conn);
            DefDatabaseSchema.InsertSourceBatch(conn, coreSource, coreDefs, [], [], []);
        }

        var defHandle = new DefDatabaseHandle("synthetic-nomods", gameDbPath, null, [coreSource]);

        var patchReport = DefQueryService.TestPatches(
            defHandle,
            new PatchEngine(),
            targetModPackageId: "subcore.fixture.xmlonly",
            targetModName: "Subcore Fixture: XML Only",
            targetModRoot: xmlOnlyRoot,
            singlePatchFilePath: null,
            includeMods: false);

        Assert.That(patchReport.Ok, Is.True);
        Assert.That(patchReport.TotalOperations, Is.EqualTo(1));
        Assert.That(patchReport.SucceededOperations, Is.EqualTo(1));
        Assert.That(patchReport.Files, Has.Count.EqualTo(1));
        Assert.That(patchReport.Files[0].Operations[0].BeforeSnippet, Does.Contain("<MarketValue>1</MarketValue>"));
        Assert.That(patchReport.Files[0].Operations[0].AfterSnippet, Does.Contain("<MarketValue>2</MarketValue>"));

        var checkReport = DefQueryService.CheckDefs(
            defHandle,
            _handle,
            targetModPackageId: "subcore.fixture.xmlonly",
            targetModRoot: xmlOnlyRoot,
            includeMods: false);

        Assert.That(checkReport.Ok, Is.True, DefValidator.FormatReport(checkReport));
        Assert.That(checkReport.DefsChecked, Is.EqualTo(1));
        Assert.That(checkReport.ErrorCount, Is.EqualTo(0));
    }

    private static RawDefRow MakeRawDef(string modPackageId, string sourceFile, int startLine, string rawXml)
    {
        var el = XElement.Parse(rawXml);
        var defType = el.Name.LocalName;
        var defName = el.Element("defName")?.Value.Trim();
        var xmlName = el.Attribute("Name")?.Value.Trim();
        var parentName = el.Attribute("ParentName")?.Value.Trim();
        var isAbstract = string.Equals(el.Attribute("Abstract")?.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase);
        var classAttr = el.Attribute("Class")?.Value.Trim();
        var mayRequire = el.Attribute("MayRequire")?.Value.Trim();
        var mayRequireAnyOf = el.Attribute("MayRequireAnyOf")?.Value.Trim();
        var label = el.Element("label")?.Value.Trim();
        var lineCount = rawXml.Split('\n').Length;

        return new RawDefRow(
            $"{modPackageId}|{sourceFile}|{startLine}|{defType}|{defName ?? xmlName ?? "anon"}",
            defType,
            defName,
            xmlName,
            parentName,
            isAbstract,
            classAttr,
            mayRequire,
            mayRequireAnyOf,
            label,
            modPackageId,
            modPackageId,
            sourceFile,
            sourceFile,
            startLine,
            startLine + lineCount - 1,
            rawXml);
    }

    private string CompileAssembly(string assemblyName, string sourceCode)
    {
        var projectDir = Path.Combine(_tempDir, assemblyName);
        Directory.CreateDirectory(projectDir);

        var csproj = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>{assemblyName}</AssemblyName>
                <ImplicitUsings>disable</ImplicitUsings>
                <Nullable>disable</Nullable>
              </PropertyGroup>
            </Project>
            """;

        File.WriteAllText(Path.Combine(projectDir, $"{assemblyName}.csproj"), csproj);
        File.WriteAllText(Path.Combine(projectDir, "Code.cs"), sourceCode);

        var psi = new ProcessStartInfo("dotnet", "build -c Release --nologo -v q")
        {
            WorkingDirectory = projectDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();

        Assert.That(proc.ExitCode, Is.EqualTo(0), $"dotnet build failed for {assemblyName}:\n{stdout}\n{stderr}");

        var dllPath = Path.Combine(projectDir, "bin", "Release", "net10.0", $"{assemblyName}.dll");
        Assert.That(File.Exists(dllPath), Is.True, $"Expected built assembly at {dllPath}");
        return dllPath;
    }
}
