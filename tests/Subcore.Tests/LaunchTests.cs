using System.Diagnostics;
using System.Runtime.Versioning;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;
using Subcore.Core.Mods;

namespace Subcore.Tests;

// Runs against a made-up install, where the game is a shell script that writes a log.
[SupportedOSPlatform("linux")]
public class LaunchTests
{
    private const string Ready = """
        log 01.000 "[Subcore Link] active-mods=ludeon.rimworld,subcore.link,test.mod"
        log 04.500 "[Subcore Link] menu-ready"
        log 12.300 "[Subcore Link] map-ready"
        exec sleep 60
        """;

    private string _temp = null!;
    private string _game = null!;
    private HostEnvironment _host = null!;
    private ModRepo _mod = null!;
    private int _hour;
    private PathOverrides _paths = null!;

    [SetUp]
    public void SetUp()
    {
        _hour = 10;
        _temp = Directory.CreateTempSubdirectory("subcore-test-").FullName;
        _game = Path.Combine(_temp, "game");
        _host = new HostEnvironment(_temp, _ => null);
        _paths = new PathOverrides(GameDir: _game);
        Write("game/Version.txt", "1.7.5028 rev893");
        Write("game/Assembly-CSharp.dll", "");
        Write("game/Data/Core/About/About.xml", "<ModMetaData><packageId>Ludeon.RimWorld</packageId></ModMetaData>");
        _mod = ModRepo.Open(WriteMod("repo"));
        WriteMod("game/Mods/test.mod");
    }

    [TearDown]
    public void TearDown()
    {
        foreach (var profile in TestProfile.Running(_host))
            GameStopper.Stop(profile);
        Directory.Delete(_temp, recursive: true);
    }

    [TestCase(true, 12.3, "-NoCrashDialog -quicktest -NoWindow 1")]
    [TestCase(false, 4.5, "-NoCrashDialog -NoWindow 1")]
    public void Waits_for_the_map_or_the_menu(bool map, double seconds, string expected)
    {
        Game($"""echo "$* $SUBCORE_LINK" > "{_temp}/args" """ + "\n" + Ready);

        var game = Launch(new() { Map = map });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(game.LoadSeconds, Is.EqualTo(seconds));
            Assert.That(game.ActiveMods, Is.EqualTo(new[] { "ludeon.rimworld", "subcore.link", "test.mod" }));
            Assert.That(game.Profile.GamePid, Is.EqualTo(game.Pid));
            Assert.That(File.ReadAllText(Path.Combine(_temp, "args")).Trim(), Is.EqualTo(expected));
            Assert.That(TestRun.Load(game.Profile)!.Mods.Select(mod => mod.PackageId), Is.EqualTo(game.ActiveMods).IgnoreCase);
        }
    }

    [TestCase("log 01.000 '[Subcore Link] active-mods=ludeon.rimworld,subcore.link'", "did not load: test.mod")]
    [TestCase("log 01.000 'Exception from asynchronous event: System.Exception: oops'", "oops")]
    [TestCase("log 01.000 'Resetting mods config and trying again.'", "turned them all off")]
    [TestCase("log 01.000 '=== CRASH ===' Crash", "The game crashed")]
    [TestCase("touch '../Crashes/report.zip'; exec sleep 4", "The game crashed before")]
    [TestCase("", "not ready after 2 seconds")]
    public void A_launch_that_fails_says_why_and_leaves_no_game(string script, string problem)
    {
        Game(script + "\nexec sleep 60");

        var error = Assert.Throws<LaunchException>(() => Launch(new() { Timeout = TimeSpan.FromSeconds(2) }))!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(error.Message, Does.Contain(problem).And.Contain(error.Log));
            Assert.That(TestProfile.Running(_host), Is.Empty);
        }
    }

    [Test]
    public void The_log_of_the_run_before_does_not_count()
    {
        Game(Ready);
        GameStopper.Stop(Launch().Profile);

        // The old log says that the game is ready. First it stays there, then it is replaced soon after the start.
        Game("exit 1", log: false);
        Assert.That(() => Launch(), Throws.TypeOf<LaunchException>().With.Message.Contains("closed before it was ready"));
        Game("exec sleep 60", before: "sleep 0.1");
        Assert.That(
            () => Launch(new() { Timeout = TimeSpan.FromSeconds(2) }),
            Throws.TypeOf<LaunchException>().With.Message.Contains("not ready after"));

        // It can even name the new game's process id.
        Game(Ready, year: 2000);
        Assert.That(
            () => Launch(new() { Timeout = TimeSpan.FromSeconds(2) }),
            Throws.TypeOf<LaunchException>().With.Message.Contains("not ready after"));
    }

    [Test]
    public void A_second_game_needs_restart()
    {
        Game(Ready);
        var first = Launch();

        Assert.That(() => Launch(), Throws.TypeOf<SubcoreException>().With.Message.Contains("--restart"));
        Assert.That(first.Profile.GamePid, Is.EqualTo(first.Pid));

        var second = Launch(new() { Restart = true });
        Assert.That(TestProfile.Running(_host).Single().GamePid, Is.EqualTo(second.Pid).And.Not.EqualTo(first.Pid));
        Assert.That(Directory.Exists($"/proc/{first.Pid}"), Is.False, "an ended game must not stay behind as a zombie");
    }

    [Test]
    public void A_launch_that_was_replaced_leaves_the_new_game_alone()
    {
        Game("exec sleep 60");
        var replaced = Task.Run(() => Launch(new() { Timeout = TimeSpan.FromSeconds(30) }));
        Assert.That(() => TestProfile.Running(_host).Any(profile => profile.GamePid is not null), Is.True.After(5000, 20));
        Game(Ready);

        var game = Launch(new() { Restart = true });

        Assert.That(async () => await replaced, Throws.TypeOf<LaunchException>());
        Assert.That(game.Profile.GamePid, Is.EqualTo(game.Pid));
    }

    [Test]
    public void Waiting_tells_a_game_that_closed_from_one_that_was_killed()
    {
        Game(Ready.Replace("exec sleep 60", """
            while [ ! -e close ]; do sleep 0.05; done
            echo '2999-12-14 23:00:00.000  INFO Log closed.' >> Player.log
            """));
        var closed = Launch();
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(closed.Profile.PlayerLog)!, "close"), "");
        Assert.That(() => Launcher().WaitForExit(closed, default), Throws.Nothing);

        Game(Ready);
        var killed = Launch();
        Process.GetProcessById(killed.Pid).Kill();
        Assert.That(() => Launcher().WaitForExit(killed, default), Throws.TypeOf<LaunchException>().With.Message.Contains("was killed"));
    }

    [Test]
    public void A_window_does_not_need_niri()
    {
        Game(Ready);
        Assert.That(() => Launch(new() { ShowWindow = true }), Throws.Nothing);
    }

    [Test]
    public void A_mod_can_be_named_like_the_computer()
    {
        // The name of the computer is hidden in what Subcore shows of a log.
        var id = $"{Environment.MachineName}.mod";
        _mod = ModRepo.Open(WriteMod("named", id));
        WriteMod("game/Mods/named", id);
        Game(Ready.Replace("test.mod", id));

        Assert.That(Launch().ActiveMods, Does.Contain(id));
    }

    [Test]
    public void Only_launches_a_mod_that_is_deployed()
    {
        Directory.Delete(Path.Combine(_game, "Mods/test.mod"), recursive: true);

        Assert.That(() => Launch(), Throws.TypeOf<SubcoreException>().With.Message.Contains($"subcore deploy {_mod.Root}"));

        // With deploys going elsewhere, a copy in the game's folder would be an old one.
        WriteMod("game/Mods/test.mod");
        Game(Ready);
        _paths = _paths with { ModsDir = Directory.CreateDirectory(Path.Combine(_temp, "elsewhere")).FullName };
        Assert.That(() => Launch(), Throws.TypeOf<SubcoreException>().With.Message.Contains("elsewhere"));
    }

    [Test]
    public void An_interrupted_launch_closes_the_game()
    {
        Game("exec sleep 60");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        Assert.That(() => Launch(stop: stop.Token), Throws.TypeOf<LaunchException>().With.Message.Contains("Interrupted"));
        Assert.That(TestProfile.Running(_host), Is.Empty);
    }

    private LaunchedGame Launch(LaunchOptions? options = null, CancellationToken stop = default) =>
        Launcher().Launch(_mod, options ?? new(), stop);

    private GameLauncher Launcher()
    {
        var config = new SubcoreConfig();
        return new GameLauncher(_host, config, new PathResolver(_host, config, _paths), _ => { });
    }

    /// <summary>Sets what the game does, and starts its log an hour after that of the last one. <c>log</c> takes the second, the message, and optionally the category.</summary>
    private void Game(string script, bool log = true, string before = "", int year = 2999)
    {
        _hour++;
        var file = Write("game/RimWorld", $$"""
            #!/bin/sh
            log() { echo "{{year}}-12-14 {{_hour}}:00:$1  INFO [${3:-Verse}] $2" >> Player.log; }
            cd "$XDG_CONFIG_HOME/unity3d/Ludeon Studios/RimWorld by Ludeon Studios" && mkdir -p Logs Crashes && cd Logs || exit 1
            {{before}}
            {{(log ? $$"""printf 'Started:   {{year}}-12-14 {{_hour}}:00:00.000 +00:00\nProcess:   pid %s\n\n' $$ > Player.log""" : "")}}
            {{script}}
            """);
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private string WriteMod(string folder, string id = "test.mod")
    {
        Write($"{folder}/About/About.xml", $"""
            <ModMetaData><packageId>{id}</packageId><supportedVersions><li>1.7</li></supportedVersions></ModMetaData>
            """);
        return Path.Combine(_temp, folder);
    }

    private string Write(string path, string text)
    {
        var file = Path.Combine(_temp, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }
}
