using System.Diagnostics;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Link;
using Subcore.Core.Scaffold;

namespace Subcore.Tests;

public class T3PresetTests
{
    private static readonly HashSet<string> ValidIcons =
    [
        "play", "test", "lint", "configure", "build", "debug",
    ];

    private string _tempDir = null!;

    [SetUp]
    public void SetUp() =>
        _tempDir = Directory.CreateTempSubdirectory("subcore-t3-preset-test-").FullName;

    [TearDown]
    public void TearDown() => DeleteDirectoryForce(_tempDir);

    [Test]
    public void Defaults_do_not_create_t3_json_for_new_adopt_or_agents()
    {
        var newDir = Path.Combine(_tempDir, "NewMod");
        var scaffoldResult = ModScaffoldGenerator.Generate(new ModScaffoldRequest(
            OutputDir: newDir,
            Name: "Default Mod",
            Author: "Author",
            PackageId: "author.defaultmod",
            Template: ModTemplateKind.Xml,
            InitGit: false));

        Assert.That(scaffoldResult.Ok, Is.True, scaffoldResult.Error);
        Assert.That(File.Exists(Path.Combine(newDir, "t3.json")), Is.False);
        Assert.That(scaffoldResult.CreatedFiles, Does.Not.Contain("t3.json"));

        var agentsInit = AgentsFileGenerator.Init(new AgentsRequest(TargetDir: newDir, Overwrite: true));
        Assert.That(agentsInit.Ok, Is.True, agentsInit.Error);
        Assert.That(File.Exists(Path.Combine(newDir, "t3.json")), Is.False);

        var agentsSync = AgentsFileGenerator.Sync(new AgentsRequest(TargetDir: newDir));
        Assert.That(agentsSync.Ok, Is.True, agentsSync.Error);
        Assert.That(File.Exists(Path.Combine(newDir, "t3.json")), Is.False);

        var adoptDir = CreateMinimalAdoptableMod("AdoptDefault");
        var adoptResult = ModAdoptService.Adopt(new ModAdoptRequest(
            RepoRoot: adoptDir,
            DryRun: false,
            Confirm: true));

        Assert.That(adoptResult.Ok, Is.True, adoptResult.Error);
        Assert.That(File.Exists(Path.Combine(adoptDir, "t3.json")), Is.False);
        Assert.That(adoptResult.RegeneratedFiles, Does.Not.Contain("t3.json"));
    }

    [Test]
    public void Opt_in_t3_creates_valid_v0_1_16_schema_for_new_adopt_and_agents()
    {
        var newDir = Path.Combine(_tempDir, "NewT3Mod");
        var scaffoldResult = ModScaffoldGenerator.Generate(new ModScaffoldRequest(
            OutputDir: newDir,
            Name: "T3 Mod",
            Author: "Author",
            PackageId: "author.t3mod",
            Template: ModTemplateKind.CSharp,
            InitGit: false,
            T3: true));

        Assert.That(scaffoldResult.Ok, Is.True, scaffoldResult.Error);
        Assert.That(scaffoldResult.CreatedFiles, Does.Contain("t3.json"));
        AssertValidPresetSchema(Path.Combine(newDir, "t3.json"));

        var adoptDir = CreateMinimalAdoptableMod("AdoptT3");
        var adoptResult = ModAdoptService.Adopt(new ModAdoptRequest(
            RepoRoot: adoptDir,
            DryRun: false,
            Confirm: true,
            T3: true));

        Assert.That(adoptResult.Ok, Is.True, adoptResult.Error);
        Assert.That(adoptResult.RegeneratedFiles, Does.Contain("t3.json"));
        AssertValidPresetSchema(Path.Combine(adoptDir, "t3.json"));

        var agentsDir = Path.Combine(_tempDir, "AgentsT3Mod");
        ModScaffoldGenerator.Generate(new ModScaffoldRequest(
            OutputDir: agentsDir,
            Name: "Agents T3 Mod",
            Author: "Author",
            PackageId: "author.agentst3mod",
            Template: ModTemplateKind.Harmony,
            InitGit: false));
        Assert.That(File.Exists(Path.Combine(agentsDir, "t3.json")), Is.False);

        var agentsResult = AgentsFileGenerator.Init(new AgentsRequest(TargetDir: agentsDir, T3: true));
        Assert.That(agentsResult.Ok, Is.True, agentsResult.Error);
        Assert.That(agentsResult.Changed, Is.True);
        AssertValidPresetSchema(Path.Combine(agentsDir, "t3.json"));
    }

    [Test]
    public void Non_destructive_merge_preserves_custom_top_level_keys_and_scripts()
    {
        var repoDir = Path.Combine(_tempDir, "MergeMod");
        Directory.CreateDirectory(repoDir);
        var t3Path = Path.Combine(repoDir, "t3.json");

        var existingJson = """
            {
              "iconPath": "About/ModIcon.png",
              "defaultThreadEnvMode": "local",
              "worktreeSubmodules": "recursive",
              "customUserKey": { "nested": true },
              "scripts": [
                {
                  "name": "Build & Check",
                  "command": "subcore check --strict",
                  "icon": "lint",
                  "runOnWorktreeCreate": true
                },
                {
                  "name": "Custom Script",
                  "command": "echo custom",
                  "icon": "configure"
                }
              ]
            }
            """;
        File.WriteAllText(t3Path, existingJson);

        var result = T3PresetGenerator.Apply(repoDir, overwrite: false);
        Assert.That(result.Created, Is.False);
        Assert.That(result.Updated, Is.True);
        Assert.That(result.Changed, Is.True);

        var doc = JsonNode.Parse(File.ReadAllText(t3Path))!.AsObject();
        Assert.That(doc["$schema"]?.GetValue<string>(), Is.EqualTo(T3PresetGenerator.SchemaUrl));
        Assert.That(doc["iconPath"]?.GetValue<string>(), Is.EqualTo("About/ModIcon.png"));
        Assert.That(doc["defaultThreadEnvMode"]?.GetValue<string>(), Is.EqualTo("local"));
        Assert.That(doc["worktreeSubmodules"]?.GetValue<string>(), Is.EqualTo("recursive"));
        Assert.That(doc["customUserKey"]?["nested"]?.GetValue<bool>(), Is.True);

        var scripts = doc["scripts"]!.AsArray();
        Assert.That(scripts.Count, Is.EqualTo(5));

        var buildScript = scripts[0]!.AsObject();
        Assert.That(buildScript["name"]?.GetValue<string>(), Is.EqualTo("Build & Check"));
        Assert.That(buildScript["command"]?.GetValue<string>(), Is.EqualTo("subcore check --strict"));
        Assert.That(buildScript["icon"]?.GetValue<string>(), Is.EqualTo("lint"));
        Assert.That(buildScript["runOnWorktreeCreate"]?.GetValue<bool>(), Is.True);

        var customScript = scripts[1]!.AsObject();
        Assert.That(customScript["name"]?.GetValue<string>(), Is.EqualTo("Custom Script"));
        Assert.That(customScript["command"]?.GetValue<string>(), Is.EqualTo("echo custom"));

        var names = scripts.Select(s => s!.AsObject()["name"]!.GetValue<string>()).ToList();
        Assert.That(names, Does.Contain("Deploy & Launch"));
        Assert.That(names, Does.Contain("Run Scenarios"));
        Assert.That(names, Does.Contain("Hot Reload"));
    }

    [Test]
    public void Non_destructive_noop_merge_preserves_custom_formatting_byte_for_byte()
    {
        var repoDir = Path.Combine(_tempDir, "NoopFormatMod");
        Directory.CreateDirectory(repoDir);
        var t3Path = Path.Combine(repoDir, "t3.json");

        // 4-space indented JSON with CRLF and all required keys + 4 preset scripts.
        const string customFormattedJson =
            "{\r\n" +
            "    \"$schema\": \"https://t3.codes/schema/t3.json\",\r\n" +
            "    \"defaultThreadEnvMode\": \"local\",\r\n" +
            "    \"scripts\": [\r\n" +
            "        { \"name\": \"Build & Check\", \"command\": \"subcore check\", \"icon\": \"build\" },\r\n" +
            "        { \"name\": \"Deploy & Launch\", \"command\": \"subcore deploy --launch\", \"icon\": \"play\" },\r\n" +
            "        { \"name\": \"Run Scenarios\", \"command\": \"subcore scenario run\", \"icon\": \"test\" },\r\n" +
            "        { \"name\": \"Hot Reload\", \"command\": \"subcore deploy --watch --hot-reload\", \"icon\": \"debug\" }\r\n" +
            "    ]\r\n" +
            "}\r\n";
        var originalBytes = System.Text.Encoding.UTF8.GetBytes(customFormattedJson);
        File.WriteAllBytes(t3Path, originalBytes);

        var plan = T3PresetGenerator.ValidateOrPlan(repoDir, overwrite: false);
        Assert.That(plan.Created, Is.False);
        Assert.That(plan.Updated, Is.False);
        Assert.That(plan.Changed, Is.False);

        var result = T3PresetGenerator.Apply(repoDir, overwrite: false);
        Assert.That(result.Created, Is.False);
        Assert.That(result.Updated, Is.False);
        Assert.That(result.Changed, Is.False);
        Assert.That(File.ReadAllBytes(t3Path), Is.EqualTo(originalBytes));
    }

    [Test]
    public void Overwrite_replaces_existing_and_malformed_t3_json()
    {
        var repoDir = Path.Combine(_tempDir, "OverwriteMod");
        Directory.CreateDirectory(repoDir);
        var t3Path = Path.Combine(repoDir, "t3.json");

        File.WriteAllText(t3Path, "{ not valid json");

        Assert.Throws<SubcoreException>(() => T3PresetGenerator.Apply(repoDir, overwrite: false));

        var result = T3PresetGenerator.Apply(repoDir, overwrite: true);
        Assert.That(result.Changed, Is.True);
        Assert.That(result.Updated, Is.True);
        AssertValidPresetSchema(t3Path);
    }

    [TestCase(ModTemplateKind.Xml)]
    [TestCase(ModTemplateKind.CSharp)]
    [TestCase(ModTemplateKind.Harmony)]
    public void Agents_md_stays_under_3200_bytes_with_t3_enabled(ModTemplateKind template)
    {
        var modDir = Path.Combine(_tempDir, $"Budget-{template}");
        var scaffold = ModScaffoldGenerator.Generate(new ModScaffoldRequest(
            OutputDir: modDir,
            Name: $"Budget {template} Mod",
            Author: "Author",
            PackageId: $"author.budget{template.ToString().ToLowerInvariant()}",
            Template: template,
            InitGit: false,
            T3: true));

        Assert.That(scaffold.Ok, Is.True, scaffold.Error);

        var agentsResult = AgentsFileGenerator.Sync(new AgentsRequest(TargetDir: modDir, T3: true));
        Assert.That(agentsResult.Ok, Is.True, agentsResult.Error);
        Assert.That(agentsResult.ManagedByteCount, Is.LessThan(3200));
        Assert.That(agentsResult.TotalByteCount, Is.LessThan(3200));
    }

    [Test]
    public void Visual_capture_service_allocates_absolute_png_paths()
    {
        var host = new HostEnvironment(_tempDir, _ => null);
        var service = new VisualCaptureService(host);

        var path = service.AllocateCapturePath("screen");

        Assert.That(Path.IsPathFullyQualified(path), Is.True);
        Assert.That(path, Does.EndWith(".png"));
    }

    [Test]
    public void Adopt_with_t3_validates_malformed_t3_json_before_mutating_and_reports_in_dry_run()
    {
        var malformedDir = CreateMinimalAdoptableMod("AdoptMalformedT3", include17: false);
        File.WriteAllText(Path.Combine(malformedDir, "build.cs"), "// legacy build");
        var aboutPath = Path.Combine(malformedDir, "About", "About.xml");
        var originalAbout = File.ReadAllText(aboutPath);
        File.WriteAllText(Path.Combine(malformedDir, "t3.json"), "{ malformed json");
        InitGitRepo(malformedDir);

        var failResult = ModAdoptService.Adopt(new ModAdoptRequest(
            RepoRoot: malformedDir,
            DryRun: false,
            Confirm: true,
            T3: true));

        Assert.That(failResult.Ok, Is.False);
        Assert.That(failResult.Error, Does.Contain("malformed JSON"));
        Assert.That(RunGit(malformedDir, "branch", "--show-current"), Is.EqualTo("main"));
        Assert.That(RunGit(malformedDir, "branch", "--list", "subcore/adopt"), Is.Empty);
        Assert.That(File.Exists(Path.Combine(malformedDir, "build.cs")), Is.True);
        Assert.That(File.ReadAllText(aboutPath), Is.EqualTo(originalAbout));

        var dryRunDir = CreateMinimalAdoptableMod("AdoptDryRunT3");
        var dryRunResult = ModAdoptService.Adopt(new ModAdoptRequest(
            RepoRoot: dryRunDir,
            DryRun: true,
            Confirm: false,
            T3: true));

        Assert.That(dryRunResult.Ok, Is.True, dryRunResult.Error);
        Assert.That(dryRunResult.DryRun, Is.True);
        Assert.That(dryRunResult.RegeneratedFiles, Does.Contain("t3.json"));
        Assert.That(ModAdoptService.FormatReport(dryRunResult), Does.Contain("t3.json"));
        Assert.That(File.Exists(Path.Combine(dryRunDir, "t3.json")), Is.False);
    }

    [Test]
    public void Agents_with_t3_validates_malformed_t3_json_before_writing_agents_md_or_shims()
    {
        var modDir = CreateMinimalAdoptableMod("AgentsMalformedT3");
        var t3Path = Path.Combine(modDir, "t3.json");
        const string malformedJson = "{ malformed json";
        File.WriteAllText(t3Path, malformedJson);

        var agentsPath = Path.Combine(modDir, "AGENTS.md");
        var claudePath = Path.Combine(modDir, "CLAUDE.md");

        var initResult = AgentsFileGenerator.Init(new AgentsRequest(
            TargetDir: modDir,
            Overwrite: false,
            T3: true));

        Assert.That(initResult.Ok, Is.False);
        Assert.That(initResult.Error, Does.Contain("malformed JSON"));
        Assert.That(File.Exists(agentsPath), Is.False);
        Assert.That(File.Exists(claudePath), Is.False);
        Assert.That(File.ReadAllText(t3Path), Is.EqualTo(malformedJson));

        const string existingAgents = "# Custom Header\n";
        const string existingClaude = "# Custom Shim\n";
        File.WriteAllText(agentsPath, existingAgents);
        File.WriteAllText(claudePath, existingClaude);

        var syncResult = AgentsFileGenerator.Sync(new AgentsRequest(
            TargetDir: modDir,
            Overwrite: false,
            T3: true));

        Assert.That(syncResult.Ok, Is.False);
        Assert.That(syncResult.Error, Does.Contain("malformed JSON"));
        Assert.That(File.ReadAllText(agentsPath), Is.EqualTo(existingAgents));
        Assert.That(File.ReadAllText(claudePath), Is.EqualTo(existingClaude));
        Assert.That(File.ReadAllText(t3Path), Is.EqualTo(malformedJson));
    }

    private string CreateMinimalAdoptableMod(string folderName, bool include17 = true)
    {
        var dir = Path.Combine(_tempDir, folderName);
        Directory.CreateDirectory(Path.Combine(dir, "About"));
        var supported = include17
            ? """
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
              """
            : """
              <supportedVersions>
                <li>1.6</li>
              </supportedVersions>
              """;
        File.WriteAllText(Path.Combine(dir, "About", "About.xml"), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <name>Adoptable Mod</name>
              <author>Author</author>
              <packageId>author.adoptable</packageId>
              {supported}
              <description>Test mod.</description>
            </ModMetaData>
            """);
        return dir;
    }

    private static void InitGitRepo(string dir)
    {
        RunGit(dir, "init", "-b", "main");
        RunGit(dir, "config", "user.name", "Subcore Test");
        RunGit(dir, "config", "user.email", "test@subcore.local");
        RunGit(dir, "add", ".");
        RunGit(dir, "-c", "commit.gpgsign=false", "commit", "-m", "initial");
    }

    private static string RunGit(string dir, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = dir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var arg in args)
            psi.ArgumentList.Add(arg);

        using var process = Process.Start(psi)!;
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.That(process.ExitCode, Is.EqualTo(0), $"git {string.Join(' ', args)} failed: {stderr}");
        return stdout.Trim();
    }

    private static void DeleteDirectoryForce(string path)
    {
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
            return;

        foreach (var entry in Directory.EnumerateFileSystemEntries(path, "*", SearchOption.AllDirectories))
        {
            try
            {
                File.SetAttributes(entry, FileAttributes.Normal);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        try
        {
            File.SetAttributes(path, FileAttributes.Normal);
            Directory.Delete(path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void AssertValidPresetSchema(string t3Path)
    {
        Assert.That(File.Exists(t3Path), Is.True, $"Expected '{t3Path}' to exist.");
        var raw = File.ReadAllText(t3Path);
        Assert.That(raw, Does.Contain("\"Build & Check\""));
        Assert.That(raw, Does.Not.Contain("\\u0026"));
        Assert.That(raw, Does.Contain("\"subcore deploy --watch --hot-reload\""));

        var doc = JsonNode.Parse(raw)!.AsObject();

        Assert.That(doc["$schema"]?.GetValue<string>(), Is.EqualTo("https://t3.codes/schema/t3.json"));
        Assert.That(doc["defaultThreadEnvMode"]?.GetValue<string>(), Is.EqualTo("worktree"));
        Assert.That(doc.ContainsKey("runOnWorktreeCreate"), Is.False);

        var scripts = doc["scripts"]!.AsArray();
        Assert.That(scripts.Count, Is.EqualTo(4));
        foreach (var node in scripts)
        {
            var script = node!.AsObject();
            Assert.That(script.ContainsKey("id"), Is.False);
            Assert.That(script["name"]?.GetValue<string>(), Is.Not.Null.And.Not.Empty);
            Assert.That(script["command"]?.GetValue<string>(), Is.Not.Null.And.Not.Empty);
            var icon = script["icon"]?.GetValue<string>();
            Assert.That(icon, Is.Not.Null);
            Assert.That(ValidIcons, Does.Contain(icon));
        }
    }
}
