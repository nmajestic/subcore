using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Game;

namespace Subcore.Tests;

// Runs against a made-up home folder with a Steam library in it, never the real one.
public class PathResolverTests
{
    private string _home = null!;
    private Dictionary<string, string> _variables = null!;

    [SetUp]
    public void SetUp()
    {
        _home = Directory.CreateTempSubdirectory("subcore-test-").FullName;
        _variables = [];
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_home, recursive: true);

    [Test]
    public void Detects_the_game_in_a_second_steam_library()
    {
        var game = AddSteamGame(library: "games/SteamLibrary");

        var paths = Resolver();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(paths.GameDir(), Is.EqualTo(new ResolvedPath(game, "Steam")));
            Assert.That(paths.ModsDir().Path, Is.EqualTo(Path.Combine(game, "Mods")));
        }
    }

    [Test]
    public void Flag_beats_variable_beats_config_beats_detection()
    {
        AddSteamGame(library: ".local/share/Steam");
        string flag = AddGame("flag"), variable = AddGame("variable"), config = AddGame("config");

        Assert.That(Resolver(config: new() { GameDir = "~/config" }).GameDir().Path, Is.EqualTo(config));
        _variables["SUBCORE_GAME_DIR"] = variable;
        Assert.That(Resolver(config: new() { GameDir = "~/config" }).GameDir().Path, Is.EqualTo(variable));
        Assert.That(Resolver(new() { GameDir = flag }, new() { GameDir = "~/config" }).GameDir().Path, Is.EqualTo(flag));
    }

    [Test]
    public void A_wrong_override_is_an_error_and_does_not_fall_back_to_detection()
    {
        AddSteamGame(library: ".local/share/Steam");

        Assert.That(
            () => Resolver(new() { GameDir = Path.Combine(_home, "nope") }).GameDir(),
            Throws.TypeOf<SubcoreException>().With.Message.Contains("nope (from --game-dir) is not a RimWorld 1.7 install"));
    }

    [Test]
    public void A_typo_in_the_config_file_is_an_error()
    {
        var file = Path.Combine(_home, "config.json");
        File.WriteAllText(file, """{ "gamedir": "/games/RimWorld" }""");

        Assert.That(() => SubcoreConfig.Load(file), Throws.TypeOf<SubcoreException>().With.Message.Contains("gamedir"));
    }

    [Test]
    public void Null_collections_in_the_config_file_are_treated_as_empty()
    {
        var file = Path.Combine(_home, "config.json");
        File.WriteAllText(file, """{ "ignore_projects": null, "profiles": null }""");
        var nullProfiles = SubcoreConfig.Load(file);

        File.WriteAllText(file, """{ "profiles": { "default": { "mods": null }, "extra": null } }""");
        var nullMods = SubcoreConfig.Load(file);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(nullProfiles.IgnoreProjects, Is.Empty);
            Assert.That(nullProfiles.Profile("default").Mods, Is.Empty);
            Assert.That(nullMods.Profile("default").Mods, Is.Empty);
            Assert.That(nullMods.Profile("extra").Mods, Is.Empty);
        }
    }

    [Test]
    public void Reads_the_game_version_from_the_assembly_version()
    {
        Assert.That(GameInstall.VersionFromAssembly(new Version(1, 7, 9833, 26819)), Is.EqualTo("1.7.5028 rev893"));
    }

    private PathResolver Resolver(PathOverrides? overrides = null, SubcoreConfig? config = null)
    {
        var host = new HostEnvironment(_home, _variables.GetValueOrDefault) { IsWindows = false };
        return new PathResolver(host, config ?? new SubcoreConfig(), overrides ?? new PathOverrides());
    }

    private string AddSteamGame(string library)
    {
        library = Path.GetFullPath(Path.Combine(_home, library));
        var game = AddGame(Path.Combine(library, "steamapps", "common", "RimWorld"));
        File.WriteAllText(Path.Combine(library, "steamapps", "appmanifest_294100.acf"), """
            "AppState"
            {
            	"appid"		"294100"
            	"installdir"		"RimWorld"
            }
            """);

        // The first entry is stale: it lists the game, but there is no manifest in it.
        var steam = Directory.CreateDirectory(Path.Combine(_home, ".local", "share", "Steam", "steamapps")).FullName;
        var escapedMoved = Path.Combine(_home, "moved").Replace("\\", "\\\\");
        var escapedLibrary = library.Replace("\\", "\\\\");
        File.WriteAllText(Path.Combine(steam, "libraryfolders.vdf"), $$"""
            "libraryfolders"
            {
            	"0"
            	{
            		"path"		"{{escapedMoved}}"
            		"apps" { "294100" "1" }
            	}
            	"1"
            	{
            		"path"		"{{escapedLibrary}}"
            		"apps" { "294100" "1" }
            	}
            }
            """);
        return game;
    }

    private string AddGame(string folder)
    {
        var game = Path.GetFullPath(Path.Combine(_home, folder));
        foreach (var file in new[] { "Version.txt", "Assembly-CSharp.dll", "Data/Core/About/About.xml" })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(game, file))!);
            File.WriteAllText(Path.Combine(game, file), "");
        }

        return game;
    }
}
