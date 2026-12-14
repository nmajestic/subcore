using System.Diagnostics;
using NUnit.Framework;
using Subcore.Core.Index;
using Subcore.Core.Patching;

namespace Subcore.Tests;

public class CompactIlReaderTests
{
    private string _rootTempDir = null!;
    private string _assemblyPath = null!;
    private string _dbPath = null!;
    private string _sourceDir = null!;
    private SourceIndexHandle _handle = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _rootTempDir = Directory.CreateTempSubdirectory("subcore-compact-il-test-").FullName;

        var projDir = Path.Combine(_rootTempDir, "SyntheticIlAsm");
        Directory.CreateDirectory(projDir);

        File.WriteAllText(
            Path.Combine(projDir, "SyntheticIlAsm.csproj"),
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
            Path.Combine(projDir, "SampleIlTypes.cs"),
            """
            using System.Collections.Generic;

            namespace Synthetic.IlSample;

            public abstract class AbstractBase
            {
                public abstract void Execute();
            }

            public class Worker
            {
                public int Offset;

                public string Label { get; set; } = "worker";

                public int ReadOnlyCode => 7;

                public virtual int Compute(int value)
                {
                    return value * 2 + Offset;
                }
            }

            public class Orchestrator
            {
                private readonly Worker _worker = new Worker();

                public int Run(int input, string tag)
                {
                    var total = 0;
                    if (input < 0)
                    {
                        total = -input;
                    }
                    else
                    {
                        for (var i = 0; i < input; i++)
                        {
                            var step = _worker.Compute(i);
                            total += step;
                        }
                    }

                    if (tag == "bonus")
                    {
                        total += 100;
                    }

                    var label = _worker.Label;
                    return total + label.Length;
                }

                public int Overloaded(int x) => x + 1;
                public int Overloaded(int x, int y) => x + y;

                public IEnumerable<int> CountUp(int max)
                {
                    for (var i = 0; i < max; i++)
                    {
                        yield return i * 3;
                    }
                }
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

        _assemblyPath = Path.Combine(projDir, "bin", "Release", "net10.0", "SyntheticIlAsm.dll");
        Assert.That(File.Exists(_assemblyPath), Is.True, $"Expected built assembly at {_assemblyPath}");

        _dbPath = Path.Combine(_rootTempDir, "symbols.db");
        _sourceDir = Path.Combine(_rootTempDir, "src");
        Directory.CreateDirectory(_sourceDir);

        using (var db = SymbolGraphSchema.Open(_dbPath))
        {
            SymbolGraphSchema.Initialize(db);
            IlIndexer.IndexAssembly(_assemblyPath, db);
            GameDecompiler.DecompileType(_assemblyPath, "T:Synthetic.IlSample.Orchestrator", _sourceDir, db);
        }

        _handle = new SourceIndexHandle(
            BuildKey: "test-build",
            SymbolsDbPath: _dbPath,
            SourceDir: _sourceDir,
            ModsSymbolsDbPath: null,
            EnsureTypeDecompiled: typeId =>
            {
                using var db = SymbolGraphSchema.Open(_dbPath);
                var res = GameDecompiler.DecompileType(_assemblyPath, typeId, _sourceDir, db);
                return res?.RelativeSourceFile;
            });
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (Directory.Exists(_rootTempDir))
            Directory.Delete(_rootTempDir, recursive: true);
    }

    [Test]
    public void Read_formats_compact_il_with_operands_locals_labels_and_sequence_points()
    {
        var result = CompactIlReader.Read(_handle, new IlViewRequest("Synthetic.IlSample.Orchestrator.Run"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Ok, Is.True, result.Error);
            Assert.That(result.AssemblyName, Is.EqualTo("SyntheticIlAsm"));
            Assert.That(result.TotalInstructions, Is.GreaterThan(15));
            Assert.That(result.Locals, Is.Not.Empty);
            Assert.That(result.Instructions.Any(i => i.Label is not null && i.Label.StartsWith("L_", StringComparison.Ordinal)), Is.True);
            Assert.That(result.Instructions.Any(i => i.BranchTargetLabel is not null), Is.True);
            Assert.That(result.Instructions.Any(i => i.Operand?.Contains("Worker::Compute", StringComparison.Ordinal) == true), Is.True);
            Assert.That(result.Instructions.Any(i => i.Operand == "\"bonus\""), Is.True);
            Assert.That(result.Instructions.Any(i => i.CSharpLine is not null && !string.IsNullOrWhiteSpace(i.CSharpSourceText)), Is.True);
            Assert.That(result.Instructions.Any(i => i.PropertyName == "Synthetic.IlSample.Worker.Label" && i.IsPropertySetter == false), Is.True);
        }

        var text = CompactIlReader.FormatText(result);
        Assert.That(text, Does.Contain("Method: Synthetic.IlSample.Orchestrator.Run(Int32, String) [SyntheticIlAsm]"));
        Assert.That(text, Does.Contain("Locals: V_0"));
        Assert.That(text, Does.Contain("// Orchestrator.cs:"));
        Assert.That(text, Does.Contain("Worker::Compute(Int32)"));
    }

    [Test]
    public void Read_triggers_on_demand_decompilation_when_sequence_points_are_missing()
    {
        // Worker was not decompiled in OneTimeSetUp, so sequence_points are initially empty.
        var result = CompactIlReader.Read(_handle, new IlViewRequest("Synthetic.IlSample.Worker.Compute"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Ok, Is.True, result.Error);
            Assert.That(result.SourceFile, Is.Not.Null.And.Not.Empty);
            Assert.That(result.Instructions.Any(i => i.CSharpLine is not null), Is.True);
            Assert.That(result.Instructions.Any(i => i.Operand == "Worker::Offset"), Is.True);
        }
    }

    [Test]
    public void Read_search_supports_multi_step_pattern_and_gap_wildcard()
    {
        var directMatch = CompactIlReader.Read(
            _handle,
            new IlViewRequest("Orchestrator.Run", Search: "callvirt Worker::Compute; stloc", Context: 3));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(directMatch.Ok, Is.True, directMatch.Error);
            Assert.That(directMatch.Matches, Is.Not.Null.And.Count.EqualTo(1));
            var win = directMatch.Matches![0];
            Assert.That(win.Instructions.Count, Is.LessThanOrEqualTo(10));
            Assert.That(win.CSharpLine, Is.Not.Null);
            Assert.That(win.Instructions.Any(i => i.OpCode == "callvirt" && i.Operand?.Contains("Worker::Compute", StringComparison.Ordinal) == true), Is.True);
        }

        var gapMatch = CompactIlReader.Read(
            _handle,
            new IlViewRequest("Orchestrator.Run", Search: "callvirt Worker::Compute; ...; stloc.0 V_0", Context: 2));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(gapMatch.Ok, Is.True, gapMatch.Error);
            Assert.That(gapMatch.Matches, Is.Not.Null.And.Count.EqualTo(1));
        }

        var boundedGapMatch = CompactIlReader.Read(
            _handle,
            new IlViewRequest("Orchestrator.Run", Search: "callvirt Worker::Compute; ..15; ldstr \"bonus\"", Context: 2));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(boundedGapMatch.Ok, Is.True, boundedGapMatch.Error);
            Assert.That(boundedGapMatch.Matches, Is.Not.Null.And.Count.EqualTo(1));
        }

        var formatted = CompactIlReader.FormatText(directMatch);
        Assert.That(formatted, Does.Contain("--- Match #1"));
        Assert.That(formatted, Does.Contain(">> "));
    }

    [Test]
    public void Read_slices_by_offset_index_csharp_line_and_caps_by_limit()
    {
        var full = CompactIlReader.Read(_handle, new IlViewRequest("Orchestrator.Run", Limit: 300));
        Assert.That(full.Ok, Is.True);
        Assert.That(full.TotalInstructions, Is.GreaterThan(10));

        var capped = CompactIlReader.Read(_handle, new IlViewRequest("Orchestrator.Run", Limit: 5));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(capped.Ok, Is.True);
            Assert.That(capped.Instructions, Has.Count.EqualTo(5));
            Assert.That(capped.LeftOut, Is.EqualTo(full.TotalInstructions - 5));
            Assert.That(capped.Hint, Is.Not.Null.And.Not.Empty);
        }

        var byIndex = CompactIlReader.Read(_handle, new IlViewRequest("Orchestrator.Run", StartIndex: 2, EndIndex: 6));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(byIndex.Ok, Is.True);
            Assert.That(byIndex.Instructions, Has.Count.EqualTo(5));
            Assert.That(byIndex.Instructions[0].Index, Is.EqualTo(2));
            Assert.That(byIndex.Instructions[^1].Index, Is.EqualTo(6));
        }

        var midOffset = full.Instructions[3].ByteOffset;
        var endOffset = full.Instructions[7].ByteOffset;
        var byOffset = CompactIlReader.Read(_handle, new IlViewRequest("Orchestrator.Run", StartOffset: midOffset, EndOffset: endOffset));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(byOffset.Ok, Is.True);
            Assert.That(byOffset.Instructions.All(i => i.ByteOffset >= midOffset && i.ByteOffset <= endOffset), Is.True);
            Assert.That(byOffset.Instructions[0].ByteOffset, Is.EqualTo(midOffset));
        }

        var targetLine = full.Instructions.First(i => i.CSharpLine is not null && i.Operand?.Contains("Worker::Compute", StringComparison.Ordinal) == true).CSharpLine!.Value;
        var byLine = CompactIlReader.Read(_handle, new IlViewRequest("Orchestrator.Run", CSharpLine: targetLine, Context: 2));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(byLine.Ok, Is.True);
            Assert.That(byLine.Instructions.Any(i => i.CSharpLine == targetLine), Is.True);
            Assert.That(byLine.Instructions.Count, Is.LessThan(full.TotalInstructions));
        }
    }

    [Test]
    public void Read_handles_overloads_property_shortcuts_abstract_methods_and_iterators()
    {
        var ambiguous = CompactIlReader.Read(_handle, new IlViewRequest("Orchestrator.Overloaded"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ambiguous.Ok, Is.False);
            Assert.That(ambiguous.AmbiguousMatches, Is.Not.Null.And.Count.EqualTo(2));
        }

        var exactOverload = CompactIlReader.Read(_handle, new IlViewRequest("Orchestrator.Overloaded(int, int)"));
        Assert.That(exactOverload.Ok, Is.True, exactOverload.Error);

        var readOnlyProp = CompactIlReader.Read(_handle, new IlViewRequest("Worker.ReadOnlyCode"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(readOnlyProp.Ok, Is.True, readOnlyProp.Error);
            Assert.That(readOnlyProp.Signature, Does.Contain("get_ReadOnlyCode"));
        }

        var readWriteProp = CompactIlReader.Read(_handle, new IlViewRequest("Worker.Label"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(readWriteProp.Ok, Is.False);
            Assert.That(readWriteProp.AmbiguousMatches, Is.Not.Null.And.Count.EqualTo(2));
        }

        var abstractMethod = CompactIlReader.Read(_handle, new IlViewRequest("AbstractBase.Execute"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(abstractMethod.Ok, Is.False);
            Assert.That(abstractMethod.Error, Does.Contain("no IL body"));
        }

        var iteratorWrapper = CompactIlReader.Read(_handle, new IlViewRequest("Orchestrator.CountUp", FollowStateMachine: false));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(iteratorWrapper.Ok, Is.True, iteratorWrapper.Error);
            Assert.That(iteratorWrapper.IsStateMachineBody, Is.False);
            Assert.That(iteratorWrapper.StateMachineNote, Does.Contain("follow_state_machine=true"));
        }

        var iteratorBody = CompactIlReader.Read(_handle, new IlViewRequest("Orchestrator.CountUp", FollowStateMachine: true));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(iteratorBody.Ok, Is.True, iteratorBody.Error);
            Assert.That(iteratorBody.IsStateMachineBody, Is.True);
            Assert.That(iteratorBody.Signature, Does.Contain("MoveNext()"));
            Assert.That(iteratorBody.TotalInstructions, Is.GreaterThan(iteratorWrapper.TotalInstructions));
        }
    }
}
