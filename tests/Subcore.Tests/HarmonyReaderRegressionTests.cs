using System.Diagnostics;
using HarmonyLib;
using NUnit.Framework;
using Subcore.Core.Index;
using Subcore.Core.Patching;

namespace Subcore.Tests;

public class HarmonyReaderRegressionTests
{
    private string _rootTempDir = null!;
    private string _targetAssemblyPath = null!;
    private string _modAssemblyPath = null!;
    private SourceIndexHandle _handle = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _rootTempDir = Directory.CreateTempSubdirectory("subcore-harmony-reader-regression-").FullName;

        var targetProjDir = Path.Combine(_rootTempDir, "SyntheticTarget");
        Directory.CreateDirectory(targetProjDir);

        File.WriteAllText(
            Path.Combine(targetProjDir, "SyntheticTarget.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>Assembly-CSharp</AssemblyName>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);

        File.WriteAllText(
            Path.Combine(targetProjDir, "TargetTypes.cs"),
            """
            using System.Collections.Generic;

            namespace Synthetic.ReaderTarget;

            public class Pawn
            {
                private int _age = 20;
                private bool _alive = true;
                private string _faction = "Player";

                public bool IsColonist => _alive && _age >= 18 && _faction.Length > 0;

                public IEnumerator<int> Iter()
                {
                    yield return 1;
                }
            }
            """);

        BuildProject(targetProjDir);
        _targetAssemblyPath = Path.Combine(targetProjDir, "bin", "Release", "net10.0", "Assembly-CSharp.dll");
        Assert.That(File.Exists(_targetAssemblyPath), Is.True);

        var dbPath = Path.Combine(_rootTempDir, "symbols.db");
        var sourceDir = Path.Combine(_rootTempDir, "src");
        Directory.CreateDirectory(sourceDir);

        using (var db = SymbolGraphSchema.Open(dbPath))
        {
            SymbolGraphSchema.Initialize(db);
            IlIndexer.IndexAssembly(_targetAssemblyPath, db);
        }

        _handle = new SourceIndexHandle(
            BuildKey: "harmony-reader-regression-build",
            SymbolsDbPath: dbPath,
            SourceDir: sourceDir,
            ModsSymbolsDbPath: null,
            EnsureTypeDecompiled: null);

        var modProjDir = Path.Combine(_rootTempDir, "SyntheticMod");
        Directory.CreateDirectory(modProjDir);

        var harmonyDllPath = typeof(Harmony).Assembly.Location;
        File.WriteAllText(
            Path.Combine(modProjDir, "SyntheticMod.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="Assembly-CSharp">
                  <HintPath>{_targetAssemblyPath}</HintPath>
                  <Private>false</Private>
                </Reference>
                <Reference Include="0Harmony">
                  <HintPath>{harmonyDllPath}</HintPath>
                  <Private>false</Private>
                </Reference>
              </ItemGroup>
            </Project>
            """);

        File.WriteAllText(
            Path.Combine(modProjDir, "Patches.cs"),
            """
            using HarmonyLib;
            using Synthetic.ReaderTarget;

            namespace Synthetic.ReaderMod;

            [HarmonyPatch(typeof(Pawn), nameof(Pawn.IsColonist), MethodType.Getter)]
            public static class PawnIsColonistGetterPatch
            {
                public static void Postfix(ref bool __result)
                {
                }
            }

            [HarmonyPatch(typeof(Pawn), nameof(Pawn.Iter), MethodType.Enumerator)]
            public static class PawnIterEnumeratorPatch
            {
                public static void Postfix()
                {
                }
            }
            """);

        BuildProject(modProjDir);
        _modAssemblyPath = Path.Combine(modProjDir, "bin", "Release", "net10.0", "SyntheticMod.dll");
        Assert.That(File.Exists(_modAssemblyPath), Is.True);
        Assert.That(File.Exists(Path.Combine(Path.GetDirectoryName(_modAssemblyPath)!, "0Harmony.dll")), Is.False);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (Directory.Exists(_rootTempDir))
            Directory.Delete(_rootTempDir, recursive: true);
    }

    [Test]
    public void ReadAssembly_and_CheckAssemblies_decode_MethodType_Getter_and_Enumerator_without_adjacent_0Harmony_dll()
    {
        var scan = HarmonyPatchReader.ReadAssembly(_modAssemblyPath, modPackageId: "synthetic.reader.mod");
        Assert.That(scan.Patches, Has.Count.EqualTo(2));

        var getterPatch = scan.Patches.Single(p => p.PatchClassFullName == "Synthetic.ReaderMod.PawnIsColonistGetterPatch");
        var enumeratorPatch = scan.Patches.Single(p => p.PatchClassFullName == "Synthetic.ReaderMod.PawnIterEnumeratorPatch");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(getterPatch.TargetTypeFullName, Is.EqualTo("Synthetic.ReaderTarget.Pawn"));
            Assert.That(getterPatch.TargetMethodName, Is.EqualTo("IsColonist"));
            Assert.That(getterPatch.TargetMethodKind, Is.EqualTo(HarmonyMethodKind.Getter));
            Assert.That(getterPatch.HasDynamicTargetMethod, Is.False);

            Assert.That(enumeratorPatch.TargetTypeFullName, Is.EqualTo("Synthetic.ReaderTarget.Pawn"));
            Assert.That(enumeratorPatch.TargetMethodName, Is.EqualTo("Iter"));
            Assert.That(enumeratorPatch.TargetMethodKind, Is.EqualTo(HarmonyMethodKind.Enumerator));
            Assert.That(enumeratorPatch.HasDynamicTargetMethod, Is.False);
        }

        var report = HarmonyPatchChecker.CheckAssemblies(
            _handle,
            [_modAssemblyPath],
            targetModLabel: "synthetic.reader.mod",
            gameDir: Path.GetDirectoryName(_targetAssemblyPath));

        var formattedReport = HarmonyPatchChecker.FormatReport(report);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True, formattedReport);
            Assert.That(report.TotalPatches, Is.EqualTo(2), formattedReport);
            Assert.That(report.OkCount, Is.EqualTo(2), formattedReport);
            Assert.That(report.ErrorCount, Is.EqualTo(0), formattedReport);
            Assert.That(report.DynamicCount, Is.EqualTo(0), formattedReport);
        }
    }

    private static void BuildProject(string projDir)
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

        Assert.That(proc.ExitCode, Is.EqualTo(0), $"Build failed in {projDir}:\n{stdout}\n{stderr}");
    }
}
