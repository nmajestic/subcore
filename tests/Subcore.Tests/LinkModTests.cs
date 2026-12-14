using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Tests;

// Installs the Subcore Link mod that ships with the build into a made-up mods folder.
public class LinkModTests
{
    private const string Dll = "1.7/Assemblies/Subcore.Link.dll";

    private string _mods = null!;
    private string _target = null!;

    [SetUp]
    public void SetUp()
    {
        _mods = Directory.CreateTempSubdirectory("subcore-test-").FullName;
        _target = Path.Combine(_mods, LinkMarkers.PackageId);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_mods, recursive: true);

    [Test]
    public void Ships_as_a_complete_mod_under_the_package_id_the_cli_uses()
    {
        var mod = ModRepo.Open(LinkMod.ShippedFolder);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(mod.PackageId, Is.EqualTo(LinkMarkers.PackageId));
            Assert.That(PlayerFiles.List(mod).Select(file => file.Path), Is.EquivalentTo(new[] { "About/About.xml", "LoadFolders.xml", Dll }));
        }
    }

    [Test]
    public void Installs_once_and_then_leaves_a_current_copy_alone()
    {
        Assert.That(LinkMod.Install(_mods), Is.True);
        // A new install would remove this, because it replaces the whole folder.
        Directory.CreateDirectory(Path.Combine(_target, "untouched"));

        Assert.That(LinkMod.Install(_mods), Is.False);
        Assert.That(Path.Combine(_target, "untouched"), Does.Exist);
    }

    [TestCase(Dll)]
    [TestCase("1.7/Assemblies/Old.dll")]
    public void Updates_a_copy_whose_files_differ(string changed)
    {
        LinkMod.Install(_mods);
        File.WriteAllText(Path.Combine(_target, changed), "old");

        Assert.That(LinkMod.Install(_mods), Is.True);

        Assert.That(LinkMod.Install(_mods), Is.False);
    }

    [Test]
    public void Refuses_to_replace_a_folder_subcore_did_not_make()
    {
        Directory.CreateDirectory(_target);

        Assert.That(() => LinkMod.Install(_mods), Throws.TypeOf<SubcoreException>().With.Message.Contains("Delete it"));
        Assert.That(Directory.GetFileSystemEntries(_mods, "*", SearchOption.AllDirectories), Is.EqualTo(new[] { _target }));
    }
}
