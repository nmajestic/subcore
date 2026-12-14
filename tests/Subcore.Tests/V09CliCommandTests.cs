using System.CommandLine;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Cli.Commands;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Index;

namespace Subcore.Tests;

[NonParallelizable]
public class V09CliCommandTests
{
    private static readonly byte[] ValidPngBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
    ];

    private string _temp = null!;
    private string? _origConfigHome;
    private string? _origCacheHome;

    [SetUp]
    public void SetUp()
    {
        _temp = Directory.CreateTempSubdirectory("subcore-v09-cli-").FullName;
        _origConfigHome = Environment.GetEnvironmentVariable("XDG_CONFIG_HOME");
        _origCacheHome = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");

        var home = Path.Combine(_temp, "home");
        Directory.CreateDirectory(home);
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", home);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", home);
    }

    [TearDown]
    public void TearDown()
    {
        Environment.SetEnvironmentVariable("XDG_CONFIG_HOME", _origConfigHome);
        Environment.SetEnvironmentVariable("XDG_CACHE_HOME", _origCacheHome);
        Directory.Delete(_temp, recursive: true);
    }

    [Test]
    public void End_to_end_new_lint_docs_publish_pipeline_succeeds()
    {
        var projectsDir = Path.Combine(_temp, "projects");
        Directory.CreateDirectory(projectsDir);

        var newRes = Invoke("new", "TestPipelineMod", "--template", "xml", "--author", "Tester", "--package-id", "tester.pipelinemod", "--dir", projectsDir, "--json");
        Assert.That(newRes.ExitCode, Is.EqualTo(0), newRes.StdOut + newRes.StdErr);

        var newJson = JsonDocument.Parse(newRes.StdOut).RootElement;
        var modRoot = newJson.GetProperty("mod_root").GetString()!;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(newJson.GetProperty("command").GetString(), Is.EqualTo("new"));
            Assert.That(newJson.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(newJson.GetProperty("package_id").GetString(), Is.EqualTo("tester.pipelinemod"));
            Assert.That(newJson.GetProperty("template").GetString(), Is.EqualTo("xml"));
            Assert.That(File.Exists(Path.Combine(modRoot, "About", "About.xml")), Is.True);
        }

        var lintRes = Invoke("lint", modRoot, "--json");
        Assert.That(lintRes.ExitCode, Is.EqualTo(0), lintRes.StdOut + lintRes.StdErr);
        var lintJson = JsonDocument.Parse(lintRes.StdOut).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(lintJson.GetProperty("command").GetString(), Is.EqualTo("lint"));
            Assert.That(lintJson.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(lintJson.GetProperty("error_count").GetInt32(), Is.EqualTo(0));
        }

        var docsRes = Invoke("docs", modRoot, "--check", "--json");
        Assert.That(docsRes.ExitCode, Is.EqualTo(0), docsRes.StdOut + docsRes.StdErr);
        var docsJson = JsonDocument.Parse(docsRes.StdOut).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(docsJson.GetProperty("command").GetString(), Is.EqualTo("docs"));
            Assert.That(docsJson.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(docsJson.GetProperty("pages_checked").GetInt32(), Is.GreaterThanOrEqualTo(2));
        }

        // Publish requires About/Preview.png unless RequirePreview=false.
        var missingPreviewRes = Invoke("publish", modRoot, "--bump", "patch", "--dry-run", "--json");
        Assert.That(missingPreviewRes.ExitCode, Is.Not.EqualTo(0));
        var missingPreviewJson = JsonDocument.Parse(missingPreviewRes.StdOut).RootElement;
        Assert.That(missingPreviewJson.GetProperty("ok").GetBoolean(), Is.False);

        File.WriteAllBytes(Path.Combine(modRoot, "About", "Preview.png"), ValidPngBytes);

        var pubRes = Invoke("publish", modRoot, "--bump", "patch", "--dry-run", "--json");
        Assert.That(pubRes.ExitCode, Is.EqualTo(0), pubRes.StdOut + pubRes.StdErr);
        var pubJson = JsonDocument.Parse(pubRes.StdOut).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(pubJson.GetProperty("command").GetString(), Is.EqualTo("publish"));
            Assert.That(pubJson.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(pubJson.GetProperty("old_version").GetString(), Is.EqualTo("0.1.0"));
            Assert.That(pubJson.GetProperty("new_version").GetString(), Is.EqualTo("0.1.1"));
        }
    }

    [Test]
    public void Lint_strict_and_area_filters_work_as_expected()
    {
        var modRoot = Path.Combine(_temp, "LintFilterMod");
        Directory.CreateDirectory(Path.Combine(modRoot, "About"));
        File.WriteAllText(Path.Combine(modRoot, "About", "About.xml"), """
            <ModMetaData>
              <name>Lint Filter Mod</name>
              <author>Tester</author>
              <packageId>tester.lintfilter</packageId>
              <supportedVersions><li>1.7</li></supportedVersions>
              <description>TODO: describe this mod.</description>
            </ModMetaData>
            """);

        var normalRes = Invoke("lint", modRoot, "--json");
        var normalJson = JsonDocument.Parse(normalRes.StdOut).RootElement;
        Assert.That(normalRes.ExitCode, Is.EqualTo(0), normalRes.StdOut);
        Assert.That(normalJson.GetProperty("warning_count").GetInt32(), Is.GreaterThan(0));

        var strictRes = Invoke("lint", modRoot, "--strict", "--json");
        var strictJson = JsonDocument.Parse(strictRes.StdOut).RootElement;
        Assert.That(strictRes.ExitCode, Is.Not.EqualTo(0));
        Assert.That(strictJson.GetProperty("ok").GetBoolean(), Is.False);

        var skipAboutRes = Invoke("lint", modRoot, "--skip", "about", "--strict", "--json");
        var skipAboutJson = JsonDocument.Parse(skipAboutRes.StdOut).RootElement;
        Assert.That(skipAboutRes.ExitCode, Is.EqualTo(0), skipAboutRes.StdOut);
        Assert.That(skipAboutJson.GetProperty("warning_count").GetInt32(), Is.EqualTo(0));
    }

    [Test]
    public void Adopt_handles_dry_run_unrecognized_items_and_docs_slug()
    {
        var modRoot = Path.Combine(_temp, "AdoptMod");
        Directory.CreateDirectory(Path.Combine(modRoot, "About"));
        File.WriteAllText(Path.Combine(modRoot, "About", "About.xml"), """
            <ModMetaData>
              <name>Adopt Mod</name>
              <author>Tester</author>
              <packageId>tester.adoptmod</packageId>
              <supportedVersions><li>1.6</li></supportedVersions>
              <description>Existing mod.</description>
            </ModMetaData>
            """);
        File.WriteAllText(Path.Combine(modRoot, "unrecognized.txt"), "keep me");

        var blockedRes = Invoke("adopt", modRoot, "--dry-run", "--json");
        Assert.That(blockedRes.ExitCode, Is.Not.EqualTo(0));
        var blockedJson = JsonDocument.Parse(blockedRes.StdOut).RootElement;
        Assert.That(blockedJson.GetProperty("ok").GetBoolean(), Is.False);
        Assert.That(blockedJson.GetProperty("unknown_top_level_items").EnumerateArray().Select(e => e.GetString()), Does.Contain("unrecognized.txt"));

        var dryAllowedRes = Invoke("adopt", modRoot, "--dry-run", "--allow-unrecognized", "--json");
        Assert.That(dryAllowedRes.ExitCode, Is.EqualTo(0), dryAllowedRes.StdOut);

        var applyRes = Invoke("adopt", modRoot, "--allow-unrecognized", "--docs-slug", "custom-adopt-slug", "--json");
        Assert.That(applyRes.ExitCode, Is.EqualTo(0), applyRes.StdOut + applyRes.StdErr);
        var applyJson = JsonDocument.Parse(applyRes.StdOut).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(applyJson.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(File.Exists(Path.Combine(modRoot, "LoadFolders.xml")), Is.True);
            Assert.That(File.ReadAllText(Path.Combine(modRoot, "subcore.json")), Does.Contain("custom-adopt-slug"));
        }
    }

    [Test]
    public void Diff_builds_code_defs_and_impact_work_in_json_mode()
    {
        var host = HostEnvironment.Current;
        SeedEmptyBuild(host, "1.7.1000-testA", "1.7.1000");
        SeedEmptyBuild(host, "1.7.2000-testB", "1.7.2000");

        var buildsRes = Invoke("diff", "builds", "--json");
        Assert.That(buildsRes.ExitCode, Is.EqualTo(0), buildsRes.StdOut);
        var buildsJson = JsonDocument.Parse(buildsRes.StdOut).RootElement;
        Assert.That(buildsJson.GetProperty("ok").GetBoolean(), Is.True);
        Assert.That(buildsJson.GetProperty("builds").GetArrayLength(), Is.EqualTo(2));

        var codeRes = Invoke("diff", "code", "1.7.1000-testA", "1.7.2000-testB", "--json");
        Assert.That(codeRes.ExitCode, Is.EqualTo(0), codeRes.StdOut + codeRes.StdErr);
        var codeJson = JsonDocument.Parse(codeRes.StdOut).RootElement;
        Assert.That(codeJson.GetProperty("ok").GetBoolean(), Is.True);
        Assert.That(codeJson.GetProperty("old_build_key").GetString(), Is.EqualTo("1.7.1000-testA"));
        Assert.That(codeJson.GetProperty("new_build_key").GetString(), Is.EqualTo("1.7.2000-testB"));

        var defsRes = Invoke("diff", "defs", "1.7.1000-testA", "1.7.2000-testB", "--json");
        Assert.That(defsRes.ExitCode, Is.EqualTo(0), defsRes.StdOut + defsRes.StdErr);
        var defsJson = JsonDocument.Parse(defsRes.StdOut).RootElement;
        Assert.That(defsJson.GetProperty("ok").GetBoolean(), Is.True);

        var modRoot = Path.Combine(_temp, "ImpactMod");
        Directory.CreateDirectory(Path.Combine(modRoot, "About"));
        File.WriteAllText(Path.Combine(modRoot, "About", "About.xml"), """
            <ModMetaData>
              <name>Impact Mod</name>
              <author>Tester</author>
              <packageId>tester.impact</packageId>
              <supportedVersions><li>1.7</li></supportedVersions>
              <description>Impact test mod.</description>
            </ModMetaData>
            """);

        var impactRes = Invoke("diff", "impact", "1.7.1000-testA", "1.7.2000-testB", modRoot, "--json");
        Assert.That(impactRes.ExitCode, Is.EqualTo(0), impactRes.StdOut + impactRes.StdErr);
        var impactJson = JsonDocument.Parse(impactRes.StdOut).RootElement;
        Assert.That(impactJson.GetProperty("ok").GetBoolean(), Is.True);
        Assert.That(impactJson.GetProperty("package_id").GetString(), Is.EqualTo("tester.impact"));

        var missingRes = Invoke("diff", "code", "does-not-exist-a", "does-not-exist-b", "--json");
        Assert.That(missingRes.ExitCode, Is.Not.EqualTo(0));
    }

    private static void SeedEmptyBuild(HostEnvironment host, string buildKey, string gameVersion)
    {
        var paths = BuildCache.ForBuild(host, buildKey);
        Directory.CreateDirectory(paths.Root);
        Directory.CreateDirectory(paths.SourceDir);
        Directory.CreateDirectory(paths.DefsSnapshotDir);

        using (var symDb = SymbolGraphSchema.Open(paths.SymbolsDb))
        {
            SymbolGraphSchema.Initialize(symDb);
        }

        using (var defDb = DefDatabaseSchema.Open(DefCachePaths.GameDefsDbPath(host, buildKey)))
        {
            DefDatabaseSchema.Initialize(defDb);
        }

        var manifest = new BuildManifest(
            BuildKey: buildKey,
            GameVersion: gameVersion,
            AssemblyVersion: gameVersion + ".0",
            SteamBuild: "0",
            GameDir: "/tmp/fake-rimworld",
            IndexedAt: DateTimeOffset.UtcNow,
            FullDecompileComplete: false,
            IlIndexSeconds: 0.1,
            DecompileSeconds: null,
            TypeCount: 0,
            MemberCount: 0,
            EdgeCount: 0,
            Assemblies: []);
        File.WriteAllText(paths.ManifestPath, JsonSerializer.Serialize(manifest));
    }

    private static (int ExitCode, string StdOut, string StdErr) Invoke(params string[] args)
    {
        var root = new RootCommand("Test root");
        var globalOptions = typeof(NewCommand).Assembly.GetType("Subcore.Cli.GlobalOptions")
            ?? throw new InvalidOperationException("Could not locate Subcore.Cli.GlobalOptions.");
        globalOptions.GetMethod("AddTo")!.Invoke(null, [root]);

        root.Subcommands.Add(DiffCommand.Create());
        root.Subcommands.Add(NewCommand.Create());
        root.Subcommands.Add(AdoptCommand.Create());
        root.Subcommands.Add(LintCommand.Create());
        root.Subcommands.Add(DocsCommand.Create());
        root.Subcommands.Add(PublishCommand.Create());

        var origOut = Console.Out;
        var origErr = Console.Error;
        using var outWriter = new StringWriter();
        using var errWriter = new StringWriter();
        Console.SetOut(outWriter);
        Console.SetError(errWriter);

        try
        {
            var parseResult = root.Parse(args);
            try
            {
                var exitCode = parseResult.Invoke(new InvocationConfiguration { EnableDefaultExceptionHandler = false });
                return (exitCode, outWriter.ToString(), errWriter.ToString());
            }
            catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
            {
                var errJson = JsonSerializer.Serialize(new { ok = false, error = ex.Message });
                return (1, outWriter.GetStringBuilder().Length > 0 ? outWriter.ToString() : errJson, errWriter.ToString());
            }
        }
        finally
        {
            Console.SetOut(origOut);
            Console.SetError(origErr);
        }
    }
}
