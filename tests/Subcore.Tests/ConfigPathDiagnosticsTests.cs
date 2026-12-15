using NUnit.Framework;
using Subcore.Core.Configuration;

namespace Subcore.Tests;

public class ConfigPathDiagnosticsTests
{
    private string _temp = null!;
    private string _home = null!;
    private Dictionary<string, string> _variables = null!;

    [SetUp]
    public void SetUp()
    {
        _temp = Directory.CreateTempSubdirectory("subcore-diag-test-").FullName;
        _home = Path.Combine(_temp, "home");
        Directory.CreateDirectory(_home);

        _variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["HOME"] = _home,
            ["USERPROFILE"] = _home,
            ["XDG_CONFIG_HOME"] = Path.Combine(_temp, "xdg-config"),
            ["APPDATA"] = Path.Combine(_temp, "appdata"),
            ["LOCALAPPDATA"] = Path.Combine(_temp, "localappdata"),
            ["XDG_CACHE_HOME"] = Path.Combine(_temp, "xdg-cache"),
            ["ProgramFiles"] = Path.Combine(_temp, "ProgramFiles"),
            ["ProgramFiles(x86)"] = Path.Combine(_temp, "ProgramFilesX86"),
        };
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_temp, recursive: true);

    [Test]
    public void InspectPaths_valid_config_game_populates_version_and_autodetects_mods_dir()
    {
        var gameDir = CreateFakeGame("rimworld", version: "1.7.5028 rev893");
        var host = CreateHost();
        var config = new SubcoreConfig { GameDir = gameDir };

        var results = ConfigPathDiagnostics.InspectPaths(host, config);
        var byKey = results.ToDictionary(r => r.Key);

        Assert.That(results.Select(r => r.Key), Is.EqualTo(new[] { "game_dir", "mods_dir", "projects_dir", "docs_site_path" }));

        using (Assert.EnterMultipleScope())
        {
            var game = byKey["game_dir"];
            Assert.That(game.SourceKind, Is.EqualTo(PathSourceKind.ConfigFile));
            Assert.That(game.SourceLabel, Is.EqualTo("config.json"));
            Assert.That(game.ConfiguredValue, Is.EqualTo(gameDir));
            Assert.That(game.ResolvedPath, Is.EqualTo(gameDir));
            Assert.That(game.IsValid, Is.True);
            Assert.That(game.RimWorldVersion, Is.EqualTo("1.7.5028 rev893"));
            Assert.That(game.Badge, Does.StartWith("ok (1.7.5028 rev893"));

            var mods = byKey["mods_dir"];
            Assert.That(mods.SourceKind, Is.EqualTo(PathSourceKind.AutoDetected));
            Assert.That(mods.SourceLabel, Is.EqualTo("auto-detected (game folder)"));
            Assert.That(mods.ResolvedPath, Is.EqualTo(Path.Combine(gameDir, "Mods")));
            Assert.That(mods.IsValid, Is.True);
            Assert.That(mods.Badge, Is.EqualTo("ok (created on launch)"));
        }

        Directory.CreateDirectory(Path.Combine(gameDir, "Mods"));
        var afterModsCreated = ConfigPathDiagnostics.InspectPaths(host, config).Single(r => r.Key == "mods_dir");
        Assert.That(afterModsCreated.Badge, Is.EqualTo("ok"));
    }

    [Test]
    public void InspectPaths_environment_variables_override_config_file()
    {
        var configGame = CreateFakeGame("config-game", version: "1.7.1000 rev1");
        var envGame = CreateFakeGame("env-game", version: "1.7.2000 rev2");
        var configProjects = Directory.CreateDirectory(Path.Combine(_temp, "config-projects")).FullName;
        var envProjects = Directory.CreateDirectory(Path.Combine(_temp, "env-projects")).FullName;
        var envMods = Directory.CreateDirectory(Path.Combine(_temp, "env-mods")).FullName;

        _variables["SUBCORE_GAME_DIR"] = envGame;
        _variables["SUBCORE_PROJECTS_DIR"] = envProjects;
        _variables["SUBCORE_MODS_DIR"] = envMods;

        var config = new SubcoreConfig
        {
            GameDir = configGame,
            ProjectsDir = configProjects,
        };

        var byKey = ConfigPathDiagnostics.InspectPaths(CreateHost(), config).ToDictionary(r => r.Key);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(byKey["game_dir"].SourceKind, Is.EqualTo(PathSourceKind.Environment));
            Assert.That(byKey["game_dir"].SourceLabel, Is.EqualTo("env (SUBCORE_GAME_DIR)"));
            Assert.That(byKey["game_dir"].ResolvedPath, Is.EqualTo(envGame));
            Assert.That(byKey["game_dir"].RimWorldVersion, Is.EqualTo("1.7.2000 rev2"));

            Assert.That(byKey["mods_dir"].SourceKind, Is.EqualTo(PathSourceKind.Environment));
            Assert.That(byKey["mods_dir"].SourceLabel, Is.EqualTo("env (SUBCORE_MODS_DIR)"));
            Assert.That(byKey["mods_dir"].ResolvedPath, Is.EqualTo(envMods));
            Assert.That(byKey["mods_dir"].IsValid, Is.True);

            Assert.That(byKey["projects_dir"].SourceKind, Is.EqualTo(PathSourceKind.Environment));
            Assert.That(byKey["projects_dir"].SourceLabel, Is.EqualTo("env (SUBCORE_PROJECTS_DIR)"));
            Assert.That(byKey["projects_dir"].ResolvedPath, Is.EqualTo(envProjects));
            Assert.That(byKey["projects_dir"].IsValid, Is.True);
        }
    }

    [Test]
    public void InspectPaths_missing_or_invalid_game_dir_never_throws_and_reports_details()
    {
        var host = CreateHost();

        var notFound = ConfigPathDiagnostics.InspectPaths(host, new SubcoreConfig()).ToDictionary(r => r.Key);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(notFound["game_dir"].SourceKind, Is.EqualTo(PathSourceKind.NotSet));
            Assert.That(notFound["game_dir"].IsValid, Is.False);
            Assert.That(notFound["game_dir"].Badge, Is.EqualTo("missing"));
            Assert.That(notFound["game_dir"].Detail, Is.Not.Null.And.Not.Empty);

            Assert.That(notFound["mods_dir"].SourceKind, Is.EqualTo(PathSourceKind.NotSet));
            Assert.That(notFound["mods_dir"].IsValid, Is.False);
            Assert.That(notFound["mods_dir"].Badge, Is.EqualTo("missing"));
        }

        var emptyDir = Directory.CreateDirectory(Path.Combine(_temp, "not-rimworld")).FullName;
        var invalidInstall = ConfigPathDiagnostics.InspectPaths(host, new SubcoreConfig { GameDir = emptyDir })
            .Single(r => r.Key == "game_dir");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(invalidInstall.SourceKind, Is.EqualTo(PathSourceKind.ConfigFile));
            Assert.That(invalidInstall.IsValid, Is.False);
            Assert.That(invalidInstall.Badge, Is.EqualTo("invalid"));
            Assert.That(invalidInstall.Detail, Does.Contain("not a RimWorld 1.7 install"));
        }

        var missingDir = Path.Combine(_temp, "does-not-exist");
        var missingConfigured = ConfigPathDiagnostics.InspectPaths(host, new SubcoreConfig { GameDir = missingDir })
            .Single(r => r.Key == "game_dir");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(missingConfigured.SourceKind, Is.EqualTo(PathSourceKind.ConfigFile));
            Assert.That(missingConfigured.IsValid, Is.False);
            Assert.That(missingConfigured.Badge, Is.EqualTo("invalid"));
            Assert.That(missingConfigured.Detail, Does.Contain(missingDir));
        }
    }

    [Test]
    public void InspectPaths_docs_site_path_handles_unset_existing_and_missing()
    {
        var host = CreateHost();

        var unset = ConfigPathDiagnostics.InspectPaths(host, new SubcoreConfig())
            .Single(r => r.Key == "docs_site_path");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(unset.SourceKind, Is.EqualTo(PathSourceKind.NotSet));
            Assert.That(unset.SourceLabel, Is.EqualTo("not set (optional)"));
            Assert.That(unset.IsValid, Is.True);
            Assert.That(unset.Badge, Is.EqualTo("optional"));
        }

        var configDir = Path.GetDirectoryName(SubcoreConfig.FilePath(host))!;
        var docsDir = Directory.CreateDirectory(Path.Combine(configDir, "docs-site")).FullName;
        var existing = ConfigPathDiagnostics.InspectPaths(host, new SubcoreConfig { DocsSitePath = "docs-site" })
            .Single(r => r.Key == "docs_site_path");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(existing.SourceKind, Is.EqualTo(PathSourceKind.ConfigFile));
            Assert.That(existing.SourceLabel, Is.EqualTo("config.json"));
            Assert.That(existing.ResolvedPath, Is.EqualTo(docsDir));
            Assert.That(existing.IsValid, Is.True);
            Assert.That(existing.Badge, Is.EqualTo("ok"));
        }

        var missing = ConfigPathDiagnostics.InspectPaths(host, new SubcoreConfig { DocsSitePath = "missing-docs" })
            .Single(r => r.Key == "docs_site_path");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(missing.SourceKind, Is.EqualTo(PathSourceKind.ConfigFile));
            Assert.That(missing.IsValid, Is.False);
            Assert.That(missing.Badge, Is.EqualTo("missing"));
        }
    }

    [Test]
    public void ScanInstalledMods_returns_sorted_deduplicated_mods_and_skips_invalid_folders()
    {
        var modsDir = Path.Combine(_temp, "mods");
        Directory.CreateDirectory(modsDir);

        WriteMod(modsDir, "ZetaFolder", "<ModMetaData><packageId>  Zeta.Mod  </packageId><name>  Zeta Mod </name></ModMetaData>");
        WriteMod(modsDir, "AlphaFolder", "<ModMetaData><packageId>alpha.mod</packageId></ModMetaData>");
        WriteMod(modsDir, "DuplicateFolder", "<ModMetaData><packageId>ALPHA.MOD</packageId><name>Duplicate Alpha</name></ModMetaData>", fileName: "about.xml");
        WriteMod(modsDir, "BrokenXml", "<ModMetaData><packageId>broken.mod");
        WriteMod(modsDir, "MissingPackageId", "<ModMetaData><name>No Id</name></ModMetaData>");
        Directory.CreateDirectory(Path.Combine(modsDir, "NoAboutFolder"));

        var mods = ConfigPathDiagnostics.ScanInstalledMods(modsDir);

        Assert.That(mods, Has.Count.EqualTo(2));
        using (Assert.EnterMultipleScope())
        {
            Assert.That(mods[0].PackageId, Is.EqualTo("alpha.mod"));
            Assert.That(mods[0].Name, Is.AnyOf("AlphaFolder", "Duplicate Alpha"));
            Assert.That(mods[1].PackageId, Is.EqualTo("zeta.mod"));
            Assert.That(mods[1].Name, Is.EqualTo("Zeta Mod"));
            Assert.That(mods[1].FolderPath, Is.EqualTo(Path.Combine(modsDir, "ZetaFolder")));
        }
    }

    [Test]
    public void InspectPaths_malformed_paths_do_not_throw_and_mark_invalid()
    {
        var host = CreateHost();
        var badPath = "/tmp/bad\0path";
        var config = new SubcoreConfig
        {
            GameDir = badPath,
            ModsDir = badPath,
            ProjectsDir = badPath,
            DocsSitePath = badPath,
        };

        var results = ConfigPathDiagnostics.InspectPaths(host, config);
        Assert.That(results, Has.Count.EqualTo(4));
        using (Assert.EnterMultipleScope())
        {
            foreach (var item in results)
            {
                Assert.That(item.IsValid, Is.False, $"Expected {item.Key} to be invalid");
                Assert.That(item.Badge, Is.EqualTo("invalid"), $"Expected {item.Key} badge to be 'invalid'");
                Assert.That(item.Detail, Is.Not.Null.And.Not.Empty, $"Expected {item.Key} detail to be non-empty");
            }
        }
    }

    [Test]
    public void ScanInstalledMods_returns_empty_for_null_whitespace_or_missing_directory()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ConfigPathDiagnostics.ScanInstalledMods(null), Is.Empty);
            Assert.That(ConfigPathDiagnostics.ScanInstalledMods("   "), Is.Empty);
            Assert.That(ConfigPathDiagnostics.ScanInstalledMods(Path.Combine(_temp, "no-such-mods")), Is.Empty);
        }
    }

    private HostEnvironment CreateHost() => new(_home, _variables.GetValueOrDefault);

    private string CreateFakeGame(string name, string version)
    {
        var dir = Path.Combine(_temp, name);
        Directory.CreateDirectory(Path.Combine(dir, "Data", "Core", "About"));
        File.WriteAllText(Path.Combine(dir, "Version.txt"), version);
        File.WriteAllText(Path.Combine(dir, "Assembly-CSharp.dll"), "");
        File.WriteAllText(Path.Combine(dir, "Data", "Core", "About", "About.xml"), "<ModMetaData><packageId>Ludeon.RimWorld</packageId></ModMetaData>");
        return dir;
    }

    private static void WriteMod(string modsDir, string folderName, string aboutXml, string fileName = "About.xml")
    {
        var aboutDir = Path.Combine(modsDir, folderName, "About");
        Directory.CreateDirectory(aboutDir);
        File.WriteAllText(Path.Combine(aboutDir, fileName), aboutXml);
    }
}
