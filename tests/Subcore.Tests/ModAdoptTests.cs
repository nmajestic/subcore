using System.Diagnostics;
using System.Text.Json;
using System.Xml.Linq;
using NUnit.Framework;
using Subcore.Core.Mods;
using Subcore.Core.Scaffold;

namespace Subcore.Tests;

public class ModAdoptTests
{
    private string _root = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-adopt-test-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        DeleteDirectory(_root);
    }

    [Test]
    public void Refuses_non_mod_directory()
    {
        var result = ModAdoptService.Adopt(new ModAdoptRequest(_root));

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Error, Does.Contain("not a RimWorld mod repo"));
        Assert.That(result.Error, Does.Contain("About/About.xml"));
    }

    [Test]
    public void Refuses_dirty_git_repository()
    {
        CreateBasicMod(_root);
        InitGitRepo(_root);
        Write("uncommitted.txt", "dirty");

        var result = ModAdoptService.Adopt(new ModAdoptRequest(_root, DryRun: false, Confirm: true));

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Error, Does.Contain("uncommitted changes"));
    }

    [Test]
    public void Dry_run_classifies_entries_without_modifying_disk()
    {
        CreateBasicMod(_root);
        Write("Source/MyMod/MyMod.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"></Project>");
        Write("1.6/Defs/Old.xml", "<Defs />");
        Write("MyMod.sln", "");
        Write("build.cs", "// old build");
        Write(".claude/settings.json", "{}");
        Write("CLAUDE.md", "old claude");
        Write("docs/old.md", "# old");
        Write("MyCustomFolder/notes.txt", "custom");
        Write("deploy.sh", "#!/bin/sh");
        InitGitRepo(_root);

        var result = ModAdoptService.Adopt(new ModAdoptRequest(
            _root,
            DryRun: true,
            Confirm: false,
            KeepPaths: ["deploy.sh"]));

        Assert.That(result.Ok, Is.True);
        Assert.That(result.DryRun, Is.True);
        Assert.That(result.BranchName, Is.Null);
        Assert.That(result.DeletedPaths, Is.Empty);
        Assert.That(result.RegeneratedFiles, Is.Empty);

        AssertClassification(result, ".git", "keep");
        AssertClassification(result, "About", "keep");
        AssertClassification(result, "Source", "keep");
        AssertClassification(result, "1.6", "keep");
        AssertClassification(result, "MyMod.sln", "keep");
        AssertClassification(result, "deploy.sh", "keep");
        AssertClassification(result, "build.cs", "wipe_known");
        AssertClassification(result, ".claude", "wipe_known");
        AssertClassification(result, "CLAUDE.md", "wipe_known");
        AssertClassification(result, "docs", "wipe_known");
        AssertClassification(result, "MyCustomFolder", "unknown_kept");

        Assert.That(result.UnknownTopLevelItems, Is.EqualTo(new[] { "MyCustomFolder" }));
        Assert.That(File.Exists(Path.Combine(_root, "build.cs")), Is.True);
        Assert.That(Directory.Exists(Path.Combine(_root, ".claude")), Is.True);
        Assert.That(RunGit(_root, "branch", "--show-current"), Is.EqualTo("main"));
    }

    [Test]
    public void Confirmed_adopt_creates_branch_wipes_legacy_keeps_custom_and_regenerates_files()
    {
        CreateBasicMod(_root, include17: false);
        Write("Defs/Things.xml", "<Defs />");
        Write("1.7/Assemblies/.keep", "");
        Write("Source/MyMod/MyMod.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net472</TargetFramework>
                <OutputPath>../../1.6/Assemblies/</OutputPath>
              </PropertyGroup>
            </Project>
            """);
        Write("build.cs", "// old build");
        Write(".claude/settings.json", "{}");
        Write("CLAUDE.md", "legacy");
        Write("docs/legacy.md", "# legacy");
        Write("deploy.sh", "#!/bin/sh\necho keep me");
        Write("MyCustomFolder/art.png", "png-data");
        InitGitRepo(_root);
        var mainHeadBefore = RunGit(_root, "rev-parse", "main");

        var result = ModAdoptService.Adopt(new ModAdoptRequest(
            _root,
            DryRun: false,
            Confirm: true,
            KeepPaths: ["deploy.sh"]));

        Assert.That(result.Ok, Is.True, result.Error);
        Assert.That(result.DryRun, Is.False);
        Assert.That(result.PackageId, Is.EqualTo("example.mymod"));
        Assert.That(result.BranchName, Is.EqualTo("subcore/adopt"));
        Assert.That(RunGit(_root, "branch", "--show-current"), Is.EqualTo("subcore/adopt"));
        Assert.That(RunGit(_root, "rev-parse", "main"), Is.EqualTo(mainHeadBefore));

        // Legacy items removed
        Assert.That(File.Exists(Path.Combine(_root, "build.cs")), Is.False);
        Assert.That(Directory.Exists(Path.Combine(_root, ".claude")), Is.False);
        Assert.That(File.Exists(Path.Combine(_root, "docs", "legacy.md")), Is.False);

        // Core, unknown, and --keep items preserved
        Assert.That(Directory.Exists(Path.Combine(_root, "Source")), Is.True);
        Assert.That(Directory.Exists(Path.Combine(_root, "About")), Is.True);
        Assert.That(Directory.Exists(Path.Combine(_root, "Defs")), Is.True);
        Assert.That(Directory.Exists(Path.Combine(_root, "1.7")), Is.True);
        Assert.That(File.Exists(Path.Combine(_root, "MyCustomFolder", "art.png")), Is.True);
        Assert.That(File.Exists(Path.Combine(_root, "deploy.sh")), Is.True);

        // About.xml updated for 1.7
        var aboutXml = XDocument.Load(Path.Combine(_root, "About", "About.xml"));
        var versions = aboutXml.Root!.Element("supportedVersions")!.Elements("li").Select(e => e.Value.Trim()).ToList();
        Assert.That(versions, Does.Contain("1.7"));
        Assert.That(result.Warnings, Has.Some.Contains("1.7"));

        // LoadFolders.xml created with v1.7
        var loadFolders = XDocument.Load(Path.Combine(_root, "LoadFolders.xml"));
        Assert.That(loadFolders.Root!.Element("v1.7"), Is.Not.Null);

        // Directory.Build.props and csproj checks
        var buildProps = File.ReadAllText(Path.Combine(_root, "Directory.Build.props"));
        Assert.That(buildProps, Does.Contain("<TargetFramework>net10.0</TargetFramework>"));
        Assert.That(buildProps, Does.Contain("<EnableSourceControlManagerQueries>false</EnableSourceControlManagerQueries>"));
        Assert.That(buildProps, Does.Contain("Directory.Build.local.props"));

        var csprojText = File.ReadAllText(Path.Combine(_root, "Source", "MyMod", "MyMod.csproj"));
        Assert.That(csprojText, Does.Contain("../../1.7/Assemblies/"));
        Assert.That(result.Warnings, Has.Some.Contains("Krafs.Rimworld.Ref"));
        Assert.That(result.Warnings, Has.Some.Contains("net10.0"));

        // Generated standard files
        Assert.That(File.ReadAllText(Path.Combine(_root, "CLAUDE.md")), Is.EqualTo("@AGENTS.md\n"));
        Assert.That(File.ReadAllText(Path.Combine(_root, "AGENTS.md")), Does.Contain("example.mymod"));
        Assert.That(File.ReadAllText(Path.Combine(_root, "README.md")), Does.Contain("Ludeon Studios"));
        Assert.That(File.ReadAllText(Path.Combine(_root, ".github", "workflows", "ci.yml")), Does.Contain("subcore check"));

        var docsIndex = File.ReadAllText(Path.Combine(_root, "docs", "index.md"));
        Assert.That(docsIndex, Does.StartWith("---\n"));
        Assert.That(docsIndex, Does.Not.Contain("\n# "));
        Assert.That(File.Exists(Path.Combine(_root, "docs", "guides", "getting-started.md")), Is.True);

        using var subcoreDoc = JsonDocument.Parse(File.ReadAllText(Path.Combine(_root, "subcore.json")));
        Assert.That(subcoreDoc.RootElement.GetProperty("docs_slug").GetString(), Is.EqualTo("example-mymod"));

        var repo = ModRepo.Open(_root);
        Assert.That(repo.Config.DocsSlug, Is.EqualTo("example-mymod"));

        var report = ModAdoptService.FormatReport(result);
        Assert.That(report, Does.Contain("subcore/adopt"));
        Assert.That(report, Does.Contain("example.mymod"));
    }

    [Test]
    public void Fails_cleanly_when_target_branch_already_exists()
    {
        CreateBasicMod(_root);
        InitGitRepo(_root);
        RunGit(_root, "branch", "subcore/adopt");

        var result = ModAdoptService.Adopt(new ModAdoptRequest(_root, DryRun: false, Confirm: true));

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Error, Does.Contain("already exists"));
    }

    [Test]
    public void Wipe_unknown_deletes_unrecognized_items_when_explicitly_enabled()
    {
        CreateBasicMod(_root);
        Write("MysteryFolder/junk.txt", "junk");

        var result = ModAdoptService.Adopt(new ModAdoptRequest(
            _root,
            DryRun: false,
            Confirm: true,
            WipeUnknown: true));

        Assert.That(result.Ok, Is.True);
        Assert.That(Directory.Exists(Path.Combine(_root, "MysteryFolder")), Is.False);
        Assert.That(result.DeletedPaths, Does.Contain("MysteryFolder"));
    }

    private static void AssertClassification(ModAdoptResult result, string path, string expected)
    {
        var item = result.Plan.SingleOrDefault(p => p.RelativePath == path);
        Assert.That(item, Is.Not.Null, $"Expected plan item for '{path}'.");
        Assert.That(item!.Classification, Is.EqualTo(expected));
    }

    private void CreateBasicMod(string root, bool include17 = true)
    {
        var versionsXml = include17 ? "<li>1.6</li><li>1.7</li>" : "<li>1.6</li>";
        Write("About/About.xml", $"""
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>example.mymod</packageId>
              <name>Example Mod</name>
              <author>TestAuthor</author>
              <supportedVersions>
                {versionsXml}
              </supportedVersions>
              <description>An example RimWorld mod.</description>
            </ModMetaData>
            """);
    }

    private void Write(string relativePath, string content)
    {
        var fullPath = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content.Replace("\r\n", "\n"));
    }

    private static void InitGitRepo(string root)
    {
        RunGit(root, "init", "-b", "main");
        RunGit(root, "config", "user.email", "test@example.com");
        RunGit(root, "config", "user.name", "Test User");
        RunGit(root, "add", ".");
        RunGit(root, "commit", "-m", "Initial commit");
    }

    private static string RunGit(string root, params string[] args)
    {
        var psi = new ProcessStartInfo("git")
        {
            WorkingDirectory = root,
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

    private static void DeleteDirectory(string path)
    {
        if (!Directory.Exists(path))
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
}
