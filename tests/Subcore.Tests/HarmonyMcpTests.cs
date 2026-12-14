using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using HarmonyLib;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Index;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
public class HarmonyMcpTests
{
    private string _tempRoot = null!;
    private string _gameDir = null!;
    private string _modsDir = null!;
    private string _projectsDir = null!;
    private string _modAlphaDir = null!;
    private string _modAlphaDll = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _tempRoot = Directory.CreateTempSubdirectory("subcore-harmony-mcp-test-").FullName;
        _gameDir = Path.Combine(_tempRoot, "game");
        _modsDir = Path.Combine(_gameDir, "Mods");
        _projectsDir = Path.Combine(_tempRoot, "projects");

        Directory.CreateDirectory(Path.Combine(_gameDir, "Data", "Core", "About"));
        Directory.CreateDirectory(_modsDir);
        Directory.CreateDirectory(_projectsDir);

        File.WriteAllText(Path.Combine(_gameDir, "Version.txt"), "1.7.9900 rev1");
        File.WriteAllText(
            Path.Combine(_gameDir, "Data", "Core", "About", "About.xml"),
            "<ModMetaData><packageId>Ludeon.RimWorld</packageId><name>Core</name></ModMetaData>");

        var gameProjDir = Path.Combine(_tempRoot, "src-game");
        Directory.CreateDirectory(gameProjDir);
        File.WriteAllText(
            Path.Combine(gameProjDir, "Assembly-CSharp.csproj"),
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
            Path.Combine(gameProjDir, "Simulation.cs"),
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
                private int _secret = 7;

                public int EvaluateMood(bool applyBonus)
                {
                    var total = _state.Mood;
                    if (applyBonus)
                    {
                        total += _state.Bonus + _secret;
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

        BuildProject(gameProjDir);
        var builtGameDll = Path.Combine(gameProjDir, "bin", "Release", "net10.0", "Assembly-CSharp.dll");
        var targetGameDll = Path.Combine(_gameDir, "Assembly-CSharp.dll");
        File.Copy(builtGameDll, targetGameDll, overwrite: true);

        var harmonyDllPath = typeof(CodeInstruction).Assembly.Location;

        _modAlphaDir = Path.Combine(_modsDir, "mod.alpha");
        BuildMod(
            _modAlphaDir,
            "mod.alpha",
            "Mod Alpha",
            "ModAlpha",
            targetGameDll,
            harmonyDllPath,
            """
            using System.Collections.Generic;
            using System.Reflection.Emit;
            using HarmonyLib;
            using Synthetic.Game;

            namespace ModAlpha;

            [HarmonyPatch(typeof(Simulation), nameof(Simulation.EvaluateMood))]
            public static class EvaluateMood_Patch
            {
                [HarmonyPostfix]
                public static void Postfix(ref int __result)
                {
                    __result += 1;
                }

                [HarmonyTranspiler]
                public static IEnumerable<CodeInstruction> Transpiler(
                    IEnumerable<CodeInstruction> instructions,
                    ILGenerator generator)
                {
                    var matcher = new CodeMatcher(instructions, generator)
                        .MatchStartForward(
                            CodeMatch.GetsProperty(AccessTools.Property(typeof(PawnState), "Mood")),
                            CodeMatch.StoresLocal()
                        )
                        .ThrowIfInvalid("Could not find PawnState.Mood");
                    return matcher.InstructionEnumeration();
                }
            }
            """);
        _modAlphaDll = Path.Combine(_modAlphaDir, "1.7", "Assemblies", "ModAlpha.dll");

        var modBetaDir = Path.Combine(_modsDir, "mod.beta");
        BuildMod(
            modBetaDir,
            "mod.beta",
            "Mod Beta",
            "ModBeta",
            targetGameDll,
            harmonyDllPath,
            """
            using HarmonyLib;
            using Synthetic.Game;

            namespace ModBeta;

            [HarmonyPatch(typeof(Simulation), nameof(Simulation.EvaluateMood))]
            public static class BetaPrefix_Patch
            {
                [HarmonyPrefix]
                public static bool Prefix(ref int __result)
                {
                    __result = 0;
                    return false;
                }
            }
            """);

        var envVars = CreateEnvVars();
        var host = new HostEnvironment(
            _tempRoot,
            name => envVars.GetValueOrDefault(name));

        var indexManager = new IndexManager(
            host,
            overrides: new PathOverrides(GameDir: _gameDir, ModsDir: _modsDir, ProjectsDir: _projectsDir));
        indexManager.EnsureReady(includeMods: true);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        try
        {
            if (Directory.Exists(_tempRoot))
                Directory.Delete(_tempRoot, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Test]
    public async Task Il_action_returns_compact_il_and_csharp_mapping()
    {
        await using var client = await ConnectAsync();

        var res = await CallJsonAsync(client, "subcore_harmony", new Dictionary<string, object?>
        {
            ["action"] = "il",
            ["target"] = "Simulation.EvaluateMood",
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(res.GetProperty("ok").GetBoolean(), Is.True, res.ToString());
            Assert.That(res.GetProperty("action").GetString(), Is.EqualTo("il"));
            Assert.That(res.GetProperty("signature").GetString(), Does.Contain("EvaluateMood"));
            Assert.That(res.GetProperty("total_instructions").GetInt32(), Is.GreaterThan(0));
            Assert.That(res.GetProperty("text").GetString(), Does.Contain("IL_0000"));
        }
    }

    [Test]
    public async Task Patch_new_action_generates_harmony_skeleton_with_private_fields()
    {
        await using var client = await ConnectAsync();

        var res = await CallJsonAsync(client, "subcore_harmony", new Dictionary<string, object?>
        {
            ["action"] = "patch_new",
            ["target"] = "Simulation.EvaluateMood",
            ["patch_kind"] = "postfix",
            ["private_fields"] = "_secret",
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(res.GetProperty("ok").GetBoolean(), Is.True, res.ToString());
            Assert.That(res.GetProperty("action").GetString(), Is.EqualTo("patch_new"));
            Assert.That(res.GetProperty("patch_kind").GetString(), Is.EqualTo("postfix"));
            var code = res.GetProperty("code").GetString() ?? "";
            Assert.That(code, Does.Contain("[HarmonyPatch("));
            Assert.That(code, Does.Contain("___secret"));
        }
    }

    [Test]
    public async Task Patch_check_action_validates_synthetic_mod_patches()
    {
        await using var client = await ConnectAsync();

        var res = await CallJsonAsync(client, "subcore_harmony", new Dictionary<string, object?>
        {
            ["action"] = "patch_check",
            ["mod"] = _modAlphaDir,
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(res.GetProperty("ok").GetBoolean(), Is.True, res.ToString());
            Assert.That(res.GetProperty("action").GetString(), Is.EqualTo("patch_check"));
            Assert.That(res.GetProperty("total_patches").GetInt32(), Is.EqualTo(2));
            Assert.That(res.GetProperty("error_count").GetInt32(), Is.Zero);
            Assert.That(res.GetProperty("text").GetString(), Does.Contain("EvaluateMood"));
        }
    }

    [Test]
    public async Task Conflicts_action_reports_mod_and_all_mode_conflicts()
    {
        await using var client = await ConnectAsync();

        var modRes = await CallJsonAsync(client, "subcore_harmony", new Dictionary<string, object?>
        {
            ["action"] = "conflicts",
            ["mod"] = _modAlphaDir,
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(modRes.GetProperty("ok").GetBoolean(), Is.True, modRes.ToString());
            Assert.That(modRes.GetProperty("action").GetString(), Is.EqualTo("conflicts"));
            Assert.That(modRes.GetProperty("all_mode").GetBoolean(), Is.False);
            Assert.That(modRes.GetProperty("conflicting_method_count").GetInt32(), Is.GreaterThanOrEqualTo(1));
            Assert.That(modRes.GetProperty("high_risk_count").GetInt32(), Is.GreaterThanOrEqualTo(1));
        }

        var allRes = await CallJsonAsync(client, "subcore_harmony", new Dictionary<string, object?>
        {
            ["action"] = "conflicts",
            ["all"] = true,
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(allRes.GetProperty("ok").GetBoolean(), Is.True, allRes.ToString());
            Assert.That(allRes.GetProperty("all_mode").GetBoolean(), Is.True);
            Assert.That(allRes.GetProperty("installed_mods_scanned").GetInt32(), Is.GreaterThanOrEqualTo(2));
            Assert.That(allRes.GetProperty("hot_methods").GetArrayLength(), Is.GreaterThanOrEqualTo(1));
        }
    }

    [Test]
    public async Task Transpile_match_action_checks_unique_ambiguous_and_dry_runs_transpiler()
    {
        await using var client = await ConnectAsync();

        var unique = await CallJsonAsync(client, "subcore_harmony", new Dictionary<string, object?>
        {
            ["action"] = "transpile_match",
            ["target"] = "Simulation.EvaluateMood",
            ["pattern"] = "call* PawnState.get_Mood",
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(unique.GetProperty("ok").GetBoolean(), Is.True, unique.ToString());
            Assert.That(unique.GetProperty("status").GetString(), Is.EqualTo("uniquematch"));
            Assert.That(unique.GetProperty("match_count").GetInt32(), Is.EqualTo(1));
            Assert.That(unique.GetProperty("code_matcher_snippet").GetString(), Does.Contain("new CodeMatcher"));
        }

        var ambiguous = await CallJsonAsync(client, "subcore_harmony", new Dictionary<string, object?>
        {
            ["action"] = "transpile_match",
            ["target"] = "Simulation.DoublePing",
            ["pattern"] = "call* PawnState.Ping",
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ambiguous.GetProperty("ok").GetBoolean(), Is.False, ambiguous.ToString());
            Assert.That(ambiguous.GetProperty("status").GetString(), Is.EqualTo("ambiguousmatch"));
            Assert.That(ambiguous.GetProperty("match_count").GetInt32(), Is.EqualTo(2));
        }

        var dryRun = await CallJsonAsync(client, "subcore_harmony", new Dictionary<string, object?>
        {
            ["action"] = "transpile_match",
            ["mod"] = _modAlphaDll,
            ["target"] = "Simulation.EvaluateMood",
            ["transpiler"] = "ModAlpha.EvaluateMood_Patch.Transpiler",
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(dryRun.GetProperty("ok").GetBoolean(), Is.True, dryRun.ToString());
            Assert.That(dryRun.GetProperty("mode").GetString(), Is.EqualTo("dry_run"));
            Assert.That(dryRun.GetProperty("results").GetArrayLength(), Is.EqualTo(1));
            Assert.That(dryRun.GetProperty("text").GetString(), Does.Contain("PASS"));
        }
    }

    [Test]
    public async Task Invalid_action_returns_single_line_error_with_harmony_hint()
    {
        await using var client = await ConnectAsync();

        var res = await CallJsonAsync(client, "subcore_harmony", new Dictionary<string, object?>
        {
            ["action"] = "bogus",
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(res.GetProperty("ok").GetBoolean(), Is.False, res.ToString());
            var error = res.GetProperty("error").GetString() ?? "";
            Assert.That(error, Is.Not.Empty);
            Assert.That(error, Does.Not.Contain("\n"));
            Assert.That(error, Does.Not.Contain("\r"));
            Assert.That(res.GetProperty("hint").GetString(), Does.Contain("harmony"));
        }
    }

    private Dictionary<string, string?> CreateEnvVars() => new()
    {
        ["HOME"] = _tempRoot,
        ["XDG_CONFIG_HOME"] = Path.Combine(_tempRoot, "config"),
        ["XDG_CACHE_HOME"] = Path.Combine(_tempRoot, "cache"),
        ["XDG_RUNTIME_DIR"] = Path.Combine(_tempRoot, "runtime"),
        ["SUBCORE_GAME_DIR"] = _gameDir,
        ["SUBCORE_MODS_DIR"] = _modsDir,
        ["SUBCORE_PROJECTS_DIR"] = _projectsDir,
    };

    private Task<McpClient> ConnectAsync()
    {
        var serverDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "subcore-harmony-test",
            Command = "dotnet",
            Arguments = [serverDll],
            EnvironmentVariables = CreateEnvVars(),
        });
        return McpClient.CreateAsync(transport);
    }

    private static async Task<JsonElement> CallJsonAsync(
        McpClient client,
        string toolName,
        IReadOnlyDictionary<string, object?>? arguments = null)
    {
        var result = await client.CallToolAsync(toolName, arguments);
        var text = result.Content.OfType<TextContentBlock>().Single().Text;
        using var doc = JsonDocument.Parse(text);
        return doc.RootElement.Clone();
    }

    private static void BuildMod(
        string modDir,
        string packageId,
        string name,
        string assemblyName,
        string gameDllPath,
        string harmonyDllPath,
        string sourceCode)
    {
        Directory.CreateDirectory(Path.Combine(modDir, "About"));
        Directory.CreateDirectory(Path.Combine(modDir, "Source"));
        Directory.CreateDirectory(Path.Combine(modDir, "1.7", "Assemblies"));

        File.WriteAllText(
            Path.Combine(modDir, "About", "About.xml"),
            $"""
            <ModMetaData>
              <packageId>{packageId}</packageId>
              <name>{name}</name>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
            </ModMetaData>
            """);

        File.WriteAllText(
            Path.Combine(modDir, "Source", $"{assemblyName}.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="Assembly-CSharp">
                  <HintPath>{gameDllPath}</HintPath>
                  <Private>false</Private>
                </Reference>
                <Reference Include="0Harmony">
                  <HintPath>{harmonyDllPath}</HintPath>
                  <Private>false</Private>
                </Reference>
              </ItemGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(modDir, "Source", "Patches.cs"), sourceCode);
        BuildProject(Path.Combine(modDir, "Source"));

        var builtDll = Path.Combine(modDir, "Source", "bin", "Release", "net10.0", $"{assemblyName}.dll");
        File.Copy(builtDll, Path.Combine(modDir, "1.7", "Assemblies", $"{assemblyName}.dll"), overwrite: true);
    }

    private static void BuildProject(string projectDir)
    {
        var psi = new ProcessStartInfo("dotnet", ["build", "-c", "Release", "--nologo", "-v:q"])
        {
            WorkingDirectory = projectDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.That(proc.ExitCode, Is.EqualTo(0), $"dotnet build failed in {projectDir}:\n{stdout}\n{stderr}");
    }
}
