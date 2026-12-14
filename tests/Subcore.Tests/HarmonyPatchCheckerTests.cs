using System.Diagnostics;
using NUnit.Framework;
using Subcore.Core.Index;
using Subcore.Core.Patching;

namespace Subcore.Tests;

public class HarmonyPatchCheckerTests
{
    private const string HarmonyStubsSource = """
        using System;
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
                public Type declaringType { get; set; }
                public string methodName { get; set; }
                public MethodType? methodType { get; set; }
                public Type[] argumentTypes { get; set; }

                public HarmonyPatch() { }
                public HarmonyPatch(Type declaringType) { this.declaringType = declaringType; }
                public HarmonyPatch(Type declaringType, Type[] argumentTypes) { this.declaringType = declaringType; this.argumentTypes = argumentTypes; }
                public HarmonyPatch(Type declaringType, string methodName) { this.declaringType = declaringType; this.methodName = methodName; }
                public HarmonyPatch(Type declaringType, string methodName, params Type[] argumentTypes) { this.declaringType = declaringType; this.methodName = methodName; this.argumentTypes = argumentTypes; }
                public HarmonyPatch(Type declaringType, MethodType methodType) { this.declaringType = declaringType; this.methodType = methodType; }
                public HarmonyPatch(Type declaringType, string methodName, MethodType methodType) { this.declaringType = declaringType; this.methodName = methodName; this.methodType = methodType; }
                public HarmonyPatch(string methodName) { this.methodName = methodName; }
                public HarmonyPatch(string methodName, params Type[] argumentTypes) { this.methodName = methodName; this.argumentTypes = argumentTypes; }
                public HarmonyPatch(string methodName, MethodType methodType) { this.methodName = methodName; this.methodType = methodType; }
                public HarmonyPatch(MethodType methodType) { this.methodType = methodType; }
            }

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
            public class HarmonyPatchCategory : Attribute
            {
                public HarmonyPatchCategory(string category) { }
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

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
            public class HarmonyReversePatch : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public class HarmonyPrepare : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public class HarmonyTargetMethod : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public class HarmonyTargetMethods : Attribute { }

            [AttributeUsage(AttributeTargets.Method)]
            public class HarmonyUncheckedReferenceBinding : Attribute { }

            [AttributeUsage(AttributeTargets.Parameter)]
            public class HarmonyOuter : Attribute { }

            public class HarmonyMethod
            {
                public HarmonyMethod(Type type, string name) { }
                public HarmonyMethod(MethodInfo method) { }
            }

            public static class AccessTools
            {
                public static MethodInfo Method(Type type, string name, Type[] parameters = null, Type[] generics = null) => null;
                public static MethodInfo PropertyGetter(Type type, string name) => null;
                public static MethodInfo PropertySetter(Type type, string name) => null;
                public static ConstructorInfo Constructor(Type type, Type[] parameters = null, bool searchForStatic = false) => null;
            }

            public class Harmony
            {
                public Harmony(string id) { }
                public void PatchAll() { }
                public void PatchAll(Assembly assembly) { }
                public void PatchAllUncategorized() { }
                public void PatchCategory(string category) { }
                public void UnpatchCategory(string category) { }
                public MethodInfo Patch(MethodBase original, HarmonyMethod prefix = null, HarmonyMethod postfix = null, HarmonyMethod transpiler = null, HarmonyMethod finalizer = null) => null;
            }
        }
        """;

    private const string SyntheticGameSource = """
        using System;

        namespace RimWorld
        {
            public class Thing
            {
                public int hitPoints;
            }

            public class Pawn : Thing
            {
                private int _ageTicks;
                public string Label { get; set; }

                public int ComputeScore(int bonus, string tag)
                {
                    int total = bonus + _ageTicks + hitPoints;
                    if (!string.IsNullOrEmpty(tag))
                    {
                        total += tag.Length;
                    }
                    if (total < 0)
                    {
                        total = 0;
                    }
                    for (int i = 0; i < 3; i++)
                    {
                        total += i;
                    }
                    return total;
                }

                public void DoWork(int count)
                {
                    int x = count;
                    for (int i = 0; i < 5; i++)
                    {
                        x += i;
                    }
                    hitPoints = x;
                }

                public void Overloaded(int a)
                {
                    int x = a;
                    for (int i = 0; i < 5; i++)
                    {
                        x += i;
                    }
                    hitPoints = x;
                }

                public void Overloaded(string s)
                {
                    if (s != null && s.Length > 0)
                    {
                        hitPoints = s.Length + 10;
                    }
                }

                public int TinyGetter() => _ageTicks;
            }
        }
        """;

    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-harmony-checker-test-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void ReadMod_and_CheckAssemblies_validate_valid_patches_and_HarmonyFixture()
    {
        var gameDll = CompileAssembly("Assembly-CSharp", SyntheticGameSource, subDir: "game");
        var harmonyDll = CompileAssembly("0Harmony", HarmonyStubsSource, subDir: "harmony");

        var modSource = """
            using System;
            using System.Reflection;
            using HarmonyLib;
            using RimWorld;

            namespace ValidMod
            {
                [HarmonyPatch(typeof(Pawn))]
                public static class SplitPatch
                {
                    [HarmonyPatch("ComputeScore", new[] { typeof(int), typeof(string) })]
                    public static void Postfix(Pawn __instance, ref int __result, int bonus, int ____ageTicks, int ___hitPoints)
                    {
                        __result += bonus + ____ageTicks + ___hitPoints;
                    }
                }

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.Label), MethodType.Getter)]
                [HarmonyPatchCategory("ui")]
                public static class GetterPatch
                {
                    public static void Postfix(ref string __result) { }
                }

                [HarmonyPatch]
                public static class DynamicStaticTargetPatch
                {
                    static MethodBase TargetMethod() => AccessTools.Method(typeof(Pawn), "DoWork", new[] { typeof(int) });
                    static void Prefix(Pawn __instance, int count) { }
                }

                [HarmonyReversePatch]
                [HarmonyPatch(typeof(Pawn), nameof(Pawn.ComputeScore))]
                public static class ReversePatcher
                {
                    public static int ComputeScore(Pawn instance, int bonus, string tag) => 0;
                }

                public static class ManualPatcher
                {
                    public static void Init()
                    {
                        var h = new Harmony("test.valid");
                        h.PatchAll(typeof(ManualPatcher).Assembly);
                        h.Patch(
                            AccessTools.Method(typeof(Pawn), nameof(Pawn.DoWork)),
                            prefix: new HarmonyMethod(typeof(ManualPatcher), nameof(ManualPrefix)));
                    }

                    public static void ManualPrefix(Pawn __instance, int count) { }
                }
            }
            """;

        var modDll = CompileAssembly("ValidMod", modSource, subDir: "mod", references: [gameDll, harmonyDll]);
        var handle = IndexGameAssemblies(gameDll);

        var report = HarmonyPatchChecker.CheckAssemblies(handle, [modDll], "valid.mod", Path.GetDirectoryName(gameDll));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True, HarmonyPatchChecker.FormatReport(report));
            Assert.That(report.ErrorCount, Is.EqualTo(0));
            Assert.That(report.TotalPatches, Is.EqualTo(5));
            Assert.That(report.ObsoleteApiCalls, Is.Empty);

            var getterItem = report.Items.Single(i => i.Patch.PatchClassFullName == "ValidMod.GetterPatch");
            Assert.That(getterItem.Patch.Category, Is.EqualTo("ui"));
            Assert.That(getterItem.Patch.TargetMethodKind, Is.EqualTo(HarmonyMethodKind.Getter));

            var targetMethodItem = report.Items.Single(i => i.Patch.PatchClassFullName == "ValidMod.DynamicStaticTargetPatch");
            Assert.That(targetMethodItem.Status, Is.EqualTo(PatchCheckStatus.Ok));
            Assert.That(targetMethodItem.Patch.HasDynamicTargetMethod, Is.False);

            var reverseItem = report.Items.Single(i => i.Patch.PatchClassFullName == "ValidMod.ReversePatcher");
            Assert.That(reverseItem.Patch.Kind, Is.EqualTo(HarmonyPatchKind.ReversePatch));

            var manualItem = report.Items.Single(i => i.Patch.IsManualPatch);
            Assert.That(manualItem.Status, Is.EqualTo(PatchCheckStatus.Ok));
            Assert.That(manualItem.Patch.TargetMethodName, Is.EqualTo("DoWork"));
            Assert.That(manualItem.ResolvedTargetSignature, Does.StartWith("RimWorld.Pawn.DoWork("));
            Assert.That(manualItem.SummaryLine, Does.Contain("-> RimWorld.Pawn.DoWork("));
        }

        // Also verify HarmonyPatchReader directly against fixtures/Harmony/1.7/Assemblies/HarmonyFixture.dll
        var fixtureDll = Path.Combine(Repo.Root, "fixtures", "Harmony", "1.7", "Assemblies", "HarmonyFixture.dll");
        Assert.That(File.Exists(fixtureDll), Is.True, $"Missing {fixtureDll}");
        var fixtureScan = HarmonyPatchReader.ReadMod(Path.Combine(Repo.Root, "fixtures", "Harmony")).Single();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(fixtureScan.ModPackageId, Is.EqualTo("subcore.fixture.harmony"));
            Assert.That(fixtureScan.Patches.Count, Is.EqualTo(1));
            Assert.That(fixtureScan.Patches[0].TargetTypeFullName, Is.EqualTo("Verse.Game"));
            Assert.That(fixtureScan.Patches[0].TargetMethodName, Is.EqualTo("FinalizeInit"));
            Assert.That(fixtureScan.Patches[0].Kind, Is.EqualTo(HarmonyPatchKind.Postfix));
        }
    }

    [Test]
    public void CheckAssemblies_detects_broken_targets_and_signature_mismatches()
    {
        var gameDll = CompileAssembly("Assembly-CSharp", SyntheticGameSource, subDir: "game");
        var harmonyDll = CompileAssembly("0Harmony", HarmonyStubsSource, subDir: "harmony");

        var brokenModSource = """
            using System;
            using System.Reflection;
            using HarmonyLib;
            using RimWorld;

            namespace BrokenMod
            {
                [HarmonyPatch(typeof(Pawn), "DoesNotExist")]
                public static class MissingMethodPatch
                {
                    public static void Postfix() { }
                }

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.Overloaded))]
                public static class AmbiguousOverloadPatch
                {
                    public static void Prefix() { }
                }

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.ComputeScore))]
                public static class WrongResultTypePatch
                {
                    public static void Postfix(ref string __result) { }
                }

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.ComputeScore))]
                public static class MissingFieldPatch
                {
                    public static void Prefix(int ___nonExistentField) { }
                }

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.ComputeScore))]
                public static class MissingNamedParamPatch
                {
                    public static void Prefix(int wrongParamName) { }
                }

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.ComputeScore))]
                public static class RefOriginalMethodPatch
                {
                    public static void Prefix(ref MethodBase __originalMethod) { }
                }

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.DoWork))]
                public static class ResultOnVoidPatch
                {
                    public static void Postfix(int __result) { }
                }
            }
            """;

        var modDll = CompileAssembly("BrokenMod", brokenModSource, subDir: "broken-mod", references: [gameDll, harmonyDll]);
        var handle = IndexGameAssemblies(gameDll);

        var report = HarmonyPatchChecker.CheckAssemblies(handle, [modDll], "broken.mod", Path.GetDirectoryName(gameDll));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(report.ErrorCount, Is.EqualTo(7));
            Assert.That(GetStatus(report, "BrokenMod.MissingMethodPatch"), Is.EqualTo(PatchCheckStatus.NotFound));
            Assert.That(GetStatus(report, "BrokenMod.AmbiguousOverloadPatch"), Is.EqualTo(PatchCheckStatus.Ambiguous));
            Assert.That(GetStatus(report, "BrokenMod.WrongResultTypePatch"), Is.EqualTo(PatchCheckStatus.SignatureMismatch));
            Assert.That(GetStatus(report, "BrokenMod.MissingFieldPatch"), Is.EqualTo(PatchCheckStatus.SignatureMismatch));
            Assert.That(GetStatus(report, "BrokenMod.MissingNamedParamPatch"), Is.EqualTo(PatchCheckStatus.SignatureMismatch));
            Assert.That(GetStatus(report, "BrokenMod.RefOriginalMethodPatch"), Is.EqualTo(PatchCheckStatus.SignatureMismatch));
            Assert.That(GetStatus(report, "BrokenMod.ResultOnVoidPatch"), Is.EqualTo(PatchCheckStatus.SignatureMismatch));
        }
    }

    [Test]
    public void CheckAssemblies_reports_warnings_obsolete_calls_and_problems_first_formatting()
    {
        var gameDll = CompileAssembly("Assembly-CSharp", SyntheticGameSource, subDir: "game");
        var stubSource = """
            namespace UnityEngine
            {
                public class StubTarget
                {
                    public void Ping()
                    {
                        int x = 1;
                        for (int i = 0; i < 10; i++)
                        {
                            x += i;
                        }
                    }
                }
            }
            """;
        var unityStubsDll = CompileAssembly("UnityStubs", stubSource, subDir: "game");
        var harmonyDll = CompileAssembly("0Harmony", HarmonyStubsSource, subDir: "harmony");

        var warnModSource = """
            using HarmonyLib;
            using RimWorld;
            using UnityEngine;

            namespace WarnMod
            {
                public static class Entry
                {
                    public static void Init()
                    {
                        new Harmony("warn.mod").PatchAll();
                    }
                }

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.DoWork))]
                public static class OkPatch
                {
                    public static void Postfix() { }
                }

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.TinyGetter))]
                public static class TinyTargetPatch
                {
                    public static void Postfix() { }
                }

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.DoWork))]
                public static class UncheckedPatch
                {
                    [HarmonyUncheckedReferenceBinding]
                    public static void Postfix() { }
                }

                [HarmonyPatch(typeof(StubTarget), nameof(StubTarget.Ping))]
                public static class NonGameAssemblyPatch
                {
                    public static void Postfix() { }
                }

                [HarmonyPatch(typeof(Pawn), "Missing")]
                public static class BrokenFirstPatch
                {
                    public static void Postfix() { }
                }
            }
            """;

        var modDll = CompileAssembly("WarnMod", warnModSource, subDir: "warn-mod", references: [gameDll, unityStubsDll, harmonyDll]);
        var handle = IndexGameAssemblies(gameDll, unityStubsDll);

        var report = HarmonyPatchChecker.CheckAssemblies(handle, [modDll], "warn.mod", Path.GetDirectoryName(gameDll));
        var formatted = HarmonyPatchChecker.FormatReport(report);
        var lines = formatted.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.ObsoleteApiCalls.Count, Is.EqualTo(1));
            Assert.That(report.ObsoleteApiCalls[0].CalledApi, Is.EqualTo("Harmony.PatchAll()"));
            Assert.That(GetStatus(report, "WarnMod.TinyTargetPatch"), Is.EqualTo(PatchCheckStatus.Warning));
            Assert.That(GetStatus(report, "WarnMod.UncheckedPatch"), Is.EqualTo(PatchCheckStatus.Warning));
            Assert.That(GetStatus(report, "WarnMod.NonGameAssemblyPatch"), Is.EqualTo(PatchCheckStatus.Warning));
            Assert.That(GetStatus(report, "WarnMod.OkPatch"), Is.EqualTo(PatchCheckStatus.Ok));

            // Problems first: NOT_FOUND before WARNING before OK, and OBSOLETE summary present.
            Assert.That(lines[0], Does.StartWith("[NOT_FOUND]"));
            Assert.That(lines.Any(l => l.StartsWith("[WARNING]", StringComparison.Ordinal)), Is.True);
            Assert.That(lines.Any(l => l.StartsWith("[OK]", StringComparison.Ordinal) && l.Contains("-> RimWorld.Pawn.DoWork(", StringComparison.Ordinal)), Is.True);
            Assert.That(lines.Last(), Does.StartWith("[OBSOLETE]"));
        }
    }

    [Test]
    public void ReadAssembly_computes_CanPrefixSkipOriginal_for_bool_and_void_prefixes()
    {
        var gameDll = CompileAssembly("Assembly-CSharp", SyntheticGameSource, subDir: "game");
        var harmonyDll = CompileAssembly("0Harmony", HarmonyStubsSource, subDir: "harmony");

        var prefixModSource = """
            using HarmonyLib;
            using RimWorld;

            namespace PrefixMod
            {
                [HarmonyPatch(typeof(Pawn), nameof(Pawn.DoWork))]
                public static class AlwaysTruePrefix
                {
                    public static bool Prefix()
                    {
                        return true;
                    }
                }

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.DoWork))]
                public static class ConditionalPrefix
                {
                    public static bool Prefix(int count)
                    {
                        return count > 0;
                    }
                }

                [HarmonyPatch(typeof(Pawn), nameof(Pawn.DoWork))]
                public static class VoidPrefix
                {
                    public static void Prefix()
                    {
                    }
                }
            }
            """;

        var modDll = CompileAssembly("PrefixMod", prefixModSource, subDir: "prefix-mod", references: [gameDll, harmonyDll]);
        var scan = HarmonyPatchReader.ReadAssembly(modDll, "prefix.mod");

        var alwaysTrue = scan.Patches.Single(p => p.PatchClassFullName == "PrefixMod.AlwaysTruePrefix");
        var conditional = scan.Patches.Single(p => p.PatchClassFullName == "PrefixMod.ConditionalPrefix");
        var voidPrefix = scan.Patches.Single(p => p.PatchClassFullName == "PrefixMod.VoidPrefix");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(alwaysTrue.CanPrefixSkipOriginal, Is.False);
            Assert.That(conditional.CanPrefixSkipOriginal, Is.True);
            Assert.That(voidPrefix.CanPrefixSkipOriginal, Is.Null);
        }
    }

    private static PatchCheckStatus GetStatus(PatchCheckReport report, string patchClassFullName) =>
        report.Items.Single(i => i.Patch.PatchClassFullName == patchClassFullName).Status;

    private SourceIndexHandle IndexGameAssemblies(params string[] assemblyPaths)
    {
        var dbPath = Path.Combine(_tempDir, "symbols.db");
        using var db = SymbolGraphSchema.Open(dbPath);
        SymbolGraphSchema.Initialize(db);

        foreach (var path in assemblyPaths)
        {
            IlIndexer.IndexAssembly(path, db);
        }

        return new SourceIndexHandle("test-build", dbPath, _tempDir, null, null);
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
}
