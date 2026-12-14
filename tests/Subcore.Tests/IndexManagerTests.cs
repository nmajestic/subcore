using System.Diagnostics;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Index;

namespace Subcore.Tests;

public class IndexManagerTests
{
    private string _rootTempDir = null!;
    private string _gameAsmV1 = null!;
    private string _gameAsmV2 = null!;
    private string _modAsmV1 = null!;
    private string _modAsmV2 = null!;
    private string _staleModAsm = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _rootTempDir = Directory.CreateTempSubdirectory("subcore-index-mgr-test-").FullName;

        _gameAsmV1 = CompileSyntheticAssembly(
            "Assembly-CSharp",
            "1.7.9833.26790",
            """
            namespace RimWorld.Fake;

            public class PawnTracker
            {
                public int Count { get; set; }

                public int ComputeScore(int bonus)
                {
                    return Count + bonus + 1;
                }
            }

            public class MapHelper
            {
                public string Name => "DefaultMap";
            }
            """);

        _gameAsmV2 = CompileSyntheticAssembly(
            "Assembly-CSharp",
            "1.7.9840.27000",
            """
            namespace RimWorld.Fake;

            public class PawnTracker
            {
                public int Count { get; set; }

                public int ComputeScore(int bonus)
                {
                    return Count + bonus + 2;
                }
            }

            public class MapHelper
            {
                public string Name => "UpdatedMap";
            }
            """);

        _modAsmV1 = CompileSyntheticAssembly(
            "SampleMod",
            "1.0.0.0",
            """
            namespace SampleMod;

            public class ModEntry
            {
                public string Label() => "v1";
            }
            """);

        _modAsmV2 = CompileSyntheticAssembly(
            "SampleMod",
            "1.0.1.0",
            """
            namespace SampleMod;

            public class ModEntry
            {
                public string Label() => "v2";
                public int Extra() => 42;
            }
            """);

        _staleModAsm = CompileSyntheticAssembly(
            "StaleOldMod",
            "1.0.0.0",
            """
            namespace StaleOldMod;

            public class LegacyClass
            {
                public void OldMethod() { }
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
    public void EnsureReady_auto_builds_index_and_on_demand_decompile_populates_source()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp, "1.7.5028 rev893", _gameAsmV1);
            var host = CreateHost(temp);
            var manager = new IndexManager(host, new SubcoreConfig(), new PathOverrides(GameDir: gameDir));

            Assert.That(manager.IsBuildIndexed(), Is.False);

            var handle = manager.EnsureReady();

            Assert.That(manager.IsBuildIndexed(), Is.True);
            Assert.That(File.Exists(handle.SymbolsDbPath), Is.True);
            Assert.That(handle.EnsureTypeDecompiled, Is.Not.Null);

            var buildPaths = BuildCache.ForBuild(host, handle.BuildKey);
            Assert.That(File.Exists(Path.Combine(buildPaths.DefsSnapshotDir, "Core", "About", "About.xml")), Is.True);
            Assert.That(File.Exists(Path.Combine(buildPaths.DefsSnapshotDir, "Core", "Defs", "Sample.xml")), Is.True);
            Assert.That(File.Exists(Path.Combine(buildPaths.DefsSnapshotDir, "Core", "Patches", "SamplePatch.xml")), Is.True);

            var typeId = FindTypeId(handle.SymbolsDbPath, "PawnTracker");
            Assert.That(GetSourceFile(handle.SymbolsDbPath, typeId), Is.Null);

            var relativeSource = handle.EnsureTypeDecompiled!(typeId);
            Assert.That(relativeSource, Is.Not.Null.And.Not.Empty);

            var fullSourcePath = Path.Combine(handle.SourceDir, relativeSource!.Replace('/', Path.DirectorySeparatorChar));
            Assert.That(File.Exists(fullSourcePath), Is.True);
            Assert.That(File.ReadAllText(fullSourcePath), Does.Contain("ComputeScore"));
            Assert.That(GetSourceFile(handle.SymbolsDbPath, typeId), Is.EqualTo(relativeSource));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Test]
    public void BuildIndex_handles_game_update_preserving_old_build_and_defs_snapshot()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp, "1.7.5028 rev893", _gameAsmV1);
            var host = CreateHost(temp);
            var manager = new IndexManager(host, new SubcoreConfig(), new PathOverrides(GameDir: gameDir));

            var build1 = manager.BuildIndex(fullDecompile: false);
            var oldDefsFile = Path.Combine(build1.Paths.DefsSnapshotDir, "Core", "Defs", "Sample.xml");
            Assert.That(File.ReadAllText(oldDefsFile), Does.Contain("OldDef"));

            // Simulate game update: bump Version.txt, Assembly-CSharp.dll, and Core Defs
            File.WriteAllText(Path.Combine(gameDir, "Version.txt"), "1.7.5035 rev900");
            File.Copy(_gameAsmV2, Path.Combine(gameDir, "Assembly-CSharp.dll"), overwrite: true);
            File.WriteAllText(Path.Combine(gameDir, "Data", "Core", "Defs", "Sample.xml"), "<Defs><ThingDef><defName>NewDef</defName></ThingDef></Defs>");

            var build2 = manager.BuildIndex(fullDecompile: false);

            Assert.That(build2.Manifest.BuildKey, Is.Not.EqualTo(build1.Manifest.BuildKey));
            Assert.That(File.Exists(build1.Paths.SymbolsDb), Is.True);
            Assert.That(File.Exists(build2.Paths.SymbolsDb), Is.True);
            Assert.That(File.ReadAllText(oldDefsFile), Does.Contain("OldDef"));
            Assert.That(File.ReadAllText(Path.Combine(build2.Paths.DefsSnapshotDir, "Core", "Defs", "Sample.xml")), Does.Contain("NewDef"));

            // Both builds remain queryable via EnsureReady(buildKey)
            var oldHandle = manager.EnsureReady(build1.Manifest.BuildKey);
            var newHandle = manager.EnsureReady(build2.Manifest.BuildKey);
            Assert.That(oldHandle.SymbolsDbPath, Is.EqualTo(build1.Paths.SymbolsDb));
            Assert.That(newHandle.SymbolsDbPath, Is.EqualTo(build2.Paths.SymbolsDb));
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Test]
    public async Task EnsureReady_serializes_concurrent_cold_builds_via_flock()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp, "1.7.5028 rev893", _gameAsmV1);
            var host = CreateHost(temp);

            var tasks = Enumerable.Range(0, 4)
                .Select(_ => Task.Run(() =>
                {
                    var manager = new IndexManager(host, new SubcoreConfig(), new PathOverrides(GameDir: gameDir));
                    return manager.EnsureReady();
                }))
                .ToArray();

            var handles = await Task.WhenAll(tasks);

            Assert.That(handles.Select(h => h.BuildKey).Distinct().Count(), Is.EqualTo(1));
            foreach (var handle in handles)
            {
                Assert.That(File.Exists(handle.SymbolsDbPath), Is.True);
                Assert.That(FindTypeId(handle.SymbolsDbPath, "PawnTracker"), Is.Not.Null);
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Test]
    public void ListBuilds_and_PruneBuilds_report_sizes_and_remove_old_builds_keeping_current()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp, "1.7.5028 rev893", _gameAsmV1);
            var host = CreateHost(temp);
            var manager = new IndexManager(host, new SubcoreConfig(), new PathOverrides(GameDir: gameDir));

            var build1 = manager.BuildIndex(fullDecompile: false);

            // Simulate two subsequent updates
            File.WriteAllText(Path.Combine(gameDir, "Version.txt"), "1.7.5035 rev900");
            File.Copy(_gameAsmV2, Path.Combine(gameDir, "Assembly-CSharp.dll"), overwrite: true);
            var build2 = manager.BuildIndex(fullDecompile: true);

            var listed = manager.ListBuilds();
            Assert.That(listed.Count, Is.EqualTo(2));
            Assert.That(listed[0].IsCurrentBuild, Is.True);
            Assert.That(listed[0].BuildKey, Is.EqualTo(build2.Manifest.BuildKey));
            Assert.That(listed[0].FullDecompileComplete, Is.True);
            Assert.That(listed[0].DiskBytes, Is.GreaterThan(0));
            Assert.That(listed[1].IsCurrentBuild, Is.False);
            Assert.That(listed[1].BuildKey, Is.EqualTo(build1.Manifest.BuildKey));
            Assert.That(listed[1].FullDecompileComplete, Is.False);

            var pruneResult = manager.PruneBuilds(keep: 1);
            Assert.That(pruneResult.RemovedBuildKeys, Is.EqualTo(new[] { build1.Manifest.BuildKey }));
            Assert.That(pruneResult.KeptBuildKeys, Is.EqualTo(new[] { build2.Manifest.BuildKey }));
            Assert.That(pruneResult.BytesFreed, Is.GreaterThan(0));
            Assert.That(Directory.Exists(build1.Paths.Root), Is.False);
            Assert.That(Directory.Exists(build2.Paths.Root), Is.True);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Test]
    public void ModAssemblyIndexer_indexes_1_7_loadfolders_skips_stale_versions_and_updates_incrementally()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp, "1.7.5028 rev893", _gameAsmV1);
            var projectsDir = Path.Combine(temp, "Projects");
            Directory.CreateDirectory(projectsDir);

            // Project mod with LoadFolders.xml (only 1.7 should be scanned, 1.6 must be skipped)
            var projModDir = Path.Combine(projectsDir, "SampleMod");
            WriteModAbout(projModDir, "author.samplemod", "Sample Mod");
            File.WriteAllText(
                Path.Combine(projModDir, "LoadFolders.xml"),
                """
                <loadFolders>
                  <v1.6>
                    <li>1.6</li>
                  </v1.6>
                  <v1.7>
                    <li>1.7</li>
                  </v1.7>
                </loadFolders>
                """);
            Directory.CreateDirectory(Path.Combine(projModDir, "1.6", "Assemblies"));
            File.Copy(_staleModAsm, Path.Combine(projModDir, "1.6", "Assemblies", "StaleOldMod.dll"));

            var activeDllPath = Path.Combine(projModDir, "1.7", "Assemblies", "SampleMod.dll");
            Directory.CreateDirectory(Path.GetDirectoryName(activeDllPath)!);
            File.Copy(_modAsmV1, activeDllPath);

            // Deployed duplicate in gameDir/Mods with same packageId should be deduplicated in favor of Projects
            var deployedDupDir = Path.Combine(gameDir, "Mods", "SampleMod");
            WriteModAbout(deployedDupDir, "author.samplemod", "Sample Mod");
            Directory.CreateDirectory(Path.Combine(deployedDupDir, "1.7", "Assemblies"));
            File.Copy(_modAsmV2, Path.Combine(deployedDupDir, "1.7", "Assemblies", "SampleMod.dll"));

            var host = CreateHost(temp);

            // 1. Initial index
            var first = ModAssemblyIndexer.IndexMods(host, gameDir, projectsDir);
            Assert.That(first.ModsScanned, Is.EqualTo(1));
            Assert.That(first.AssembliesTotal, Is.EqualTo(1));
            Assert.That(first.AssembliesIndexed, Is.EqualTo(1));
            Assert.That(first.AssembliesSkipped, Is.EqualTo(0));
            Assert.That(first.AssembliesRemoved, Is.EqualTo(0));

            var modsDb = BuildCache.ModsSymbolsDbPath(host);
            Assert.That(TypeExists(modsDb, "ModEntry"), Is.True);
            Assert.That(TypeExists(modsDb, "LegacyClass"), Is.False);
            Assert.That(MemberExists(modsDb, "Extra"), Is.False);

            // 2. Unchanged re-index -> skipped
            var second = ModAssemblyIndexer.IndexMods(host, gameDir, projectsDir);
            Assert.That(second.AssembliesIndexed, Is.EqualTo(0));
            Assert.That(second.AssembliesSkipped, Is.EqualTo(1));
            Assert.That(second.AssembliesRemoved, Is.EqualTo(0));

            // 3. Updated DLL -> re-indexed with new member
            File.Copy(_modAsmV2, activeDllPath, overwrite: true);
            var third = ModAssemblyIndexer.IndexMods(host, gameDir, projectsDir);
            Assert.That(third.AssembliesIndexed, Is.EqualTo(1));
            Assert.That(third.AssembliesSkipped, Is.EqualTo(0));
            Assert.That(MemberExists(modsDb, "Extra"), Is.True);

            // 4. Removed DLL -> deleted from mods-symbols.db
            File.Delete(activeDllPath);
            var fourth = ModAssemblyIndexer.IndexMods(host, gameDir, projectsDir);
            Assert.That(fourth.AssembliesTotal, Is.EqualTo(0));
            Assert.That(fourth.AssembliesRemoved, Is.EqualTo(1));
            Assert.That(TypeExists(modsDb, "ModEntry"), Is.False);
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    [Test]
    public void Cli_index_command_builds_reports_status_and_prunes_with_json_output()
    {
        var temp = CreateTempDir();
        try
        {
            var gameDir = CreateFakeGameInstall(temp, "1.7.5028 rev893", _gameAsmV1);

            var (buildCode, buildOutput) = Cli.Run(temp, "index", "--lazy", "--game-dir", gameDir, "--json");
            Assert.That(buildCode, Is.EqualTo(0), buildOutput);

            using (var buildJson = JsonDocument.Parse(buildOutput))
            {
                var root = buildJson.RootElement;
                Assert.That(root.GetProperty("command").GetString(), Is.EqualTo("index"));
                Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
                Assert.That(root.GetProperty("rebuilt").GetBoolean(), Is.True);
                Assert.That(root.GetProperty("manifest").GetProperty("full_decompile_complete").GetBoolean(), Is.False);
            }

            // Simulate update so there are 2 builds to test --status and --prune
            File.WriteAllText(Path.Combine(gameDir, "Version.txt"), "1.7.5035 rev900");
            File.Copy(_gameAsmV2, Path.Combine(gameDir, "Assembly-CSharp.dll"), overwrite: true);
            var (build2Code, build2Output) = Cli.Run(temp, "index", "--lazy", "--game-dir", gameDir, "--json");
            Assert.That(build2Code, Is.EqualTo(0), build2Output);

            var (statusCode, statusOutput) = Cli.Run(temp, "index", "--status", "--game-dir", gameDir, "--json");
            Assert.That(statusCode, Is.EqualTo(0), statusOutput);

            using (var statusJson = JsonDocument.Parse(statusOutput))
            {
                var builds = statusJson.RootElement.GetProperty("builds");
                Assert.That(builds.GetArrayLength(), Is.EqualTo(2));
                Assert.That(builds[0].GetProperty("is_current_build").GetBoolean(), Is.True);
            }

            var (pruneCode, pruneOutput) = Cli.Run(temp, "index", "--prune", "--keep", "1", "--game-dir", gameDir, "--json");
            Assert.That(pruneCode, Is.EqualTo(0), pruneOutput);

            using (var pruneJson = JsonDocument.Parse(pruneOutput))
            {
                var root = pruneJson.RootElement;
                Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
                Assert.That(root.GetProperty("removed_build_keys").GetArrayLength(), Is.EqualTo(1));
                Assert.That(root.GetProperty("kept_build_keys").GetArrayLength(), Is.EqualTo(1));
            }
        }
        finally
        {
            Directory.Delete(temp, recursive: true);
        }
    }

    private string CompileSyntheticAssembly(string assemblyName, string assemblyVersion, string sourceCode)
    {
        var projDir = Path.Combine(_rootTempDir, $"{assemblyName}_{assemblyVersion.Replace('.', '_')}");
        Directory.CreateDirectory(projDir);

        File.WriteAllText(
            Path.Combine(projDir, $"{assemblyName}.csproj"),
            $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <AssemblyName>{assemblyName}</AssemblyName>
                <AssemblyVersion>{assemblyVersion}</AssemblyVersion>
                <FileVersion>{assemblyVersion}</FileVersion>
                <ImplicitUsings>enable</ImplicitUsings>
                <Nullable>enable</Nullable>
              </PropertyGroup>
            </Project>
            """);

        File.WriteAllText(Path.Combine(projDir, "Types.cs"), sourceCode);

        var psi = new ProcessStartInfo("dotnet", "build -c Release --nologo -v quiet")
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
        Directory.CreateTempSubdirectory("subcore-idx-case-").FullName;

    private static HostEnvironment CreateHost(string tempRoot) =>
        new(tempRoot, name => name is "XDG_CACHE_HOME" or "XDG_CONFIG_HOME" or "XDG_RUNTIME_DIR" ? tempRoot : null);

    private static string CreateFakeGameInstall(string tempRoot, string version, string assemblyCSharpSource)
    {
        var gameDir = Path.Combine(tempRoot, "game");
        Directory.CreateDirectory(Path.Combine(gameDir, "Data", "Core", "About"));
        Directory.CreateDirectory(Path.Combine(gameDir, "Data", "Core", "Defs"));
        Directory.CreateDirectory(Path.Combine(gameDir, "Data", "Core", "Patches"));

        File.WriteAllText(Path.Combine(gameDir, "Version.txt"), version);
        File.Copy(assemblyCSharpSource, Path.Combine(gameDir, "Assembly-CSharp.dll"), overwrite: true);
        File.WriteAllText(
            Path.Combine(gameDir, "Data", "Core", "About", "About.xml"),
            "<ModMetaData><packageId>Ludeon.RimWorld</packageId><name>Core</name></ModMetaData>");
        File.WriteAllText(
            Path.Combine(gameDir, "Data", "Core", "Defs", "Sample.xml"),
            "<Defs><ThingDef><defName>OldDef</defName></ThingDef></Defs>");
        File.WriteAllText(
            Path.Combine(gameDir, "Data", "Core", "Patches", "SamplePatch.xml"),
            "<Patch><Operation Class=\"PatchOperationAdd\" /></Patch>");

        return gameDir;
    }

    private static void WriteModAbout(string modDir, string packageId, string name)
    {
        var aboutDir = Path.Combine(modDir, "About");
        Directory.CreateDirectory(aboutDir);
        File.WriteAllText(
            Path.Combine(aboutDir, "About.xml"),
            $"""
            <ModMetaData>
              <packageId>{packageId}</packageId>
              <name>{name}</name>
              <supportedVersions><li>1.7</li></supportedVersions>
            </ModMetaData>
            """);
    }

    private static string FindTypeId(string dbPath, string typeName)
    {
        using var db = SymbolGraphSchema.Open(dbPath, readOnly: true);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT id FROM types WHERE name = $name LIMIT 1;";
        cmd.Parameters.AddWithValue("$name", typeName);
        var result = cmd.ExecuteScalar() as string;
        Assert.That(result, Is.Not.Null, $"Type '{typeName}' was not found in {dbPath}");
        return result!;
    }

    private static string? GetSourceFile(string dbPath, string typeId)
    {
        using var db = SymbolGraphSchema.Open(dbPath, readOnly: true);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT source_file FROM types WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", typeId);
        var val = cmd.ExecuteScalar();
        return val is DBNull ? null : val as string;
    }

    private static bool TypeExists(string dbPath, string typeName)
    {
        using var db = SymbolGraphSchema.Open(dbPath, readOnly: true);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM types WHERE name = $name;";
        cmd.Parameters.AddWithValue("$name", typeName);
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    }

    private static bool MemberExists(string dbPath, string memberName)
    {
        using var db = SymbolGraphSchema.Open(dbPath, readOnly: true);
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM members WHERE name = $name;";
        cmd.Parameters.AddWithValue("$name", memberName);
        return Convert.ToInt32(cmd.ExecuteScalar()) > 0;
    }
}
