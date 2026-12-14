using System.Diagnostics;
using System.Text.Json;
using HarmonyLib;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Index;

namespace Subcore.Tests;

public class HarmonyCliTests
{
    private string _rootTemp = null!;
    private string _gameDir = null!;
    private string _modsDir = null!;
    private string _projectsDir = null!;
    private string _goodModDir = null!;
    private string _goodModDll = null!;
    private string _badModDir = null!;
    private string _otherModDir = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _rootTemp = Directory.CreateTempSubdirectory("subcore-harmony-cli-test-").FullName;
        _gameDir = Path.Combine(_rootTemp, "game");
        _modsDir = Path.Combine(_rootTemp, "mods");
        _projectsDir = Path.Combine(_rootTemp, "projects");
        Directory.CreateDirectory(_modsDir);
        Directory.CreateDirectory(_projectsDir);

        var targetProjDir = Path.Combine(_rootTemp, "BuildTarget");
        Directory.CreateDirectory(targetProjDir);
        File.WriteAllText(
            Path.Combine(targetProjDir, "Assembly-CSharp.csproj"),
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
            Path.Combine(targetProjDir, "GameTypes.cs"),
            """
            namespace Synthetic.Game;

            public class PawnState
            {
                public int Mood => 15;
                public int Bonus { get; set; } = 3;
                public int Ping(int value) => value + 1;
            }

            public class Simulation
            {
                private readonly PawnState _state = new PawnState();
                private int _secretCounter = 7;

                public int EvaluateMood(bool applyBonus)
                {
                    var total = _state.Mood;
                    if (applyBonus)
                    {
                        total += _state.Bonus + _secretCounter;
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
        var builtTargetDll = Path.Combine(targetProjDir, "bin", "Release", "net10.0", "Assembly-CSharp.dll");
        Assert.That(File.Exists(builtTargetDll), Is.True);

        Directory.CreateDirectory(Path.Combine(_gameDir, "Data", "Core", "About"));
        File.WriteAllText(Path.Combine(_gameDir, "Version.txt"), "1.7.5028 rev893");
        File.Copy(builtTargetDll, Path.Combine(_gameDir, "Assembly-CSharp.dll"), overwrite: true);
        File.Copy(typeof(CodeInstruction).Assembly.Location, Path.Combine(_gameDir, "0Harmony.dll"), overwrite: true);
        File.WriteAllText(
            Path.Combine(_gameDir, "Data", "Core", "About", "About.xml"),
            "<ModMetaData><packageId>Ludeon.RimWorld</packageId><name>Core</name></ModMetaData>");

        var targetAssemblyInGame = Path.Combine(_gameDir, "Assembly-CSharp.dll");
        var harmonyInGame = Path.Combine(_gameDir, "0Harmony.dll");

        // Good mod: valid postfix + valid transpiler on Simulation.EvaluateMood
        _goodModDir = Path.Combine(_projectsDir, "GoodMod");
        _goodModDll = BuildMod(
            _goodModDir,
            "test.goodmod",
            "Good Mod",
            "GoodMod",
            targetAssemblyInGame,
            harmonyInGame,
            """
            using System.Collections.Generic;
            using System.Reflection.Emit;
            using HarmonyLib;
            using Synthetic.Game;

            namespace GoodMod;

            [HarmonyPatch(typeof(Simulation), nameof(Simulation.EvaluateMood))]
            public static class Patch_EvaluateMood
            {
                public static void Postfix(ref int __result, bool applyBonus)
                {
                    if (applyBonus)
                        __result += 1;
                }

                public static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
                {
                    foreach (var instr in instructions)
                    {
                        if (instr.opcode == OpCodes.Callvirt)
                        {
                            yield return instr;
                            continue;
                        }

                        yield return instr;
                    }
                }
            }
            """);

        // Other mod: also patches Simulation.EvaluateMood with a skipping prefix (creates conflict with GoodMod)
        _otherModDir = Path.Combine(_gameDir, "Mods", "OtherMod");
        BuildMod(
            _otherModDir,
            "test.othermod",
            "Other Mod",
            "OtherMod",
            targetAssemblyInGame,
            harmonyInGame,
            """
            using HarmonyLib;
            using Synthetic.Game;

            namespace OtherMod;

            [HarmonyPatch(typeof(Simulation), nameof(Simulation.EvaluateMood))]
            public static class OtherPatch_EvaluateMood
            {
                public static bool Prefix(ref int __result)
                {
                    __result = 99;
                    return false;
                }
            }
            """);

        // Bad mod: targets a non-existent method so `harmony patch check` fails
        _badModDir = Path.Combine(_rootTemp, "BadMod");
        BuildMod(
            _badModDir,
            "test.badmod",
            "Bad Mod",
            "BadMod",
            targetAssemblyInGame,
            harmonyInGame,
            """
            using HarmonyLib;
            using Synthetic.Game;

            namespace BadMod;

            [HarmonyPatch(typeof(Simulation), "DoesNotExist")]
            public static class BrokenPatch
            {
                public static void Postfix()
                {
                }
            }
            """);

        // Pre-warm the index and decompile Simulation so CLI calls are fast and deterministic.
        var host = new HostEnvironment(_rootTemp, name => name is "XDG_CACHE_HOME" or "XDG_CONFIG_HOME" or "XDG_RUNTIME_DIR" ? _rootTemp : null);
        var manager = new IndexManager(host, new SubcoreConfig(), new PathOverrides(_projectsDir, _gameDir, _modsDir));
        var handle = manager.EnsureReady(includeMods: true);
        handle.EnsureTypeDecompiled?.Invoke("T:Synthetic.Game.Simulation");
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (Directory.Exists(_rootTemp))
            Directory.Delete(_rootTemp, recursive: true);
    }

    [Test]
    public void Il_command_returns_matched_instructions_as_json()
    {
        var (exitCode, output) = RunCli("harmony", "il", "Simulation.EvaluateMood", "--search", "callvirt PawnState.get_Mood", "--json");

        var json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("command").GetString(), Is.EqualTo("il"));
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("matches").GetArrayLength(), Is.EqualTo(1));
        }
    }

    [Test]
    public void Patch_new_generates_postfix_skeleton_as_json()
    {
        var (exitCode, output) = RunCli("harmony", "patch", "new", "Simulation.EvaluateMood", "--kind", "postfix", "--json");

        var json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("command").GetString(), Is.EqualTo("new"));
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("patch_kind").GetString(), Is.EqualTo("postfix"));
            Assert.That(json.GetProperty("code").GetString(), Does.Contain("Postfix("));
        }
    }

    [Test]
    public void Patch_check_passes_for_valid_mod_and_dll_and_fails_for_broken_patch()
    {
        var (goodExit, goodOutput) = RunCli("harmony", "patch", "check", _goodModDir, "--json");
        var goodJson = JsonDocument.Parse(goodOutput).RootElement;

        var (dllExit, dllOutput) = RunCli("harmony", "patch", "check", _goodModDll, "--json");
        var dllJson = JsonDocument.Parse(dllOutput).RootElement;

        var (badExit, badOutput) = RunCli("harmony", "patch", "check", _badModDir, "--json");
        var badJson = JsonDocument.Parse(badOutput).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(goodExit, Is.EqualTo(0), goodOutput);
            Assert.That(goodJson.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(goodJson.GetProperty("ok_count").GetInt32(), Is.GreaterThanOrEqualTo(1));

            Assert.That(dllExit, Is.EqualTo(0), dllOutput);
            Assert.That(dllJson.GetProperty("ok").GetBoolean(), Is.True);

            Assert.That(badExit, Is.EqualTo(1), badOutput);
            Assert.That(badJson.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(badJson.GetProperty("error_count").GetInt32(), Is.GreaterThanOrEqualTo(1));
        }
    }

    [Test]
    public void Conflicts_command_detects_mod_conflicts_and_supports_all_mode()
    {
        var (modExit, modOutput) = RunCli("harmony", "conflicts", _goodModDir, "--json");
        var modJson = JsonDocument.Parse(modOutput).RootElement;

        var (allExit, allOutput) = RunCli("harmony", "conflicts", "--all", "--json");
        var allJson = JsonDocument.Parse(allOutput).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(modExit, Is.EqualTo(0), modOutput);
            Assert.That(modJson.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(modJson.GetProperty("conflicting_method_count").GetInt32(), Is.GreaterThanOrEqualTo(1));

            Assert.That(allExit, Is.EqualTo(0), allOutput);
            Assert.That(allJson.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(allJson.GetProperty("all_mode").GetBoolean(), Is.True);
            Assert.That(allJson.GetProperty("hot_methods").GetArrayLength(), Is.GreaterThanOrEqualTo(1));
        }
    }

    [Test]
    public void Transpile_match_handles_unique_pattern_ambiguous_pattern_and_mod_dry_run()
    {
        var (uniqueExit, uniqueOutput) = RunCli(
            "harmony", "transpile", "match", "Simulation.EvaluateMood",
            "--pattern", "callvirt PawnState.get_Mood",
            "--json");
        var uniqueJson = JsonDocument.Parse(uniqueOutput).RootElement;

        var (ambigExit, ambigOutput) = RunCli(
            "harmony", "transpile", "match", "Simulation.DoublePing",
            "--pattern", "callvirt PawnState.Ping",
            "--json");
        var ambigJson = JsonDocument.Parse(ambigOutput).RootElement;

        var (dryRunExit, dryRunOutput) = RunCli(
            "harmony", "transpile", "match",
            "--mod", _goodModDir,
            "--json");
        var dryRunJson = JsonDocument.Parse(dryRunOutput).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(uniqueExit, Is.EqualTo(0), uniqueOutput);
            Assert.That(uniqueJson.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(uniqueJson.GetProperty("match_count").GetInt32(), Is.EqualTo(1));
            Assert.That(uniqueJson.GetProperty("code_matcher_snippet").GetString(), Does.Contain("CodeMatcher"));

            Assert.That(ambigExit, Is.EqualTo(1), ambigOutput);
            Assert.That(ambigJson.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(ambigJson.GetProperty("match_count").GetInt32(), Is.EqualTo(2));

            Assert.That(dryRunExit, Is.EqualTo(0), dryRunOutput);
            Assert.That(dryRunJson.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(dryRunJson.GetProperty("passed").GetInt32(), Is.EqualTo(1));
        }
    }

    private (int ExitCode, string Output) RunCli(params string[] args)
    {
        return Cli.Run(
            _rootTemp,
            [.. args, "--game-dir", _gameDir, "--mods-dir", _modsDir, "--projects-dir", _projectsDir]);
    }

    private static string BuildMod(
        string modDir,
        string packageId,
        string name,
        string assemblyName,
        string targetAssemblyPath,
        string harmonyDllPath,
        string code)
    {
        var aboutDir = Path.Combine(modDir, "About");
        var sourceDir = Path.Combine(modDir, "Source");
        var assembliesDir = Path.Combine(modDir, "1.7", "Assemblies");
        Directory.CreateDirectory(aboutDir);
        Directory.CreateDirectory(sourceDir);
        Directory.CreateDirectory(assembliesDir);

        File.WriteAllText(
            Path.Combine(aboutDir, "About.xml"),
            $"""
            <ModMetaData>
              <packageId>{packageId}</packageId>
              <name>{name}</name>
              <supportedVersions><li>1.7</li></supportedVersions>
            </ModMetaData>
            """);

        File.WriteAllText(
            Path.Combine(sourceDir, $"{assemblyName}.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <AssemblyName>{assemblyName}</AssemblyName>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="Assembly-CSharp">
                  <HintPath>{targetAssemblyPath}</HintPath>
                  <Private>false</Private>
                </Reference>
                <Reference Include="0Harmony">
                  <HintPath>{harmonyDllPath}</HintPath>
                  <Private>false</Private>
                </Reference>
              </ItemGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(sourceDir, "Patches.cs"), code);
        BuildProject(sourceDir);

        var builtDll = Path.Combine(sourceDir, "bin", "Release", "net10.0", $"{assemblyName}.dll");
        var destDll = Path.Combine(assembliesDir, $"{assemblyName}.dll");
        File.Copy(builtDll, destDll, overwrite: true);
        return destDll;
    }

    private static void BuildProject(string projectDir)
    {
        var psi = new ProcessStartInfo("dotnet", "build -c Release --nologo -v quiet")
        {
            WorkingDirectory = projectDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.That(proc.ExitCode, Is.EqualTo(0), $"Build failed in {projectDir}:\n{stdout}\n{stderr}");
    }
}
