using System.Diagnostics;
using NUnit.Framework;
using Subcore.Core.Diff;
using Subcore.Core.Index;

namespace Subcore.Tests;

public class CodeDiffTests
{
    private string _rootTempDir = null!;
    private SourceIndexHandle _v1Handle = null!;
    private SourceIndexHandle _v2Handle = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _rootTempDir = Directory.CreateTempSubdirectory("subcore-code-diff-test-").FullName;

        const string v1Source = """
            namespace Alpha.Core
            {
                public class RemovedHelper
                {
                    public int Ping() => 1;
                }

                public class OldWidget
                {
                    public int GetMagic() => 42;
                    public int Compute(int x) => (x * 3) + 7;
                }

                public class Processor
                {
                    public int UnchangedMethod(int x) => x + 1;

                    public int BodyChangedMethod(int x)
                    {
                        var y = x * 2;
                        return y + 1;
                    }

                    public int SignatureChangedMethod(int a) => a + 10;

                    public int OldMethodName(int v)
                    {
                        var doubled = v * 2;
                        return doubled + 5;
                    }

                    public int RemovedMethod() => 111;
                }
            }

            namespace Beta.Extra
            {
                public class ExtraService
                {
                    public string Run() => "v1";
                }
            }
            """;

        const string v2Source = """
            namespace Alpha.Core
            {
                public class AddedHelper
                {
                    public int Pong() => 2;
                }

                public class NewWidget
                {
                    public int GetMagic() => 42;
                    public int Compute(int x) => (x * 3) + 7;
                }

                public class Processor
                {
                    public int UnchangedMethod(int x) => x + 1;

                    public int BodyChangedMethod(int x)
                    {
                        var y = x * 3;
                        return y + 7;
                    }

                    public int SignatureChangedMethod(int a, bool flag) => flag ? a + 10 : a;

                    public int NewMethodName(int v)
                    {
                        var doubled = v * 2;
                        return doubled + 5;
                    }

                    public string AddedMethod() => "added";
                }
            }

            namespace Beta.Extra
            {
                public class ExtraService
                {
                    public string Run() => "v2";
                }
            }
            """;

        _v1Handle = BuildAndIndex("v1", v1Source);
        _v2Handle = BuildAndIndex("v2", v2Source);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (Directory.Exists(_rootTempDir))
            Directory.Delete(_rootTempDir, recursive: true);
    }

    private SourceIndexHandle BuildAndIndex(string label, string csharpSource)
    {
        var projDir = Path.Combine(_rootTempDir, $"proj-{label}");
        Directory.CreateDirectory(projDir);

        File.WriteAllText(
            Path.Combine(projDir, "DiffSynthetic.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(projDir, "Types.cs"), csharpSource);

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

        var dllPath = Path.Combine(projDir, "bin", "Release", "net10.0", "DiffSynthetic.dll");
        var cacheDir = Path.Combine(_rootTempDir, $"cache-{label}");
        var dbPath = Path.Combine(cacheDir, "symbols.db");
        var sourceDir = Path.Combine(cacheDir, "source");

        using (var db = SymbolGraphSchema.Open(dbPath))
        {
            SymbolGraphSchema.Initialize(db);
            IlIndexer.IndexAssembly(dllPath, db);
            GameDecompiler.DecompileAssembly(dllPath, sourceDir, db);
        }

        return new SourceIndexHandle(label, dbPath, sourceDir, null, null);
    }

    [Test]
    public void Diff_summary_counts_and_classifies_all_change_kinds()
    {
        var summaryOnly = CodeDiffService.Diff(_v1Handle, _v2Handle);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(summaryOnly.Ok, Is.True);
            Assert.That(summaryOnly.TypeChanges, Is.Empty);
            Assert.That(summaryOnly.MemberChanges, Is.Empty);
            Assert.That(summaryOnly.ByNamespace, Has.Count.EqualTo(2));
            Assert.That(summaryOnly.LeftOut, Is.GreaterThan(0));
            Assert.That(summaryOnly.Hint, Is.Not.Null);
        }

        var report = CodeDiffService.FormatReport(summaryOnly);
        Assert.That(report, Does.Contain("Namespace summary:"));
        Assert.That(report, Does.Contain("Alpha.Core"));
        Assert.That(report, Does.Contain("Beta.Extra"));

        var detailed = CodeDiffService.Diff(
            _v1Handle,
            _v2Handle,
            new CodeDiffRequest(IncludeDetails: true, Limit: 100));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(detailed.Ok, Is.True);
            Assert.That(detailed.TotalTypeChanges, Is.EqualTo(3));
            Assert.That(detailed.LeftOut, Is.EqualTo(0));

            var alpha = detailed.ByNamespace.Single(n => n.Namespace == "Alpha.Core");
            Assert.That(alpha.TypesAdded, Is.EqualTo(1));
            Assert.That(alpha.TypesRemoved, Is.EqualTo(1));
            Assert.That(alpha.TypesRenamed, Is.EqualTo(1));
            Assert.That(alpha.MembersAdded, Is.EqualTo(3));
            Assert.That(alpha.MembersRemoved, Is.EqualTo(3));
            Assert.That(alpha.MembersRenamed, Is.EqualTo(1));
            Assert.That(alpha.SignatureChanged, Is.EqualTo(1));
            Assert.That(alpha.BodyChanged, Is.EqualTo(1));

            var beta = detailed.ByNamespace.Single(n => n.Namespace == "Beta.Extra");
            Assert.That(beta.BodyChanged, Is.EqualTo(1));

            Assert.That(
                detailed.TypeChanges,
                Has.Some.Matches<TypeDiffItem>(t =>
                    t.Kind == CodeChangeKind.Added && t.FullName == "Alpha.Core.AddedHelper"));
            Assert.That(
                detailed.TypeChanges,
                Has.Some.Matches<TypeDiffItem>(t =>
                    t.Kind == CodeChangeKind.Removed && t.FullName == "Alpha.Core.RemovedHelper"));
            Assert.That(
                detailed.TypeChanges,
                Has.Some.Matches<TypeDiffItem>(t =>
                    t.Kind == CodeChangeKind.Renamed &&
                    t.FullName == "Alpha.Core.OldWidget" &&
                    t.NewFullName == "Alpha.Core.NewWidget"));

            Assert.That(
                detailed.MemberChanges,
                Has.Some.Matches<MemberDiffItem>(m =>
                    m.Kind == CodeChangeKind.BodyChanged &&
                    m.TypeFullName == "Alpha.Core.Processor" &&
                    m.NewSignature!.Contains("BodyChangedMethod")));
            Assert.That(
                detailed.MemberChanges,
                Has.Some.Matches<MemberDiffItem>(m =>
                    m.Kind == CodeChangeKind.SignatureChanged &&
                    m.TypeFullName == "Alpha.Core.Processor" &&
                    m.OldSignature!.Contains("SignatureChangedMethod") &&
                    m.NewSignature!.Contains("SignatureChangedMethod")));
            Assert.That(
                detailed.MemberChanges,
                Has.Some.Matches<MemberDiffItem>(m =>
                    m.Kind == CodeChangeKind.Renamed &&
                    m.TypeFullName == "Alpha.Core.Processor" &&
                    m.OldSignature!.Contains("OldMethodName") &&
                    m.NewSignature!.Contains("NewMethodName")));
            Assert.That(
                detailed.MemberChanges,
                Has.Some.Matches<MemberDiffItem>(m =>
                    m.Kind == CodeChangeKind.Added &&
                    m.TypeFullName == "Alpha.Core.Processor" &&
                    m.NewSignature!.Contains("AddedMethod")));
            Assert.That(
                detailed.MemberChanges,
                Has.Some.Matches<MemberDiffItem>(m =>
                    m.Kind == CodeChangeKind.Removed &&
                    m.TypeFullName == "Alpha.Core.Processor" &&
                    m.OldSignature!.Contains("RemovedMethod")));

            Assert.That(
                detailed.MemberChanges,
                Has.None.Matches<MemberDiffItem>(m =>
                    (m.OldSignature ?? m.NewSignature)!.Contains("UnchangedMethod")));
            Assert.That(
                detailed.MemberChanges,
                Has.None.Matches<MemberDiffItem>(m =>
                    m.TypeFullName == "Alpha.Core.NewWidget"));
        }
    }

    [Test]
    public void Diff_with_include_source_diff_returns_compact_unified_diff()
    {
        var result = CodeDiffService.Diff(
            _v1Handle,
            _v2Handle,
            new CodeDiffRequest(TypeFilter: "Processor", IncludeSourceDiff: true));

        Assert.That(result.Ok, Is.True);
        var bodyChanged = result.MemberChanges.Single(m =>
            m.Kind == CodeChangeKind.BodyChanged &&
            m.NewSignature!.Contains("BodyChangedMethod"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(bodyChanged.SourceDiff, Is.Not.Null.And.Not.Empty);
            Assert.That(bodyChanged.SourceDiff, Does.Contain("@@"));
            Assert.That(bodyChanged.SourceDiff, Does.Contain("-"));
            Assert.That(bodyChanged.SourceDiff, Does.Contain("+"));
            Assert.That(bodyChanged.SourceDiff, Does.Contain("x * 2"));
            Assert.That(bodyChanged.SourceDiff, Does.Contain("x * 3"));
        }

        var report = CodeDiffService.FormatReport(result);
        Assert.That(report, Does.Contain("x * 3"));
    }

    [Test]
    public void Diff_filters_by_namespace_type_and_only_mod_touched()
    {
        var nsFiltered = CodeDiffService.Diff(
            _v1Handle,
            _v2Handle,
            new CodeDiffRequest(NamespaceFilter: "Beta", IncludeDetails: true));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(nsFiltered.Ok, Is.True);
            Assert.That(nsFiltered.TotalTypeChanges, Is.EqualTo(0));
            Assert.That(nsFiltered.TotalMemberChanges, Is.EqualTo(1));
            Assert.That(nsFiltered.MemberChanges[0].TypeFullName, Is.EqualTo("Beta.Extra.ExtraService"));
        }

        var typeFiltered = CodeDiffService.Diff(
            _v1Handle,
            _v2Handle,
            new CodeDiffRequest(TypeFilter: "ExtraService"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(typeFiltered.Ok, Is.True);
            Assert.That(typeFiltered.MemberChanges, Has.Count.EqualTo(1));
            Assert.That(typeFiltered.MemberChanges[0].TypeFullName, Is.EqualTo("Beta.Extra.ExtraService"));
        }

        var modsDbPath = Path.Combine(_rootTempDir, "mods-symbols.db");
        using (var modsDb = SymbolGraphSchema.Open(modsDbPath))
        {
            SymbolGraphSchema.Initialize(modsDb);
            var asm = new AssemblyRow("SampleMod", "1.0.0.0", "mvid-mod", "sha-mod", "/mods/SampleMod.dll", "test.mod", DateTimeOffset.UtcNow);
            var edges = new[]
            {
                new EdgeRow("M:SampleMod.Patch.Postfix", "M:Alpha.Core.Processor.BodyChangedMethod(System.Int32)", EdgeKinds.Call, null)
            };
            SymbolGraphSchema.InsertBatch(modsDb, asm, [], [], [], edges, []);
        }

        var modTouched = CodeDiffService.Diff(
            _v1Handle,
            _v2Handle,
            new CodeDiffRequest(
                OnlyModTouched: true,
                IncludeDetails: true,
                ModsSymbolsDbPath: modsDbPath));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(modTouched.Ok, Is.True);
            Assert.That(modTouched.TotalTypeChanges, Is.EqualTo(0));
            Assert.That(modTouched.TotalMemberChanges, Is.EqualTo(1));
            Assert.That(modTouched.MemberChanges[0].NewId, Is.EqualTo("M:Alpha.Core.Processor.BodyChangedMethod(System.Int32)"));
        }
    }

    [Test]
    public void Diff_greedy_signature_pairing_does_not_unmark_already_paired_old_member()
    {
        var oldDbPath = Path.Combine(_rootTempDir, "greedy-old.db");
        var newDbPath = Path.Combine(_rootTempDir, "greedy-new.db");
        var asmRow = new AssemblyRow("Game", "1.0.0.0", "mvid-g", "sha-g", "/fake/Game.dll", null, DateTimeOffset.UtcNow);
        var typeRow = new TypeRow("T:Game.Svc", "Game", "Game", "Svc", "Game.Svc", "class", "public", false, false, false, null, "", null, 1, null, null, null);

        using (var oldDb = SymbolGraphSchema.Open(oldDbPath))
        {
            SymbolGraphSchema.Initialize(oldDb);
            SymbolGraphSchema.InsertBatch(oldDb, asmRow, [typeRow], [],
            [
                new MemberRow("M:Game.Svc.Foo(System.Int32)", typeRow.Id, "Game", MemberKinds.Method, "Foo", "Foo(int)", "T:System.Void", "void", "public", false, false, false, false, 1, "hash-a", null, null, null)
            ], [], []);
        }

        using (var newDb = SymbolGraphSchema.Open(newDbPath))
        {
            SymbolGraphSchema.Initialize(newDb);
            SymbolGraphSchema.InsertBatch(newDb, asmRow, [typeRow], [],
            [
                new MemberRow("M:Game.Svc.Foo(System.Int32,System.Boolean)", typeRow.Id, "Game", MemberKinds.Method, "Foo", "Foo(int, bool)", "T:System.Void", "void", "public", false, false, false, false, 1, "hash-a", null, null, null),
                new MemberRow("M:Game.Svc.Foo(System.String)", typeRow.Id, "Game", MemberKinds.Method, "Foo", "Foo(string)", "T:System.Void", "void", "public", false, false, false, false, 2, "hash-b", null, null, null)
            ], [], []);
        }

        var result = CodeDiffService.Diff(
            new SourceIndexHandle("old", oldDbPath, _rootTempDir, null, null),
            new SourceIndexHandle("new", newDbPath, _rootTempDir, null, null),
            new CodeDiffRequest(IncludeDetails: true));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Ok, Is.True);
            Assert.That(result.MemberChanges.Count(m => m.OldId == "M:Game.Svc.Foo(System.Int32)"), Is.EqualTo(1));
            Assert.That(result.MemberChanges.Any(m => m.Kind == CodeChangeKind.Removed && m.OldId == "M:Game.Svc.Foo(System.Int32)"), Is.False);
            Assert.That(result.MemberChanges.Any(m => m.Kind == CodeChangeKind.SignatureChanged && m.NewId == "M:Game.Svc.Foo(System.Int32,System.Boolean)"), Is.True);
            Assert.That(result.MemberChanges.Any(m => m.Kind == CodeChangeKind.Added && m.NewId == "M:Game.Svc.Foo(System.String)"), Is.True);
        }
    }
}
