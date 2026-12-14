using System.Xml.Linq;
using NUnit.Framework;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.Mods;
using Subcore.Core.Patching;
using Subcore.Core.Scaffold;

namespace Subcore.Tests;

public class ModScaffoldTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp() =>
        _tempDir = Directory.CreateTempSubdirectory("subcore-scaffold-test-").FullName;

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [TestCase(ModTemplateKind.Xml)]
    [TestCase(ModTemplateKind.CSharp)]
    [TestCase(ModTemplateKind.Harmony)]
    public void Generates_valid_mod_repo_for_each_template(ModTemplateKind template)
    {
        var outputDir = Path.Combine(_tempDir, $"Mod-{template}");
        var request = new ModScaffoldRequest(
            OutputDir: outputDir,
            Name: "My Test Mod",
            Author: "Test Author",
            PackageId: "testauthor.mytestmod",
            Template: template,
            Description: "A generated test mod.",
            InitGit: true);

        var result = ModScaffoldGenerator.Generate(request);

        Assert.That(result.Ok, Is.True, result.Error);
        Assert.That(result.Error, Is.Null);
        Assert.That(result.PackageId, Is.EqualTo("testauthor.mytestmod"));
        Assert.That(result.Template, Is.EqualTo(template));
        Assert.That(result.GitInitialized, Is.True);
        Assert.That(Directory.Exists(Path.Combine(outputDir, ".git")), Is.True);
        Assert.That(Directory.Exists(Path.Combine(outputDir, "1.7", "Patches")), Is.True);
        Assert.That(Directory.Exists(Path.Combine(outputDir, "1.7", "Textures")), Is.True);
        Assert.That(Directory.GetFiles(Path.Combine(outputDir, "1.7", "Textures"), "*", SearchOption.AllDirectories), Is.Empty);

        var repo = ModRepo.Open(outputDir);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(repo.PackageId, Is.EqualTo("testauthor.mytestmod"));
            Assert.That(repo.Name, Is.EqualTo("My Test Mod"));
            Assert.That(repo.Version, Is.EqualTo("0.1.0"));
            Assert.That(repo.Config.DocsSlug, Is.EqualTo("my-test-mod"));
        }

        var about = XDocument.Load(Path.Combine(outputDir, "About", "About.xml")).Root!;
        Assert.That(about.Element("supportedVersions")?.Elements("li").Select(e => e.Value), Is.EqualTo(new[] { "1.7" }));
        if (template == ModTemplateKind.Harmony)
        {
            Assert.That(
                about.Element("modDependencies")?.Elements("li").Select(e => e.Element("packageId")?.Value),
                Is.EqualTo(new[] { ModScaffoldGenerator.HarmonyPackageId }));
            Assert.That(
                about.Element("loadAfter")?.Elements("li").Select(e => e.Value),
                Is.EqualTo(new[] { ModScaffoldGenerator.HarmonyPackageId }));
        }

        var loadFolders = LoadFolders.Read(outputDir);
        Assert.That(loadFolders.Select(f => (f.Version, f.Path)), Is.EqualTo(new[] { ("1.7", ""), ("1.7", "1.7") }));

        var exampleItem = File.ReadAllText(Path.Combine(outputDir, "1.7", "Defs", "ThingDefs_Items", "ExampleItem.xml"));
        Assert.That(exampleItem, Does.Contain("Things/Item/Resource/Steel"));

        var readme = File.ReadAllText(Path.Combine(outputDir, "README.md"));
        Assert.That(readme, Does.Contain(ModScaffoldGenerator.LudeonEulaDisclaimer));

        var docsIndex = File.ReadAllText(Path.Combine(outputDir, "docs", "index.md"));
        Assert.That(docsIndex, Does.StartWith("---\n"));
        Assert.That(docsIndex, Does.Contain("title: \"My Test Mod\""));
        Assert.That(docsIndex, Does.Contain("description: \"A generated test mod.\""));
        Assert.That(docsIndex, Does.Not.Contain("\n# "));

        var gettingStarted = File.ReadAllText(Path.Combine(outputDir, "docs", "guides", "getting-started.md"));
        Assert.That(gettingStarted, Does.StartWith("---\n"));
        Assert.That(gettingStarted, Does.Contain("title: Getting Started"));
        Assert.That(gettingStarted, Does.Not.Contain("\n# "));

        Assert.That(File.ReadAllText(Path.Combine(outputDir, "CLAUDE.md")), Is.EqualTo("@AGENTS.md\n"));
    }

    [TestCase(ModTemplateKind.CSharp)]
    [TestCase(ModTemplateKind.Harmony)]
    public void Generated_csharp_and_harmony_mods_build_cleanly_and_pass_hygiene(ModTemplateKind template)
    {
        var outputDir = Path.Combine(_tempDir, $"Build-{template}");
        var request = new ModScaffoldRequest(
            OutputDir: outputDir,
            Name: "Build Check Mod",
            Author: "Subcore",
            PackageId: $"subcore.buildcheck.{template.ToString().ToLowerInvariant()}",
            Template: template,
            InitGit: false);

        var result = ModScaffoldGenerator.Generate(request);
        Assert.That(result.Ok, Is.True, result.Error);

        var repo = ModRepo.Open(outputDir);
        var tasks = new ModTasks(repo, new ToolRunner(capture: true));
        var steps = tasks.Prepare(build: true, test: false).ToList();

        Assert.That(steps.All(s => !s.Failed), Is.True, string.Join("\n", steps.Select(s => $"{s.Name}: {s.Status}\n{s.Output}")));

        var assembliesDir = Path.Combine(outputDir, "1.7", "Assemblies");
        var shippedDlls = Directory.GetFiles(assembliesDir, "*.dll").Select(Path.GetFileName).ToList();
        Assert.That(shippedDlls, Is.EqualTo(new[] { "BuildCheckMod.dll" }));

        if (template == ModTemplateKind.Harmony)
        {
            var scans = HarmonyPatchReader.ReadMod(outputDir, repo.PackageId);
            Assert.That(scans, Has.Count.EqualTo(1));
            var scan = scans[0];
            using (Assert.EnterMultipleScope())
            {
                Assert.That(scan.ObsoleteApiCalls, Is.Empty);
                Assert.That(scan.Patches, Has.Count.EqualTo(1));
                Assert.That(scan.Patches[0].TargetMethodName, Is.EqualTo("FinalizeInit"));
            }
        }
    }

    [Test]
    public void Validates_inputs_and_refuses_non_empty_directory_without_overwrite()
    {
        var missingName = ModScaffoldGenerator.Generate(new ModScaffoldRequest(
            OutputDir: Path.Combine(_tempDir, "a"),
            Name: " ",
            Author: "Author",
            PackageId: "author.mod",
            InitGit: false));
        Assert.That(missingName.Ok, Is.False);
        Assert.That(missingName.Error, Does.Contain("name").IgnoreCase);

        var badPackageId = ModScaffoldGenerator.Generate(new ModScaffoldRequest(
            OutputDir: Path.Combine(_tempDir, "b"),
            Name: "Good Name",
            Author: "Author",
            PackageId: "not_valid_id",
            InitGit: false));
        Assert.That(badPackageId.Ok, Is.False);
        Assert.That(badPackageId.Error, Does.Contain("Package ID"));

        var existingDir = Path.Combine(_tempDir, "existing");
        Directory.CreateDirectory(existingDir);
        File.WriteAllText(Path.Combine(existingDir, "marker.txt"), "keep");

        var refused = ModScaffoldGenerator.Generate(new ModScaffoldRequest(
            OutputDir: existingDir,
            Name: "Existing Mod",
            Author: "Author",
            PackageId: "author.existing",
            Template: ModTemplateKind.Xml,
            InitGit: false,
            Overwrite: false));
        Assert.That(refused.Ok, Is.False);
        Assert.That(refused.Error, Does.Contain("already exists"));

        var overwritten = ModScaffoldGenerator.Generate(new ModScaffoldRequest(
            OutputDir: existingDir,
            Name: "Existing Mod",
            Author: "Author",
            PackageId: "author.existing",
            Template: ModTemplateKind.Xml,
            InitGit: false,
            Overwrite: true));
        Assert.That(overwritten.Ok, Is.True, overwritten.Error);
    }

    [Test]
    public void Helper_methods_produce_valid_identifiers_and_package_ids()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ModScaffoldGenerator.SanitizeIdentifier("My Cool Mod!"), Is.EqualTo("MyCoolMod"));
            Assert.That(ModScaffoldGenerator.SanitizeIdentifier("123 Mod"), Is.EqualTo("_123Mod"));
            Assert.That(ModScaffoldGenerator.SanitizeIdentifier("---"), Is.EqualTo("Mod"));
            Assert.That(ModScaffoldGenerator.SuggestPackageId("Jane Doe", "Cool Mod 2"), Is.EqualTo("janedoe.coolmod2"));
        }
    }

    [Test]
    public void Config_models_round_trip_docs_and_profile_fields()
    {
        var configPath = Path.Combine(_tempDir, "config.json");
        new SubcoreConfig { DocsSitePath = "/srv/docs" }.Save(configPath);
        var loadedConfig = SubcoreConfig.Load(configPath);
        Assert.That(loadedConfig.DocsSitePath, Is.EqualTo("/srv/docs"));
        Assert.That(File.ReadAllText(configPath), Does.Contain("\"docs_site_path\": \"/srv/docs\""));

        var modDir = Path.Combine(_tempDir, "mod");
        Directory.CreateDirectory(Path.Combine(modDir, "About"));
        File.WriteAllText(Path.Combine(modDir, "About", "About.xml"), "<ModMetaData><packageId>a.b</packageId></ModMetaData>");
        File.WriteAllText(Path.Combine(modDir, "subcore.json"), """{ "docs_slug": "my-mod", "test_profile": "combat" }""");

        var repo = ModRepo.Open(modDir);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(repo.Config.DocsSlug, Is.EqualTo("my-mod"));
            Assert.That(repo.Config.TestProfile, Is.EqualTo("combat"));
        }
    }
}
