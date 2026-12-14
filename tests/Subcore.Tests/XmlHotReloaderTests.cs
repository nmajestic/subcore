using NUnit.Framework;
using Subcore.Core.HotReload;

namespace Subcore.Tests;

public class XmlHotReloaderTests
{
    private string _modRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _modRoot = Directory.CreateTempSubdirectory("subcore-xml-hotreload-").FullName;
        Directory.CreateDirectory(Path.Combine(_modRoot, "About"));
        File.WriteAllText(
            Path.Combine(_modRoot, "About", "About.xml"),
            """
            <ModMetaData>
              <name>HotReload Test Mod</name>
              <author>Test</author>
              <packageId>test.hotreload</packageId>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
            </ModMetaData>
            """);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_modRoot, recursive: true);

    [Test]
    public void Valid_modified_def_xml_allows_hot_reload_without_restart()
    {
        var defFile = WriteDefFile(
            "1.7/Defs/Things.xml",
            """
            <Defs>
              <ThingDef Abstract="True" Name="BaseTestItem">
                <thingClass>ThingWithComps</thingClass>
              </ThingDef>
              <ThingDef ParentName="BaseTestItem">
                <defName>Test_Widget</defName>
                <label>widget</label>
              </ThingDef>
            </Defs>
            """);

        var previous = XmlHotReloader.SnapshotModDefs(_modRoot);
        Assert.That(previous, Is.EquivalentTo(new[] { new DefKey("ThingDef", "Test_Widget") }));

        File.WriteAllText(
            defFile,
            """
            <Defs>
              <ThingDef Abstract="True" Name="BaseTestItem">
                <thingClass>ThingWithComps</thingClass>
              </ThingDef>
              <ThingDef ParentName="BaseTestItem">
                <defName>Test_Widget</defName>
                <label>updated widget</label>
              </ThingDef>
            </Defs>
            """);

        var plan = XmlHotReloader.PlanReload(_modRoot, previous, [defFile]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.CanHotReload, Is.True);
            Assert.That(plan.RestartRequired, Is.False);
            Assert.That(plan.ParseErrors, Is.Empty);
            Assert.That(plan.AddedDefs, Is.Empty);
            Assert.That(plan.RemovedDefs, Is.Empty);
            Assert.That(plan.RestartReasons, Is.Empty);
            Assert.That(plan.ChangedXmlFiles, Is.EqualTo(new[] { "1.7/Defs/Things.xml" }));
        }
    }

    [Test]
    public void Broken_or_truncated_xml_refuses_hot_reload_with_parse_errors()
    {
        var defFile = WriteDefFile(
            "1.7/Defs/Broken.xml",
            """
            <Defs>
              <ThingDef>
                <defName>Test_Broken</defName>
                <label>missing closing tag
              </ThingDef>
            </Defs>
            """);

        var plan = XmlHotReloader.PlanReload(_modRoot, previousDefs: null, [defFile]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.CanHotReload, Is.False);
            Assert.That(plan.ParseErrors, Is.Not.Empty);
            Assert.That(plan.ParseErrors[0], Does.Contain("Broken.xml"));
        }
    }

    [Test]
    public void Removed_def_requires_restart_with_def_name_in_reasons()
    {
        var defFile = WriteDefFile(
            "Defs/Items.xml",
            """
            <Defs>
              <ThingDef>
                <defName>Test_Alpha</defName>
                <label>alpha</label>
              </ThingDef>
              <ThingDef>
                <defName>Test_Beta</defName>
                <label>beta</label>
              </ThingDef>
            </Defs>
            """);

        var previous = XmlHotReloader.SnapshotModDefs(_modRoot);

        File.WriteAllText(
            defFile,
            """
            <Defs>
              <ThingDef>
                <defName>Test_Alpha</defName>
                <label>alpha</label>
              </ThingDef>
            </Defs>
            """);

        var plan = XmlHotReloader.PlanReload(_modRoot, previous, [defFile]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.CanHotReload, Is.False);
            Assert.That(plan.RestartRequired, Is.True);
            Assert.That(plan.RemovedDefs, Is.EqualTo(new[] { new DefKey("ThingDef", "Test_Beta") }));
            Assert.That(plan.RestartReasons, Has.Some.Contains("Test_Beta"));
        }
    }

    [Test]
    public void Added_def_requires_harmony_for_hot_reload()
    {
        var defFile = WriteDefFile(
            "Common/Defs/Recipes.xml",
            """
            <Defs>
              <RecipeDef>
                <defName>Test_CraftAlpha</defName>
                <label>craft alpha</label>
              </RecipeDef>
            </Defs>
            """);

        var previous = XmlHotReloader.SnapshotModDefs(_modRoot);

        File.WriteAllText(
            defFile,
            """
            <Defs>
              <RecipeDef>
                <defName>Test_CraftAlpha</defName>
                <label>craft alpha</label>
              </RecipeDef>
              <RecipeDef>
                <defName>Test_CraftNew</defName>
                <label>craft new</label>
              </RecipeDef>
            </Defs>
            """);

        var withoutHarmony = XmlHotReloader.PlanReload(_modRoot, previous, [defFile], harmonyLoaded: false);
        var withHarmony = XmlHotReloader.PlanReload(_modRoot, previous, [defFile], harmonyLoaded: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(withoutHarmony.RestartRequired, Is.True);
            Assert.That(withoutHarmony.CanHotReload, Is.False);
            Assert.That(withoutHarmony.RestartReasons, Has.Some.Contains("Test_CraftNew"));

            Assert.That(withHarmony.CanHotReload, Is.True);
            Assert.That(withHarmony.RestartRequired, Is.False);
            Assert.That(withHarmony.AddedDefs, Is.EqualTo(new[] { new DefKey("RecipeDef", "Test_CraftNew") }));
        }
    }

    [Test]
    public void Changed_texture_png_is_classified_as_normalized_relative_path_without_extension()
    {
        var texA = Path.Combine(_modRoot, "1.7", "Textures", "Things", "Item", "Widget.png");
        var texB = Path.Combine(_modRoot, "Textures", "UI", "Icons", "Badge.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(texA)!);
        Directory.CreateDirectory(Path.GetDirectoryName(texB)!);
        File.WriteAllBytes(texA, [1, 2, 3]);
        File.WriteAllBytes(texB, [4, 5, 6]);

        var plan = XmlHotReloader.PlanReload(
            _modRoot,
            previousDefs: null,
            changedFiles: [texA, texB]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plan.CanHotReload, Is.True);
            Assert.That(plan.ChangedTextureFiles, Is.EqualTo(new[] { "Things/Item/Widget", "UI/Icons/Badge" }));
        }
    }

    private string WriteDefFile(string relativePath, string contents)
    {
        var fullPath = Path.Combine(_modRoot, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, contents);
        return fullPath;
    }
}
