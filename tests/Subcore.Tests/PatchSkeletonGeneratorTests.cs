using System.Diagnostics;
using System.Runtime.Loader;
using HarmonyLib;
using NUnit.Framework;
using Subcore.Core.Index;
using Subcore.Core.Patching;

namespace Subcore.Tests;

[TestFixture]
public class PatchSkeletonGeneratorTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-patch-skeleton-test-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (!Directory.Exists(_tempDir))
            return;

        try
        {
            Directory.Delete(_tempDir, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Test]
    public void Generate_compiles_and_applies_all_tricky_targets_against_real_harmony_3()
    {
        var targetSource = """
            using System;
            using System.Collections.Generic;
            using System.Runtime.CompilerServices;

            namespace Synthetic.Game;

            public struct Counter
            {
                public int Value;

                [MethodImpl(MethodImplOptions.NoInlining)]
                public int Increment(int delta)
                {
                    Value += delta;
                    return Value;
                }
            }

            public abstract class AbstractBase
            {
                public abstract void AbstractOp();
            }

            public class TrickyTarget
            {
                private int _secret = 42;

                static TrickyTarget()
                {
                    _ = 1;
                }

                public int Mood
                {
                    [MethodImpl(MethodImplOptions.NoInlining)]
                    get => _secret;
                }

                [MethodImpl(MethodImplOptions.NoInlining)]
                public int Compute(int x)
                {
                    return x + _secret;
                }

                [MethodImpl(MethodImplOptions.NoInlining)]
                public int Compute(int x, ref string label)
                {
                    label = label + ":" + x;
                    return x + _secret;
                }

                [MethodImpl(MethodImplOptions.NoInlining)]
                public T Echo<T>(T value)
                {
                    return value;
                }

                [MethodImpl(MethodImplOptions.NoInlining)]
                public IEnumerable<int> YieldNumbers(int count)
                {
                    for (var i = 0; i < count; i++)
                        yield return i;
                }

                [MethodImpl(MethodImplOptions.NoInlining)]
                public void PawnTick()
                {
                    _secret++;
                }

                [MethodImpl(MethodImplOptions.NoInlining)]
                public int AlwaysThrows()
                {
                    throw new InvalidOperationException("boom");
                }
            }
            """;

        var targetDll = CompileTargetAssembly("SyntheticGame", targetSource);
        var dbPath = Path.Combine(_tempDir, "symbols.db");
        using (var db = SymbolGraphSchema.Open(dbPath))
        {
            SymbolGraphSchema.Initialize(db);
            IlIndexer.IndexAssembly(targetDll, db);
        }

        var handle = new SourceIndexHandle(
            BuildKey: "test-build",
            SymbolsDbPath: dbPath,
            SourceDir: _tempDir,
            ModsSymbolsDbPath: null,
            EnsureTypeDecompiled: null);

        var requests = new[]
        {
            // 1. Overloaded method with ref param + private field + prefix + __state
            new PatchSkeletonRequest(
                Target: "Synthetic.Game.TrickyTarget.Compute(int, ref string)",
                PatchKind: SkeletonPatchKinds.Prefix,
                Namespace: "GeneratedPatches",
                ClassName: "TrickyTarget_ComputeRef_Prefix",
                PrivateFields: ["_secret"],
                IncludeState: true),

            // 2. Property getter (postfix)
            new PatchSkeletonRequest(
                Target: "Synthetic.Game.TrickyTarget.Mood",
                PatchKind: SkeletonPatchKinds.Postfix,
                Namespace: "GeneratedPatches",
                ClassName: "TrickyTarget_Mood_Postfix"),

            // 3. Struct instance method (ref __instance, finalizer)
            new PatchSkeletonRequest(
                Target: "Synthetic.Game.Counter.Increment",
                PatchKind: SkeletonPatchKinds.Finalizer,
                Namespace: "GeneratedPatches",
                ClassName: "Counter_Increment_Finalizer"),

            // 4. Generic method (TargetMethod + GenericTypeArgs, postfix)
            new PatchSkeletonRequest(
                Target: "Synthetic.Game.TrickyTarget.Echo",
                PatchKind: SkeletonPatchKinds.Postfix,
                Namespace: "GeneratedPatches",
                ClassName: "TrickyTarget_Echo_Postfix",
                GenericTypeArgs: "int"),

            // 5. Iterator method (MethodType.Enumerator, postfix)
            new PatchSkeletonRequest(
                Target: "Synthetic.Game.TrickyTarget.YieldNumbers",
                PatchKind: SkeletonPatchKinds.Postfix,
                Namespace: "GeneratedPatches",
                ClassName: "TrickyTarget_YieldNumbers_Postfix"),

            // 6. Transpiler with CodeMatcher
            new PatchSkeletonRequest(
                Target: "Synthetic.Game.TrickyTarget.Compute(int)",
                PatchKind: SkeletonPatchKinds.Transpiler,
                Namespace: "GeneratedPatches",
                ClassName: "TrickyTarget_Compute_Transpiler")
        };

        var generatedSources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var req in requests)
        {
            var result = PatchSkeletonGenerator.Generate(handle, req);
            Assert.That(result.Ok, Is.True, $"Expected generation to succeed for '{req.Target}' ({req.PatchKind}), got error: {result.Error}");
            Assert.That(result.Code, Is.Not.Null.And.Not.Empty);
            Assert.That(result.Code, Does.Not.Contain("HarmonyUncheckedReferenceBinding"));
            Assert.That(result.Code, Does.Not.Contain("PatchAll()"));
            Assert.That(result.BootstrapSnippet, Is.EqualTo("new Harmony(\"your.mod.id\").PatchAll(typeof(ModEntry).Assembly);"));

            generatedSources[result.SuggestedFileName!] = result.Code!;
        }

        // Spot-check key Harmony 3.0 constructs in generated code
        Assert.That(generatedSources["TrickyTarget_ComputeRef_Prefix.cs"], Does.Contain("ArgumentType.Ref"));
        Assert.That(generatedSources["TrickyTarget_ComputeRef_Prefix.cs"], Does.Contain("ref int ____secret"));
        Assert.That(generatedSources["TrickyTarget_ComputeRef_Prefix.cs"], Does.Contain("out object? __state"));
        Assert.That(generatedSources["TrickyTarget_Mood_Postfix.cs"], Does.Contain("MethodType.Getter"));
        Assert.That(generatedSources["Counter_Increment_Finalizer.cs"], Does.Contain("ref Synthetic.Game.Counter __instance"));
        Assert.That(generatedSources["TrickyTarget_Echo_Postfix.cs"], Does.Contain("TargetMethod()"));
        Assert.That(generatedSources["TrickyTarget_YieldNumbers_Postfix.cs"], Does.Contain("MethodType.Enumerator"));
        Assert.That(generatedSources["TrickyTarget_Compute_Transpiler.cs"], Does.Contain("CodeMatcher"));
        Assert.That(generatedSources["TrickyTarget_Compute_Transpiler.cs"], Does.Contain("ThrowIfInvalid"));

        // Compile all generated skeletons into a real assembly referencing SyntheticGame + Lib.Harmony
        var patchDll = CompilePatchAssembly("GeneratedPatchMod", targetDll, generatedSources);

        // Load both in an isolated AssemblyLoadContext and apply all patches with Harmony 3.0
        var alc = new AssemblyLoadContext("PatchSkeletonVerifyAlc", isCollectible: true);
        var harmony = new Harmony("test.skeletons." + Guid.NewGuid().ToString("N"));
        try
        {
            using (var targetStream = new MemoryStream(File.ReadAllBytes(targetDll)))
                alc.LoadFromStream(targetStream);
            using var patchStream = new MemoryStream(File.ReadAllBytes(patchDll));
            var patchAssembly = alc.LoadFromStream(patchStream);

            Assert.DoesNotThrow(() => harmony.PatchAll(patchAssembly));
            Assert.That(harmony.GetPatchedMethods().Count(), Is.GreaterThanOrEqualTo(6));
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            alc.Unload();
        }
    }

    [Test]
    public void Generate_refuses_abstract_method_and_warns_on_tiny_hot_non_game_cctor_throwing_and_other_mods()
    {
        var source = """
            using System;

            namespace Synthetic.Quality;

            public abstract class BaseThing
            {
                public abstract void AbstractMethod();
            }

            public class Thing
            {
                static Thing()
                {
                    _ = 1;
                }

                public int TinyGetter => 1;

                public void PawnTick()
                {
                    var x = 1 + 2;
                    _ = x;
                }

                public int AlwaysThrows()
                {
                    throw new InvalidOperationException("never returns");
                }
            }
            """;

        var targetDll = CompileTargetAssembly("SyntheticQuality", source);
        var dbPath = Path.Combine(_tempDir, "symbols.db");
        using (var db = SymbolGraphSchema.Open(dbPath))
        {
            SymbolGraphSchema.Initialize(db);
            IlIndexer.IndexAssembly(targetDll, db);
        }

        var handle = new SourceIndexHandle("test-build", dbPath, _tempDir, null, null);

        // 1. Refuse abstract method for postfix
        var abstractResult = PatchSkeletonGenerator.Generate(
            handle,
            new PatchSkeletonRequest("Synthetic.Quality.BaseThing.AbstractMethod", SkeletonPatchKinds.Postfix));
        Assert.That(abstractResult.Ok, Is.False);
        Assert.That(abstractResult.Error, Does.Contain("no IL body"));

        // 2. Tiny getter + non-Assembly-CSharp + OtherPatchingMods
        var tinyResult = PatchSkeletonGenerator.Generate(
            handle,
            new PatchSkeletonRequest(
                "Synthetic.Quality.Thing.TinyGetter",
                SkeletonPatchKinds.Postfix,
                OtherPatchingMods: ["ModA", "ModB"]));
        Assert.That(tinyResult.Ok, Is.True);
        Assert.That(tinyResult.Warnings, Has.Some.Contains("IL instructions"));
        Assert.That(tinyResult.Warnings, Has.Some.Contains("WaylithClr.JitPatchableAssemblies"));
        Assert.That(tinyResult.Warnings, Has.Some.Contains("ModA, ModB"));

        // 3. Hot method warning
        var hotResult = PatchSkeletonGenerator.Generate(
            handle,
            new PatchSkeletonRequest("Synthetic.Quality.Thing.PawnTick", SkeletonPatchKinds.Prefix));
        Assert.That(hotResult.Ok, Is.True);
        Assert.That(hotResult.Warnings, Has.Some.Contains("hot tick/render path"));

        // 4. Static constructor warning
        var cctorResult = PatchSkeletonGenerator.Generate(
            handle,
            new PatchSkeletonRequest("Synthetic.Quality.Thing..cctor", SkeletonPatchKinds.Prefix));
        Assert.That(cctorResult.Ok, Is.True);
        Assert.That(cctorResult.Warnings, Has.Some.Contains("static constructor"));

        // 5. Always-throwing method warning on Postfix
        var throwResult = PatchSkeletonGenerator.Generate(
            handle,
            new PatchSkeletonRequest("Synthetic.Quality.Thing.AlwaysThrows", SkeletonPatchKinds.Postfix));
        Assert.That(throwResult.Ok, Is.True);
        Assert.That(throwResult.Warnings, Has.Some.Contains("always throws"));
    }

    [Test]
    public void Generate_detects_mod_root_namespace_and_reports_ambiguous_or_invalid_inputs()
    {
        var source = """
            namespace Synthetic.Resolve;

            public class Worker
            {
                private int _hidden;
                public void Run(int a) { _ = _hidden + a; }
                public void Run(string b) { _ = b; }
            }
            """;

        var targetDll = CompileTargetAssembly("SyntheticResolve", source);
        var dbPath = Path.Combine(_tempDir, "symbols.db");
        using (var db = SymbolGraphSchema.Open(dbPath))
        {
            SymbolGraphSchema.Initialize(db);
            IlIndexer.IndexAssembly(targetDll, db);
        }

        // Create a mock mod root with an existing [HarmonyPatch] file
        var modRoot = Path.Combine(_tempDir, "MyCoolMod");
        var modSourceDir = Path.Combine(modRoot, "Source", "MyCoolMod");
        Directory.CreateDirectory(modSourceDir);
        File.WriteAllText(Path.Combine(modSourceDir, "ExistingPatch.cs"), """
            using HarmonyLib;

            namespace MyCoolMod.HarmonyPatches;

            [HarmonyPatch]
            public static class ExistingPatch { }
            """);

        var handle = new SourceIndexHandle("test-build", dbPath, _tempDir, null, null);

        // 1. Ambiguous overload without parameter list
        var ambiguous = PatchSkeletonGenerator.Generate(
            handle,
            new PatchSkeletonRequest("Synthetic.Resolve.Worker.Run"));
        Assert.That(ambiguous.Ok, Is.False);
        Assert.That(ambiguous.AmbiguousMatches, Is.Not.Null.And.Count.EqualTo(2));

        // 2. Disambiguated + ModRoot namespace detection
        var disambiguated = PatchSkeletonGenerator.Generate(
            handle,
            new PatchSkeletonRequest(
                "Synthetic.Resolve.Worker.Run(int)",
                ModRoot: modRoot));
        Assert.That(disambiguated.Ok, Is.True);
        Assert.That(disambiguated.Code, Does.Contain("namespace MyCoolMod.HarmonyPatches;"));

        // 3. Missing parameter error
        var badParam = PatchSkeletonGenerator.Generate(
            handle,
            new PatchSkeletonRequest(
                "Synthetic.Resolve.Worker.Run(int)",
                IncludeParams: ["doesNotExist"]));
        Assert.That(badParam.Ok, Is.False);
        Assert.That(badParam.Error, Does.Contain("doesNotExist"));

        // 4. Missing private field error
        var badField = PatchSkeletonGenerator.Generate(
            handle,
            new PatchSkeletonRequest(
                "Synthetic.Resolve.Worker.Run(int)",
                PrivateFields: ["_missingField"]));
        Assert.That(badField.Ok, Is.False);
        Assert.That(badField.Error, Does.Contain("_missingField"));
    }

    private string CompileTargetAssembly(string assemblyName, string sourceCode)
    {
        var projectDir = Path.Combine(_tempDir, "build-" + assemblyName);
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

        return RunDotnetBuild(projectDir, assemblyName);
    }

    private string CompilePatchAssembly(
        string assemblyName,
        string targetDllPath,
        IReadOnlyDictionary<string, string> sourceFiles)
    {
        var projectDir = Path.Combine(_tempDir, "build-" + assemblyName);
        Directory.CreateDirectory(projectDir);

        var harmonyAssemblyPath = typeof(Harmony).Assembly.Location;
        var csproj = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>{assemblyName}</AssemblyName>
                <ImplicitUsings>disable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="{Path.GetFileNameWithoutExtension(targetDllPath)}">
                  <HintPath>{targetDllPath}</HintPath>
                </Reference>
                <Reference Include="0Harmony">
                  <HintPath>{harmonyAssemblyPath}</HintPath>
                </Reference>
              </ItemGroup>
            </Project>
            """;

        File.WriteAllText(Path.Combine(projectDir, $"{assemblyName}.csproj"), csproj);
        foreach (var (fileName, content) in sourceFiles)
            File.WriteAllText(Path.Combine(projectDir, fileName), content);

        return RunDotnetBuild(projectDir, assemblyName);
    }

    private static string RunDotnetBuild(string projectDir, string assemblyName)
    {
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
