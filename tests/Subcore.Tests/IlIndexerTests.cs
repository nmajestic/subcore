using System.Diagnostics;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Index;
using Subcore.Core.Launch;
using Subcore.Mcp;
using Subcore.Mcp.Tools;

namespace Subcore.Tests;

public class IlIndexerTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-il-indexer-test-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void IndexAssembly_extracts_types_members_edges_and_attributes()
    {
        var source = """
            using System;

            namespace Synthetic.Core;

            [AttributeUsage(AttributeTargets.Class | AttributeTargets.Method)]
            public sealed class MarkerAttribute : Attribute
            {
                public string Tag { get; }
                public int Priority { get; set; }

                public MarkerAttribute(string tag)
                {
                    Tag = tag;
                }
            }

            public interface IWorker
            {
                void Execute(int count);
                void ExplicitOnly();
            }

            public class BaseWorker
            {
                public virtual void Work()
                {
                }
            }

            public class HelperTarget
            {
                public int InstanceField;
                public static int StaticField;

                public static void StaticCall() { }
                public virtual void VirtualCall() { }
                public void DelegateTarget() { }
            }

            [Marker("worker", Priority = 7)]
            public class ConcreteWorker : BaseWorker, IWorker
            {
                private readonly HelperTarget _target = new HelperTarget();

                [Marker("override-work")]
                public override void Work()
                {
                    HelperTarget.StaticCall();
                    _target.VirtualCall();
                    int a = _target.InstanceField;
                    int b = HelperTarget.StaticField;
                    _target.InstanceField = a + 1;
                    HelperTarget.StaticField = b + 1;
                    Action act = _target.DelegateTarget;
                    act();
                }

                public void Execute(int count)
                {
                    Work();
                }

                void IWorker.ExplicitOnly()
                {
                }
            }
            """;

        var dllPath = CompileAssembly("SyntheticCore", source);
        var dbPath = Path.Combine(_tempDir, "symbols.db");
        using var db = SymbolGraphSchema.Open(dbPath);
        SymbolGraphSchema.Initialize(db);

        var result = IlIndexer.IndexAssembly(dllPath, db);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.AssemblyName, Is.EqualTo("SyntheticCore"));
            Assert.That(result.TypeCount, Is.GreaterThanOrEqualTo(5));
            Assert.That(result.MemberCount, Is.GreaterThanOrEqualTo(10));

            Assert.That(CountRows(db, "SELECT COUNT(*) FROM types WHERE id = 'T:Synthetic.Core.ConcreteWorker';"), Is.EqualTo(1));
            Assert.That(CountRows(db, "SELECT COUNT(*) FROM type_interfaces WHERE type_id = 'T:Synthetic.Core.ConcreteWorker' AND interface_id = 'T:Synthetic.Core.IWorker';"), Is.EqualTo(1));

            const string workId = "M:Synthetic.Core.ConcreteWorker.Work";
            Assert.That(HasEdge(db, workId, "M:Synthetic.Core.BaseWorker.Work", EdgeKinds.Override), Is.True);
            Assert.That(HasEdge(db, "M:Synthetic.Core.ConcreteWorker.Execute(System.Int32)", "M:Synthetic.Core.IWorker.Execute(System.Int32)", EdgeKinds.Implements), Is.True);
            Assert.That(HasEdge(db, "M:Synthetic.Core.ConcreteWorker.Synthetic#Core#IWorker#ExplicitOnly", "M:Synthetic.Core.IWorker.ExplicitOnly", EdgeKinds.Implements), Is.True);

            Assert.That(HasEdge(db, workId, "M:Synthetic.Core.HelperTarget.StaticCall", EdgeKinds.Call), Is.True);
            Assert.That(HasEdge(db, workId, "M:Synthetic.Core.HelperTarget.VirtualCall", EdgeKinds.CallVirt), Is.True);
            Assert.That(HasEdge(db, workId, "M:Synthetic.Core.HelperTarget.DelegateTarget", EdgeKinds.Delegate), Is.True);
            Assert.That(HasEdge(db, workId, "F:Synthetic.Core.HelperTarget.InstanceField", EdgeKinds.FieldRead), Is.True);
            Assert.That(HasEdge(db, workId, "F:Synthetic.Core.HelperTarget.StaticField", EdgeKinds.FieldRead), Is.True);
            Assert.That(HasEdge(db, workId, "F:Synthetic.Core.HelperTarget.InstanceField", EdgeKinds.FieldWrite), Is.True);
            Assert.That(HasEdge(db, workId, "F:Synthetic.Core.HelperTarget.StaticField", EdgeKinds.FieldWrite), Is.True);
            Assert.That(HasEdge(db, workId, "T:System.Action", EdgeKinds.TypeRef), Is.True);

            var typeAttrArgs = ScalarString(db,
                "SELECT arguments_json FROM attributes WHERE target_id = 'T:Synthetic.Core.ConcreteWorker' AND target_kind = 'type' AND attribute_type_id = 'T:Synthetic.Core.MarkerAttribute';");
            Assert.That(typeAttrArgs, Does.Contain("worker"));
            Assert.That(typeAttrArgs, Does.Contain("Priority"));
            Assert.That(typeAttrArgs, Does.Contain("7"));

            var memberAttrCount = CountRows(db,
                "SELECT COUNT(*) FROM attributes WHERE target_id = 'M:Synthetic.Core.ConcreteWorker.Work' AND target_kind = 'member' AND attribute_type_id = 'T:Synthetic.Core.MarkerAttribute';");
            Assert.That(memberAttrCount, Is.EqualTo(1));
        }
    }

    [Test]
    public void IndexAssembly_attributes_lambdas_iterators_async_and_local_functions_to_owning_methods()
    {
        var source = """
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;

            namespace Synthetic.Closures;

            public class Targets
            {
                public int CapturedField;
                public void NonCapturingTarget() { }
                public void CapturingTarget(int x) { }
                public void IteratorTarget() { }
                public void AsyncTarget() { }
                public void LocalFuncTarget() { }
            }

            public class Owner
            {
                private readonly Targets _targets = new Targets();

                public void UseNonCapturingLambda()
                {
                    Action a = () => new Targets().NonCapturingTarget();
                    a();
                }

                public void UseCapturingLambda(int captured)
                {
                    Action a = () =>
                    {
                        _targets.CapturingTarget(captured);
                        int _ = _targets.CapturedField;
                    };
                    a();
                }

                public IEnumerable<int> UseIterator()
                {
                    _targets.IteratorTarget();
                    yield return 1;
                }

                public async Task UseAsync()
                {
                    await Task.Yield();
                    _targets.AsyncTarget();
                }

                public void UseLocalFunction()
                {
                    void InnerHelper()
                    {
                        _targets.LocalFuncTarget();
                    }
                    InnerHelper();
                }
            }
            """;

        var dllPath = CompileAssembly("SyntheticClosures", source);
        var dbPath = Path.Combine(_tempDir, "symbols.db");
        using var db = SymbolGraphSchema.Open(dbPath);
        SymbolGraphSchema.Initialize(db);

        IlIndexer.IndexAssembly(dllPath, db);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(CountRows(db, "SELECT COUNT(*) FROM types WHERE name LIKE '%<%' OR name LIKE '%>%';"), Is.EqualTo(0));
            Assert.That(CountRows(db, "SELECT COUNT(*) FROM members WHERE name LIKE '%<%' OR name LIKE '%>%';"), Is.EqualTo(0));

            AssertAttributedEdge(db, "M:Synthetic.Closures.Owner.UseNonCapturingLambda", "M:Synthetic.Closures.Targets.NonCapturingTarget", EdgeKinds.Call);
            AssertAttributedEdge(db, "M:Synthetic.Closures.Owner.UseCapturingLambda(System.Int32)", "M:Synthetic.Closures.Targets.CapturingTarget(System.Int32)", EdgeKinds.CallVirt);
            AssertAttributedEdge(db, "M:Synthetic.Closures.Owner.UseCapturingLambda(System.Int32)", "F:Synthetic.Closures.Targets.CapturedField", EdgeKinds.FieldRead);
            AssertAttributedEdge(db, "M:Synthetic.Closures.Owner.UseIterator", "M:Synthetic.Closures.Targets.IteratorTarget", EdgeKinds.CallVirt);
            AssertAttributedEdge(db, "M:Synthetic.Closures.Owner.UseAsync", "M:Synthetic.Closures.Targets.AsyncTarget", EdgeKinds.CallVirt);
            AssertAttributedEdge(db, "M:Synthetic.Closures.Owner.UseLocalFunction", "M:Synthetic.Closures.Targets.LocalFuncTarget", EdgeKinds.CallVirt);
        }
    }

    [Test]
    public void IlBodyHasher_is_stable_across_recompilation_with_shifted_metadata_tokens()
    {
        var v1Source = """
            using System;

            namespace Synthetic.Hash;

            public class Calculator
            {
                public int Compute(int x)
                {
                    string label = "stable-literal";
                    if (x > 10)
                        return x * 2 + label.Length;
                    return x + 1;
                }

                public int Mutated(int x)
                {
                    return x + 5;
                }
            }
            """;

        var v2Source = """
            using System;

            namespace Synthetic.Hash;

            public class ExtraDummyOne
            {
                public string A() => "dummy-1";
                public string B() => "dummy-2";
            }

            public class ExtraDummyTwo
            {
                public int Value;
                public void Touch() { Value = 42; }
            }

            public class Calculator
            {
                public void ExtraPrependedMethod()
                {
                    string s = "extra-string-shifting-us-heap";
                    Console.WriteLine(s);
                }

                public int Compute(int x)
                {
                    string label = "stable-literal";
                    if (x > 10)
                        return x * 2 + label.Length;
                    return x + 1;
                }

                public int Mutated(int x)
                {
                    return x + 99;
                }
            }
            """;

        var dll1 = CompileAssembly("SyntheticHashV1", v1Source, subDir: "v1");
        var dll2 = CompileAssembly("SyntheticHashV2", v2Source, subDir: "v2");

        var dbPath1 = Path.Combine(_tempDir, "h1.db");
        var dbPath2 = Path.Combine(_tempDir, "h2.db");
        using var db1 = SymbolGraphSchema.Open(dbPath1);
        using var db2 = SymbolGraphSchema.Open(dbPath2);
        SymbolGraphSchema.Initialize(db1);
        SymbolGraphSchema.Initialize(db2);

        IlIndexer.IndexAssembly(dll1, db1);
        IlIndexer.IndexAssembly(dll2, db2);

        var hash1Compute = ScalarString(db1, "SELECT il_hash FROM members WHERE id = 'M:Synthetic.Hash.Calculator.Compute(System.Int32)';");
        var hash2Compute = ScalarString(db2, "SELECT il_hash FROM members WHERE id = 'M:Synthetic.Hash.Calculator.Compute(System.Int32)';");
        var hash1Mutated = ScalarString(db1, "SELECT il_hash FROM members WHERE id = 'M:Synthetic.Hash.Calculator.Mutated(System.Int32)';");
        var hash2Mutated = ScalarString(db2, "SELECT il_hash FROM members WHERE id = 'M:Synthetic.Hash.Calculator.Mutated(System.Int32)';");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(hash1Compute, Is.Not.Null.And.Length.EqualTo(64));
            Assert.That(hash1Compute, Is.EqualTo(hash2Compute));
            Assert.That(hash1Mutated, Is.Not.EqualTo(hash2Mutated));
        }
    }

    [Test]
    public void IndexAssembly_resolves_redirected_assembly_references()
    {
        var unityStubSource = """
            namespace UnityEngine
            {
                public class Vector3
                {
                    public float x;
                    public float Magnitude() => x;
                }
            }
            """;

        var unityOriginalDll = CompileAssembly("UnityEngine.CoreModule", unityStubSource, subDir: "orig-unity");
        var unityStubsDll = CompileAssembly("UnityStubs", unityStubSource, subDir: "stubs-unity");

        var consumerSource = """
            using UnityEngine;

            namespace Synthetic.Consumer;

            public class Mover
            {
                public float ReadMag(Vector3 v)
                {
                    float a = v.x;
                    return a + v.Magnitude();
                }
            }
            """;

        var consumerDll = CompileAssembly("SyntheticConsumer", consumerSource, subDir: "consumer-build", references: [unityOriginalDll]);

        var isolatedDir = Path.Combine(_tempDir, "isolated");
        Directory.CreateDirectory(isolatedDir);
        var isolatedConsumerDll = Path.Combine(isolatedDir, "SyntheticConsumer.dll");
        File.Copy(consumerDll, isolatedConsumerDll);
        File.Copy(unityStubsDll, Path.Combine(isolatedDir, "UnityStubs.dll"));

        var dbPath = Path.Combine(_tempDir, "redirect.db");
        using var db = SymbolGraphSchema.Open(dbPath);
        SymbolGraphSchema.Initialize(db);

        var redirects = AssemblyRedirects.Parse("UnityEngine*=UnityStubs");
        IlIndexer.IndexAssembly(isolatedConsumerDll, db, redirects: redirects);

        const string readMagId = "M:Synthetic.Consumer.Mover.ReadMag(UnityEngine.Vector3)";
        using (Assert.EnterMultipleScope())
        {
            Assert.That(CountRows(db, $"SELECT COUNT(*) FROM members WHERE id = '{readMagId}';"), Is.EqualTo(1));
            Assert.That(HasEdge(db, readMagId, "T:UnityEngine.Vector3", EdgeKinds.TypeRef), Is.True);
            Assert.That(HasEdge(db, readMagId, "F:UnityEngine.Vector3.x", EdgeKinds.FieldRead), Is.True);
            Assert.That(HasEdge(db, readMagId, "M:UnityEngine.Vector3.Magnitude", EdgeKinds.CallVirt), Is.True);
        }
    }

    [Test]
    public void IndexAssembly_handles_structs_multidimensional_arrays_and_function_pointers()
    {
        var source = """
            namespace Synthetic.EdgeCases;

            public struct Point
            {
                public int X;
                public int Y;
            }

            public static class Holder
            {
                public static int UsePointAndGrid()
                {
                    var p = new Point { X = 1, Y = 2 };
                    int[,] grid = new int[2, 2];
                    grid[0, 1] = p.X + p.Y;
                    return grid[0, 1];
                }

                public static unsafe int InvokeFnPtr(delegate*<int, int> fn, int value)
                {
                    return fn(value);
                }
            }
            """;

        var dllPath = CompileAssembly("SyntheticEdgeCases", source, allowUnsafe: true);
        var dbPath = Path.Combine(_tempDir, "edge-cases.db");
        using var db = SymbolGraphSchema.Open(dbPath);
        SymbolGraphSchema.Initialize(db);

        var result = IlIndexer.IndexAssembly(dllPath, db);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.AssemblyName, Is.EqualTo("SyntheticEdgeCases"));
            Assert.That(CountRows(db, "SELECT COUNT(*) FROM types WHERE id = 'T:Synthetic.EdgeCases.Point';"), Is.EqualTo(1));
            Assert.That(CountRows(db, "SELECT COUNT(*) FROM members WHERE id = 'F:Synthetic.EdgeCases.Point.X';"), Is.EqualTo(1));
            Assert.That(CountRows(db, "SELECT COUNT(*) FROM members WHERE id = 'F:Synthetic.EdgeCases.Point.Y';"), Is.EqualTo(1));
            Assert.That(CountRows(db, "SELECT COUNT(*) FROM members WHERE metadata_token = 0;"), Is.EqualTo(0));

            var gridHash = ScalarString(db, "SELECT il_hash FROM members WHERE id = 'M:Synthetic.EdgeCases.Holder.UsePointAndGrid';");
            Assert.That(gridHash, Is.Not.Null.And.Length.EqualTo(64));

            var fnPtrHash = ScalarString(db, "SELECT il_hash FROM members WHERE name = 'InvokeFnPtr';");
            Assert.That(fnPtrHash, Is.Not.Null.And.Length.EqualTo(64));
        }
    }

    [Test]
    public void IndexAssembly_indexes_property_accessors_and_skips_primitive_type_refs()
    {
        var source = """
            using System;

            namespace Synthetic.Properties;

            public static class Helper
            {
                public static int Compute() => 7;
            }

            public class Holder
            {
                private int _backing;

                public int Value
                {
                    get => _backing + Helper.Compute();
                    set => _backing = value;
                }

                public string Describe(object input) => input?.ToString() ?? string.Empty;
            }
            """;

        var dllPath = CompileAssembly("SyntheticProperties", source);
        var dbPath = Path.Combine(_tempDir, "props.db");
        using var db = SymbolGraphSchema.Open(dbPath);
        SymbolGraphSchema.Initialize(db);

        IlIndexer.IndexAssembly(dllPath, db);

        const string propId = "P:Synthetic.Properties.Holder.Value";
        const string getterId = "M:Synthetic.Properties.Holder.get_Value";
        const string setterId = "M:Synthetic.Properties.Holder.set_Value(System.Int32)";
        const string backingFieldId = "F:Synthetic.Properties.Holder._backing";
        const string computeId = "M:Synthetic.Properties.Helper.Compute";

        using (Assert.EnterMultipleScope())
        {
            Assert.That(CountRows(db, $"SELECT COUNT(*) FROM members WHERE id = '{propId}';"), Is.EqualTo(1));
            Assert.That(CountRows(db, $"SELECT COUNT(*) FROM members WHERE id = '{getterId}';"), Is.EqualTo(1));
            Assert.That(CountRows(db, $"SELECT COUNT(*) FROM members WHERE id = '{setterId}';"), Is.EqualTo(1));

            var getterHash = ScalarString(db, $"SELECT il_hash FROM members WHERE id = '{getterId}';");
            var setterHash = ScalarString(db, $"SELECT il_hash FROM members WHERE id = '{setterId}';");
            Assert.That(getterHash, Is.Not.Null.And.Length.EqualTo(64));
            Assert.That(setterHash, Is.Not.Null.And.Length.EqualTo(64));

            Assert.That(HasEdge(db, getterId, backingFieldId, EdgeKinds.FieldRead), Is.True);
            Assert.That(HasEdge(db, getterId, computeId, EdgeKinds.Call), Is.True);
            Assert.That(HasEdge(db, setterId, backingFieldId, EdgeKinds.FieldWrite), Is.True);

            Assert.That(CountRows(db, $"SELECT COUNT(*) FROM edges WHERE kind = '{EdgeKinds.TypeRef}' AND target_id = 'T:System.Int32';"), Is.EqualTo(0));
            Assert.That(CountRows(db, $"SELECT COUNT(*) FROM edges WHERE kind = '{EdgeKinds.TypeRef}' AND target_id = 'T:System.Object';"), Is.EqualTo(0));
            Assert.That(CountRows(db, $"SELECT COUNT(*) FROM edges WHERE kind = '{EdgeKinds.TypeRef}' AND target_id = 'T:System.String';"), Is.EqualTo(0));
        }
    }

    [Test]
    public async Task IndexAssembly_records_corrupt_dependency_and_surfaces_warning_in_cli_and_mcp()
    {
        var depSource = """
            namespace Synthetic.BrokenDep;

            public class DepBase
            {
                public virtual int Compute() => 7;
            }
            """;

        var depDll = CompileAssembly("BrokenDep", depSource, subDir: "dep-build");

        var consumerSource = """
            using Synthetic.BrokenDep;

            namespace Synthetic.Consumer;

            public class ConsumerClass : DepBase
            {
                public override int Compute() => base.Compute() + 1;
            }
            """;

        var consumerDll = CompileAssembly("Assembly-CSharp", consumerSource, subDir: "consumer-build", references: [depDll]);

        var gameDir = Path.Combine(_tempDir, "fake-game");
        Directory.CreateDirectory(Path.Combine(gameDir, "Data", "Core", "About"));
        File.WriteAllText(Path.Combine(gameDir, "Version.txt"), "1.7.5028 rev893");
        File.WriteAllText(Path.Combine(gameDir, "Data", "Core", "About", "About.xml"), "<ModMetaData><packageId>ludeon.rimworld</packageId></ModMetaData>");
        var gameAssemblyPath = Path.Combine(gameDir, "Assembly-CSharp.dll");
        var corruptDepPath = Path.Combine(gameDir, "BrokenDep.dll");
        File.Copy(consumerDll, gameAssemblyPath);
        File.WriteAllText(corruptDepPath, "not a valid PE image");

        var directDbPath = Path.Combine(_tempDir, "direct.db");
        using (var db = SymbolGraphSchema.Open(directDbPath))
        {
            SymbolGraphSchema.Initialize(db);
            var directResult = IlIndexer.IndexAssembly(gameAssemblyPath, db, additionalSearchDirs: [gameDir]);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(directResult.SkippedAssemblies, Has.Count.EqualTo(1));
                Assert.That(directResult.SkippedAssemblies[0].Assembly, Is.EqualTo("BrokenDep"));
                Assert.That(directResult.SkippedAssemblies[0].Path, Is.EqualTo(corruptDepPath));
                Assert.That(directResult.SkippedAssemblies[0].Reason, Is.Not.Empty);
            }
        }

        var homeDir = Path.Combine(_tempDir, "home");
        Directory.CreateDirectory(homeDir);
        var host = new HostEnvironment(homeDir, _ => null);

        var manager = new IndexManager(host, new SubcoreConfig(), new PathOverrides(GameDir: gameDir));
        var buildResult = manager.BuildIndex(fullDecompile: false, force: true);

        var sessionStore = new RuntimeSessionStore(host);
        using var ops = new BackgroundOperations(host, sessionStore, manager);
        var op = ops.StartIndex(buildResult.Manifest.BuildKey, includeMods: false);
        var completed = await ops.WaitForOperationAsync(op.Id, waitSeconds: 10, CancellationToken.None);

        var srcTool = new SrcTool(manager, ops);
        var srcJson = await srcTool.Src("find", "ConsumerClass");

        var (cliExitCode, cliOut) = Cli.Run(homeDir, "index", "--lazy", "--force", "--game-dir", gameDir, "--json");
        var (textExitCode, textOut) = Cli.Run(homeDir, "index", "--lazy", "--game-dir", gameDir);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(buildResult.Warnings, Is.Not.Null.And.Not.Empty);
            Assert.That(buildResult.Warnings!, Has.Some.Contains("BrokenDep"));
            Assert.That(buildResult.Manifest.Warnings, Is.Not.Null.And.Not.Empty);

            Assert.That(completed, Is.Not.Null);
            Assert.That(completed!.State, Is.EqualTo(OperationStates.Ready));
            Assert.That(completed.Summary, Does.Contain("warning"));
            Assert.That(completed.Result, Is.Not.Null);
            var opWarnings = completed.Result!.Value.GetProperty("warnings").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.That(opWarnings, Has.Some.Contains("BrokenDep"));

            var srcDoc = JsonDocument.Parse(srcJson).RootElement;
            Assert.That(srcDoc.GetProperty("ok").GetBoolean(), Is.True);
            var srcWarnings = srcDoc.GetProperty("warnings").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.That(srcWarnings, Has.Some.Contains("BrokenDep"));

            Assert.That(cliExitCode, Is.EqualTo(0), cliOut);
            var cliJson = JsonDocument.Parse(cliOut).RootElement;
            var cliWarnings = cliJson.GetProperty("warnings").EnumerateArray().Select(e => e.GetString()).ToList();
            Assert.That(cliWarnings, Has.Some.Contains("BrokenDep"));

            Assert.That(textExitCode, Is.EqualTo(0), textOut);
            Assert.That(textOut, Does.Contain("warnings"));
            Assert.That(textOut, Does.Contain("BrokenDep"));
        }
    }

    private string CompileAssembly(
        string assemblyName,
        string sourceCode,
        string? subDir = null,
        IEnumerable<string>? references = null,
        bool allowUnsafe = false)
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

        var unsafeXml = allowUnsafe
            ? $"{Environment.NewLine}    <AllowUnsafeBlocks>true</AllowUnsafeBlocks>"
            : string.Empty;

        var csproj = $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>{assemblyName}</AssemblyName>
                <ImplicitUsings>disable</ImplicitUsings>
                <Nullable>disable</Nullable>{unsafeXml}
              </PropertyGroup>
            {refXml}</Project>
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

    private static long CountRows(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(cmd.ExecuteScalar());
    }

    private static string? ScalarString(SqliteConnection db, string sql)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = sql;
        return cmd.ExecuteScalar() as string;
    }

    private static bool HasEdge(SqliteConnection db, string sourceId, string targetId, string kind)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT COUNT(*) FROM edges
            WHERE source_id = $source AND target_id = $target AND kind = $kind;
            """;
        cmd.Parameters.AddWithValue("$source", sourceId);
        cmd.Parameters.AddWithValue("$target", targetId);
        cmd.Parameters.AddWithValue("$kind", kind);
        return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
    }

    private static void AssertAttributedEdge(SqliteConnection db, string sourceId, string targetId, string kind)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = """
            SELECT via_compiler_generated FROM edges
            WHERE source_id = $source AND target_id = $target AND kind = $kind;
            """;
        cmd.Parameters.AddWithValue("$source", sourceId);
        cmd.Parameters.AddWithValue("$target", targetId);
        cmd.Parameters.AddWithValue("$kind", kind);
        var via = cmd.ExecuteScalar() as string;
        Assert.That(via, Is.Not.Null.And.Not.Empty, $"Expected attributed edge {sourceId} -> {targetId} ({kind})");
    }
}
