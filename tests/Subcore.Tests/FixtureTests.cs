using System.Xml.Linq;
using NUnit.Framework;

namespace Subcore.Tests;

// The fixture mods are what every later test runs against, so check that they are sound.
public class FixtureTests
{
    [TestCase("XmlOnly", "subcore.fixture.xmlonly")]
    [TestCase("CSharp", "subcore.fixture.csharp", "CSharpFixture.dll")]
    [TestCase("Harmony", "subcore.fixture.harmony", "HarmonyFixture.dll")]
    [TestCase("MultiProject", "subcore.fixture.multiproject", "MultiFixture.Api.dll", "MultiFixture.Core.dll", "MultiFixture.dll")]
    [TestCase("Storyteller", "subcore.fixture.storyteller", "StorytellerFixture.dll")]
    public void Fixture_is_a_1_7_mod_that_ships_only_its_own_assemblies(string folder, string packageId, params string[] dlls)
    {
        var mod = Path.Combine(Repo.Fixtures, folder);
        var about = XDocument.Load(Path.Combine(mod, "About", "About.xml")).Root!;
        var assemblies = Path.Combine(mod, "1.7", "Assemblies");
        var shipped = Directory.Exists(assemblies)
            ? Directory.GetFiles(assemblies, "*.dll", SearchOption.AllDirectories).Select(Path.GetFileName)
            : [];

        using (Assert.EnterMultipleScope())
        {
            Assert.That(about.Element("packageId")?.Value, Is.EqualTo(packageId));
            Assert.That(about.Element("supportedVersions")?.Elements().Select(v => v.Value), Is.EqualTo(new[] { "1.7" }));
            // Game DLLs or 0Harmony.dll here would mean a reference package leaked into the output.
            Assert.That(shipped, Is.EquivalentTo(dlls));
        }
    }

    // Fixtures write their own versions, so nothing else keeps them in step with each other
    // or with Directory.Packages.props.
    [Test]
    public void Fixtures_pin_the_same_game_and_harmony_versions_as_subcore()
    {
        var packages = Directory.GetFiles(Repo.Fixtures, "*.csproj", SearchOption.AllDirectories)
            .SelectMany(file => XDocument.Load(file).Descendants("PackageReference"))
            .ToLookup(p => p.Attribute("Include")!.Value, p => p.Attribute("Version")!.Value);
        var versions = XDocument.Load(Path.Combine(Repo.Root, "Directory.Packages.props"));
        var harmony = versions.Descendants("HarmonyVersion").Single().Value;
        var game = versions.Descendants("PackageVersion")
            .Single(p => p.Attribute("Include")!.Value == "Krafs.Rimworld.Ref").Attribute("Version")!.Value;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(packages["Krafs.Rimworld.Ref"], Is.Not.Empty.And.All.EqualTo(game));
            Assert.That(packages["Lib.Harmony.Ref"], Is.Not.Empty.And.All.EqualTo(harmony));
        }
    }
}
