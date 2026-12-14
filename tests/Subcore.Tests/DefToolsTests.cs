using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
public class DefToolsTests
{
    private string _rootTempDir = null!;
    private string _syntheticAsmPath = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _rootTempDir = Directory.CreateTempSubdirectory("subcore-def-tools-test-").FullName;
        _syntheticAsmPath = CompileSyntheticAssembly(
            "Assembly-CSharp",
            "1.7.9900.1",
            """
            using System;
            using System.Collections.Generic;
            using System.Xml;

            namespace Verse
            {
                public class Def
                {
                    public string defName = "";
                    public string? label;
                    public int stackLimit = 1;
                }

                public enum Tradeability
                {
                    None,
                    Buyable,
                    Sellable,
                    All
                }

                public class StatModifier
                {
                    public Def? stat;
                    public float value;

                    public void LoadDataFromXmlCustom(XmlNode xmlRoot)
                    {
                    }
                }

                public class ThingDef : Def
                {
                    public Tradeability tradeability = Tradeability.All;
                    public List<StatModifier>? statBases;
                    public ThingDef? recipeMaker;
                }

                public class ThingDefUsageReader
                {
                    public Tradeability ReadTradeability(ThingDef def)
                    {
                        return def.tradeability;
                    }
                }
            }

            namespace RimWorld
            {
                [AttributeUsage(AttributeTargets.Class)]
                public sealed class DefOfAttribute : Attribute
                {
                }

                [DefOf]
                public static class ThingDefOf
                {
                    public static Verse.ThingDef? Steel;
                }
            }
            """);
    }

    [OneTimeTearDown]
    public void OneTimeTearDown()
    {
        if (Directory.Exists(_rootTempDir))
            Directory.Delete(_rootTempDir, recursive: true);
    }

    [Test]
    public void Cli_def_and_patch_subcommands_cover_find_show_fields_usage_refs_check_and_patch_test()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp);
            var validMod = WriteSampleMod(temp, "projects/valid.mod", "test.valid", "Valid Mod", includeBrokenDef: false, includePatch: true);
            var brokenMod = WriteSampleMod(temp, "projects/broken.mod", "test.broken", "Broken Mod", includeBrokenDef: true, includePatch: false);
            var home = Path.Combine(temp, "home");
            Directory.CreateDirectory(home);

            var findJson = RunCliJson(home, "def", "find", "Steel", "--game-dir", gameDir, "--mods-dir", Path.Combine(gameDir, "Mods"), "--projects-dir", Path.Combine(temp, "projects"), "--json");
            using (Assert.EnterMultipleScope())
            {
                Assert.That(findJson.GetProperty("ok").GetBoolean(), Is.True, findJson.ToString());
                Assert.That(findJson.GetProperty("total").GetInt32(), Is.GreaterThanOrEqualTo(1));
                Assert.That(findJson.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("Steel")), Is.True);
            }

            var showJson = RunCliJson(home, "def", "show", "Steel", "--provenance", "--game-dir", gameDir, "--mods-dir", Path.Combine(gameDir, "Mods"), "--projects-dir", Path.Combine(temp, "projects"), "--json");
            using (Assert.EnterMultipleScope())
            {
                Assert.That(showJson.GetProperty("ok").GetBoolean(), Is.True, showJson.ToString());
                Assert.That(showJson.GetProperty("def_name").GetString(), Is.EqualTo("Steel"));
                Assert.That(showJson.GetProperty("xml").GetString(), Does.Contain("<stackLimit>75</stackLimit>"));
                Assert.That(showJson.GetProperty("provenance").GetArrayLength(), Is.GreaterThan(0));
            }

            var fieldsJson = RunCliJson(home, "def", "fields", "ThingDef", "--game-dir", gameDir, "--json");
            using (Assert.EnterMultipleScope())
            {
                Assert.That(fieldsJson.GetProperty("ok").GetBoolean(), Is.True, fieldsJson.ToString());
                Assert.That(fieldsJson.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("tradeability")), Is.True);
            }

            var usageJson = RunCliJson(home, "def", "usage", "ThingDef.tradeability", "--game-dir", gameDir, "--json");
            using (Assert.EnterMultipleScope())
            {
                Assert.That(usageJson.GetProperty("ok").GetBoolean(), Is.True, usageJson.ToString());
                Assert.That(usageJson.GetProperty("direct_count").GetInt32(), Is.GreaterThanOrEqualTo(1));
                Assert.That(usageJson.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("ReadTradeability")), Is.True);
            }

            var refsJson = RunCliJson(home, "def", "refs", "Steel", "--game-dir", gameDir, "--mods-dir", Path.Combine(gameDir, "Mods"), "--projects-dir", Path.Combine(temp, "projects"), "--json");
            using (Assert.EnterMultipleScope())
            {
                Assert.That(refsJson.GetProperty("ok").GetBoolean(), Is.True, refsJson.ToString());
                Assert.That(refsJson.GetProperty("incoming_count").GetInt32(), Is.GreaterThanOrEqualTo(1));
                Assert.That(refsJson.GetProperty("outgoing_count").GetInt32(), Is.GreaterThanOrEqualTo(1));
            }

            var checkValid = RunCliJson(home, "def", "check", validMod, "--game-dir", gameDir, "--mods-dir", Path.Combine(gameDir, "Mods"), "--projects-dir", Path.Combine(temp, "projects"), "--json");
            using (Assert.EnterMultipleScope())
            {
                Assert.That(checkValid.GetProperty("ok").GetBoolean(), Is.True, checkValid.ToString());
                Assert.That(checkValid.GetProperty("error_count").GetInt32(), Is.EqualTo(0));
            }

            var (brokenExit, brokenOutput) = Cli.Run(home, "def", "check", brokenMod, "--game-dir", gameDir, "--mods-dir", Path.Combine(gameDir, "Mods"), "--projects-dir", Path.Combine(temp, "projects"), "--json");
            Assert.That(brokenExit, Is.EqualTo(1), brokenOutput);
            using (var brokenDoc = JsonDocument.Parse(brokenOutput))
            {
                Assert.That(brokenDoc.RootElement.GetProperty("ok").GetBoolean(), Is.False);
                Assert.That(brokenDoc.RootElement.GetProperty("error_count").GetInt32(), Is.GreaterThan(0));
            }

            var patchJson = RunCliJson(home, "patch", "test", validMod, "--game-dir", gameDir, "--mods-dir", Path.Combine(gameDir, "Mods"), "--projects-dir", Path.Combine(temp, "projects"), "--json");
            using (Assert.EnterMultipleScope())
            {
                Assert.That(patchJson.GetProperty("ok").GetBoolean(), Is.True, patchJson.ToString());
                Assert.That(patchJson.GetProperty("files_tested").GetInt32(), Is.EqualTo(1));
                Assert.That(patchJson.GetProperty("succeeded_operations").GetInt32(), Is.EqualTo(1));
            }

            var patchText = Cli.Run(home, "patch", "test", Path.Combine(validMod, "Patches", "Patch.xml"), "--game-dir", gameDir, "--mods-dir", Path.Combine(gameDir, "Mods"), "--projects-dir", Path.Combine(temp, "projects"));
            Assert.That(patchText.ExitCode, Is.EqualTo(0), patchText.Output);
            Assert.That(patchText.Output, Does.Contain("PASS patch test"));
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    [Test]
    public async Task Mcp_def_and_verify_tools_work_over_stdio_for_all_actions()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp);
            var validMod = WriteSampleMod(temp, "projects/valid.mod", "test.valid", "Valid Mod", includeBrokenDef: false, includePatch: true);
            var brokenMod = WriteSampleMod(temp, "projects/broken.mod", "test.broken", "Broken Mod", includeBrokenDef: true, includePatch: false);

            await using var client = await ConnectMcpAsync(temp, gameDir);

            var find = await CallJsonAsync(client, "subcore_def", new Dictionary<string, object?>
            {
                ["action"] = "find",
                ["target"] = "Steel",
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(find.GetProperty("ok").GetBoolean(), Is.True, find.ToString());
                Assert.That(find.GetProperty("total").GetInt32(), Is.GreaterThanOrEqualTo(1));
            }

            var show = await CallJsonAsync(client, "subcore_def", new Dictionary<string, object?>
            {
                ["action"] = "show",
                ["target"] = "Steel",
                ["provenance"] = true,
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(show.GetProperty("ok").GetBoolean(), Is.True, show.ToString());
                Assert.That(show.GetProperty("xml").GetString(), Does.Contain("refined steel"));
                Assert.That(show.GetProperty("provenance").GetArrayLength(), Is.GreaterThan(0));
            }

            var fields = await CallJsonAsync(client, "subcore_def", new Dictionary<string, object?>
            {
                ["action"] = "fields",
                ["target"] = "ThingDef",
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(fields.GetProperty("ok").GetBoolean(), Is.True, fields.ToString());
                Assert.That(fields.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("tradeability")), Is.True);
            }

            var usage = await CallJsonAsync(client, "subcore_def", new Dictionary<string, object?>
            {
                ["action"] = "usage",
                ["target"] = "ThingDef.tradeability",
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(usage.GetProperty("ok").GetBoolean(), Is.True, usage.ToString());
                Assert.That(usage.GetProperty("direct_count").GetInt32(), Is.GreaterThanOrEqualTo(1));
            }

            var refs = await CallJsonAsync(client, "subcore_def", new Dictionary<string, object?>
            {
                ["action"] = "refs",
                ["target"] = "Steel",
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(refs.GetProperty("ok").GetBoolean(), Is.True, refs.ToString());
                Assert.That(refs.GetProperty("incoming_count").GetInt32(), Is.GreaterThanOrEqualTo(1));
            }

            var checkValid = await CallJsonAsync(client, "subcore_def", new Dictionary<string, object?>
            {
                ["action"] = "check",
                ["mod"] = validMod,
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(checkValid.GetProperty("ok").GetBoolean(), Is.True, checkValid.ToString());
                Assert.That(checkValid.GetProperty("error_count").GetInt32(), Is.EqualTo(0));
            }

            var checkBroken = await CallJsonAsync(client, "subcore_def", new Dictionary<string, object?>
            {
                ["action"] = "check",
                ["mod"] = brokenMod,
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(checkBroken.GetProperty("ok").GetBoolean(), Is.False, checkBroken.ToString());
                Assert.That(checkBroken.GetProperty("error_count").GetInt32(), Is.GreaterThan(0));
            }

            var verify = await CallJsonAsync(client, "subcore_verify", new Dictionary<string, object?>
            {
                ["action"] = "patch_test",
                ["mod"] = validMod,
            });
            using (Assert.EnterMultipleScope())
            {
                Assert.That(verify.GetProperty("ok").GetBoolean(), Is.True, verify.ToString());
                Assert.That(verify.GetProperty("files_tested").GetInt32(), Is.EqualTo(1));
                Assert.That(verify.GetProperty("succeeded").GetInt32(), Is.EqualTo(1));
                Assert.That(verify.GetProperty("failed").GetInt32(), Is.EqualTo(0));
            }
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    private string CreateFakeGameInstall(string tempRoot)
    {
        var gameDir = Path.Combine(tempRoot, "game");
        Directory.CreateDirectory(Path.Combine(gameDir, "Data", "Core", "About"));
        Directory.CreateDirectory(Path.Combine(gameDir, "Data", "Core", "Defs"));
        Directory.CreateDirectory(Path.Combine(gameDir, "Mods"));

        File.WriteAllText(Path.Combine(gameDir, "Version.txt"), "1.7.9900 rev1");
        File.Copy(_syntheticAsmPath, Path.Combine(gameDir, "Assembly-CSharp.dll"), overwrite: true);
        File.WriteAllText(
            Path.Combine(gameDir, "Data", "Core", "About", "About.xml"),
            "<ModMetaData><packageId>Ludeon.RimWorld</packageId><name>Core</name></ModMetaData>");
        File.WriteAllText(
            Path.Combine(gameDir, "Data", "Core", "Defs", "Core.xml"),
            """
            <Defs>
              <ThingDef Name="ResourceBase" Abstract="True">
                <tradeability>All</tradeability>
                <stackLimit>75</stackLimit>
              </ThingDef>
              <ThingDef ParentName="ResourceBase">
                <defName>Steel</defName>
                <label>steel</label>
              </ThingDef>
              <ThingDef ParentName="ResourceBase">
                <defName>Plasteel</defName>
                <label>plasteel</label>
                <recipeMaker>Steel</recipeMaker>
              </ThingDef>
            </Defs>
            """);
        return gameDir;
    }

    private static string WriteSampleMod(
        string tempRoot,
        string relativePath,
        string packageId,
        string name,
        bool includeBrokenDef,
        bool includePatch)
    {
        var modDir = Path.Combine(tempRoot, relativePath);
        Directory.CreateDirectory(Path.Combine(modDir, "About"));
        Directory.CreateDirectory(Path.Combine(modDir, "Defs"));

        File.WriteAllText(
            Path.Combine(modDir, "About", "About.xml"),
            $"""
            <ModMetaData>
              <packageId>{packageId}</packageId>
              <name>{name}</name>
              <supportedVersions><li>1.7</li></supportedVersions>
            </ModMetaData>
            """);

        if (includeBrokenDef)
        {
            File.WriteAllText(
                Path.Combine(modDir, "Defs", "Broken.xml"),
                """
                <Defs>
                  <ThingDef ParentName="MissingParentBase">
                    <defName>BadThing</defName>
                    <nonExistentField>123</nonExistentField>
                  </ThingDef>
                </Defs>
                """);
        }
        else
        {
            File.WriteAllText(
                Path.Combine(modDir, "Defs", "Things.xml"),
                """
                <Defs>
                  <ThingDef ParentName="ResourceBase">
                    <defName>TestOre</defName>
                    <label>test ore</label>
                    <tradeability>Buyable</tradeability>
                  </ThingDef>
                </Defs>
                """);
        }

        if (includePatch)
        {
            Directory.CreateDirectory(Path.Combine(modDir, "Patches"));
            File.WriteAllText(
                Path.Combine(modDir, "Patches", "Patch.xml"),
                """
                <Patch>
                  <Operation Class="PatchOperationReplace">
                    <xpath>Defs/ThingDef[defName="Steel"]/label</xpath>
                    <value>
                      <label>refined steel</label>
                    </value>
                  </Operation>
                </Patch>
                """);
        }

        return modDir;
    }

    private static JsonElement RunCliJson(string home, params string[] args)
    {
        var (exitCode, output) = Cli.Run(home, args);
        Assert.That(exitCode, Is.EqualTo(0), $"CLI failed:\n{output}");
        using var doc = JsonDocument.Parse(output);
        return doc.RootElement.Clone();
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

    private static Task<McpClient> ConnectMcpAsync(string tempRoot, string gameDir)
    {
        var serverDll = Path.Combine(AppContext.BaseDirectory, "subcore-mcp.dll");
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "subcore-def-test",
            Command = "dotnet",
            Arguments = [serverDll],
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["HOME"] = tempRoot,
                ["XDG_CONFIG_HOME"] = Path.Combine(tempRoot, "config"),
                ["XDG_CACHE_HOME"] = Path.Combine(tempRoot, "cache"),
                ["XDG_RUNTIME_DIR"] = Path.Combine(tempRoot, "runtime"),
                ["SUBCORE_GAME_DIR"] = gameDir,
                ["SUBCORE_MODS_DIR"] = Path.Combine(gameDir, "Mods"),
                ["SUBCORE_PROJECTS_DIR"] = Path.Combine(tempRoot, "projects"),
            },
        });
        return McpClient.CreateAsync(transport);
    }

    private string CompileSyntheticAssembly(string assemblyName, string version, string sourceCode)
    {
        var projDir = Path.Combine(_rootTempDir, $"proj-{assemblyName}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(projDir);
        File.WriteAllText(
            Path.Combine(projDir, $"{assemblyName}.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
                <AssemblyVersion>{version}</AssemblyVersion>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(projDir, "Synthetic.cs"), sourceCode);

        var psi = new ProcessStartInfo("dotnet", ["build", "-c", "Release"])
        {
            WorkingDirectory = projDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        using var proc = Process.Start(psi)!;
        var stdout = proc.StandardOutput.ReadToEnd();
        var stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        Assert.That(proc.ExitCode, Is.EqualTo(0), $"Synthetic build failed:\n{stdout}\n{stderr}");

        var dllPath = Path.Combine(projDir, "bin", "Release", "net10.0", $"{assemblyName}.dll");
        Assert.That(File.Exists(dllPath), Is.True);
        return dllPath;
    }

    private static string CreateTempDir() =>
        Directory.CreateTempSubdirectory("subcore-def-case-").FullName;

    private static void CleanupDir(string dir)
    {
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
    }
}
