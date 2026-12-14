using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using NUnit.Framework;
using Subcore.Core.Lint;

namespace Subcore.Tests;

public class ModLintTests
{
    private string _tempRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _tempRoot = Directory.CreateTempSubdirectory("subcore-lint-test-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempRoot))
            Directory.Delete(_tempRoot, recursive: true);
    }

    [TestCase("XmlOnly", "subcore.fixture.xmlonly")]
    [TestCase("CSharp", "subcore.fixture.csharp")]
    [TestCase("Harmony", "subcore.fixture.harmony")]
    [TestCase("MultiProject", "subcore.fixture.multiproject")]
    public void Valid_fixture_mods_pass_with_zero_errors(string fixtureName, string expectedPackageId)
    {
        var modRoot = Path.Combine(Repo.Fixtures, fixtureName);
        var report = ModLinter.Lint(modRoot);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.True, () => ModLinter.FormatReport(report));
            Assert.That(report.ErrorCount, Is.EqualTo(0));
            Assert.That(report.PackageId, Is.EqualTo(expectedPackageId));
        }
    }

    [Test]
    public void Broken_synthetic_mod_catches_all_defect_classes()
    {
        var modRoot = Path.Combine(_tempRoot, "BrokenMod");
        var gameDir = Path.Combine(_tempRoot, "FakeGame");
        Directory.CreateDirectory(Path.Combine(gameDir, "Data", "Core", "About"));
        File.WriteAllText(
            Path.Combine(gameDir, "Data", "Core", "About", "About.xml"),
            "<ModMetaData><packageId>Ludeon.RimWorld</packageId></ModMetaData>");
        WriteMethod93Zip(
            Path.Combine(gameDir, "Assets.zip"),
            ["Textures/Things/VanillaItem.png"]);

        // 1. about: invalid packageId, missing 1.7, TODO placeholder, missing dependency
        WriteFile(modRoot, "About/About.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <packageId>invalid_pkg_no_dot</packageId>
              <name>TODO Mod Name</name>
              <author>Author</author>
              <supportedVersions>
                <li>1.6</li>
              </supportedVersions>
              <modDependencies>
                <li>
                  <packageId>missing.dep.mod</packageId>
                  <displayName>Missing Dep</displayName>
                </li>
              </modDependencies>
              <description>Some description</description>
            </ModMetaData>
            """);

        // 2. layout: missing folder, 1.9 vs 1.10 ordering, misplaced DLL, leftover dev files (.bak/.psd), .gitkeep ignored
        WriteFile(modRoot, "LoadFolders.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <loadFolders>
              <v1.10>
                <li>Common</li>
              </v1.10>
              <v1.9>
                <li>MissingFolder</li>
              </v1.9>
            </loadFolders>
            """);
        WriteFile(modRoot, "Common/Assemblies/Misplaced.dll", "dll");
        WriteFile(modRoot, "Common/Defs/backup.xml.bak", "bak");
        WriteFile(modRoot, "Common/Textures/source.psd", "psd");
        WriteFile(modRoot, "Common/Textures/.gitkeep", "");

        // 3. assemblies: forbidden 0Harmony.dll
        WriteFile(modRoot, "1.7/Assemblies/0Harmony.dll", "dll");

        // 4. defs & patches: malformed XML + valid Def referencing missing texture and Graphic_Multi missing cardinals
        WriteFile(modRoot, "Defs/Bad.xml", "<Defs><ThingDef></Defs>");
        WriteFile(modRoot, "Patches/BadPatch.xml", "<Patch><Operation>");
        WriteFile(modRoot, "Defs/Items.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Defs>
              <ThingDef>
                <defName>ValidDef</defName>
                <graphicData>
                  <texPath>Things/MissingTex</texPath>
                </graphicData>
              </ThingDef>
              <ThingDef>
                <defName>MultiDef</defName>
                <graphicData>
                  <texPath>Things/MultiThing</texPath>
                  <graphicClass>Graphic_Multi</graphicClass>
                </graphicData>
              </ThingDef>
            </Defs>
            """);

        // 5. textures: Graphic_Multi with only _south, orphan _m mask, unused texture
        WriteMinimalPng(Path.Combine(modRoot, "Textures/Things/MultiThing_south.png"));
        WriteMinimalPng(Path.Combine(modRoot, "Textures/Things/Orphan_m.png"));
        WriteMinimalPng(Path.Combine(modRoot, "Textures/Things/UnusedTex.png"));

        // 6. translations: missing literal .Translate() key (while ignoring interpolated/concatenated), stale DefInjected
        WriteFile(modRoot, "Source/Mod.cs", """
            public static class Mod
            {
                public static void Test(string x)
                {
                    _ = "Existing_Key".Translate();
                    _ = "Missing_Key".Translate();
                    _ = $"Interp_{x}".Translate();
                    _ = ("Concat_" + x).Translate();
                }
            }
            """);
        WriteFile(modRoot, "Languages/English/Keyed/Keys.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <LanguageData>
              <Existing_Key>Hello</Existing_Key>
            </LanguageData>
            """);
        WriteFile(modRoot, "Languages/English/DefInjected/ThingDef/Items.xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <LanguageData>
              <ValidDef.label>Valid</ValidDef.label>
              <OldRemovedDef.label>Stale</OldRemovedDef.label>
            </LanguageData>
            """);

        // 7. docs hook
        WriteFile(modRoot, "docs/index.md", "# Docs");
        var options = new ModLintOptions(
            GameDir: gameDir,
            DocsChecker: _ => [new LintIssue(LintSeverity.Warning, "docs", "docs_frontmatter", "Missing title", "docs/index.md", 1, "Add title")]);

        var report = ModLinter.Lint(modRoot, options);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.Ok, Is.False);
            Assert.That(report.ErrorCount, Is.GreaterThan(0));
            Assert.That(report.WarningCount, Is.GreaterThan(0));

            Assert.That(report.Issues.Any(i => i.Area == "about" && i.Code == "invalid_package_id" && i.Severity == LintSeverity.Error), Is.True);
            Assert.That(report.Issues.Any(i => i.Area == "about" && i.Code == "missing_supported_version_1_7"), Is.True);
            Assert.That(report.Issues.Any(i => i.Area == "about" && i.Code == "placeholder_text"), Is.True);
            Assert.That(report.Issues.Any(i => i.Area == "about" && i.Code == "missing_dependency"), Is.True);

            Assert.That(report.Issues.Any(i => i.Area == "layout" && i.Code == "missing_load_folder" && i.Severity == LintSeverity.Error), Is.True);
            Assert.That(report.Issues.Any(i => i.Area == "layout" && i.Code == "version_key_ordering"), Is.True);
            Assert.That(report.Issues.Any(i => i.Area == "layout" && i.Code == "assembly_layout"), Is.True);
            Assert.That(report.Issues.Count(i => i.Area == "layout" && i.Code == "leftover_dev_file"), Is.EqualTo(2));

            Assert.That(report.Issues.Any(i => i.Area == "assemblies" && i.Code == "forbidden_assembly" && i.Severity == LintSeverity.Error), Is.True);

            Assert.That(report.Issues.Any(i => i.Area == "defs" && i.Code == "invalid_def_xml" && i.Severity == LintSeverity.Error), Is.True);
            Assert.That(report.Issues.Any(i => i.Area == "patches" && i.Code == "invalid_patch_xml" && i.Severity == LintSeverity.Error), Is.True);

            Assert.That(report.Issues.Any(i => i.Area == "textures" && i.Code == "missing_texture" && i.Severity == LintSeverity.Error), Is.True);
            Assert.That(report.Issues.Any(i => i.Area == "textures" && i.Code == "orphan_mask_texture"), Is.True);
            Assert.That(report.Issues.Any(i => i.Area == "textures" && i.Code == "missing_cardinal_texture"), Is.True);
            Assert.That(report.Issues.Any(i => i.Area == "textures" && i.Code == "unused_texture"), Is.True);

            Assert.That(report.Issues.Where(i => i.Area == "translations" && i.Code == "missing_translation_key").Select(i => i.Message),
                Has.One.Contains("Missing_Key").And.None.Contains("Existing_Key").And.None.Contains("Interp_").And.None.Contains("Concat_"));
            Assert.That(report.Issues.Any(i => i.Area == "translations" && i.Code == "stale_def_injected"), Is.True);

            Assert.That(report.Issues.Any(i => i.Area == "docs" && i.Code == "docs_frontmatter"), Is.True);
        }
    }

    [Test]
    public void AssetArchiveIndex_parses_method_93_zstd_zip_without_decompressing()
    {
        var zipPath = Path.Combine(_tempRoot, "Assets.zip");
        WriteMethod93Zip(zipPath,
        [
            "Textures/Things/Item/Resource/WoodLog/WoodLog_a.png",
            "Textures/Things/Pawn/Humanlike/Body/Naked_Fat_south.png",
            "Textures/UI/Icons/ThingCategories/Manufactured.png",
        ]);

        var index = new AssetArchiveIndex();
        index.AddZip(zipPath);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(index.Count, Is.EqualTo(3));
            Assert.That(index.HasTexture("Things/UI/Icons/ThingCategories/Manufactured"), Is.False);
            Assert.That(index.HasTexture("UI/Icons/ThingCategories/Manufactured"), Is.True);
            Assert.That(index.HasTexture("ui/icons/thingcategories/manufactured"), Is.True);
            Assert.That(index.HasTexture("Things/Pawn/Humanlike/Body/Naked_Fat"), Is.True);
            Assert.That(index.HasTexture("Things/Item/Resource/WoodLog"), Is.True);
            Assert.That(index.HasTexture("Things/DoesNotExist"), Is.False);
        }
    }

    [Test]
    public void FormatReport_orders_errors_before_warnings_grouped_by_area_with_fix_hints()
    {
        var issues = new List<LintIssue>
        {
            new(LintSeverity.Warning, "textures", "unused_texture", "Unused tex", "Textures/A.png", FixHint: "Remove it."),
            new(LintSeverity.Error, "about", "missing_about", "Missing About.xml", "About/About.xml", FixHint: "Create About.xml."),
            new(LintSeverity.Warning, "about", "placeholder_text", "Placeholder in name", "About/About.xml", 4, "Replace TODO."),
        };

        var report = new ModLintReport(
            Ok: false,
            ModRoot: "/tmp/mod",
            PackageId: "test.mod",
            ErrorCount: 1,
            WarningCount: 2,
            Issues: issues,
            CountsByArea: new Dictionary<string, int> { ["about"] = 2, ["textures"] = 1 });

        var formatted = ModLinter.FormatReport(report);
        var aboutIdx = formatted.IndexOf("[about]", StringComparison.Ordinal);
        var texturesIdx = formatted.IndexOf("[textures]", StringComparison.Ordinal);
        var errorIdx = formatted.IndexOf("ERROR missing_about", StringComparison.Ordinal);
        var aboutWarnIdx = formatted.IndexOf("WARN placeholder_text", StringComparison.Ordinal);
        var texWarnIdx = formatted.IndexOf("WARN unused_texture", StringComparison.Ordinal);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(formatted, Does.Contain("Lint FAILED: test.mod (1 errors, 2 warnings)"));
            Assert.That(aboutIdx, Is.GreaterThanOrEqualTo(0));
            Assert.That(texturesIdx, Is.GreaterThan(aboutIdx));
            Assert.That(errorIdx, Is.GreaterThan(aboutIdx).And.LessThan(aboutWarnIdx));
            Assert.That(texWarnIdx, Is.GreaterThan(texturesIdx));
            Assert.That(formatted, Does.Contain("Fix: Create About.xml."));
            Assert.That(formatted, Does.Contain("Fix: Remove it."));
        }
    }

    private static void WriteFile(string root, string relPath, string content)
    {
        var full = Path.Combine(root, relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private static void WriteMinimalPng(string path, int width = 64, int height = 64)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var bytes = new byte[24];
        byte[] sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        sig.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8, 4), 13);
        Encoding.ASCII.GetBytes("IHDR", bytes.AsSpan(12, 4));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(16, 4), (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(20, 4), (uint)height);
        File.WriteAllBytes(path, bytes);
    }

    private static void WriteMethod93Zip(string zipPath, IEnumerable<string> entryNames)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(zipPath)!);
        using (var fs = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite))
        using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var name in entryNames)
            {
                var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
                using var entryStream = entry.Open();
                entryStream.Write("fake-zstd-payload"u8);
            }
        }

        // Patch compression method in both Local File Headers (PK\x03\x04) and Central Directory Headers (PK\x01\x02) to 93 (Zstd).
        var raw = File.ReadAllBytes(zipPath);
        for (var i = 0; i <= raw.Length - 12; i++)
        {
            if (raw[i] == 0x50 && raw[i + 1] == 0x4B && raw[i + 2] == 0x03 && raw[i + 3] == 0x04)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(i + 8, 2), 93);
            }
            else if (raw[i] == 0x50 && raw[i + 1] == 0x4B && raw[i + 2] == 0x01 && raw[i + 3] == 0x02)
            {
                BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(i + 10, 2), 93);
            }
        }

        File.WriteAllBytes(zipPath, raw);
    }
}
