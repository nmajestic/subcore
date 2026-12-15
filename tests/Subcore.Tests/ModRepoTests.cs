using System.IO.Compression;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Mods;

namespace Subcore.Tests;

// Works on a made-up mod repo in a temp folder.
public class ModRepoTests
{
    private string _root = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-test-").FullName;
        Write("About/About.xml", "<ModMetaData><packageId>Test.Mod</packageId><modVersion>1.2.0</modVersion></ModMetaData>");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    [Test]
    public void Finds_what_to_build()
    {
        Assert.That(Targets(), Is.Empty);

        Write("Source/B/B.csproj");
        Write("Source/A/A.csproj");
        Write("Source/A/obj/Generated.csproj");
        Assert.That(Targets(), Is.EqualTo(new[] { "Source/A/A.csproj", "Source/B/B.csproj" }));

        Write("Source/Mod.sln");
        Assert.That(Targets(), Is.EqualTo(new[] { "Source/Mod.sln" }));

        Write("Mod.slnx");
        Write("Mod.sln");
        Assert.That(Targets(), Is.EqualTo(new[] { "Mod.slnx" }));

        Write("Other.slnx");
        Assert.That(Targets, Throws.TypeOf<SubcoreException>().With.Message.Contains("subcore.json"));

        Write("subcore.json", """{ "solution": "Other.slnx" }""");
        Assert.That(Targets(), Is.EqualTo(new[] { "Other.slnx" }));
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("..")]
    [TestCase("a/b")]
    public void Rejects_a_folder_name_that_would_leave_the_mods_folder(string folder)
    {
        Write("subcore.json", $$"""{ "folder": "{{folder}}" }""");

        Assert.That(() => ModRepo.Open(_root), Throws.TypeOf<SubcoreException>());
    }

    [Test]
    public void Ships_only_what_players_need()
    {
        string[] shipped =
        [
            "1.7/Assemblies/Mod.dll", "1.7/Defs/Things.xml", "About/About.xml", "About/Preview.png", "Common/Shaders/Glow.frag.glsl",
            "Compat/Patches/Other.xml", "Extra/notes.txt", "LoadFolders.xml", "Textures/Source/Icon.png",
        ];
        string[] left =
        [
            ".git/config", "1.7/Assemblies/Mod.pdb", "1.7/Assemblies/Mod.xml", "1.7/Defs/.Things.xml.swp", "1.7/Defs/Things.xml~",
            "1.7/Source/Old.cs", "Common/Shaders/Glow.spv-cache", "Common/Assets.zip", "Common/Assets.zip.fingerprint", "README.md",
            "Source/Mod/Mod.cs", "Textures/.gitkeep", "artifacts/Mod.zip",
        ];
        foreach (var file in shipped.Concat(left).Where(file => file != "About/About.xml"))
            Write(file);

        // The empty entry stands for the repo root, which must not ship everything in it.
        Write("LoadFolders.xml", "<loadFolders><v1.7><li>/</li><li>1.7</li><li IfModActive=\"a.b\">Compat</li></v1.7></loadFolders>");
        Write("subcore.json", """{ "extra_files": ["Extra"] }""");

        Assert.That(PlayerFiles.List(ModRepo.Open(_root)).Select(file => file.Path), Is.EqualTo(shipped));
    }

    [TestCase("0Harmony.dll")]
    [TestCase("Assembly-CSharp.dll")]
    [TestCase("System.Text.Json.dll")]
    public void Refuses_to_ship_a_dll_players_already_have(string dll)
    {
        Write("1.7/Assemblies/Mod.dll");
        Assert.That(Errors(), Is.Empty);

        Write($"1.7/Assemblies/{dll}");
        Assert.That(Errors(), Has.Count.EqualTo(1).And.Some.Contains(dll));

        IReadOnlyList<string> Errors() => AssemblyHygiene.Errors(PlayerFiles.List(ModRepo.Open(_root)));
    }

    [Test]
    public void The_same_files_give_the_same_zip()
    {
        Write("Defs/Things.xml");
        var mod = ModRepo.Open(_root);
        var zip = ModPackage.Create(mod, PlayerFiles.List(mod));
        var first = File.ReadAllBytes(zip);

        File.SetLastWriteTimeUtc(Path.Combine(_root, "Defs/Things.xml"), DateTime.UnixEpoch.AddYears(40));
        ModPackage.Create(mod, PlayerFiles.List(mod));
        var second = File.ReadAllBytes(zip);

        using var archive = ZipFile.OpenRead(zip);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(Path.GetRelativePath(_root, zip).Replace('\\', '/'), Is.EqualTo("artifacts/Test.Mod-1.2.0.zip"));
            Assert.That(archive.Entries.Select(e => e.FullName), Is.EqualTo(new[] { "Test.Mod/About/About.xml", "Test.Mod/Defs/Things.xml" }));
            Assert.That(second, Is.EqualTo(first));
        }
    }

    [Test]
    public void A_warning_fails_every_build_not_only_the_first()
    {
        Write("Source/Mod.csproj", """<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>""");
        Write("Source/Mod.cs", "class Mod { void Run() { int unused; } }");
        var tasks = new ModTasks(ModRepo.Open(_root), new ToolRunner(capture: true));

        var builds = new[] { tasks.Build(), tasks.Build() };

        Assert.That(builds, Has.All.Property("Status").EqualTo(StepStatus.Failed).And.All.Property("Output").Contains("CS0168"));
    }

    private IEnumerable<string> Targets() =>
        ModRepo.Open(_root).BuildTargets().Select(target => Path.GetRelativePath(_root, target).Replace('\\', '/')).ToList();

    private void Write(string path, string text = "")
    {
        var file = Path.Combine(_root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }
}
