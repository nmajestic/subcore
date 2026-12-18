using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using NUnit.Framework;
using Subcore.Core.HotReload;

namespace Subcore.Tests;

public class CSharpHotReloaderTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-hotreload-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void EmitDelta_succeeds_for_method_body_edit_and_chains_second_edit()
    {
        const string v1 = """
            namespace SampleMod;

            public class Calculator
            {
                public int Compute(int x)
                {
                    return x + 1;
                }
            }
            """;

        const string v2 = """
            namespace SampleMod;

            public class Calculator
            {
                public int Compute(int x)
                {
                    return x + 10;
                }
            }
            """;

        const string v3 = """
            namespace SampleMod;

            public class Calculator
            {
                public int Compute(int x)
                {
                    return (x + 10) * 2;
                }
            }
            """;

        var (projectPath, dllPath, pdbPath, sourcePath, refs, baselineDir) = BuildSyntheticLibrary("SampleMod", v1);
        using var session = new CSharpHotReloadSession();
        var baseline = session.CaptureBaseline(
            projectPath,
            dllPath,
            pdbPath,
            baselineDir,
            [sourcePath],
            refs);

        var delta1 = session.EmitDelta(new Dictionary<string, string> { [sourcePath] = v2 });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(delta1.Ok, Is.True, delta1.Error);
            Assert.That(delta1.RestartRequired, Is.False);
            Assert.That(delta1.ExpectedMvid, Is.EqualTo(baseline.Mvid));
            Assert.That(delta1.MetadataDelta, Is.Not.Null.And.Not.Empty);
            Assert.That(delta1.IlDelta, Is.Not.Null.And.Not.Empty);
            Assert.That(delta1.PdbDelta, Is.Not.Null.And.Not.Empty);
            Assert.That(delta1.UpdatedMethodTokens, Is.Not.Empty);
        }

        var delta2 = session.EmitDelta(new Dictionary<string, string> { [sourcePath] = v3 });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(delta2.Ok, Is.True, delta2.Error);
            Assert.That(delta2.RestartRequired, Is.False);
            Assert.That(delta2.MetadataDelta, Is.Not.Null.And.Not.Empty);
            Assert.That(delta2.IlDelta, Is.Not.Null.And.Not.Empty);
            Assert.That(delta2.PdbDelta, Is.Not.Null.And.Not.Empty);
            Assert.That(delta2.UpdatedMethodTokens, Is.Not.Empty);
        }
    }

    [Test]
    public void EmitDelta_succeeds_when_adding_new_method_and_new_class()
    {
        const string v1 = """
            namespace SampleMod;

            public class Greeter
            {
                public string Hello() => "hi";
            }
            """;

        const string v2 = """
            namespace SampleMod;

            public class Greeter
            {
                public string Hello() => FormatGreeting("hi");

                private string FormatGreeting(string text) => text + "!";
            }

            public class Helper
            {
                public int Value() => 42;
            }
            """;

        var (projectPath, dllPath, pdbPath, sourcePath, refs, baselineDir) = BuildSyntheticLibrary("SampleModAdd", v1);
        using var session = new CSharpHotReloadSession();
        session.CaptureBaseline(
            projectPath,
            dllPath,
            pdbPath,
            baselineDir,
            [sourcePath],
            refs);

        var delta = session.EmitDelta(new Dictionary<string, string> { [sourcePath] = v2 });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(delta.Ok, Is.True, delta.Error);
            Assert.That(delta.RestartRequired, Is.False);
            Assert.That(delta.MetadataDelta, Is.Not.Null.And.Not.Empty);
            Assert.That(delta.IlDelta, Is.Not.Null.And.Not.Empty);
            Assert.That(delta.PdbDelta, Is.Not.Null.And.Not.Empty);
        }
    }

    [Test]
    public void EmitDelta_reports_restart_required_for_changed_base_class_and_static_initializer()
    {
        const string v1 = """
            namespace SampleMod;

            public class BaseA { }
            public class BaseB { }

            public class Target : BaseA
            {
                public static int Factor = 2;

                public int Run() => Factor;
            }
            """;

        const string changedBase = """
            namespace SampleMod;

            public class BaseA { }
            public class BaseB { }

            public class Target : BaseB
            {
                public static int Factor = 2;

                public int Run() => Factor;
            }
            """;

        const string changedStaticInit = """
            namespace SampleMod;

            public class BaseA { }
            public class BaseB { }

            public class Target : BaseA
            {
                public static int Factor = 99;

                public int Run() => Factor;
            }
            """;

        var (projectPath, dllPath, pdbPath, sourcePath, refs, baselineDir) = BuildSyntheticLibrary("SampleModRude", v1);
        using var session = new CSharpHotReloadSession();
        session.CaptureBaseline(
            projectPath,
            dllPath,
            pdbPath,
            baselineDir,
            [sourcePath],
            refs);

        var baseDelta = session.EmitDelta(new Dictionary<string, string> { [sourcePath] = changedBase });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(baseDelta.Ok, Is.False);
            Assert.That(baseDelta.RestartRequired, Is.True);
            Assert.That(baseDelta.RudeEdits, Has.Some.Contains("base type"));
        }

        var staticDelta = session.EmitDelta(new Dictionary<string, string> { [sourcePath] = changedStaticInit });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(staticDelta.Ok, Is.False);
            Assert.That(staticDelta.RestartRequired, Is.True);
            Assert.That(staticDelta.RudeEdits, Has.Some.Contains("static initializer"));
        }
    }

    [Test]
    public void EmitDelta_reports_restart_required_for_field_type_and_static_flip()
    {
        const string v1 = """
            namespace SampleMod;

            public class StateHolder
            {
                public int Count;
                public int Value;
            }
            """;

        const string changedType = """
            namespace SampleMod;

            public class StateHolder
            {
                public long Count;
                public int Value;
            }
            """;

        const string flippedStatic = """
            namespace SampleMod;

            public class StateHolder
            {
                public int Count;
                public static int Value;
            }
            """;

        var (projectPath, dllPath, pdbPath, sourcePath, refs, baselineDir) = BuildSyntheticLibrary("SampleModFieldRude", v1);
        using var session = new CSharpHotReloadSession();
        session.CaptureBaseline(
            projectPath,
            dllPath,
            pdbPath,
            baselineDir,
            [sourcePath],
            refs);

        var typeDelta = session.EmitDelta(new Dictionary<string, string> { [sourcePath] = changedType });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(typeDelta.Ok, Is.False);
            Assert.That(typeDelta.RestartRequired, Is.True);
            Assert.That(typeDelta.RudeEdits, Is.Not.Empty);
        }

        var staticDelta = session.EmitDelta(new Dictionary<string, string> { [sourcePath] = flippedStatic });
        using (Assert.EnterMultipleScope())
        {
            Assert.That(staticDelta.Ok, Is.False);
            Assert.That(staticDelta.RestartRequired, Is.True);
            Assert.That(staticDelta.RudeEdits, Is.Not.Empty);
        }
    }

    [Test]
    public void CaptureBaseline_copies_outside_mod_folder_and_matches_dll_mvid()
    {
        const string source = """
            namespace SampleMod;

            public class Marker
            {
                public int Id() => 1;
            }
            """;

        var (projectPath, dllPath, pdbPath, sourcePath, refs, baselineDir) = BuildSyntheticLibrary("SampleModMvid", source);
        using var session = new CSharpHotReloadSession();
        var baseline = session.CaptureBaseline(
            projectPath,
            dllPath,
            pdbPath,
            baselineDir,
            [sourcePath],
            refs);

        Guid actualDllMvid;
        using (var peReader = new PEReader(ImmutableArray.Create(File.ReadAllBytes(dllPath))))
        {
            var reader = peReader.GetMetadataReader();
            actualDllMvid = reader.GetGuid(reader.GetModuleDefinition().Mvid);
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(baseline.Mvid, Is.EqualTo(actualDllMvid));
            Assert.That(baseline.BaselineDllPath, Does.StartWith(baselineDir));
            Assert.That(baseline.BaselinePdbPath, Does.StartWith(baselineDir));
            Assert.That(File.Exists(baseline.BaselineDllPath), Is.True);
            Assert.That(File.Exists(baseline.BaselinePdbPath), Is.True);
            Assert.That(baseline.BaselineDllPath, Is.Not.EqualTo(dllPath));
        }
    }

    [Test]
    public void ParseCscCommandLineArgs_extracts_sources_references_defines_and_lang_version()
    {
        var projectDir = Path.Combine(_tempDir, "ModProj");
        const string diag = """
            Task "Csc"
              /usr/bin/dotnet /usr/share/dotnet/sdk/10.0.100/Roslyn/bincore/csc.dll /noconfig /unsafe+ /define:TRACE;DEBUG;NET10_0 /reference:"libs/0Harmony.dll" /reference:System.Runtime.dll /langversion:13.0 Source/Main.cs obj/Debug/net10.0/AssemblyInfo.cs
            """;

        var inputs = CSharpHotReloadSession.ParseCscCommandLineArgs(diag, projectDir);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(inputs.SourceFiles, Is.EquivalentTo(new[]
            {
                Path.GetFullPath("Source/Main.cs", projectDir),
                Path.GetFullPath("obj/Debug/net10.0/AssemblyInfo.cs", projectDir),
            }));
            Assert.That(inputs.ReferencePaths, Is.EquivalentTo(new[]
            {
                Path.GetFullPath("libs/0Harmony.dll", projectDir),
                Path.GetFullPath("System.Runtime.dll", projectDir),
            }));
            Assert.That(inputs.ParseOptions.PreprocessorSymbolNames, Is.EquivalentTo(new[] { "TRACE", "DEBUG", "NET10_0" }));
            Assert.That(inputs.ParseOptions.LanguageVersion, Is.EqualTo(LanguageVersion.CSharp13));
            Assert.That(inputs.CompilationOptions.AllowUnsafe, Is.True);
        }
    }

    private (
        string ProjectPath,
        string DllPath,
        string PdbPath,
        string SourcePath,
        IReadOnlyList<string> References,
        string BaselineDir)
        BuildSyntheticLibrary(string assemblyName, string sourceText)
    {
        var modDir = Path.Combine(_tempDir, assemblyName);
        var outDir = Path.Combine(modDir, "1.7", "Assemblies");
        var baselineDir = Path.Combine(_tempDir, "baselines", assemblyName);
        Directory.CreateDirectory(outDir);

        var projectPath = Path.Combine(modDir, $"{assemblyName}.csproj");
        var sourcePath = Path.Combine(modDir, "Code.cs");
        var dllPath = Path.Combine(outDir, $"{assemblyName}.dll");
        var pdbPath = Path.Combine(outDir, $"{assemblyName}.pdb");

        File.WriteAllText(projectPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />", Encoding.UTF8);
        File.WriteAllText(sourcePath, sourceText, Encoding.UTF8);

        var references = GetCoreRuntimeReferences();
        var syntaxTree = CSharpSyntaxTree.ParseText(sourceText, CSharpParseOptions.Default, path: sourcePath, encoding: Encoding.UTF8);
        var compilation = CSharpCompilation.Create(
            assemblyName,
            [syntaxTree],
            references.Select(static path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug));

        using var dllStream = File.Create(dllPath);
        using var pdbStream = File.Create(pdbPath);
        var emitResult = compilation.Emit(
            dllStream,
            pdbStream,
            options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));

        Assert.That(emitResult.Success, Is.True, string.Join(Environment.NewLine, emitResult.Diagnostics));

        return (projectPath, dllPath, pdbPath, sourcePath, references, baselineDir);
    }

    private static IReadOnlyList<string> GetCoreRuntimeReferences()
    {
        var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        if (string.IsNullOrWhiteSpace(tpa))
            return [typeof(object).Assembly.Location];

        return tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }
}
