using System.Diagnostics;
using HarmonyLib;
using NUnit.Framework;
using Subcore.Core.Index;
using Subcore.Core.Patching;

namespace Subcore.Tests;

public class TranspilerMatchTests
{
    private string _rootTempDir = null!;
    private string _targetAssemblyPath = null!;
    private string _modAssemblyPath = null!;
    private string _dbPath = null!;
    private string _sourceDir = null!;
    private SourceIndexHandle _handle = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _rootTempDir = Directory.CreateTempSubdirectory("subcore-transpiler-match-test-").FullName;

        var targetProjDir = Path.Combine(_rootTempDir, "SyntheticTarget");
        Directory.CreateDirectory(targetProjDir);

        File.WriteAllText(
            Path.Combine(targetProjDir, "SyntheticTarget.csproj"),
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
            Path.Combine(targetProjDir, "TargetTypes.cs"),
            """
            namespace Synthetic.TranspileTarget;

            public class PawnState
            {
                public int Mood => 15;
                public int Bonus { get; set; } = 3;

                public int Ping(int value) => value + 1;
            }

            public class Simulation
            {
                private readonly PawnState _state = new PawnState();

                public int EvaluateMood(bool applyBonus)
                {
                    var total = _state.Mood;
                    if (applyBonus)
                    {
                        total += _state.Bonus;
                    }

                    return total;
                }

                public int DoublePing(int x)
                {
                    var a = _state.Ping(x);
                    var b = _state.Ping(a);
                    return a + b;
                }
            }
            """);

        BuildProject(targetProjDir);
        _targetAssemblyPath = Path.Combine(targetProjDir, "bin", "Release", "net10.0", "SyntheticTarget.dll");
        Assert.That(File.Exists(_targetAssemblyPath), Is.True);

        _dbPath = Path.Combine(_rootTempDir, "symbols.db");
        _sourceDir = Path.Combine(_rootTempDir, "src");
        Directory.CreateDirectory(_sourceDir);

        using (var db = SymbolGraphSchema.Open(_dbPath))
        {
            SymbolGraphSchema.Initialize(db);
            IlIndexer.IndexAssembly(_targetAssemblyPath, db);
            GameDecompiler.DecompileType(_targetAssemblyPath, "T:Synthetic.TranspileTarget.Simulation", _sourceDir, db);
        }

        _handle = new SourceIndexHandle(
            BuildKey: "transpiler-test-build",
            SymbolsDbPath: _dbPath,
            SourceDir: _sourceDir,
            ModsSymbolsDbPath: null,
            EnsureTypeDecompiled: null);

        var modProjDir = Path.Combine(_rootTempDir, "SyntheticMod");
        Directory.CreateDirectory(modProjDir);

        var harmonyDllPath = typeof(CodeInstruction).Assembly.Location;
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
                <Reference Include="SyntheticTarget">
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
            Path.Combine(modProjDir, "ModTranspilers.cs"),
            """
            using System.Collections.Generic;
            using System.Reflection.Emit;
            using HarmonyLib;
            using Synthetic.TranspileTarget;

            namespace Synthetic.ModPatches;

            public static class ModTranspilers
            {
                public static int ReplacementMood(PawnState state) => 99;

                public static IEnumerable<CodeInstruction> ValidMoodTranspiler(
                    IEnumerable<CodeInstruction> instructions,
                    ILGenerator generator)
                {
                    var matcher = new CodeMatcher(instructions, generator)
                        .MatchStartForward(
                            CodeMatch.GetsProperty(AccessTools.Property(typeof(PawnState), "Mood")),
                            CodeMatch.StoresLocal()
                        )
                        .ThrowIfInvalid("Expected IL pattern not found in Synthetic.TranspileTarget.Simulation.EvaluateMood(bool)");

                    matcher.SetInstruction(CodeInstruction.Call(() => ReplacementMood(default!)));
                    return matcher.InstructionEnumeration();
                }

                public static IEnumerable<CodeInstruction> BrokenMatchTranspiler(
                    IEnumerable<CodeInstruction> instructions,
                    ILGenerator generator)
                {
                    var matcher = new CodeMatcher(instructions, generator)
                        .MatchStartForward(new CodeMatch(OpCodes.Ldstr, "definitely-missing-string"))
                        .ThrowIfInvalid("Expected IL pattern not found: missing-string-anchor");

                    return matcher.InstructionEnumeration();
                }

                public static IEnumerable<CodeInstruction> UnplacedLabelTranspiler(
                    IEnumerable<CodeInstruction> instructions,
                    ILGenerator generator)
                {
                    var unplaced = generator.DefineLabel();
                    yield return new CodeInstruction(OpCodes.Br, unplaced);
                    foreach (var ci in instructions)
                        yield return ci;
                }

                public static IEnumerable<CodeInstruction> InsertNopTranspiler(
                    IEnumerable<CodeInstruction> instructions)
                {
                    yield return new CodeInstruction(OpCodes.Nop);
                    foreach (var ci in instructions)
                        yield return ci;
                }

                public static IEnumerable<CodeInstruction> DefaultOpcodeTranspiler(
                    IEnumerable<CodeInstruction> instructions)
                {
                    yield return new CodeInstruction(default(OpCode));
                    foreach (var ci in instructions)
                        yield return ci;
                }
            }
            """);

        BuildProject(modProjDir);
        _modAssemblyPath = Path.Combine(modProjDir, "bin", "Release", "net10.0", "SyntheticMod.dll");
        Assert.That(File.Exists(_modAssemblyPath), Is.True);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (Directory.Exists(_rootTempDir))
            Directory.Delete(_rootTempDir, recursive: true);
    }

    [Test]
    public void MatchPattern_returns_unique_match_with_harmony3_codematcher_snippet()
    {
        var result = TranspilerMatchService.MatchPattern(
            _handle,
            new TranspileMatchRequest(
                Target: "Synthetic.TranspileTarget.Simulation.EvaluateMood",
                Pattern: "callvirt PawnState::get_Mood; stloc"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Ok, Is.True, result.Error);
            Assert.That(result.Status, Is.EqualTo(TranspileMatchStatus.UniqueMatch));
            Assert.That(result.MatchCount, Is.EqualTo(1));
            Assert.That(result.Matches, Has.Count.EqualTo(1));
            Assert.That(result.CodeMatcherSnippet, Is.Not.Null);
            Assert.That(result.CodeMatcherSnippet, Does.Contain("CodeMatch.GetsProperty"));
            Assert.That(result.CodeMatcherSnippet, Does.Contain("CodeMatch.StoresLocal()"));
            Assert.That(result.CodeMatcherSnippet, Does.Contain(".ThrowIfInvalid("));
        }

        var formatted = TranspilerMatchService.FormatMatchResult(result);
        Assert.That(formatted, Does.Contain("UNIQUE MATCH (1)"));
    }

    [Test]
    public void MatchPattern_returns_ambiguous_match_with_offsets_and_narrowing_hint()
    {
        var result = TranspilerMatchService.MatchPattern(
            _handle,
            new TranspileMatchRequest(
                Target: "Synthetic.TranspileTarget.Simulation.DoublePing",
                Pattern: "callvirt PawnState::Ping"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Status, Is.EqualTo(TranspileMatchStatus.AmbiguousMatch));
            Assert.That(result.MatchCount, Is.EqualTo(2));
            Assert.That(result.Matches, Has.Count.EqualTo(2));
            Assert.That(result.CodeMatcherSnippet, Is.Null);
            Assert.That(result.Hint, Does.Contain("matched 2 times"));
            Assert.That(result.Hint, Does.Contain("IL_"));
        }
    }

    [Test]
    public void MatchPattern_returns_no_match_when_pattern_is_absent()
    {
        var result = TranspilerMatchService.MatchPattern(
            _handle,
            new TranspileMatchRequest(
                Target: "Synthetic.TranspileTarget.Simulation.EvaluateMood",
                Pattern: "ldstr nonexistent"));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Status, Is.EqualTo(TranspileMatchStatus.NoMatch));
            Assert.That(result.MatchCount, Is.EqualTo(0));
            Assert.That(result.Matches, Is.Empty);
            Assert.That(result.CodeMatcherSnippet, Is.Null);
        }
    }

    [Test]
    public void DryRunTranspiler_executes_in_isolated_child_process_and_reports_pass_throwIfInvalid_and_unplaced_label()
    {
        var valid = TranspilerMatchService.DryRunTranspiler(
            _handle,
            target: "Synthetic.TranspileTarget.Simulation.EvaluateMood",
            modAssemblyPath: _modAssemblyPath,
            transpilerTypeFullName: "Synthetic.ModPatches.ModTranspilers",
            transpilerMethodName: "ValidMoodTranspiler");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(valid.Ok, Is.True, valid.Error);
            Assert.That(valid.ChangedInstructionCount, Is.GreaterThan(0));
            Assert.That(valid.ValidationErrors, Is.Empty);
            Assert.That(valid.DiffSummary, Is.Not.Empty);
        }

        var broken = TranspilerMatchService.DryRunTranspiler(
            _handle,
            target: "Synthetic.TranspileTarget.Simulation.EvaluateMood",
            modAssemblyPath: _modAssemblyPath,
            transpilerTypeFullName: "Synthetic.ModPatches.ModTranspilers",
            transpilerMethodName: "BrokenMatchTranspiler");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(broken.Ok, Is.False);
            Assert.That(broken.Error, Does.Contain("missing-string-anchor"));
        }

        var unplacedLabel = TranspilerMatchService.DryRunTranspiler(
            _handle,
            target: "Synthetic.TranspileTarget.Simulation.EvaluateMood",
            modAssemblyPath: _modAssemblyPath,
            transpilerTypeFullName: "Synthetic.ModPatches.ModTranspilers",
            transpilerMethodName: "UnplacedLabelTranspiler");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unplacedLabel.Ok, Is.False);
            Assert.That(unplacedLabel.ValidationErrors, Is.Not.Empty);
            Assert.That(
                unplacedLabel.ValidationErrors.Any(e => e.Contains("unplaced Label", StringComparison.OrdinalIgnoreCase)),
                Is.True);
        }
    }

    [Test]
    public void DryRunTranspiler_allows_nop_opcode_and_rejects_default_opcode()
    {
        var nopResult = TranspilerMatchService.DryRunTranspiler(
            _handle,
            target: "Synthetic.TranspileTarget.Simulation.EvaluateMood",
            modAssemblyPath: _modAssemblyPath,
            transpilerTypeFullName: "Synthetic.ModPatches.ModTranspilers",
            transpilerMethodName: "InsertNopTranspiler");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(nopResult.Ok, Is.True, nopResult.Error);
            Assert.That(nopResult.ValidationErrors, Is.Empty);
            Assert.That(nopResult.ChangedInstructionCount, Is.GreaterThan(0));
        }

        var defaultResult = TranspilerMatchService.DryRunTranspiler(
            _handle,
            target: "Synthetic.TranspileTarget.Simulation.EvaluateMood",
            modAssemblyPath: _modAssemblyPath,
            transpilerTypeFullName: "Synthetic.ModPatches.ModTranspilers",
            transpilerMethodName: "DefaultOpcodeTranspiler");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(defaultResult.Ok, Is.False);
            Assert.That(defaultResult.ValidationErrors, Is.Not.Empty);
            Assert.That(
                defaultResult.ValidationErrors.Any(e => e.Contains("uninitialized (default) OpCode", StringComparison.OrdinalIgnoreCase)),
                Is.True);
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

    [Test]
    public void SearchInstructions_handles_trailing_gap_wildcard_without_out_of_range()
    {
        IReadOnlyList<IlInstructionLine> instructions =
        [
            new(0, 0, "IL_0000", "ldarg.0", null, null, null, null, null, null, null, null, "IL_0000: ldarg.0"),
            new(1, 1, "IL_0001", "ret", null, null, null, null, null, null, null, null, "IL_0001: ret"),
        ];

        var matches = CompactIlReader.SearchInstructions(instructions, "ret; ...");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(matches, Has.Count.EqualTo(1));
            Assert.That(matches[0].EndInstructionIndex, Is.EqualTo(1));
            Assert.That(matches[0].EndOffset, Is.EqualTo(1));
        }
    }
}
