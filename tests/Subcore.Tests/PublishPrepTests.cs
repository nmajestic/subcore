using System.IO.Compression;
using System.Xml.Linq;
using NUnit.Framework;
using Subcore.Core.Publish;

namespace Subcore.Tests;

public class PublishPrepTests
{
    private static readonly byte[] ValidPngBytes =
    [
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A,
        0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44, 0x52,
    ];

    private string _root = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-publish-test-").FullName;
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    [Test]
    public void Full_publish_prep_bumps_versions_preserves_workshop_id_and_builds_deterministic_zip()
    {
        CreateValidMod(version: "0.1.0");
        Write("About/PublishedFileId.txt", " 2987654321 \n");
        Write("Directory.Build.props", """
            <Project>
              <PropertyGroup>
                <Version>0.1.0</Version>
              </PropertyGroup>
            </Project>
            """);
        Write("subcore.json", """{ "extra_files": ["subcore.json"] }""");
        Write(".subcore-deploy.json", """{ "package_id": "Test.PublishMod" }""");
        Write("Source/Mod.cs", "namespace TestMod { public class Mod {} }");
        Write("Scenarios/Start.rsc", "<scenario />");
        Write("docs/README.md", "# Docs");
        Write("Defs/Things.xml", "<Defs><ThingDef><defName>TestThing</defName></ThingDef></Defs>");

        var result = PublishPrepService.Prepare(new PublishPrepRequest(
            ModRoot: _root,
            Bump: VersionBumpKind.Minor,
            ChangelogNote: "Added workshop publish prep",
            SkipBuild: true));

        Assert.That(result.Ok, Is.True, string.Join("; ", result.Errors));
        Assert.That(result.PackageId, Is.EqualTo("Test.PublishMod"));
        Assert.That(result.OldVersion, Is.EqualTo("0.1.0"));
        Assert.That(result.NewVersion, Is.EqualTo("0.2.0"));
        Assert.That(result.PreservedPublishedFileId, Is.True);
        Assert.That(result.PublishedFileId, Is.EqualTo("2987654321"));
        Assert.That(result.UpdatedFiles, Is.EqualTo(new[] { "About/About.xml", "Directory.Build.props", "CHANGELOG.md" }));
        Assert.That(result.Checklist, Is.Not.Empty);

        var aboutDoc = XDocument.Load(Path.Combine(_root, "About", "About.xml"));
        Assert.That(aboutDoc.Root?.Element("modVersion")?.Value, Is.EqualTo("0.2.0"));

        var propsDoc = XDocument.Load(Path.Combine(_root, "Directory.Build.props"));
        Assert.That(propsDoc.Descendants("Version").Single().Value, Is.EqualTo("0.2.0"));

        var changelog = File.ReadAllText(Path.Combine(_root, "CHANGELOG.md"));
        Assert.That(changelog, Does.Contain("## [0.2.0] - "));
        Assert.That(changelog, Does.Contain("- Added workshop publish prep"));

        Assert.That(result.ReleaseFolder, Is.Not.Null);
        Assert.That(Directory.Exists(result.ReleaseFolder!), Is.True);
        Assert.That(File.Exists(Path.Combine(result.ReleaseFolder!, "About", "About.xml")), Is.True);
        Assert.That(File.Exists(Path.Combine(result.ReleaseFolder!, "About", "Preview.png")), Is.True);
        Assert.That(File.Exists(Path.Combine(result.ReleaseFolder!, "About", "PublishedFileId.txt")), Is.True);
        Assert.That(File.Exists(Path.Combine(result.ReleaseFolder!, "Defs", "Things.xml")), Is.True);

        Assert.That(File.Exists(Path.Combine(result.ReleaseFolder!, "subcore.json")), Is.False);
        Assert.That(File.Exists(Path.Combine(result.ReleaseFolder!, ".subcore-deploy.json")), Is.False);
        Assert.That(Directory.Exists(Path.Combine(result.ReleaseFolder!, "Source")), Is.False);
        Assert.That(Directory.Exists(Path.Combine(result.ReleaseFolder!, "Scenarios")), Is.False);
        Assert.That(Directory.Exists(Path.Combine(result.ReleaseFolder!, "docs")), Is.False);

        Assert.That(result.ZipPath, Is.Not.Null);
        Assert.That(File.Exists(result.ZipPath!), Is.True);
        Assert.That(Path.GetFileName(result.ZipPath!), Is.EqualTo("Test.PublishMod-0.2.0.zip"));

        using (var archive = ZipFile.OpenRead(result.ZipPath!))
        {
            var entries = archive.Entries.Select(e => e.FullName).ToList();
            Assert.That(entries, Is.EqualTo(new[]
            {
                "Test.PublishMod/About/About.xml",
                "Test.PublishMod/About/Preview.png",
                "Test.PublishMod/About/PublishedFileId.txt",
                "Test.PublishMod/Defs/Things.xml",
            }));
        }

        var firstZipBytes = File.ReadAllBytes(result.ZipPath!);
        var secondResult = PublishPrepService.Prepare(new PublishPrepRequest(
            ModRoot: _root,
            Bump: VersionBumpKind.None,
            SkipBuild: true));
        Assert.That(secondResult.Ok, Is.True);
        var secondZipBytes = File.ReadAllBytes(secondResult.ZipPath!);
        Assert.That(secondZipBytes, Is.EqualTo(firstZipBytes));

        var report = PublishPrepService.FormatReport(result);
        Assert.That(report, Does.Contain("Publish Prep: READY"));
        Assert.That(report, Does.Contain("2987654321 (preserved)"));
    }

    [Test]
    public void Refuses_when_preview_is_missing_or_exceeds_one_megabyte()
    {
        CreateValidMod(version: "0.1.0", writePreview: false);

        var missingResult = PublishPrepService.Prepare(new PublishPrepRequest(
            ModRoot: _root,
            SkipBuild: true));

        Assert.That(missingResult.Ok, Is.False);
        Assert.That(missingResult.Errors, Has.Some.Contains("Preview.png is missing"));

        var oversized = new byte[PublishPrepService.MaxWorkshopPreviewBytes + 1];
        ValidPngBytes.CopyTo(oversized, 0);
        File.WriteAllBytes(Path.Combine(_root, "About", "Preview.png"), oversized);

        var oversizedResult = PublishPrepService.Prepare(new PublishPrepRequest(
            ModRoot: _root,
            SkipBuild: true));

        Assert.That(oversizedResult.Ok, Is.False);
        Assert.That(oversizedResult.Errors, Has.Some.Contains("1 MB"));
    }

    [Test]
    public void Refuses_when_lint_gate_returns_errors()
    {
        CreateValidMod(version: "0.1.0");

        var result = PublishPrepService.Prepare(new PublishPrepRequest(
            ModRoot: _root,
            Bump: VersionBumpKind.Patch,
            SkipBuild: true,
            LintGate: _ => (false, ["Missing localization key."], ["Minor style warning."])));

        Assert.That(result.Ok, Is.False);
        Assert.That(result.Errors, Is.EqualTo(new[] { "Missing localization key." }));
        Assert.That(result.Warnings, Is.EqualTo(new[] { "Minor style warning." }));
        Assert.That(Directory.Exists(Path.Combine(_root, "artifacts")), Is.False);
    }

    [Test]
    public void Dry_run_verifies_checks_without_modifying_files_or_writing_artifacts()
    {
        CreateValidMod(version: "0.1.0");
        const string propsContent = "<Project><PropertyGroup><Version>0.1.0</Version></PropertyGroup></Project>";
        Write("Directory.Build.props", propsContent);
        var originalAbout = File.ReadAllText(Path.Combine(_root, "About", "About.xml"));

        var result = PublishPrepService.Prepare(new PublishPrepRequest(
            ModRoot: _root,
            Bump: VersionBumpKind.Minor,
            ChangelogNote: "Should not be written",
            DryRun: true,
            SkipBuild: true));

        Assert.That(result.Ok, Is.True, string.Join("; ", result.Errors));
        Assert.That(result.OldVersion, Is.EqualTo("0.1.0"));
        Assert.That(result.NewVersion, Is.EqualTo("0.2.0"));
        Assert.That(result.UpdatedFiles, Is.Empty);
        Assert.That(result.ReleaseFolder, Is.Null);
        Assert.That(result.ZipPath, Is.Null);
        Assert.That(result.Checklist, Is.Not.Empty);

        Assert.That(File.ReadAllText(Path.Combine(_root, "About", "About.xml")), Is.EqualTo(originalAbout));
        Assert.That(File.ReadAllText(Path.Combine(_root, "Directory.Build.props")), Is.EqualTo(propsContent));
        Assert.That(File.Exists(Path.Combine(_root, "CHANGELOG.md")), Is.False);
        Assert.That(Directory.Exists(Path.Combine(_root, "artifacts")), Is.False);
    }

    [TestCase("0.1.0", VersionBumpKind.None, "0.1.0")]
    [TestCase("0.1.0-dev", VersionBumpKind.None, "0.1.0")]
    [TestCase("0.1.0-dev", VersionBumpKind.Patch, "0.1.1")]
    [TestCase("0.1.5", VersionBumpKind.Minor, "0.2.0")]
    [TestCase("1.2.3", VersionBumpKind.Major, "2.0.0")]
    public void BumpSemVer_handles_bumps_and_dev_suffix(string current, VersionBumpKind bump, string expected)
    {
        Assert.That(PublishPrepService.BumpSemVer(current, bump), Is.EqualTo(expected));
    }

    [Test]
    public void Prepare_rejects_output_dir_equal_to_or_ancestor_of_mod_root()
    {
        CreateValidMod("1.0.0");

        Assert.Throws<Subcore.Core.SubcoreException>(() =>
            PublishPrepService.Prepare(new PublishPrepRequest(ModRoot: _root, OutputDir: _root, SkipBuild: true)));

        var parentDir = Path.GetDirectoryName(_root)!;
        Assert.Throws<Subcore.Core.SubcoreException>(() =>
            PublishPrepService.Prepare(new PublishPrepRequest(ModRoot: _root, OutputDir: parentDir, SkipBuild: true)));
        Assert.That(File.Exists(Path.Combine(_root, "About", "About.xml")), Is.True);
    }

    private void CreateValidMod(string version, bool writePreview = true)
    {
        Write("About/About.xml", $"""
            <ModMetaData>
              <packageId>Test.PublishMod</packageId>
              <name>Test Publish Mod</name>
              <author>Subcore</author>
              <modVersion>{version}</modVersion>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
              <description>A test mod for Workshop publish prep.</description>
            </ModMetaData>
            """);

        if (writePreview)
        {
            var previewPath = Path.Combine(_root, "About", "Preview.png");
            Directory.CreateDirectory(Path.GetDirectoryName(previewPath)!);
            File.WriteAllBytes(previewPath, ValidPngBytes);
        }
    }

    private void Write(string relativePath, string content)
    {
        var fullPath = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
    }
}
