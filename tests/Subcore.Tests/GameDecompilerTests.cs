using System.Diagnostics;
using System.Reflection.PortableExecutable;
using ICSharpCode.Decompiler.Metadata;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Data.Sqlite;
using NUnit.Framework;
using Subcore.Core.Index;

namespace Subcore.Tests;

public class GameDecompilerTests
{
    private string _rootTempDir = null!;
    private string _assemblyPath = null!;
    private string _redirectTargetPath = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _rootTempDir = Directory.CreateTempSubdirectory("subcore-decompiler-test-").FullName;

        var projDir = Path.Combine(_rootTempDir, "SyntheticAsm");
        Directory.CreateDirectory(projDir);

        File.WriteAllText(
            Path.Combine(projDir, "SyntheticAsm.csproj"),
            """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);

        File.WriteAllText(
            Path.Combine(projDir, "SampleTypes.cs"),
            """
            namespace Sample.Game;

            public enum WidgetMode
            {
                Idle = 0,
                Active = 1
            }

            public class Widget
            {
                public int _count;

                public string Label { get; set; } = "default";

                public int Compute(int input)
                {
                    var total = 0;
                    if (input < 0)
                    {
                        total = -input;
                    }
                    else if (input == 0)
                    {
                        total = 42;
                    }
                    else
                    {
                        for (var i = 0; i < input; i++)
                        {
                            total += i;
                        }
                    }

                    return total + _count;
                }

                public class NestedPart
                {
                    public int Value { get; set; }

                    public int Double(int x) => x * 2;
                }
            }

            public class Box<T>
            {
                public T? Item { get; set; }

                public bool HasItem() => Item is not null;
            }
            """);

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

        Assert.That(proc.ExitCode, Is.EqualTo(0), $"Synthetic assembly build failed:\n{stdout}\n{stderr}");

        _assemblyPath = Path.Combine(projDir, "bin", "Release", "net10.0", "SyntheticAsm.dll");
        Assert.That(File.Exists(_assemblyPath), Is.True, $"Expected built assembly at {_assemblyPath}");

        _redirectTargetPath = Path.Combine(Path.GetDirectoryName(_assemblyPath)!, "RedirectTarget.dll");
        File.Copy(_assemblyPath, _redirectTargetPath, overwrite: true);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (Directory.Exists(_rootTempDir))
            Directory.Delete(_rootTempDir, recursive: true);
    }

    [Test]
    public void DecompileType_writes_single_file_and_populates_member_spans_and_sequence_points()
    {
        var testDir = Path.Combine(_rootTempDir, "test-single");
        var sourceDir = Path.Combine(testDir, "source");
        var dbPath = Path.Combine(testDir, "symbols.db");

        using var db = SeedDatabase(dbPath, _assemblyPath);

        const string widgetTypeId = "T:Sample.Game.Widget";
        const string nestedTypeId = "T:Sample.Game.Widget.NestedPart";
        const string computeMethodId = "M:Sample.Game.Widget.Compute(System.Int32)";
        const string labelPropId = "P:Sample.Game.Widget.Label";
        const string countFieldId = "F:Sample.Game.Widget._count";

        var result = GameDecompiler.DecompileType(_assemblyPath, widgetTypeId, sourceDir, db);

        Assert.That(result, Is.Not.Null);
        Assert.That(result!.Error, Is.Null);
        Assert.That(result.TopLevelTypeId, Is.EqualTo(widgetTypeId));
        Assert.That(result.RelativeSourceFile, Is.EqualTo("SyntheticAsm/Sample/Game/Widget.cs"));

        var writtenPath = Path.Combine(sourceDir, result.RelativeSourceFile.Replace('/', Path.DirectorySeparatorChar));
        Assert.That(File.Exists(writtenPath), Is.True);

        var content = File.ReadAllText(writtenPath);
        Assert.That(content, Does.Not.Contain("\r\n"), "Decompiled file must use LF line endings");
        var lines = content.Split('\n');

        using (Assert.EnterMultipleScope())
        {
            var widgetSpan = QuerySpan(db, "types", widgetTypeId);
            Assert.That(widgetSpan.SourceFile, Is.EqualTo("SyntheticAsm/Sample/Game/Widget.cs"));
            Assert.That(widgetSpan.StartLine, Is.GreaterThan(0));
            Assert.That(widgetSpan.EndLine, Is.GreaterThan(widgetSpan.StartLine!.Value));
            Assert.That(lines[widgetSpan.StartLine!.Value - 1], Does.Contain("class Widget"));

            var nestedSpan = QuerySpan(db, "types", nestedTypeId);
            Assert.That(nestedSpan.SourceFile, Is.EqualTo("SyntheticAsm/Sample/Game/Widget.cs"));
            Assert.That(nestedSpan.StartLine, Is.GreaterThan(widgetSpan.StartLine!.Value));
            Assert.That(lines[nestedSpan.StartLine!.Value - 1], Does.Contain("class NestedPart"));

            var computeSpan = QuerySpan(db, "members", computeMethodId);
            Assert.That(computeSpan.SourceFile, Is.EqualTo("SyntheticAsm/Sample/Game/Widget.cs"));
            Assert.That(computeSpan.StartLine, Is.GreaterThan(0));
            Assert.That(lines[computeSpan.StartLine!.Value - 1], Does.Contain("Compute("));

            var propSpan = QuerySpan(db, "members", labelPropId);
            Assert.That(propSpan.StartLine, Is.GreaterThan(0));
            Assert.That(lines[propSpan.StartLine!.Value - 1], Does.Contain("Label"));

            var fieldSpan = QuerySpan(db, "members", countFieldId);
            Assert.That(fieldSpan.StartLine, Is.GreaterThan(0));
            Assert.That(lines[fieldSpan.StartLine!.Value - 1], Does.Contain("_count"));

            var seqPoints = QuerySequencePoints(db, computeMethodId);
            Assert.That(seqPoints, Is.Not.Empty);
            Assert.That(seqPoints.All(sp => sp.IlOffset >= 0), Is.True);
            Assert.That(
                seqPoints.All(sp => sp.StartLine >= computeSpan.StartLine && sp.StartLine <= computeSpan.EndLine),
                Is.True,
                "All sequence points for Compute should fall within Compute's line span");
        }
    }

    [Test]
    public void DecompileAssembly_runs_in_parallel_reports_progress_and_handles_generics()
    {
        var testDir = Path.Combine(_rootTempDir, "test-parallel");
        var sourceDir = Path.Combine(testDir, "source");
        var dbPath = Path.Combine(testDir, "symbols.db");

        using var db = SeedDatabase(dbPath, _assemblyPath);
        var progressUpdates = new List<DecompileProgress>();
        var progressLock = new object();

        var summary = GameDecompiler.DecompileAssembly(
            _assemblyPath,
            sourceDir,
            db,
            progress: p =>
            {
                lock (progressLock)
                    progressUpdates.Add(p);
            },
            maxDegreeOfParallelism: 2);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(summary.AssembliesProcessed, Is.EqualTo(1));
            Assert.That(summary.TotalTypes, Is.EqualTo(3)); // Widget, Box`1, WidgetMode
            Assert.That(summary.DecompiledTypes, Is.EqualTo(3));
            Assert.That(summary.FailedTypes, Is.EqualTo(0));
            Assert.That(summary.MemberLocations, Is.GreaterThan(0));
            Assert.That(summary.SequencePoints, Is.GreaterThan(0));
            Assert.That(progressUpdates, Is.Not.Empty);
            Assert.That(progressUpdates[^1].CompletedTypes, Is.EqualTo(3));
            Assert.That(progressUpdates[^1].TotalTypes, Is.EqualTo(3));

            var csFiles = Directory.GetFiles(sourceDir, "*.cs", SearchOption.AllDirectories);
            Assert.That(csFiles, Has.Length.EqualTo(3));
            Assert.That(File.Exists(Path.Combine(sourceDir, "SyntheticAsm", "Sample", "Game", "Widget.cs")), Is.True);
            Assert.That(File.Exists(Path.Combine(sourceDir, "SyntheticAsm", "Sample", "Game", "Box_1.cs")), Is.True);
            Assert.That(File.Exists(Path.Combine(sourceDir, "SyntheticAsm", "Sample", "Game", "WidgetMode.cs")), Is.True);

            var boxSpan = QuerySpan(db, "types", "T:Sample.Game.Box`1");
            Assert.That(boxSpan.SourceFile, Is.EqualTo("SyntheticAsm/Sample/Game/Box_1.cs"));
            Assert.That(boxSpan.StartLine, Is.GreaterThan(0));

            var idleSpan = QuerySpan(db, "members", "F:Sample.Game.WidgetMode.Idle");
            Assert.That(idleSpan.SourceFile, Is.EqualTo("SyntheticAsm/Sample/Game/WidgetMode.cs"));
            Assert.That(idleSpan.StartLine, Is.GreaterThan(0));
        }
    }

    [Test]
    public void DecompileResolver_applies_assembly_redirects_and_suppresses_empty_targets()
    {
        var redirects = AssemblyRedirects.Parse("UnityEngine.*=RedirectTarget;Unity.Newtonsoft.Json=");
        using var resolver = new DecompileResolver(_assemblyPath, redirects);

        var redirected = resolver.Resolve(AssemblyNameReference.Parse("UnityEngine.CoreModule"));
        var suppressed = resolver.Resolve(AssemblyNameReference.Parse("Unity.Newtonsoft.Json"));
        var missing = resolver.Resolve(AssemblyNameReference.Parse("0Harmony.Missing.Optional"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(redirected, Is.Not.Null);
            Assert.That(Path.GetFileName(redirected!.FileName), Is.EqualTo("RedirectTarget.dll"));
            Assert.That(suppressed, Is.Null);
            Assert.That(missing, Is.Null);
        }
    }

    private static SqliteConnection SeedDatabase(string dbPath, string assemblyPath)
    {
        var conn = SymbolGraphSchema.Open(dbPath);
        SymbolGraphSchema.Initialize(conn);

        using var peFile = new PEFile(assemblyPath, PEStreamOptions.PrefetchMetadata);
        using var resolver = new DecompileResolver(assemblyPath);
        var typeSystem = new DecompilerTypeSystem(peFile, resolver);

        var types = new List<TypeRow>();
        var members = new List<MemberRow>();

        foreach (var typeDef in typeSystem.MainModule.TypeDefinitions)
        {
            if (typeDef.Name == "<Module>" || typeDef.Name.StartsWith('<'))
                continue;

            var typeId = SymbolId.ForEntity(typeDef);
            var declaringId = typeDef.DeclaringTypeDefinition is not null
                ? SymbolId.ForEntity(typeDef.DeclaringTypeDefinition)
                : null;

            types.Add(new TypeRow(
                Id: typeId,
                Assembly: peFile.Name,
                Namespace: typeDef.Namespace,
                Name: typeDef.Name,
                FullName: typeDef.FullName,
                Kind: TypeKinds.Class,
                Accessibility: "public",
                IsAbstract: typeDef.IsAbstract,
                IsSealed: typeDef.IsSealed,
                IsStatic: typeDef.IsStatic,
                BaseTypeId: null,
                GenericParamsJson: "[]",
                DeclaringTypeId: declaringId,
                MetadataToken: 0,
                SourceFile: null,
                StartLine: null,
                EndLine: null));

            foreach (var member in typeDef.Members)
            {
                if (member.MetadataToken.IsNil || member.Name.StartsWith('<'))
                    continue;

                members.Add(new MemberRow(
                    Id: SymbolId.ForEntity(member),
                    TypeId: typeId,
                    Assembly: peFile.Name,
                    Kind: member.SymbolKind.ToString().ToLowerInvariant(),
                    Name: member.Name,
                    Signature: member.FullName,
                    ReturnTypeId: null,
                    ReturnTypeName: null,
                    Accessibility: "public",
                    IsStatic: member.IsStatic,
                    IsVirtual: member.IsVirtual,
                    IsOverride: member.IsOverride,
                    IsAbstract: member.IsAbstract,
                    MetadataToken: 0,
                    IlHash: null,
                    SourceFile: null,
                    StartLine: null,
                    EndLine: null));
            }
        }

        SymbolGraphSchema.InsertBatch(
            conn,
            new AssemblyRow(peFile.Name, "1.0.0.0", "mvid", "sha", assemblyPath, null, DateTimeOffset.UtcNow),
            types,
            [],
            members,
            [],
            []);

        return conn;
    }

    private static (string? SourceFile, int? StartLine, int? EndLine) QuerySpan(SqliteConnection conn, string table, string id)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT source_file, start_line, end_line FROM {table} WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        using var reader = cmd.ExecuteReader();
        Assert.That(reader.Read(), Is.True, $"Expected row {id} in {table}");

        var sourceFile = reader.IsDBNull(0) ? null : reader.GetString(0);
        int? startLine = reader.IsDBNull(1) ? null : reader.GetInt32(1);
        int? endLine = reader.IsDBNull(2) ? null : reader.GetInt32(2);
        return (sourceFile, startLine, endLine);
    }

    private static List<(int IlOffset, int StartLine)> QuerySequencePoints(SqliteConnection conn, string memberId)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT il_offset, start_line FROM sequence_points WHERE member_id = $id ORDER BY il_offset;";
        cmd.Parameters.AddWithValue("$id", memberId);
        using var reader = cmd.ExecuteReader();

        var rows = new List<(int, int)>();
        while (reader.Read())
            rows.Add((reader.GetInt32(0), reader.GetInt32(1)));
        return rows;
    }
}
