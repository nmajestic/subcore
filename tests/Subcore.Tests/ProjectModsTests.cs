using NUnit.Framework;
using Subcore.Core.Mods;

namespace Subcore.Tests;

// Works on a made-up projects folder.
public class ProjectModsTests
{
    private string _projects = null!;

    [SetUp]
    public void SetUp() => _projects = Directory.CreateTempSubdirectory("subcore-test-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_projects, recursive: true);

    [Test]
    public void One_bad_mod_does_not_hide_the_others()
    {
        AddMod("broken", "<ModMetaData><packageId>");
        AddMod("good", "good.mod");
        AddMod("old", "good.mod");
        Directory.CreateDirectory(Path.Combine(_projects, "not-a-mod"));

        var found = ProjectMods.Find(_projects, ignore: ["old", "not-a-mod"]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(found.Ignored, Is.EqualTo(new[] { "old" }));
            Assert.That(found.Mods.Select(mod => (Path.GetFileName(mod.Folder), mod.Mod?.PackageId)),
                Is.EqualTo(new[] { ("broken", null), ("good", "good.mod") }));
            Assert.That(found.Mods[0].Problem, Does.Contain("About.xml"));
        }
    }

    [Test]
    public void Mods_that_would_replace_each_other_are_both_problems()
    {
        AddMod("a", "some.mod");
        AddMod("a-backup", "Some.Mod");
        AddMod("b", "other.mod", folder: "Shared");
        AddMod("c", "third.mod", folder: "shared");

        var found = ProjectMods.Find(_projects, ignore: []);

        Assert.That(found.Mods, Has.Count.EqualTo(4).And.All.Property("Mod").Null.And.All.Property("Problem").Contains("ignore_projects"));
        Assert.That(found.Mods[0].Problem, Does.Contain("a-backup").And.Contains("packageId some.mod"));
        Assert.That(found.Mods[3].Problem, Does.Contain("deploy folder shared"));
    }

    private void AddMod(string name, string about, string? folder = null)
    {
        var root = Path.Combine(_projects, name);
        Directory.CreateDirectory(Path.Combine(root, "About"));
        File.WriteAllText(
            Path.Combine(root, "About/About.xml"),
            about.StartsWith('<') ? about : $"<ModMetaData><packageId>{about}</packageId></ModMetaData>");
        if (folder is not null)
            File.WriteAllText(Path.Combine(root, "subcore.json"), $$"""{ "folder": "{{folder}}" }""");
    }
}
