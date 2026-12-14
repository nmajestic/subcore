using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.LoadOrder;

namespace Subcore.Tests;

// Runs against a made-up Steam library with made-up mods in it.
public class LoadOrderTests
{
    private string _library = null!;

    [SetUp]
    public void SetUp()
    {
        _library = Directory.CreateTempSubdirectory("subcore-test-").FullName;
        Write("appmanifest_294100.acf", """
            "AppState"
            {
            	"installdir" "RimWorld"
            	"InstalledDepots" { "11" { "dlcappid" "1" } "21" { "dlcappid" "2" } }
            }
            """);
        Write("workshop/appworkshop_294100.acf", """
            "AppWorkshop" { "WorkshopItemsInstalled" { "101" { "size" "1" } "102" { "size" "1" } } }
            """);

        Mod("common/RimWorld/Data/Core", "Ludeon.RimWorld");
        Mod("common/RimWorld/Data/Alpha", "Ludeon.RimWorld.Alpha", "<steamAppId>2</steamAppId>");
        Mod("common/RimWorld/Data/Zeta", "Ludeon.RimWorld.Zeta", "<steamAppId>1</steamAppId>");
        Mod("common/RimWorld/Data/Removed", "Ludeon.RimWorld.Removed", "<steamAppId>3</steamAppId>");
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_library, recursive: true);

    [Test]
    public void Orders_what_the_mod_needs_and_nothing_else()
    {
        Local("Test.Mod", Depends("test.library") + "<loadAfter><li>test.unrelated</li></loadAfter>");
        Local("test.library", Depends("Test.Framework"));
        Local("Test.Unrelated");
        Local("test.link");
        Write("common/RimWorld/Mods/Broken/About/About.xml", "<ModMetaData>");
        Workshop("101", "Test.Framework", Depends("test.base") + """
            <loadBefore><li>Test.Library</li></loadBefore>
            <loadBeforeByVersion><v1.7><li>Ludeon.RimWorld</li></v1.7></loadBeforeByVersion>
            """);
        Workshop("102", "test.base");

        var order = Resolve("test.mod", "test.link");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(order.Mods.Select(mod => mod.ActiveId), Is.EqualTo(new[]
            {
                "test.base", "test.framework", "ludeon.rimworld", "ludeon.rimworld.zeta", "ludeon.rimworld.alpha",
                "test.library", "test.link", "test.mod",
            }));
            Assert.That(order.KnownExpansions, Is.EqualTo(new[] { "ludeon.rimworld.zeta", "ludeon.rimworld.alpha" }));
            Assert.That(order.Warnings, Has.Count.EqualTo(1).And.Some.Contains("Broken"));
        }
    }

    [Test]
    public void Names_every_missing_dependency_and_who_needs_it()
    {
        Local("test.mod", Depends("test.library", "test.absent"));
        Local("test.library", Depends("test.unsubscribed"));
        Workshop("999", "test.unsubscribed");

        Assert.That(() => Resolve("test.mod"), Throws.TypeOf<SubcoreException>().With.Message
            .Contains("test.absent), needed by test.mod: https://example.com/test.absent").And.Message
            .Contains("test.unsubscribed), needed by test.library"));
    }

    [Test]
    public void Shows_the_rules_that_contradict_each_other()
    {
        Local("test.mod", Depends("test.library") + "<loadAfter><li>test.library</li></loadAfter>");
        Local("test.library", "<loadAfter><li>test.mod</li></loadAfter>");

        Assert.That(() => Resolve("test.mod"), Throws.TypeOf<SubcoreException>().With.Message
            .Contains("test.mod before test.library: test.library has loadAfter test.mod").And.Message
            .Contains("test.library before test.mod: test.mod has loadAfter test.library"));
    }

    [Test]
    public void The_local_copy_of_a_mod_wins_over_the_workshop_copy()
    {
        Local("test.mod", Depends("test.library_steam"));
        Local("test.library");
        Workshop("101", "Test.Library");

        var order = Resolve("test.mod");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(order.Mods.Select(mod => mod.ActiveId), Does.Contain("test.library").And.Not.Contain("test.library_steam"));
            Assert.That(order.Warnings, Has.Count.EqualTo(1).And.Some.Contains("test.library is installed more than once"));
            Assert.That(Resolve("test.library_steam").Mods[^1].ActiveId, Is.EqualTo("test.library_steam"));
        }
    }

    private ResolvedOrder Resolve(string mod, params string[] extraMods) =>
        LoadOrderResolver.Resolve(ModCatalog.Load(Path.Combine(_library, "steamapps/common/RimWorld")), mod, extraMods, strict: true);

    private static string Depends(params string[] ids) =>
        $"<modDependencies>{string.Concat(ids.Select(id => $"<li><packageId>{id}</packageId><displayName>Name</displayName><downloadUrl>https://example.com/{id}</downloadUrl></li>"))}</modDependencies>";

    private void Local(string id, string about = "") => Mod($"common/RimWorld/Mods/{id}", id, about);

    private void Workshop(string item, string id, string about = "") => Mod($"workshop/content/294100/{item}", id, about);

    private void Mod(string folder, string id, string about = "") =>
        Write($"{folder}/About/About.xml", $"<ModMetaData><packageId>{id}</packageId><supportedVersions><li>1.7</li></supportedVersions>{about}</ModMetaData>");

    private void Write(string path, string text)
    {
        var file = Path.Combine(_library, "steamapps", path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }
}
