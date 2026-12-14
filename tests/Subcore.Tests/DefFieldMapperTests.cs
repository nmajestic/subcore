using System.Diagnostics;
using NUnit.Framework;
using Subcore.Core.Defs;
using Subcore.Core.Index;

namespace Subcore.Tests;

public class DefFieldMapperTests
{
    private string _tempDir = null!;
    private string _symbolsDbPath = null!;
    private SourceIndexHandle _handle = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-def-mapper-test-").FullName;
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

                    [Unsaved]
                    public int shortHash;
                }

                public class SubProps
                {
                    public List<ThingDef> parentDefs;
                }

                public class ThingDef : Def
                {
                    [LoadAlias("oldMass")]
                    public float mass = 1.5f;

                    public bool stackable = true;

                    public Tradeability tradeability = Tradeability.All;

                    [NoTranslate]
                    public string tag = "item";

                    public List<ThingDefCountClass> costList = new List<ThingDefCountClass>();

                    public Dictionary<string, float> statFactors;

                    public ThingDef linkedDef;

                    public List<ThingDef> relatedDefs;

                    public SubProps subProps;

                    public Type thingClass;
                }

                public class SpecialThingDef : ThingDef
                {
                    public SpecialThingDef()
                    {
                        mass = 2.5f;
                    }
                }

                public class CompProperties
                {
                    public Type compClass;
                }
            }

            namespace RimWorld
            {
                using Verse;

                public class CompProperties_Power : CompProperties
                {
                    public float basePowerConsumption = 100f;
                }

                public class AlphaDialog
                {
                    public class Option
                    {
                        public string label;
                    }
                }

                public class ZetaMaker
                {
                    public class Option
                    {
                        public float weight;
                    }

                    public List<Option> options;
                }
            }
            """;

        var dllPath = CompileAssembly("SyntheticRimWorld", source);
        _symbolsDbPath = Path.Combine(_tempDir, "symbols.db");
        using (var db = SymbolGraphSchema.Open(_symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(db);
            IlIndexer.IndexAssembly(dllPath, db);
        }

        _handle = new SourceIndexHandle(
            "synthetic-build",
            _symbolsDbPath,
            Path.Combine(_tempDir, "source"),
            null,
            null);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void ResolveType_maps_def_and_class_names_with_inheritance_attributes_and_aliases()
    {
        using var mapper = new DefFieldMapper(_handle);

        var thingDef = mapper.ResolveType("ThingDef");
        Assert.That(thingDef, Is.Not.Null);
        Assert.That(thingDef!.TypeId, Is.EqualTo("T:Verse.ThingDef"));
        Assert.That(thingDef.FullName, Is.EqualTo("Verse.ThingDef"));
        Assert.That(thingDef.IsDefSubclass, Is.True);
        Assert.That(thingDef.RootDefTypeId, Is.EqualTo("T:Verse.ThingDef"));
        Assert.That(thingDef.HasCustomXmlLoader, Is.False);

        // Inherited fields from Verse.Def + declared fields on Verse.ThingDef
        Assert.That(mapper.LookupField(thingDef.TypeId, "defName"), Is.Not.Null);
        Assert.That(mapper.LookupField(thingDef.TypeId, "label")!.IsMustTranslate, Is.True);
        Assert.That(mapper.LookupField(thingDef.TypeId, "defName")!.IsNoTranslate, Is.True);
        Assert.That(mapper.LookupField(thingDef.TypeId, "shortHash")!.IsUnsaved, Is.True);

        // [LoadAlias] and case-insensitive lookup
        var massField = mapper.LookupField(thingDef.TypeId, "oldMass");
        Assert.That(massField, Is.Not.Null);
        Assert.That(massField!.Name, Is.EqualTo("mass"));
        Assert.That(massField.LoadAliases, Contains.Item("oldMass"));
        Assert.That(mapper.LookupField(thingDef.TypeId, "MASS"), Is.EqualTo(massField));
        Assert.That(mapper.LookupField(thingDef.TypeId, "nonExistentField"), Is.Null);

        // Class="..." resolution with and without namespace
        var compShort = mapper.ResolveType("CompProperties_Power");
        var compFull = mapper.ResolveType("RimWorld.CompProperties_Power");
        Assert.That(compShort, Is.Not.Null);
        Assert.That(compFull, Is.Not.Null);
        Assert.That(compShort!.TypeId, Is.EqualTo("T:RimWorld.CompProperties_Power"));
        Assert.That(compFull!.TypeId, Is.EqualTo(compShort.TypeId));
        Assert.That(compShort.IsDefSubclass, Is.False);
        Assert.That(compShort.RootDefTypeId, Is.Null);
        Assert.That(mapper.LookupField(compShort.TypeId, "compClass"), Is.Not.Null);
        Assert.That(mapper.LookupField(compShort.TypeId, "basePowerConsumption"), Is.Not.Null);
    }

    [Test]
    public void ExtractDefaults_reads_constant_ctor_chains_and_marks_computed_initializers()
    {
        using var mapper = new DefFieldMapper(_handle);

        var thingDef = mapper.ResolveType("ThingDef")!;
        Assert.That(thingDef.FieldLookup["mass"].DefaultValue, Is.EqualTo("1.5"));
        Assert.That(thingDef.FieldLookup["stackable"].DefaultValue, Is.EqualTo("true"));
        Assert.That(thingDef.FieldLookup["tradeability"].DefaultValue, Is.EqualTo("All"));
        Assert.That(thingDef.FieldLookup["tag"].DefaultValue, Is.EqualTo("\"item\""));
        Assert.That(thingDef.FieldLookup["label"].DefaultValue, Is.EqualTo("\"defaultLabel\""));
        Assert.That(thingDef.FieldLookup["costList"].DefaultValue, Is.EqualTo("computed / see .ctor"));
        Assert.That(thingDef.FieldLookup["defName"].DefaultValue, Is.Null);

        // Derived .ctor overrides base .ctor default
        var specialThingDef = mapper.ResolveType("SpecialThingDef")!;
        Assert.That(specialThingDef.RootDefTypeId, Is.EqualTo("T:Verse.ThingDef"));
        Assert.That(specialThingDef.FieldLookup["mass"].DefaultValue, Is.EqualTo("2.5"));
        Assert.That(specialThingDef.FieldLookup["stackable"].DefaultValue, Is.EqualTo("true"));
    }

    [Test]
    public void ClassifyFields_identifies_enums_defrefs_lists_dictionaries_and_custom_xml_loaders()
    {
        using var mapper = new DefFieldMapper(_handle);

        var thingDef = mapper.ResolveType("ThingDef")!;

        var tradeability = thingDef.FieldLookup["tradeability"];
        Assert.That(tradeability.Kind, Is.EqualTo(XmlFieldKind.Enum));
        Assert.That(tradeability.EnumValues, Is.EqualTo(new[] { "None", "Sellable", "Buyable", "All" }));

        var linkedDef = thingDef.FieldLookup["linkedDef"];
        Assert.That(linkedDef.Kind, Is.EqualTo(XmlFieldKind.DefRef));

        var costList = thingDef.FieldLookup["costList"];
        Assert.That(costList.Kind, Is.EqualTo(XmlFieldKind.List));
        Assert.That(costList.ElementTypeId, Is.EqualTo("T:Verse.ThingDefCountClass"));
        Assert.That(costList.ElementTypeName, Is.EqualTo("ThingDefCountClass"));
        Assert.That(costList.ElementHasCustomXml, Is.True);

        var statFactors = thingDef.FieldLookup["statFactors"];
        Assert.That(statFactors.Kind, Is.EqualTo(XmlFieldKind.Dictionary));
        Assert.That(statFactors.KeyTypeId, Is.EqualTo("T:System.String"));
        Assert.That(statFactors.ElementTypeId, Is.EqualTo("T:System.Single"));

        var thingClass = thingDef.FieldLookup["thingClass"];
        Assert.That(thingClass.Kind, Is.EqualTo(XmlFieldKind.TypeRef));

        var countClass = mapper.ResolveType("ThingDefCountClass")!;
        Assert.That(countClass.HasCustomXmlLoader, Is.True);

        Assert.That(mapper.HasCustomXmlLoader("T:RimWorld.QuestGen.SlateRef`1"), Is.True);
        Assert.That(mapper.HasCustomXmlLoader("T:RimWorld.QuestGen.ISlateRef"), Is.True);
    }

    [Test]
    public void ResolveType_handles_self_and_mutually_referential_generic_fields()
    {
        using var mapper = new DefFieldMapper(_handle);

        var thingDef = mapper.ResolveType("ThingDef");
        Assert.That(thingDef, Is.Not.Null);

        var relatedDefs = thingDef!.FieldLookup["relatedDefs"];
        Assert.That(relatedDefs.Kind, Is.EqualTo(XmlFieldKind.List));
        Assert.That(relatedDefs.ElementTypeId, Is.EqualTo("T:Verse.ThingDef"));

        var subPropsField = thingDef.FieldLookup["subProps"];
        Assert.That(subPropsField.Kind, Is.EqualTo(XmlFieldKind.Object));
        Assert.That(subPropsField.FieldTypeId, Is.EqualTo("T:Verse.SubProps"));

        var subProps = mapper.ResolveType("SubProps");
        Assert.That(subProps, Is.Not.Null);

        var parentDefs = subProps!.FieldLookup["parentDefs"];
        Assert.That(parentDefs.Kind, Is.EqualTo(XmlFieldKind.List));
        Assert.That(parentDefs.ElementTypeId, Is.EqualTo("T:Verse.ThingDef"));
    }

    [Test]
    public void ResolveType_resolves_nested_generic_element_types_on_declaring_type_before_global_short_names()
    {
        using var mapper = new DefFieldMapper(_handle);

        var zetaMaker = mapper.ResolveType("ZetaMaker");
        Assert.That(zetaMaker, Is.Not.Null);

        var options = zetaMaker!.FieldLookup["options"];
        Assert.That(options.Kind, Is.EqualTo(XmlFieldKind.List));
        Assert.That(options.ElementTypeId, Is.EqualTo("T:RimWorld.ZetaMaker.Option"));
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
