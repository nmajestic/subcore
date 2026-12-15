using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Mods;

namespace Subcore.Tests;

// Deploys a made-up mod to a made-up mods folder.
public class ModInstallerTests
{
    private const string About = "About/About.xml";
    private const string Marker = ".subcore-deploy.json";

    private string _temp = null!;
    private string _mods = null!;
    private string _target = null!;
    private ModRepo _mod = null!;

    [SetUp]
    public void SetUp()
    {
        _temp = Directory.CreateTempSubdirectory("subcore-test-").FullName;
        _mods = Path.Combine(_temp, "game", "Mods");
        _target = Path.Combine(_mods, "test.mod");
        _mod = AddMod(Path.Combine(_temp, "repo"));
        Write(_mod.Root, "Defs/Old.xml");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_temp, recursive: true);

    [Test]
    public void Replaces_its_own_folder_and_leaves_nothing_behind()
    {
        Assert.That(Deploy(), Is.EqualTo(_target));
        File.Delete(Path.Combine(_mod.Root, "Defs/Old.xml"));
        Write(_mod.Root, "Defs/New.xml");

        Deploy();

        Assert.That(InMods(), Is.EquivalentTo(Deployed("Defs/New.xml")));
    }

    [Test]
    public void A_failed_copy_keeps_the_old_deploy()
    {
        Deploy();
        var files = PlayerFiles.List(_mod).Append(new PlayerFile("Defs/Gone.xml", Path.Combine(_temp, "gone")));

        Assert.That(() => ModInstaller.Install(_mod, files, _mods, takeover: false), Throws.InstanceOf<IOException>());

        Assert.That(InMods(), Is.EquivalentTo(Deployed("Defs/Old.xml")));
    }

    [Test]
    public void Replaces_a_folder_it_did_not_make_only_on_takeover()
    {
        Write(_target, "notes.txt");
        Assert.That(() => Deploy(), Throws.TypeOf<SubcoreException>().With.Message.Contains("--takeover"));
        Assert.That(InMods(), Is.EqualTo(new[] { "test.mod/notes.txt" }));

        Deploy(takeover: true);

        Assert.That(InMods(), Is.EquivalentTo(Deployed("Defs/Old.xml")));
    }

    [Test]
    public void Replaces_another_mods_deploy_only_on_takeover()
    {
        Write(_target, Marker, """{ "package_id": "other.mod" }""");
        Assert.That(() => Deploy(), Throws.TypeOf<SubcoreException>().With.Message.Contains("other.mod"));

        Deploy(takeover: true);

        Assert.That(InMods(), Is.EquivalentTo(Deployed("Defs/Old.xml")));
    }

    [Test]
    public void Removes_a_copy_under_another_name_only_when_marked_or_on_takeover()
    {
        var copy = AddMod(Path.Combine(_mods, "HandMade"), "Test.Mod").Root;
        Assert.That(() => Deploy(), Throws.TypeOf<SubcoreException>().With.Message.Contains(copy));
        Assert.That(Directory.Exists(_target), Is.False);

        Deploy(takeover: true);
        Assert.That(InMods(), Is.EquivalentTo(Deployed("Defs/Old.xml")));

        // What a deploy leaves behind when the mod's folder setting changes.
        Directory.Move(_target, copy);
        Deploy();
        Assert.That(InMods(), Is.EquivalentTo(Deployed("Defs/Old.xml")));
    }

    [TestCase("test.mod")]
    [TestCase("linked")]
    public void Takeover_of_a_link_removes_only_the_link(string name)
    {
        Directory.CreateDirectory(_mods);
        Directory.CreateSymbolicLink(Path.Combine(_mods, name), _mod.Root);
        Assert.That(() => Deploy(), Throws.TypeOf<SubcoreException>().With.Message.Contains("--takeover"));

        Deploy(takeover: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(InMods(), Is.EquivalentTo(Deployed("Defs/Old.xml")));
            Assert.That(File.Exists(Path.Combine(_mod.Root, About)));
        }
    }

    // The mods folder is reached through a link, so comparing the paths as text is not enough.
    [TestCase("test.mod")]
    [TestCase("test.mod/nested")]
    [TestCase("other-name")]
    public void Never_deletes_the_repo_it_deploys_from(string folder)
    {
        _mod = AddMod(Path.Combine(_mods, folder));
        var link = Path.Combine(_temp, "link");
        Directory.CreateSymbolicLink(link, _mods);

        Assert.That(
            () => ModInstaller.Install(_mod, PlayerFiles.List(_mod), link, takeover: true),
            Throws.TypeOf<SubcoreException>().With.Message.Contains("source repo"));
        Assert.That(InMods(), Is.EqualTo(new[] { $"{folder}/{About}" }));
    }

    [Test]
    public void Recovers_the_old_copy_when_a_run_died_during_the_swap()
    {
        Deploy();
        var work = Path.Combine(_mods, ".subcore-deploy");
        Write(work, "new/half-copied.xml");
        Directory.CreateDirectory(Path.Combine(work, "old"));
        Directory.Move(_target, Path.Combine(work, "old/test.mod"));

        // Deploying another mod recovers it too.
        var other = AddMod(Path.Combine(_temp, "other"), "other.mod");
        ModInstaller.Install(other, PlayerFiles.List(other), _mods, takeover: false);

        Assert.That(InMods(), Is.EquivalentTo(Deployed("Defs/Old.xml").Append($"other.mod/{About}").Append($"other.mod/{Marker}")));
    }

    [Test]
    public void Deploys_at_the_same_time_do_not_disturb_each_other()
    {
        Assert.That(() => Parallel.For(0, 40, _ => Deploy()), Throws.Nothing);

        Assert.That(InMods(), Is.EquivalentTo(Deployed("Defs/Old.xml")));
    }

    private string Deploy(bool takeover = false) => ModInstaller.Install(_mod, PlayerFiles.List(_mod), _mods, takeover);

    private static string[] Deployed(string def) => [$"test.mod/{Marker}", $"test.mod/{About}", $"test.mod/{def}"];

    /// <summary>Every file in the mods folder, and every empty folder.</summary>
    private IEnumerable<string> InMods() =>
        Directory.GetFileSystemEntries(_mods, "*", SearchOption.AllDirectories)
            .Where(path => !Directory.Exists(path) || Directory.GetFileSystemEntries(path).Length == 0)
            .Select(path => Path.GetRelativePath(_mods, path).Replace(Path.DirectorySeparatorChar, '/'));

    private static ModRepo AddMod(string root, string packageId = "test.mod")
    {
        Write(root, About, $"<ModMetaData><packageId>{packageId}</packageId></ModMetaData>");
        return ModRepo.Open(root);
    }

    private static void Write(string root, string path, string text = "<Defs/>")
    {
        var file = Path.Combine(root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }
}
