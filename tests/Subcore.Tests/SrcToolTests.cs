using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Index;
using Subcore.Core.Launch;
using Subcore.Mcp;
using Subcore.Mcp.Tools;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
public class SrcToolTests
{
    private string _rootTempDir = null!;
    private string _syntheticAsmPath = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _rootTempDir = Directory.CreateTempSubdirectory("subcore-src-tool-test-").FullName;
        _syntheticAsmPath = CompileSyntheticAssembly(
            "Assembly-CSharp",
            "1.7.9900.1",
            """
            namespace Verse
            {
                public interface IExposable
                {
                    void ExposeData();
                }

                public class ThingDef
                {
                    public string defName = "Default";
                }

                public class ThingComp
                {
                    public virtual void CompTick() { }
                }

                public class CompCustom : ThingComp, IExposable
                {
                    public int counter;

                    public override void CompTick()
                    {
                        counter++;
                    }

                    public void ExposeData()
                    {
                        counter = 0;
                    }
                }

                public class Pawn : IExposable
                {
                    public ThingDef? def;
                    private readonly CompCustom _comp = new();

                    public void Tick()
                    {
                        _comp.CompTick();
                    }

                    public string ReadDefName()
                    {
                        return def?.defName ?? string.Empty;
                    }

                    public void ExposeData()
                    {
                        _comp.ExposeData();
                    }
                }
            }

            namespace RimWorld
            {
                public class StorytellerComp_RandomMain
                {
                    public void NotifyPawn(Verse.Pawn pawn)
                    {
                        pawn.Tick();
                    }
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
    public void Cli_src_subcommands_auto_index_and_answer_all_eight_actions()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp);
            var home = Path.Combine(temp, "home");
            Directory.CreateDirectory(home);

            var findJson = RunCliJson(home, "src", "find", "Pawn", "--game-dir", gameDir, "--json");
            Assert.That(findJson.GetProperty("ok").GetBoolean(), Is.True, findJson.ToString());
            Assert.That(findJson.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("Verse.Pawn")), Is.True);

            var typeText = Cli.Run(home, "src", "type", "Verse.Pawn", "--game-dir", gameDir);
            Assert.That(typeText.ExitCode, Is.EqualTo(0), typeText.Output);
            Assert.That(typeText.Output, Does.Contain("Verse.Pawn"));
            Assert.That(typeText.Output, Does.Contain("Tick()"));

            var callersJson = RunCliJson(home, "src", "callers", "Verse.Pawn.Tick", "--game-dir", gameDir, "--json");
            Assert.That(callersJson.GetProperty("ok").GetBoolean(), Is.True, callersJson.ToString());
            Assert.That(callersJson.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("NotifyPawn")), Is.True);

            var calleesJson = RunCliJson(home, "src", "callees", "Verse.Pawn.Tick", "--game-dir", gameDir, "--json");
            Assert.That(calleesJson.GetProperty("ok").GetBoolean(), Is.True, calleesJson.ToString());
            Assert.That(calleesJson.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("CompTick")), Is.True);

            var refsJson = RunCliJson(home, "src", "refs", "Verse.CompCustom.counter", "--game-dir", gameDir, "--json");
            Assert.That(refsJson.GetProperty("ok").GetBoolean(), Is.True, refsJson.ToString());
            Assert.That(refsJson.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("CompTick")), Is.True);

            var overridesJson = RunCliJson(home, "src", "overrides", "Verse.ThingComp.CompTick", "--game-dir", gameDir, "--json");
            Assert.That(overridesJson.GetProperty("ok").GetBoolean(), Is.True, overridesJson.ToString());
            Assert.That(overridesJson.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("CompCustom.CompTick")), Is.True);

            var subtypesJson = RunCliJson(home, "src", "subtypes", "Verse.ThingComp", "--game-dir", gameDir, "--json");
            Assert.That(subtypesJson.GetProperty("ok").GetBoolean(), Is.True, subtypesJson.ToString());
            Assert.That(subtypesJson.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("Verse.CompCustom")), Is.True);

            var sourceText = Cli.Run(home, "src", "source", "Verse.Pawn.Tick", "--game-dir", gameDir);
            Assert.That(sourceText.ExitCode, Is.EqualTo(0), sourceText.Output);
            Assert.That(sourceText.Output, Does.Contain("CompTick()"));

            var sourceRangeJson = RunCliJson(home, "src", "source", "Verse.Pawn", "--whole-type", "--lines", "1:15", "--game-dir", gameDir, "--json");
            Assert.That(sourceRangeJson.GetProperty("ok").GetBoolean(), Is.True, sourceRangeJson.ToString());
            Assert.That(sourceRangeJson.GetProperty("source").GetProperty("start_line").GetInt32(), Is.EqualTo(1));
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    [Test]
    public async Task Mcp_src_tool_runs_all_actions_and_enforces_whole_type_guard()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp);
            await using var client = await ConnectMcpAsync(temp, gameDir);

            var find = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "find",
                ["target"] = "StorytellerComp",
                ["namespace_filter"] = "RimWorld",
            });
            Assert.That(find.GetProperty("ok").GetBoolean(), Is.True, find.ToString());
            Assert.That(find.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("StorytellerComp_RandomMain")), Is.True);

            var type = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "type",
                ["target"] = "Verse.Pawn",
            });
            Assert.That(type.GetProperty("ok").GetBoolean(), Is.True, type.ToString());
            Assert.That(type.GetProperty("full_name").GetString(), Is.EqualTo("Verse.Pawn"));

            var callers = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "callers",
                ["target"] = "Verse.Pawn.Tick",
            });
            Assert.That(callers.GetProperty("ok").GetBoolean(), Is.True, callers.ToString());
            Assert.That(callers.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("NotifyPawn")), Is.True);

            var callees = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "callees",
                ["target"] = "Verse.Pawn.Tick",
            });
            Assert.That(callees.GetProperty("ok").GetBoolean(), Is.True, callees.ToString());
            Assert.That(callees.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("CompTick")), Is.True);

            var refs = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "refs",
                ["target"] = "Verse.CompCustom.counter",
            });
            Assert.That(refs.GetProperty("ok").GetBoolean(), Is.True, refs.ToString());
            Assert.That(refs.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("ExposeData")), Is.True);

            var overrides = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "overrides",
                ["target"] = "Verse.IExposable.ExposeData",
            });
            Assert.That(overrides.GetProperty("ok").GetBoolean(), Is.True, overrides.ToString());
            Assert.That(overrides.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("Pawn.ExposeData")), Is.True);

            var subtypes = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "subtypes",
                ["target"] = "Verse.IExposable",
            });
            Assert.That(subtypes.GetProperty("ok").GetBoolean(), Is.True, subtypes.ToString());
            Assert.That(subtypes.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("Verse.Pawn")), Is.True);

            var bareTypeSource = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "source",
                ["target"] = "Verse.Pawn",
            });
            AssertSingleLineSourceError(bareTypeSource);

            var memberSource = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "source",
                ["target"] = "Verse.Pawn.Tick",
            });
            Assert.That(memberSource.GetProperty("ok").GetBoolean(), Is.True, memberSource.ToString());
            Assert.That(memberSource.GetProperty("code").GetString(), Does.Contain("CompTick()"));

            var bogusAction = await CallJsonAsync(client, "subcore_src", new Dictionary<string, object?>
            {
                ["action"] = "invalid_action",
                ["target"] = "Verse.Pawn",
            });
            AssertSingleLineSourceError(bogusAction);
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    [Test]
    public async Task Mcp_src_tool_returns_async_op_id_when_cold_index_exceeds_inline_wait()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp);
            var host = new HostEnvironment(
                temp,
                name => name is "XDG_CACHE_HOME" or "XDG_CONFIG_HOME" or "XDG_RUNTIME_DIR" ? temp : null);

            var realManager = new IndexManager(host, new SubcoreConfig(), new PathOverrides(GameDir: gameDir));
            using var slowProvider = new SlowFakeIndexProvider(realManager);
            var sessionStore = new RuntimeSessionStore(host);
            using var ops = new BackgroundOperations(host, sessionStore, slowProvider);
            var srcTool = new SrcTool(slowProvider, ops);
            var statusTool = new StatusTool(host, sessionStore, ops);

            var initialJson = await srcTool.Src("find", "Pawn");

            using var initialDoc = JsonDocument.Parse(initialJson);
            var initial = initialDoc.RootElement;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(slowProvider.IsBuildIndexed(), Is.False, "Should return async op_id before slow indexing finishes.");
                Assert.That(initial.GetProperty("ok").GetBoolean(), Is.True, initialJson);
                Assert.That(initial.GetProperty("done").GetBoolean(), Is.False, initialJson);
                Assert.That(initial.GetProperty("state").GetString(), Is.EqualTo(OperationStates.Indexing), initialJson);
            }

            var opId = initial.GetProperty("op_id").GetString();
            Assert.That(opId, Does.StartWith("op_"));

            slowProvider.Release();
            var statusJson = await statusTool.Status(op_id: opId, wait_seconds: 15);
            using var statusDoc = JsonDocument.Parse(statusJson);
            var status = statusDoc.RootElement;
            using (Assert.EnterMultipleScope())
            {
                Assert.That(status.GetProperty("ok").GetBoolean(), Is.True, statusJson);
                Assert.That(status.GetProperty("done").GetBoolean(), Is.True, statusJson);
                Assert.That(status.GetProperty("state").GetString(), Is.EqualTo(OperationStates.Ready), statusJson);
            }

            var retryJson = await srcTool.Src("find", "Pawn");
            using var retryDoc = JsonDocument.Parse(retryJson);
            var retry = retryDoc.RootElement;
            Assert.That(retry.GetProperty("ok").GetBoolean(), Is.True, retryJson);
            Assert.That(retry.GetProperty("results").EnumerateArray().Any(e => e.GetString()!.Contains("Verse.Pawn")), Is.True, retryJson);
        }
        finally
        {
            CleanupDir(temp);
        }
    }

    private sealed class SlowFakeIndexProvider(IndexManager inner) : ISourceIndexProvider, IDisposable
    {
        private readonly ManualResetEventSlim _releaseGate = new(false);
        private volatile bool _ready;

        public void Release() => _releaseGate.Set();

        public bool IsBuildIndexed(string? buildKey = null) => _ready;

        public SourceIndexHandle EnsureReady(
            string? buildKey = null,
            bool includeMods = false,
            CancellationToken cancellationToken = default)
        {
            if (!_ready)
            {
                _releaseGate.Wait(TimeSpan.FromSeconds(15), cancellationToken);
                _ready = true;
            }

            return inner.EnsureReady(buildKey, includeMods, cancellationToken);
        }

        public void Dispose()
        {
            _releaseGate.Set();
            _releaseGate.Dispose();
        }
    }

    private string CreateFakeGameInstall(string tempRoot)
    {
        var gameDir = Path.Combine(tempRoot, "game");
        Directory.CreateDirectory(Path.Combine(gameDir, "Data", "Core", "About"));
        Directory.CreateDirectory(Path.Combine(gameDir, "Mods"));

        File.WriteAllText(Path.Combine(gameDir, "Version.txt"), "1.7.9900 rev1");
        File.Copy(_syntheticAsmPath, Path.Combine(gameDir, "Assembly-CSharp.dll"), overwrite: true);
        File.WriteAllText(
            Path.Combine(gameDir, "Data", "Core", "About", "About.xml"),
            "<ModMetaData><packageId>Ludeon.RimWorld</packageId><name>Core</name></ModMetaData>");
        return gameDir;
    }

    private static void AssertSingleLineSourceError(JsonElement root)
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.False, root.ToString());
            var error = root.GetProperty("error").GetString() ?? "";
            Assert.That(error, Is.Not.Empty);
            Assert.That(error, Does.Not.Contain("\n"));
            Assert.That(error, Does.Not.Contain("\r"));
            Assert.That(root.GetProperty("hint").GetString(), Does.Contain("source"));
        }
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
            Name = "subcore-src-test",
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
        Directory.CreateTempSubdirectory("subcore-src-case-").FullName;

    private static void CleanupDir(string dir)
    {
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
    }
}
