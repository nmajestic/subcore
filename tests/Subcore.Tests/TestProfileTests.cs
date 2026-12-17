using System.Diagnostics;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;

namespace Subcore.Tests;

public class TestProfileTests
{
    private const string GameFolder = "unity3d/Ludeon Studios/RimWorld by Ludeon Studios";

    private string _home = null!;
    private HostEnvironment _host = null!;
    private TestProfile _profile = null!;
    private int? _game;

    [SetUp]
    public void SetUp()
    {
        _home = Directory.CreateTempSubdirectory("subcore-test-").FullName;
        _host = new HostEnvironment(_home, _ => null);
        _profile = TestProfile.Open(_host);
        _game = null;
    }

    [TearDown]
    public void TearDown()
    {
        if (_game is not null)
            Kill();
        FakeGame.DeleteDirectoryWithRetry(_home);
    }

    [Test]
    public void Writes_the_mod_list_in_the_games_format()
    {
        _profile.Write(["old.mod"], [], "1.7.1 rev1");
        _profile.Write(["test.library", "ludeon.rimworld", "ludeon.rimworld.royalty", "test.mod"], ["ludeon.rimworld.royalty"], "1.7.5028 rev893");

        Assert.That(File.ReadAllBytes(Config("ModsConfig.xml")), Is.EqualTo("""
            <?xml version="1.0" encoding="utf-8"?>
            <ModsConfigData>
              <version>1.7.5028 rev893</version>
              <activeMods>
                <li>test.library</li>
                <li>ludeon.rimworld</li>
                <li>ludeon.rimworld.royalty</li>
                <li>test.mod</li>
              </activeMods>
              <knownExpansions>
                <li>ludeon.rimworld.royalty</li>
              </knownExpansions>
            </ModsConfigData>
            """u8.ToArray()));
    }

    [Test]
    public void Sets_its_prefs_and_keeps_the_others()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Config("Prefs.xml"))!);
        File.WriteAllText(Config("Prefs.xml"), "<PrefsData><volumeGame>0.3</volumeGame><devMode>False</devMode></PrefsData>");

        _profile.Write(["ludeon.rimworld"], [], "1.7.5028 rev893");

        Assert.That(File.ReadAllText(Config("Prefs.xml")), Is.EqualTo("""
            <?xml version="1.0" encoding="utf-8"?>
            <PrefsData>
              <volumeGame>0.3</volumeGame>
              <devMode>True</devMode>
              <runInBackground>True</runInBackground>
              <volumeMaster>0</volumeMaster>
            </PrefsData>
            """));
    }

    [Test]
    [Platform("Linux", Reason = "Tests Linux XDG_CONFIG_HOME isolation via /bin/sh")]
    public void A_run_that_is_killed_leaves_the_players_folder_alone()
    {
        var player = Directory.CreateDirectory(Path.Combine(_home, ".config", GameFolder, "Config")).FullName;
        File.WriteAllText(Path.Combine(player, "ModsConfig.xml"), "the player's own");
        var before = Snapshot();

        _profile.Write(["ludeon.rimworld"], [], "1.7.5028 rev893");
        Start($"""
            cd "$XDG_CONFIG_HOME/{GameFolder}" && echo reset > Config/ModsConfig.xml && mkdir Logs && echo started > Logs/Player.log
            sleep 60
            """);
        Assert.That(() => File.Exists(_profile.PlayerLog), Is.True.After(5000, 20));
        Kill();

        Assert.That(Snapshot(), Is.EqualTo(before));

        List<(string, DateTime, string?)> Snapshot() =>
            [.. Directory.GetFileSystemEntries(Path.Combine(_home, ".config"), "*", SearchOption.AllDirectories)
                .Order()
                .Select(path => (path, File.GetLastWriteTimeUtc(path), File.Exists(path) ? File.ReadAllText(path) : null))];
    }

    [Test]
    public void The_game_keeps_the_profile_locked_until_it_dies()
    {
        using (var held = _profile.TryLock())
        {
            Assert.That(held, Is.Not.Null);
            Assert.That(_profile.TryLock(), Is.Null);
            Assert.That(_profile.GamePid, Is.Null);
            _game = FakeGame.StartIdleProcess(held!, _home);
        }

        // Closing the lock is all that is left of the starter, as when Subcore exits.
        using (Assert.EnterMultipleScope())
        {
            Assert.That(_profile.TryLock(), Is.Null);
            Assert.That(_profile.GamePid, Is.EqualTo(_game));
            Assert.That(TestProfile.Running(_host).Select(profile => profile.Root), Is.EqualTo(new[] { _profile.Root }));
            Assert.That(TestProfile.Open(_host, headless: true).InUse, Is.False);
        }

        Kill();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(_profile.GamePid, Is.Null);
            Assert.That(TestProfile.Running(_host), Is.Empty);
            using var again = _profile.TryLock();
            Assert.That(again, Is.Not.Null);
        }
    }

    [Test]
    [Platform("Linux", Reason = "Inspects /proc/<pid>/stat and /proc/<pid>/fd for posix_spawn isolation")]
    public void The_game_is_cut_off_from_subcore()
    {
        var game = Directory.CreateDirectory(Path.Combine(_home, "game")).FullName;
        var report = Path.Combine(_home, "report");

        // Field 5 is the process group, and field 6 the session.
        Start($"""
            echo "$PWD $EXTRA" $(cut -d' ' -f5,6 /proc/$$/stat) > "{report}.new"
            mv "{report}.new" "{report}"
            exec sleep 60
            """, game);
        Assert.That(() => File.Exists(report), Is.True.After(5000, 20));

        // Read from outside, because a shell opens files of its own while it runs a command.
        var files = new DirectoryInfo($"/proc/{_game}/fd").GetFiles().OrderBy(file => file.Name).Select(file => file.LinkTarget);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(File.ReadAllLines(report), Is.EqualTo(new[] { $"{game} ünicode with spaces {_game} {_game}" }));
            Assert.That(files, Is.EqualTo(new[] { "/dev/null", "/dev/null", "/dev/null", $"{_profile.Root}.lock" }));
        }
    }

    [Test]
    public void A_game_that_does_not_start_frees_the_profile()
    {
        using (var held = _profile.TryLock()!)
            Assert.That(() => held.Start("/nope/RimWorld", [], _home), Throws.TypeOf<SubcoreException>().With.Message.Contains("/nope/RimWorld"));

        Assert.That(_profile.InUse, Is.False);
    }

    [TestCase("")]
    [TestCase("..")]
    [TestCase("../other")]
    [TestCase("/tmp")]
    [TestCase("a.headless")]
    [TestCase("a\n")]
    public void Refuses_names_that_could_leave_the_profiles_folder(string name)
    {
        Assert.That(() => TestProfile.Open(_host, name), Throws.TypeOf<SubcoreException>().With.Message.Contains("not a valid profile name"));
    }

    [Test]
    public void Reads_named_profiles_from_the_config_file()
    {
        var file = Path.Combine(_home, "config.json");
        File.WriteAllText(file, """{ "profiles": { "quicktest": { "mods": ["test.library"] } } }""");

        var config = SubcoreConfig.Load(file);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(config.Profile("quicktest").Mods, Is.EqualTo(new[] { "test.library" }));
            Assert.That(config.Profile(TestProfile.DefaultName).Mods, Is.Empty);
            Assert.That(() => config.Profile("quiktest"), Throws.TypeOf<SubcoreException>().With.Message.Contains("one of: quicktest, default"));
        }
    }

    private string Config(string file) => Path.Combine(_profile.DataFolder, "Config", file);

    private void Start(string script, string? workingDir = null)
    {
        using var held = _profile.TryLock()!;
        _game = held.Start("/bin/sh", ["-c", script], workingDir ?? _home, new Dictionary<string, string> { ["EXTRA"] = "ünicode with spaces" });
    }

    private void Kill()
    {
        if (OperatingSystem.IsWindows())
        {
            FakeGame.KillProcess(_game!.Value);
        }
        else
        {
            using var kill = Process.Start("/bin/sh", ["-c", $"kill -s KILL -- -{_game}"]);
            kill.WaitForExit();
        }

        _game = null;
        Assert.That(() => _profile.InUse, Is.False.After(5000, 20));
    }
}
