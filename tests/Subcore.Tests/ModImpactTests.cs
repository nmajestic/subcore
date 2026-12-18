using System.Diagnostics;
using HarmonyLib;
using NUnit.Framework;
using Subcore.Core.Defs;
using Subcore.Core.Diff;
using Subcore.Core.Index;

namespace Subcore.Tests;

public class ModImpactTests
{
    private string _rootTempDir = null!;
    private string _v1GameDllPath = null!;
    private string _v2GameDllPath = null!;
    private SourceIndexHandle _v1Code = null!;
    private SourceIndexHandle _v2Code = null!;
    private DefDatabaseHandle _v1Defs = null!;
    private DefDatabaseHandle _v2Defs = null!;
    private string _projectsDir = null!;
    private string _brokenModDir = null!;
    private string _atRiskModDir = null!;
    private string _fineModDir = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _rootTempDir = Directory.CreateTempSubdirectory("subcore-mod-impact-test-").FullName;

        const string v1Source = """
            namespace Game.Core
            {
                public class Processor
                {
                    public int UnchangedMethod(int x) => x + 10;

                    public int OldMethodName(int v)
                    {
                        var doubled = v * 2;
                        return doubled + 5;
                    }

                    public int TranspileSafeMethod(int x)
                    {
                        var y = x + 1;
                        return y * 2;
                    }
                }
            }
            """;

        const string v2Source = """
            namespace Game.Core
            {
                public class Processor
                {
                    public int UnchangedMethod(int x) => x + 10;

                    public int NewMethodName(int v)
                    {
                        var doubled = v * 2;
                        return doubled + 5;
                    }

                    public int TranspileSafeMethod(int x)
                    {
                        var y = x + 1;
                        return y * 3;
                    }
                }
            }
            """;

        (_v1Code, _v1GameDllPath) = BuildAndIndexGame("v1", v1Source);
        (_v2Code, _v2GameDllPath) = BuildAndIndexGame("v2", v2Source);

        _v1Defs = CreateDefsSnapshot(
            "v1",
            [
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Bases.xml", 1,
                    "ThingDef", null, "BaseItem", null, true,
                    """
                    <ThingDef Name="BaseItem" Abstract="True">
                      <statBases>
                        <Mass>1.0</Mass>
                      </statBases>
                    </ThingDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Items.xml", 1,
                    "ThingDef", "MovedFieldItem", null, "BaseItem", false,
                    """
                    <ThingDef ParentName="BaseItem">
                      <defName>MovedFieldItem</defName>
                      <label>moved item</label>
                      <statBases>
                        <MarketValue>50</MarketValue>
                      </statBases>
                    </ThingDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Items.xml", 20,
                    "ThingDef", "UnchangedItem", null, null, false,
                    """
                    <ThingDef>
                      <defName>UnchangedItem</defName>
                      <label>unchanged item</label>
                    </ThingDef>
                    """)
            ]);

        _v2Defs = CreateDefsSnapshot(
            "v2",
            [
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Bases.xml", 1,
                    "ThingDef", null, "BaseItem", null, true,
                    """
                    <ThingDef Name="BaseItem" Abstract="True">
                      <statBases>
                        <Mass>2.5</Mass>
                        <MarketValue>50</MarketValue>
                      </statBases>
                    </ThingDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Items.xml", 1,
                    "ThingDef", "MovedFieldItem", null, "BaseItem", false,
                    """
                    <ThingDef ParentName="BaseItem">
                      <defName>MovedFieldItem</defName>
                      <label>moved item</label>
                    </ThingDef>
                    """),
                MakeDef(
                    "ludeon.rimworld", "Core", "Defs/Items.xml", 20,
                    "ThingDef", "UnchangedItem", null, null, false,
                    """
                    <ThingDef>
                      <defName>UnchangedItem</defName>
                      <label>unchanged item</label>
                    </ThingDef>
                    """)
            ]);

        _projectsDir = Path.Combine(_rootTempDir, "projects");
        Directory.CreateDirectory(_projectsDir);

        _brokenModDir = CreateBrokenMod();
        _atRiskModDir = CreateAtRiskMod();
        _fineModDir = CreateFineMod();
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (Directory.Exists(_rootTempDir))
            Directory.Delete(_rootTempDir, recursive: true);
    }

    [Test]
    public void AnalyzeMod_classifies_broken_at_risk_and_fine_mods()
    {
        var broken = ModImpactAnalyzer.AnalyzeMod(_brokenModDir, _v1Code, _v2Code, _v1Defs, _v2Defs);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(broken.Ok, Is.True);
            Assert.That(broken.PackageId, Is.EqualTo("test.broken.mod"));
            Assert.That(broken.OverallStatus, Is.EqualTo(ModImpactSeverity.Broken));
            Assert.That(broken.BrokenCount, Is.GreaterThanOrEqualTo(3));
            Assert.That(broken.Items, Has.Some.Matches<ModImpactItem>(i =>
                i.Severity == ModImpactSeverity.Broken &&
                i.Category == "harmony_patch" &&
                i.FixHint.Contains("NewMethodName", StringComparison.Ordinal)));
            Assert.That(broken.Items, Has.Some.Matches<ModImpactItem>(i =>
                i.Severity == ModImpactSeverity.Broken &&
                i.Category == "csharp_call" &&
                i.Reason.Contains("NewMethodName", StringComparison.Ordinal)));
            Assert.That(broken.Items, Has.Some.Matches<ModImpactItem>(i =>
                i.Severity == ModImpactSeverity.Broken &&
                i.Category == "xpath_patch" &&
                i.Reason.Contains("0 matches", StringComparison.Ordinal)));
        }

        var atRisk = ModImpactAnalyzer.AnalyzeMod(_atRiskModDir, _v1Code, _v2Code, _v1Defs, _v2Defs);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(atRisk.Ok, Is.True);
            Assert.That(atRisk.PackageId, Is.EqualTo("test.atrisk.mod"));
            Assert.That(atRisk.OverallStatus, Is.EqualTo(ModImpactSeverity.AtRisk));
            Assert.That(atRisk.BrokenCount, Is.EqualTo(0));
            Assert.That(atRisk.AtRiskCount, Is.GreaterThanOrEqualTo(2));
            Assert.That(atRisk.Items, Has.Some.Matches<ModImpactItem>(i =>
                i.Severity == ModImpactSeverity.AtRisk &&
                i.Category == "harmony_transpiler" &&
                i.Reason.Contains("dry-run succeeded", StringComparison.Ordinal)));
            Assert.That(atRisk.Items, Has.Some.Matches<ModImpactItem>(i =>
                i.Severity == ModImpactSeverity.AtRisk &&
                i.Category == "def_parent" &&
                i.GameTarget == "BaseItem"));
        }

        var fine = ModImpactAnalyzer.AnalyzeMod(_fineModDir, _v1Code, _v2Code, _v1Defs, _v2Defs);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(fine.Ok, Is.True);
            Assert.That(fine.PackageId, Is.EqualTo("test.fine.mod"));
            Assert.That(fine.OverallStatus, Is.EqualTo(ModImpactSeverity.ProbablyFine));
            Assert.That(fine.BrokenCount, Is.EqualTo(0));
            Assert.That(fine.AtRiskCount, Is.EqualTo(0));
        }
    }

    [Test]
    public void AnalyzeProjects_analyzes_all_mods_and_formats_summary_report()
    {
        var all = ModImpactAnalyzer.AnalyzeProjects(_projectsDir, _v1Code, _v2Code, _v1Defs, _v2Defs);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(all.Ok, Is.True);
            Assert.That(all.OldBuildKey, Is.EqualTo("v1"));
            Assert.That(all.NewBuildKey, Is.EqualTo("v2"));
            Assert.That(all.ModsAnalyzed, Is.EqualTo(3));
            Assert.That(all.BrokenMods, Is.EqualTo(1));
            Assert.That(all.AtRiskMods, Is.EqualTo(1));
            Assert.That(all.FineMods, Is.EqualTo(1));
            Assert.That(all.Mods, Has.Count.EqualTo(3));
        }

        var formatted = ModImpactAnalyzer.FormatAllReport(all);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(formatted, Does.Contain("3 mods analyzed"));
            Assert.That(formatted, Does.Contain("1 BROKEN, 1 AT RISK, 1 PROBABLY FINE"));
            Assert.That(formatted, Does.Contain("test.broken.mod [BROKEN]"));
            Assert.That(formatted, Does.Contain("test.atrisk.mod [AT RISK]"));
            Assert.That(formatted, Does.Contain("test.fine.mod [PROBABLY FINE]"));
            Assert.That(formatted, Does.Contain("Fix:"));
        }
    }

    private string CreateBrokenMod()
    {
        var modDir = CreateModSkeleton("BrokenMod", "test.broken.mod", "Broken Mod");

        const string source = """
            using HarmonyLib;
            using Game.Core;

            namespace BrokenModNamespace;

            public static class BrokenCaller
            {
                public static int CallRenamed(Processor p) => p.OldMethodName(3);
            }

            [HarmonyPatch(typeof(Processor), nameof(Processor.OldMethodName))]
            public static class OldMethodPatch
            {
                public static void Postfix(ref int __result)
                {
                    __result += 1;
                }
            }
            """;

        BuildModAssembly(modDir, "BrokenMod", source);

        var patchesDir = Path.Combine(modDir, "Patches");
        Directory.CreateDirectory(patchesDir);
        File.WriteAllText(
            Path.Combine(patchesDir, "ItemPatch.xml"),
            """
            <Patch>
              <Operation Class="PatchOperationReplace">
                <xpath>Defs/ThingDef[defName="MovedFieldItem"]/statBases/MarketValue</xpath>
                <value>
                  <MarketValue>75</MarketValue>
                </value>
              </Operation>
            </Patch>
            """);

        return modDir;
    }

    private string CreateAtRiskMod()
    {
        var modDir = CreateModSkeleton("AtRiskMod", "test.atrisk.mod", "AtRisk Mod");

        const string source = """
            using System.Collections.Generic;
            using System.Reflection.Emit;
            using HarmonyLib;
            using Game.Core;

            namespace AtRiskModNamespace;

            [HarmonyPatch(typeof(Processor), nameof(Processor.TranspileSafeMethod))]
            public static class SafeTranspilerPatch
            {
                [HarmonyTranspiler]
                public static IEnumerable<CodeInstruction> Transpiler(
                    IEnumerable<CodeInstruction> instructions,
                    ILGenerator generator)
                {
                    var matcher = new CodeMatcher(instructions, generator)
                        .MatchStartForward(CodeMatch.LoadsConstant(1))
                        .ThrowIfInvalid("Could not find constant 1")
                        .Insert(new CodeInstruction(OpCodes.Nop));
                    return matcher.InstructionEnumeration();
                }
            }
            """;

        BuildModAssembly(modDir, "AtRiskMod", source);

        var defsDir = Path.Combine(modDir, "Defs");
        Directory.CreateDirectory(defsDir);
        File.WriteAllText(
            Path.Combine(defsDir, "AtRiskItems.xml"),
            """
            <Defs>
              <ThingDef ParentName="BaseItem">
                <defName>AtRiskThing</defName>
                <label>at risk thing</label>
              </ThingDef>
            </Defs>
            """);

        return modDir;
    }

    private string CreateFineMod()
    {
        var modDir = CreateModSkeleton("FineMod", "test.fine.mod", "Fine Mod");

        const string source = """
            using HarmonyLib;
            using Game.Core;

            namespace FineModNamespace;

            public static class FineCaller
            {
                public static int CallUnchanged(Processor p) => p.UnchangedMethod(5);
            }

            [HarmonyPatch(typeof(Processor), nameof(Processor.UnchangedMethod))]
            public static class UnchangedPatch
            {
                public static void Postfix(ref int __result)
                {
                    __result += 2;
                }
            }
            """;

        BuildModAssembly(modDir, "FineMod", source);

        var defsDir = Path.Combine(modDir, "Defs");
        Directory.CreateDirectory(defsDir);
        File.WriteAllText(
            Path.Combine(defsDir, "FineItems.xml"),
            """
            <Defs>
              <ThingDef>
                <defName>FineThing</defName>
                <label>fine thing</label>
              </ThingDef>
            </Defs>
            """);

        return modDir;
    }

    private string CreateModSkeleton(string folderName, string packageId, string modName)
    {
        var modDir = Path.Combine(_projectsDir, folderName);
        var aboutDir = Path.Combine(modDir, "About");
        Directory.CreateDirectory(aboutDir);
        File.WriteAllText(
            Path.Combine(aboutDir, "About.xml"),
            $"""
            <ModMetaData>
              <packageId>{packageId}</packageId>
              <name>{modName}</name>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
            </ModMetaData>
            """);
        return modDir;
    }

    private void BuildModAssembly(string modDir, string assemblyName, string csharpSource)
    {
        var srcDir = Path.Combine(_rootTempDir, $"src-{assemblyName}");
        Directory.CreateDirectory(srcDir);

        var harmonyDllPath = typeof(CodeInstruction).Assembly.Location;
        File.WriteAllText(
            Path.Combine(srcDir, $"{assemblyName}.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="GameCore">
                  <HintPath>{_v1GameDllPath}</HintPath>
                  <Private>false</Private>
                </Reference>
                <Reference Include="0Harmony">
                  <HintPath>{harmonyDllPath}</HintPath>
                  <Private>false</Private>
                </Reference>
              </ItemGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(srcDir, "ModCode.cs"), csharpSource);
        RunDotnetBuild(srcDir, assemblyName);

        var builtDll = Path.Combine(srcDir, "bin", "Release", "net10.0", $"{assemblyName}.dll");
        Assert.That(File.Exists(builtDll), Is.True, $"Expected built mod DLL: {builtDll}");

        var targetAssembliesDir = Path.Combine(modDir, "1.7", "Assemblies");
        Directory.CreateDirectory(targetAssembliesDir);
        File.Copy(builtDll, Path.Combine(targetAssembliesDir, $"{assemblyName}.dll"), overwrite: true);
    }

    private (SourceIndexHandle Handle, string DllPath) BuildAndIndexGame(string label, string csharpSource)
    {
        var projDir = Path.Combine(_rootTempDir, $"game-{label}");
        Directory.CreateDirectory(projDir);

        File.WriteAllText(
            Path.Combine(projDir, "GameCore.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(projDir, "GameTypes.cs"), csharpSource);
        RunDotnetBuild(projDir, $"game-{label}");

        var dllPath = Path.Combine(projDir, "bin", "Release", "net10.0", "GameCore.dll");
        var cacheDir = Path.Combine(_rootTempDir, $"cache-{label}");
        var dbPath = Path.Combine(cacheDir, "symbols.db");
        var sourceDir = Path.Combine(cacheDir, "source");

        using (var db = SymbolGraphSchema.Open(dbPath))
        {
            SymbolGraphSchema.Initialize(db);
            IlIndexer.IndexAssembly(dllPath, db);
            GameDecompiler.DecompileAssembly(dllPath, sourceDir, db);
        }

        return (new SourceIndexHandle(label, dbPath, sourceDir, null, null), dllPath);
    }

    private static void RunDotnetBuild(string projDir, string label)
    {
        var psi = new ProcessStartInfo("dotnet", "build -c Release --nologo -v quiet")
        {
            WorkingDirectory = projDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.That(proc.ExitCode, Is.EqualTo(0), $"Synthetic {label} build failed:\n{stdout}\n{stderr}");
    }

    private DefDatabaseHandle CreateDefsSnapshot(string buildKey, IReadOnlyList<RawDefRow> defs)
    {
        var dbPath = Path.Combine(_rootTempDir, $"{buildKey}.defs.db");
        using var conn = DefDatabaseSchema.Open(dbPath);
        DefDatabaseSchema.Initialize(conn);

        var source = new DefSourceRow(
            "ludeon.rimworld",
            "Core",
            "core",
            $"/fake/{buildKey}/Core",
            0,
            $"hash-{buildKey}",
            DateTimeOffset.UtcNow);

        DefDatabaseSchema.InsertSourceBatch(conn, source, defs, [], [], []);
        return new DefDatabaseHandle(buildKey, dbPath, null, [source]);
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

    [Test]
    public void AnalyzeMod_does_not_truncate_member_changes_when_over_200_types_change()
    {
        var oldDbPath = Path.Combine(_rootTempDir, "big-old.db");
        var newDbPath = Path.Combine(_rootTempDir, "big-new.db");
        var asm = new AssemblyRow("Assembly-CSharp", "1.0.0.0", "mvid-big", "sha-big", "/fake/Assembly-CSharp.dll", null, DateTimeOffset.UtcNow);

        var oldTypes = new List<TypeRow>();
        var newTypes = new List<TypeRow>();
        for (var i = 0; i < 210; i++)
        {
            var id = $"T:Game.Type{i:D3}";
            oldTypes.Add(new TypeRow(id, "Assembly-CSharp", "Game", $"Type{i:D3}", $"Game.Type{i:D3}", "class", "public", false, false, false, null, "", null, i + 1, null, null, null));
        }

        var targetType = new TypeRow("T:Game.Target", "Assembly-CSharp", "Game", "Target", "Game.Target", "class", "public", false, false, false, null, "", null, 999, null, null, null);
        oldTypes.Add(targetType);
        newTypes.Add(targetType);

        using (var oldDb = SymbolGraphSchema.Open(oldDbPath))
        {
            SymbolGraphSchema.Initialize(oldDb);
            SymbolGraphSchema.InsertBatch(oldDb, asm, oldTypes, [],
            [
                new MemberRow("M:Game.Target.Removed()", targetType.Id, "Assembly-CSharp", MemberKinds.Method, "Removed", "Removed()", "T:System.Void", "void", "public", false, false, false, false, 1, "h1", null, null, null)
            ], [], []);
        }

        using (var newDb = SymbolGraphSchema.Open(newDbPath))
        {
            SymbolGraphSchema.Initialize(newDb);
            SymbolGraphSchema.InsertBatch(newDb, asm, newTypes, [], [], [], []);
        }

        var diff = CodeDiffService.Diff(
            new SourceIndexHandle("old", oldDbPath, _rootTempDir, null, null),
            new SourceIndexHandle("new", newDbPath, _rootTempDir, null, null),
            new CodeDiffRequest(IncludeDetails: true, Unbounded: true));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(diff.Ok, Is.True);
            Assert.That(diff.TypeChanges, Has.Count.EqualTo(210));
            Assert.That(diff.MemberChanges, Has.Count.EqualTo(1));
            Assert.That(diff.MemberChanges[0].OldId, Is.EqualTo("M:Game.Target.Removed()"));
        }
    }
}
