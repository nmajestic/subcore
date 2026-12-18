using NUnit.Framework;
using Subcore.Core.Docs;

namespace Subcore.Tests;

public class ModDocsTests
{
    private string _tempRoot = null!;

    [SetUp]
    public void SetUp() => _tempRoot = Directory.CreateTempSubdirectory("subcore-docs-test-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_tempRoot, recursive: true);

    [Test]
    public void Valid_docs_pass_validation_refresh_metadata_and_sync_to_starlight_site()
    {
        var modRoot = CreateMod(
            "SampleMod",
            packageId: "acme.samplemod",
            name: "Sample Mod",
            version: "1.4.0",
            supportedVersions: ["1.6", "1.7"]);

        var siteRoot = CreateStarlightSite("sample-mod");

        WriteFile(modRoot, "docs/index.md", """
            ---
            title: Sample Mod
            description: Overview of Sample Mod.
            sidebar:
              order: 1
              label: Home
            ---
            Welcome to Sample Mod.

            <!-- subcore:meta:start -->
            stale content
            <!-- subcore:meta:end -->

            See the [Usage Guide](guides/usage) and [API Overview](api/overview.md#methods).
            External [link](https://example.com) and [anchor](#welcome) are ignored.

            ```csharp
            // # Not a duplicate H1
            // [ignored](missing.md)
            ```
            """);

        WriteFile(modRoot, "docs/guides/usage.md", """
            ---
            title: Usage Guide
            description: How to use Sample Mod.
            ---
            ![Screenshot](../assets/shot.png)
            Back to [Home](../index.md).
            """);

        WriteFile(modRoot, "docs/api/overview.md", """
            ---
            title: API Overview
            description: Public API reference.
            ---
            ## Methods
            Details here.
            """);

        WriteBytes(modRoot, "docs/assets/shot.png", [137, 80, 78, 71]);

        var result = ModDocsService.ProcessMod(modRoot, new ModDocsOptions(DocsSitePath: siteRoot));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Ok, Is.True);
            Assert.That(result.PackageId, Is.EqualTo("acme.samplemod"));
            Assert.That(result.DocsSlug, Is.EqualTo("sample-mod"));
            Assert.That(result.PagesChecked, Is.EqualTo(3));
            Assert.That(result.UpdatedPages, Is.EqualTo(1));
            Assert.That(result.Synced, Is.True);
            Assert.That(result.SyncedFileCount, Is.EqualTo(4));
            Assert.That(result.RemovedStaleFiles, Is.EqualTo(0));
            Assert.That(result.Issues, Is.Empty);
        }

        var syncedIndex = File.ReadAllText(Path.Combine(result.SyncTargetDir!, "index.md"));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(syncedIndex, Does.Contain("Sample Mod"));
            Assert.That(syncedIndex, Does.Contain("acme.samplemod"));
            Assert.That(syncedIndex, Does.Contain("1.4.0"));
            Assert.That(syncedIndex, Does.Contain("1.6, 1.7"));
            Assert.That(syncedIndex, Does.Not.Contain("stale content"));
            Assert.That(File.Exists(Path.Combine(result.SyncTargetDir!, "guides", "usage.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(result.SyncTargetDir!, "api", "overview.md")), Is.True);
            Assert.That(File.Exists(Path.Combine(result.SyncTargetDir!, "assets", "shot.png")), Is.True);
        }

        var checkResult = ModDocsService.ProcessMod(modRoot, new ModDocsOptions(CheckOnly: true, DocsSitePath: siteRoot));
        Assert.That(checkResult.Ok, Is.True);
        Assert.That(checkResult.Issues, Is.Empty);
    }

    [Test]
    public void Deleting_a_page_removes_stale_file_on_sync_and_check_detects_out_of_sync_without_writing()
    {
        var modRoot = CreateMod("SyncMod", packageId: "acme.syncmod", name: "Sync Mod");
        var siteRoot = CreateStarlightSite("sync-mod");

        WriteFile(modRoot, "docs/index.md", """
            ---
            title: Sync Mod
            description: Root page.
            ---
            See [extra](extra.md).
            """);
        WriteFile(modRoot, "docs/extra.md", """
            ---
            title: Extra
            description: Extra page.
            ---
            Extra content.
            """);

        var initial = ModDocsService.ProcessMod(modRoot, new ModDocsOptions(DocsSitePath: siteRoot));
        Assert.That(initial.Ok, Is.True);
        Assert.That(initial.SyncedFileCount, Is.EqualTo(2));

        File.Delete(Path.Combine(modRoot, "docs", "extra.md"));
        WriteFile(modRoot, "docs/index.md", """
            ---
            title: Sync Mod
            description: Root page updated.
            ---
            No extra page anymore.
            """);

        var staleTargetFile = Path.Combine(initial.SyncTargetDir!, "extra.md");
        Assert.That(File.Exists(staleTargetFile), Is.True);

        var check = ModDocsService.ProcessMod(modRoot, new ModDocsOptions(CheckOnly: true, DocsSitePath: siteRoot));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(check.Ok, Is.False);
            Assert.That(check.Synced, Is.False);
            Assert.That(check.Issues.Any(i => i.Code == "sync_out_of_date" && i.Severity == DocsIssueSeverity.Error), Is.True);
            Assert.That(File.Exists(staleTargetFile), Is.True);
        }

        var resync = ModDocsService.ProcessMod(modRoot, new ModDocsOptions(DocsSitePath: siteRoot));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(resync.Ok, Is.True);
            Assert.That(resync.Synced, Is.True);
            Assert.That(resync.SyncedFileCount, Is.EqualTo(1));
            Assert.That(resync.RemovedStaleFiles, Is.EqualTo(1));
            Assert.That(File.Exists(staleTargetFile), Is.False);
        }
    }

    [Test]
    public void Validation_catches_missing_index_missing_description_duplicate_h1_broken_link_and_broken_asset()
    {
        var modRoot = CreateMod("BrokenMod", packageId: "acme.broken", name: "Broken Mod");
        WriteFile(modRoot, "docs/guide.md", """
            ---
            title: Broken Guide
            ---
            # Duplicate Heading

            See [missing page](nope.md) and ![missing image](assets/missing.png).
            """);

        var result = ModDocsService.ProcessMod(modRoot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Issues.Select(i => i.Code), Does.Contain("missing_index"));
            Assert.That(result.Issues.Select(i => i.Code), Does.Contain("missing_description"));
            Assert.That(result.Issues.Select(i => i.Code), Does.Contain("duplicate_h1"));
            Assert.That(result.Issues.Select(i => i.Code), Does.Contain("broken_link"));
            Assert.That(result.Issues.Select(i => i.Code), Does.Contain("broken_asset"));
        }
    }

    [Test]
    public void Check_mode_flags_stale_metadata_without_modifying_file()
    {
        var modRoot = CreateMod("MetaMod", packageId: "acme.metamod", name: "Meta Mod", version: "2.0.0");
        WriteFile(modRoot, "docs/index.md", """
            ---
            title: Meta Mod
            description: Metadata check test.
            ---
            <!-- subcore:meta:start -->
            old metadata
            <!-- subcore:meta:end -->
            """);

        var check = ModDocsService.ProcessMod(modRoot, new ModDocsOptions(CheckOnly: true));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(check.Ok, Is.False);
            Assert.That(check.UpdatedPages, Is.EqualTo(0));
            Assert.That(check.Issues.Select(i => i.Code), Does.Contain("stale_metadata"));
            Assert.That(File.ReadAllText(Path.Combine(modRoot, "docs", "index.md")), Does.Contain("old metadata"));
        }
    }

    [Test]
    public void ProcessAll_handles_multiple_mods_and_warns_when_slug_not_registered_in_astro_config()
    {
        var projectsDir = Path.Combine(_tempRoot, "projects");
        Directory.CreateDirectory(projectsDir);

        var modA = CreateModIn(projectsDir, "ModAlpha", packageId: "acme.alpha", name: "Mod Alpha");
        WriteFile(modA, "docs/index.md", """
            ---
            title: Mod Alpha
            description: Alpha docs.
            ---
            Alpha body.
            """);

        var modB = CreateModIn(projectsDir, "ModBeta", packageId: "acme.beta", name: "Mod Beta");
        WriteFile(modB, "subcore.json", """{ "docsSlug": "custom-beta" }""");
        WriteFile(modB, "docs/index.md", """
            ---
            title: Mod Beta
            description: Beta docs.
            ---
            Beta body.
            """);

        var modIgnored = CreateModIn(projectsDir, "ModIgnored", packageId: "acme.ignored", name: "Mod Ignored");
        WriteFile(modIgnored, "docs/only-bad.md", "no frontmatter");

        var siteRoot = CreateStarlightSite("mod-alpha");

        var allResult = ModDocsService.ProcessAll(
            projectsDir,
            ignoreProjects: ["ModIgnored"],
            options: new ModDocsOptions(DocsSitePath: siteRoot));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(allResult.Ok, Is.True);
            Assert.That(allResult.ModsProcessed, Is.EqualTo(2));
            Assert.That(allResult.ModsFailed, Is.EqualTo(0));
            Assert.That(allResult.Mods[0].DocsSlug, Is.EqualTo("mod-alpha"));
            Assert.That(allResult.Mods[0].Issues, Is.Empty);
            Assert.That(allResult.Mods[1].DocsSlug, Is.EqualTo("custom-beta"));
            Assert.That(allResult.Mods[1].Issues.Any(i =>
                i.Severity == DocsIssueSeverity.Warning && i.Code == "unregistered_slug"), Is.True);
        }

        var report = ModDocsService.FormatAllReport(allResult);
        Assert.That(report, Does.Contain("Processed 2 mod(s), 0 failed."));
    }

    [Test]
    public void ProcessMod_rejects_docs_slug_path_traversal()
    {
        var modRoot = CreateMod(
            "TraversalMod",
            packageId: "acme.traversalmod",
            name: "Traversal Mod",
            version: "1.0.0",
            supportedVersions: ["1.7"]);
        var siteRoot = CreateStarlightSite("safe-mod");
        WriteFile(modRoot, "docs/index.md", """
            ---
            title: Traversal Mod
            description: Test traversal protection.
            ---
            Hello.
            """);

        Assert.Throws<Subcore.Core.SubcoreException>(() =>
            ModDocsService.ProcessMod(modRoot, new ModDocsOptions(DocsSitePath: siteRoot, DocsSlugOverride: "../outside")));
        Assert.Throws<Subcore.Core.SubcoreException>(() =>
            ModDocsService.ProcessMod(modRoot, new ModDocsOptions(DocsSitePath: siteRoot, DocsSlugOverride: "nested/slug")));
    }

    private string CreateMod(
        string folderName,
        string packageId,
        string name,
        string? version = null,
        IReadOnlyList<string>? supportedVersions = null) =>
        CreateModIn(_tempRoot, folderName, packageId, name, version, supportedVersions);

    private static string CreateModIn(
        string parentDir,
        string folderName,
        string packageId,
        string name,
        string? version = null,
        IReadOnlyList<string>? supportedVersions = null)
    {
        var modRoot = Path.Combine(parentDir, folderName);
        Directory.CreateDirectory(Path.Combine(modRoot, "About"));

        var versionXml = version is not null ? $"\n  <modVersion>{version}</modVersion>" : "";
        var supportedXml = supportedVersions is { Count: > 0 }
            ? $"\n  <supportedVersions>{string.Concat(supportedVersions.Select(v => $"<li>{v}</li>"))}</supportedVersions>"
            : "";

        File.WriteAllText(
            Path.Combine(modRoot, "About", "About.xml"),
            $"""
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>{packageId}</packageId>
              <name>{name}</name>{versionXml}{supportedXml}
            </ModMetaData>
            """);

        return modRoot;
    }

    private string CreateStarlightSite(params string[] registeredSlugs)
    {
        var siteRoot = Path.Combine(_tempRoot, "starlight-site");
        Directory.CreateDirectory(Path.Combine(siteRoot, "src", "content", "docs"));

        var items = string.Join(", ", registeredSlugs.Select(s => $"{{ slug: '{s}' }}"));
        File.WriteAllText(
            Path.Combine(siteRoot, "astro.config.mjs"),
            $"export default {{ integrations: [starlight({{ sidebar: [{items}] }})] }};\n");

        return siteRoot;
    }

    private static void WriteFile(string root, string relativePath, string content)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content.Replace("\r\n", "\n"));
    }

    private static void WriteBytes(string root, string relativePath, byte[] bytes)
    {
        var path = Path.Combine(root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
    }
}
