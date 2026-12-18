using System.Diagnostics;
using System.Reflection;
using NUnit.Framework;
using Subcore.Core.Index;
using Subcore.Core.Patching;

namespace Subcore.Tests;

public class HarmonyConflictTests
{
    private const string HarmonyStubsSource = """
        using System;
        using System.Collections.Generic;
        using System.Reflection;

        namespace HarmonyLib
        {
            public enum MethodType
            {
                Normal = 0,
                Getter = 1,
                Setter = 2,
                Constructor = 3,
                StaticConstructor = 4,
                Enumerator = 5,
                Async = 6
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method | AttributeTargets.Delegate, AllowMultiple = true)]
            public class HarmonyPatch : Attribute
            {
                public HarmonyPatch() { }
                public HarmonyPatch(Type declaringType) { }
                public HarmonyPatch(Type declaringType, string methodName) { }
                public HarmonyPatch(Type declaringType, string methodName, params Type[] argumentTypes) { }
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
            public class HarmonyPriority : Attribute
            {
                public HarmonyPriority(int priority) { }
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
            public class HarmonyBefore : Attribute
            {
                public HarmonyBefore(params string[] before) { }
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
            public class HarmonyAfter : Attribute
            {
                public HarmonyAfter(params string[] after) { }
            }

            [AttributeUsage(AttributeTargets.Method)]
            public class HarmonyPrefix : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public class HarmonyPostfix : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public class HarmonyTranspiler : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public class HarmonyFinalizer : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public class HarmonyUncheckedReferenceBinding : Attribute { }

            public class CodeInstruction
            {
            }
        }
        """;

    private const string SyntheticGameSource = """
        namespace RimWorld
        {
            public class Pawn
            {
                public int MethodA(int x) => x + 1;
                public int MethodB(int x) => x + 2;
                public int MethodC(int x) => x + 3;
                public int MethodD(int x) => x + 4;
            }
        }
        """;

    private const string TargetModSource = """
        using System.Collections.Generic;
        using HarmonyLib;
        using RimWorld;

        namespace TargetMod
        {
            [HarmonyPatch(typeof(Pawn), nameof(Pawn.MethodA))]
            public static class PatchMethodA
            {
                public static void Postfix(ref int __result) { __result += 1; }
            }

            [HarmonyPatch(typeof(Pawn), nameof(Pawn.MethodB))]
            public static class PatchMethodB
            {
                public static void Postfix(ref int __result) { __result += 2; }
            }

            [HarmonyPatch(typeof(Pawn), nameof(Pawn.MethodC))]
            public static class PatchMethodC
            {
                public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => instructions;
            }

            [HarmonyPatch(typeof(Pawn), nameof(Pawn.MethodD))]
            public static class PatchMethodD
            {
                public static void Postfix(ref int __result) { __result += 4; }
            }
        }
        """;

    private const string ConflictModASource = """
        using System.Collections.Generic;
        using HarmonyLib;
        using RimWorld;

        namespace ConflictModA
        {
            [HarmonyPatch(typeof(Pawn), nameof(Pawn.MethodA))]
            [HarmonyPriority(600)]
            [HarmonyBefore("other.mod")]
            [HarmonyAfter("base.mod")]
            public static class PatchMethodA
            {
                public static bool Prefix(int x) => x > 0;
            }

            [HarmonyPatch(typeof(Pawn), nameof(Pawn.MethodC))]
            public static class PatchMethodC
            {
                public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => instructions;
            }
        }
        """;

    private const string ConflictModBSource = """
        using HarmonyLib;
        using RimWorld;

        namespace ConflictModB
        {
            [HarmonyPatch(typeof(Pawn), nameof(Pawn.MethodB))]
            public static class PatchMethodB
            {
                public static bool Prefix() => true;
            }
        }
        """;

    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"subcore-harmony-conflict-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
        }
    }

    [Test]
    public void DetectForAssemblies_via_mods_symbols_db_flags_risks_excludes_self_and_avoids_false_positive_skipping_prefix()
    {
        var harmonyDll = CompileAssembly("0Harmony", HarmonyStubsSource, subDir: "harmony");
        var gameDll = CompileAssembly("Assembly-CSharp", SyntheticGameSource, subDir: "game");

        var targetDll = CompileAssembly("TargetMod", TargetModSource, subDir: "target-mod", references: [gameDll, harmonyDll]);
        var modADll = CompileAssembly("ConflictModA", ConflictModASource, subDir: "mod-a", references: [gameDll, harmonyDll]);
        var modBDll = CompileAssembly("ConflictModB", ConflictModBSource, subDir: "mod-b", references: [gameDll, harmonyDll]);

        var handle = IndexGameAndMods(
            gameDll,
            [
                ("target.mod", targetDll),
                ("conflict.mod.a", modADll),
                ("conflict.mod.b", modBDll)
            ]);

        var report = HarmonyConflictDetector.DetectForAssemblies(
            handle,
            [targetDll],
            "target.mod",
            gameDir: Path.GetDirectoryName(gameDll));

        Assert.That(report.Ok, Is.True);
        Assert.That(report.AllMode, Is.False);
        Assert.That(report.TargetMod, Is.EqualTo("target.mod"));
        Assert.That(report.InstalledModsScanned, Is.EqualTo(2));
        Assert.That(report.InstalledAssembliesScanned, Is.EqualTo(2));
        Assert.That(report.TargetModPatchCount, Is.EqualTo(4));
        Assert.That(report.ConflictingMethodCount, Is.EqualTo(3));
        Assert.That(report.HighRiskCount, Is.EqualTo(2));
        Assert.That(report.Conflicts.Count, Is.EqualTo(3));

        Assert.That(report.Conflicts.Any(c => c.TargetDisplay.Contains("MethodD", StringComparison.Ordinal)), Is.False);
        Assert.That(report.Conflicts.SelectMany(c => c.OtherPatches).Any(p => p.ModPackageId == "target.mod"), Is.False);

        var methodA = report.Conflicts.Single(c => c.TargetDisplay.Contains("MethodA", StringComparison.Ordinal));
        Assert.That(methodA.TargetDisplay, Does.StartWith("RimWorld.Pawn.MethodA("));
        var otherA = methodA.OtherPatches.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(otherA.ModPackageId, Is.EqualTo("conflict.mod.a"));
            Assert.That(otherA.Priority, Is.EqualTo(600));
            Assert.That(otherA.Before, Is.EqualTo(new[] { "other.mod" }));
            Assert.That(otherA.After, Is.EqualTo(new[] { "base.mod" }));
            Assert.That(otherA.CanPrefixSkipOriginal, Is.True);
            Assert.That(methodA.Risks.Any(r => r.Kind == ConflictRiskKinds.SkippingPrefix && r.Severity == "high"), Is.True);
        }

        var methodB = report.Conflicts.Single(c => c.TargetDisplay.Contains("MethodB", StringComparison.Ordinal));
        var otherB = methodB.OtherPatches.Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(otherB.ModPackageId, Is.EqualTo("conflict.mod.b"));
            Assert.That(otherB.CanPrefixSkipOriginal, Is.False);
            Assert.That(methodB.Risks, Is.Empty);
        }

        var methodC = report.Conflicts.Single(c => c.TargetDisplay.Contains("MethodC", StringComparison.Ordinal));
        Assert.That(methodC.Risks.Any(r => r.Kind == ConflictRiskKinds.MultipleTranspilers && r.Severity == "high"), Is.True);

        var indexA = report.Conflicts.ToList().IndexOf(methodA);
        var indexC = report.Conflicts.ToList().IndexOf(methodC);
        var indexB = report.Conflicts.ToList().IndexOf(methodB);
        Assert.That(indexA, Is.LessThan(indexB));
        Assert.That(indexC, Is.LessThan(indexB));
    }

    [Test]
    public void AnalyzeAll_ranks_by_distinct_mod_count_reports_counts_and_caps_results()
    {
        var harmonyDll = CompileAssembly("0Harmony", HarmonyStubsSource, subDir: "harmony");
        var gameDll = CompileAssembly("Assembly-CSharp", SyntheticGameSource, subDir: "game");

        var targetDll = CompileAssembly("TargetMod", TargetModSource, subDir: "target-mod", references: [gameDll, harmonyDll]);
        var modADll = CompileAssembly("ConflictModA", ConflictModASource, subDir: "mod-a", references: [gameDll, harmonyDll]);
        var modBDll = CompileAssembly("ConflictModB", ConflictModBSource, subDir: "mod-b", references: [gameDll, harmonyDll]);

        var handle = IndexGameAndMods(
            gameDll,
            [
                ("target.mod", targetDll),
                ("conflict.mod.a", modADll),
                ("conflict.mod.b", modBDll)
            ]);

        var fullReport = HarmonyConflictDetector.AnalyzeAll(
            handle,
            gameDir: Path.GetDirectoryName(gameDll));

        Assert.That(fullReport.Ok, Is.True);
        Assert.That(fullReport.AllMode, Is.True);
        Assert.That(fullReport.InstalledModsScanned, Is.EqualTo(3));
        Assert.That(fullReport.ConflictingMethodCount, Is.EqualTo(4));
        Assert.That(fullReport.HighRiskCount, Is.EqualTo(2));
        Assert.That(fullReport.LeftOut, Is.EqualTo(0));

        Assert.That(fullReport.HotMethods.Take(3).All(m => m.ModCount == 2), Is.True);
        Assert.That(fullReport.HotMethods.Last().TargetDisplay, Does.Contain("MethodD"));
        Assert.That(fullReport.HotMethods.Last().ModCount, Is.EqualTo(1));

        var methodA = fullReport.HotMethods.Single(m => m.TargetDisplay.Contains("MethodA", StringComparison.Ordinal));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(methodA.ModCount, Is.EqualTo(2));
            Assert.That(methodA.PatchCount, Is.EqualTo(2));
            Assert.That(methodA.SkippingPrefixCount, Is.EqualTo(1));
            Assert.That(methodA.TranspilerCount, Is.EqualTo(0));
            Assert.That(methodA.Risks.Any(r => r.Kind == ConflictRiskKinds.SkippingPrefix), Is.True);
        }

        var methodC = fullReport.HotMethods.Single(m => m.TargetDisplay.Contains("MethodC", StringComparison.Ordinal));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(methodC.TranspilerCount, Is.EqualTo(2));
            Assert.That(methodC.Risks.Any(r => r.Kind == ConflictRiskKinds.MultipleTranspilers), Is.True);
        }

        var cappedReport = HarmonyConflictDetector.AnalyzeAll(
            handle,
            gameDir: Path.GetDirectoryName(gameDll),
            limit: 2);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cappedReport.HotMethods.Count, Is.EqualTo(2));
            Assert.That(cappedReport.LeftOut, Is.EqualTo(2));
            Assert.That(cappedReport.Hint, Is.Not.Null.And.Not.Empty);
        }
    }

    [Test]
    public void FormatReport_prints_high_risk_first_with_ordering_and_risk_tags()
    {
        var harmonyDll = CompileAssembly("0Harmony", HarmonyStubsSource, subDir: "harmony");
        var gameDll = CompileAssembly("Assembly-CSharp", SyntheticGameSource, subDir: "game");

        var targetDll = CompileAssembly("TargetMod", TargetModSource, subDir: "target-mod", references: [gameDll, harmonyDll]);
        var modADll = CompileAssembly("ConflictModA", ConflictModASource, subDir: "mod-a", references: [gameDll, harmonyDll]);
        var modBDll = CompileAssembly("ConflictModB", ConflictModBSource, subDir: "mod-b", references: [gameDll, harmonyDll]);

        var handle = IndexGameAndMods(
            gameDll,
            [
                ("target.mod", targetDll),
                ("conflict.mod.a", modADll),
                ("conflict.mod.b", modBDll)
            ]);

        var report = HarmonyConflictDetector.DetectForAssemblies(
            handle,
            [targetDll],
            "target.mod",
            gameDir: Path.GetDirectoryName(gameDll));

        var formatted = HarmonyConflictDetector.FormatReport(report);

        Assert.That(formatted, Does.Contain("Harmony conflicts for target.mod: 3 shared method(s), 2 high-risk"));
        Assert.That(formatted, Does.Contain("RimWorld.Pawn.MethodA("));
        Assert.That(formatted, Does.Contain("[HIGH RISK:"));
        Assert.That(formatted, Does.Contain("other [conflict.mod.a]:"));
        Assert.That(formatted, Does.Contain("priority=600"));
        Assert.That(formatted, Does.Contain("before=[other.mod]"));
        Assert.That(formatted, Does.Contain("after=[base.mod]"));
        Assert.That(formatted, Does.Contain("[can skip original]"));
        Assert.That(formatted, Does.Contain("other [conflict.mod.b]:"));
    }

    [Test]
    public void DetectForAssemblies_handles_missing_mods_db_and_corrupt_dll_gracefully()
    {
        var harmonyDll = CompileAssembly("0Harmony", HarmonyStubsSource, subDir: "harmony");
        var gameDll = CompileAssembly("Assembly-CSharp", SyntheticGameSource, subDir: "game");
        var targetDll = CompileAssembly("TargetMod", TargetModSource, subDir: "target-mod", references: [gameDll, harmonyDll]);

        var handleNoMods = IndexGameAndMods(gameDll, []);
        var missingDbHandle = handleNoMods with { ModsSymbolsDbPath = null };

        var noDbReport = HarmonyConflictDetector.DetectForAssemblies(
            missingDbHandle,
            [targetDll],
            "target.mod",
            gameDir: Path.GetDirectoryName(gameDll));

        Assert.That(noDbReport.Ok, Is.True);
        Assert.That(noDbReport.Conflicts, Is.Empty);
        Assert.That(noDbReport.Warnings.Any(w => w.Contains("mods-symbols.db", StringComparison.Ordinal)), Is.True);

        var corruptDll = Path.Combine(_tempDir, "corrupt.dll");
        File.WriteAllText(corruptDll, "not a valid PE file");

        var corruptReport = HarmonyConflictDetector.DetectForAssemblies(
            missingDbHandle,
            [targetDll],
            "target.mod",
            otherAssembliesOverride: [("corrupt.mod", corruptDll)],
            gameDir: Path.GetDirectoryName(gameDll));

        Assert.That(corruptReport.Ok, Is.True);
        Assert.That(corruptReport.Warnings.Any(w => w.Contains("corrupt.dll", StringComparison.Ordinal)), Is.True);
    }

    [Test]
    public void ScanCache_bounds_capacity_drops_stale_entries_and_is_thread_safe()
    {
        var cacheType = typeof(HarmonyConflictDetector).GetNestedType("BoundedScanCache", BindingFlags.NonPublic);
        Assert.That(cacheType, Is.Not.Null);

        var cache = Activator.CreateInstance(cacheType!, 4)!;
        var tryGetMethod = cacheType!.GetMethod("TryGet")!;
        var setMethod = cacheType.GetMethod("Set")!;
        var countProp = cacheType.GetProperty("Count")!;

        int GetCount() => (int)countProp.GetValue(cache)!;
        bool TryGet(string path, string key, out AssemblyPatchScan? scan)
        {
            object?[] args = [path, key, null];
            var found = (bool)tryGetMethod.Invoke(cache, args)!;
            scan = (AssemblyPatchScan?)args[2];
            return found;
        }

        void Set(string path, string key, AssemblyPatchScan scan) =>
            setMethod.Invoke(cache, [path, key, scan]);

        static AssemblyPatchScan MakeScan(string path, string modId) =>
            new(modId, Path.GetFileNameWithoutExtension(path), path, [], [], []);

        // Fill up to capacity 4.
        for (var i = 0; i < 4; i++)
            Set($"/mods/m{i}.dll", "k1", MakeScan($"/mods/m{i}.dll", $"mod.{i}"));
        Assert.That(GetCount(), Is.EqualTo(4));

        // Touch m0 so m1 becomes LRU.
        Assert.That(TryGet("/mods/m0.dll", "k1", out var m0Scan), Is.True);
        Assert.That(m0Scan!.ModPackageId, Is.EqualTo("mod.0"));

        // Adding m4 should evict m1 (LRU) and keep m0.
        Set("/mods/m4.dll", "k1", MakeScan("/mods/m4.dll", "mod.4"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(GetCount(), Is.EqualTo(4));
            Assert.That(TryGet("/mods/m1.dll", "k1", out _), Is.False);
            Assert.That(TryGet("/mods/m0.dll", "k1", out _), Is.True);
            Assert.That(TryGet("/mods/m4.dll", "k1", out _), Is.True);
        }

        // Changing CacheKey on TryGet drops the stale entry for that FullPath.
        Assert.That(TryGet("/mods/m0.dll", "k2", out _), Is.False);
        Assert.That(GetCount(), Is.EqualTo(3));

        // Setting an existing FullPath with a new CacheKey replaces it without growing Count.
        Set("/mods/m4.dll", "k2", MakeScan("/mods/m4.dll", "mod.4.v2"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(GetCount(), Is.EqualTo(3));
            Assert.That(TryGet("/mods/m4.dll", "k1", out _), Is.False);
            Assert.That(GetCount(), Is.EqualTo(2));
        }

        // Concurrent read/write stress test.
        var stressCache = Activator.CreateInstance(cacheType, 16)!;
        Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 8 }, worker =>
        {
            for (var step = 0; step < 50; step++)
            {
                var path = $"/mods/stress_{(worker + step) % 32}.dll";
                var key = $"v{step % 5}";
                object?[] args = [path, key, null];
                if (!(bool)tryGetMethod.Invoke(stressCache, args)!)
                {
                    setMethod.Invoke(stressCache, [path, key, MakeScan(path, $"mod.{worker}")]);
                }
            }
        });

        Assert.That((int)countProp.GetValue(stressCache)!, Is.LessThanOrEqualTo(16));
    }

    [Test]
    public void ScanCache_replaces_stale_entry_when_assembly_rebuilt_at_same_path()
    {
        var scanCacheField = typeof(HarmonyConflictDetector).GetField("ScanCache", BindingFlags.Static | BindingFlags.NonPublic)!;
        var scanCache = scanCacheField.GetValue(null)!;
        var clearMethod = scanCache.GetType().GetMethod("Clear")!;
        var countProp = scanCache.GetType().GetProperty("Count")!;
        clearMethod.Invoke(scanCache, null);

        var harmonyDll = CompileAssembly("0Harmony", HarmonyStubsSource);
        var gameDll = CompileAssembly("Assembly-CSharp", SyntheticGameSource);

        var v1Source = """
            using HarmonyLib;
            using RimWorld;

            namespace RebuildMod
            {
                [HarmonyPatch(typeof(Pawn), nameof(Pawn.MethodA))]
                public static class PatchV1
                {
                    public static void Postfix(ref int __result) { __result += 1; }
                }
            }
            """;

        var v2Source = """
            using HarmonyLib;
            using RimWorld;

            namespace RebuildMod
            {
                [HarmonyPatch(typeof(Pawn), nameof(Pawn.MethodB))]
                public static class PatchV2
                {
                    public static void Postfix(ref int __result) { __result += 2; }
                }
            }
            """;

        var modDll = CompileAssembly("RebuildMod", v1Source, subDir: "RebuildMod", references: [harmonyDll, gameDll]);
        var handle = IndexGameAndMods(gameDll, [("author.rebuild", modDll)]);

        var report1 = HarmonyConflictDetector.AnalyzeAll(handle, assembliesOverride: [("author.rebuild", modDll)]);
        Assert.That(report1.HotMethods.Select(m => m.TargetDisplay), Does.Contain("RimWorld.Pawn.MethodA(Int32)"));
        Assert.That((int)countProp.GetValue(scanCache)!, Is.EqualTo(1));

        // Rebuild at the exact same path with different patch target and bumped mtime so CacheKey changes.
        var rebuiltDll = CompileAssembly("RebuildMod", v2Source, subDir: "RebuildMod", references: [harmonyDll, gameDll]);
        Assert.That(rebuiltDll, Is.EqualTo(modDll));
        File.SetLastWriteTimeUtc(rebuiltDll, File.GetLastWriteTimeUtc(rebuiltDll).AddSeconds(5));

        var report2 = HarmonyConflictDetector.AnalyzeAll(handle, assembliesOverride: [("author.rebuild", rebuiltDll)]);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(report2.HotMethods.Select(m => m.TargetDisplay), Does.Contain("RimWorld.Pawn.MethodB(Int32)"));
            Assert.That(report2.HotMethods.Select(m => m.TargetDisplay), Does.Not.Contain("RimWorld.Pawn.MethodA(Int32)"));
            Assert.That((int)countProp.GetValue(scanCache)!, Is.EqualTo(1));
        }
    }

    private SourceIndexHandle IndexGameAndMods(
        string gameAssemblyPath,
        IReadOnlyList<(string ModPackageId, string AssemblyPath)> modAssemblies)
    {
        var symbolsDbPath = Path.Combine(_tempDir, "symbols.db");
        using (var db = SymbolGraphSchema.Open(symbolsDbPath))
        {
            SymbolGraphSchema.Initialize(db);
            IlIndexer.IndexAssembly(gameAssemblyPath, db);
        }

        var modsDbPath = Path.Combine(_tempDir, "mods-symbols.db");
        using (var modsDb = SymbolGraphSchema.Open(modsDbPath))
        {
            SymbolGraphSchema.Initialize(modsDb);
            var gameDir = Path.GetDirectoryName(gameAssemblyPath)!;
            foreach (var (pkgId, asmPath) in modAssemblies)
            {
                var asmDir = Path.GetDirectoryName(asmPath)!;
                IlIndexer.IndexAssembly(
                    asmPath,
                    modsDb,
                    additionalSearchDirs: [gameDir, asmDir],
                    modPackageId: pkgId);
            }
        }

        return new SourceIndexHandle("test-build", symbolsDbPath, _tempDir, modsDbPath, null);
    }

    private string CompileAssembly(
        string assemblyName,
        string sourceCode,
        string? subDir = null,
        IEnumerable<string>? references = null)
    {
        var projectDir = Path.Combine(_tempDir, subDir ?? assemblyName);
        Directory.CreateDirectory(projectDir);

        var refXml = string.Empty;
        if (references is not null)
        {
            var items = string.Join(
                Environment.NewLine,
                references.Select(r => $"    <Reference Include=\"{Path.GetFileNameWithoutExtension(r)}\"><HintPath>{r}</HintPath></Reference>"));
            refXml = $"  <ItemGroup>{Environment.NewLine}{items}{Environment.NewLine}  </ItemGroup>{Environment.NewLine}";
        }

        var csproj = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>{assemblyName}</AssemblyName>
                <ImplicitUsings>disable</ImplicitUsings>
                <Nullable>disable</Nullable>
              </PropertyGroup>
            {refXml}</Project>
            """;

        File.WriteAllText(Path.Combine(projectDir, $"{assemblyName}.csproj"), csproj);
        File.WriteAllText(Path.Combine(projectDir, "Code.cs"), sourceCode);

        var psi = new ProcessStartInfo("dotnet", $"build {assemblyName}.csproj -c Release --nologo -v q")
        {
            WorkingDirectory = projectDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();

        Assert.That(proc.ExitCode, Is.EqualTo(0), $"dotnet build failed for {assemblyName}:{Environment.NewLine}{stdout}{Environment.NewLine}{stderr}");
        return Path.Combine(projectDir, "bin", "Release", "net10.0", $"{assemblyName}.dll");
    }

    [Test]
    public void Infix_conflict_keys_include_outer_target_so_distinct_targets_do_not_collide()
    {
        var methodA = new RuntimePatchedMethodDto(
            TargetMethod: "Game.Alpha.Run()",
            TargetAssembly: "Assembly-CSharp",
            Patches:
            [
                new RuntimePatchEntryDto("prefix", "owner.a", "mod.a", "ModA", "ModA.PatchA", "Inner", 400, 0, [], [], false, InfixTarget: "SharedHelper")
            ]);
        var methodB = new RuntimePatchedMethodDto(
            TargetMethod: "Game.Beta.Execute()",
            TargetAssembly: "Assembly-CSharp",
            Patches:
            [
                new RuntimePatchEntryDto("prefix", "owner.b", "mod.b", "ModB", "ModB.PatchB", "Inner", 400, 0, [], [], false, InfixTarget: "SharedHelper")
            ]);

        var snapshot = new RuntimePatchSnapshot(
            HarmonyLoaded: true,
            HarmonyVersion: "3.0.0",
            TotalMethods: 2,
            TotalPatches: 2,
            Methods: [methodA, methodB],
            Note: null);

        var report = RuntimeHarmonyConflicts.Analyze(snapshot, targetModPackageId: "mod.a");
        Assert.That(report.Conflicts, Is.Empty);
    }
}
