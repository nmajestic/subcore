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
[Platform("Linux")]
public class LaunchTests
{
    private FakeGame _game = null!;
    private ModRepo _mod = null!;
    private PathOverrides _paths = null!;

    [SetUp]
    public void SetUp()
    {
        _game = new FakeGame();
        _paths = new PathOverrides(GameDir: _game.Folder);
        _mod = ModRepo.Open(_game.WriteMod("repo"));
        _game.WriteMod("game/Mods/test.mod");
    }

    [TearDown]
    public void TearDown() => _game.Dispose();

    [TestCase(true, 12.3, "-NoCrashDialog -quicktest -NoWindow 1")]
    [TestCase(false, 4.5, "-NoCrashDialog -NoWindow 1")]
    public void Waits_for_the_map_or_the_menu(bool map, double seconds, string expected)
    {
        _game.Does($"""echo "$* $SUBCORE_LINK" > "{_game.Temp}/args" """ + "\n" + FakeGame.Ready);

        var game = Launch(new() { Map = map });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(game.LoadSeconds, Is.EqualTo(seconds));
            Assert.That(game.ActiveMods, Is.EqualTo(new[] { "ludeon.rimworld", "subcore.link", "test.mod" }));
            Assert.That(game.Profile.GamePid, Is.EqualTo(game.Pid));
            Assert.That(File.ReadAllText(Path.Combine(_game.Temp, "args")).Trim(), Is.EqualTo(expected));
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
        _game.Does(script + "\nexec sleep 60");

        var error = Assert.Throws<LaunchException>(() => Launch(new() { Timeout = TimeSpan.FromSeconds(2) }))!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(error.Message, Does.Contain(problem).And.Contain(error.Log));
            Assert.That(TestProfile.Running(_game.Host), Is.Empty);
        }
    }

    [Test]
    public void The_log_of_the_run_before_does_not_count()
    {
        _game.Does(FakeGame.Ready);
        GameStopper.Stop(Launch().Profile);

        // The old log says that the game is ready. First it stays there, then it is replaced soon after the start.
        _game.Does("exit 1", log: false);
        Assert.That(() => Launch(), Throws.TypeOf<LaunchException>().With.Message.Contains("closed before it was ready"));
        _game.Does("exec sleep 60", before: "sleep 0.1");
        Assert.That(
            () => Launch(new() { Timeout = TimeSpan.FromSeconds(2) }),
            Throws.TypeOf<LaunchException>().With.Message.Contains("not ready after"));

        // It can even name the new game's process id.
        _game.Does(FakeGame.Ready, year: 2000);
        Assert.That(
            () => Launch(new() { Timeout = TimeSpan.FromSeconds(2) }),
            Throws.TypeOf<LaunchException>().With.Message.Contains("not ready after"));
    }

    [Test]
    public void A_second_game_needs_restart()
    {
        _game.Does(FakeGame.Ready);
        var first = Launch();

        Assert.That(() => Launch(), Throws.TypeOf<SubcoreException>().With.Message.Contains("--restart"));
        Assert.That(first.Profile.GamePid, Is.EqualTo(first.Pid));

        var second = Launch(new() { Restart = true });
        Assert.That(TestProfile.Running(_game.Host).Single().GamePid, Is.EqualTo(second.Pid).And.Not.EqualTo(first.Pid));
        Assert.That(Directory.Exists($"/proc/{first.Pid}"), Is.False, "an ended game must not stay behind as a zombie");
    }

    [Test]
    public void A_launch_that_was_replaced_leaves_the_new_game_alone()
    {
        _game.Does("exec sleep 60");
        var replaced = Task.Run(() => Launch(new() { Timeout = TimeSpan.FromSeconds(30) }));
        Assert.That(() => TestProfile.Running(_game.Host).Any(profile => profile.GamePid is not null), Is.True.After(5000, 20));
        _game.Does(FakeGame.Ready);

        var game = Launch(new() { Restart = true });

        Assert.That(async () => await replaced, Throws.TypeOf<LaunchException>());
        Assert.That(game.Profile.GamePid, Is.EqualTo(game.Pid));
    }

    [Test]
    public void Waiting_tells_a_game_that_closed_from_one_that_was_killed()
    {
        _game.Does(FakeGame.Ready.Replace("exec sleep 60", """
            while [ ! -e close ]; do sleep 0.05; done
            echo '2999-12-14 23:00:00.000  INFO Log closed.' >> Player.log
            """));
        var closed = Launch();
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(closed.Profile.PlayerLog)!, "close"), "");
        Assert.That(() => Launcher().WaitForExit(closed, default), Throws.Nothing);

        _game.Does(FakeGame.Ready);
        var killed = Launch();
        Process.GetProcessById(killed.Pid).Kill();
        Assert.That(() => Launcher().WaitForExit(killed, default), Throws.TypeOf<LaunchException>().With.Message.Contains("was killed"));
    }

    [Test]
    public void A_window_does_not_need_niri()
    {
        _game.Does(FakeGame.Ready);
        Assert.That(() => Launch(new() { ShowWindow = true }), Throws.Nothing);
    }

    [Test]
    public void A_mod_can_be_named_like_the_computer()
    {
        // The name of the computer is hidden in what Subcore shows of a log.
        var id = $"{Environment.MachineName}.mod";
        _mod = ModRepo.Open(_game.WriteMod("named", id));
        _game.WriteMod("game/Mods/named", id);
        _game.Does(FakeGame.Ready.Replace("test.mod", id));

        Assert.That(Launch().ActiveMods, Does.Contain(id));
    }

    [Test]
    public void Only_launches_a_mod_that_is_deployed()
    {
        Directory.Delete(Path.Combine(_game.Folder, "Mods/test.mod"), recursive: true);

        Assert.That(() => Launch(), Throws.TypeOf<SubcoreException>().With.Message.Contains($"subcore deploy {_mod.Root}"));

        // With deploys going elsewhere, a copy in the game's folder would be an old one.
        _game.WriteMod("game/Mods/test.mod");
        _game.Does(FakeGame.Ready);
        _paths = _paths with { ModsDir = Directory.CreateDirectory(Path.Combine(_game.Temp, "elsewhere")).FullName };
        Assert.That(() => Launch(), Throws.TypeOf<SubcoreException>().With.Message.Contains("elsewhere"));

        // A link to the game's folder is that folder.
        _paths = _paths with { ModsDir = Directory.CreateSymbolicLink(Path.Combine(_game.Temp, "link"), Path.Combine(_game.Folder, "Mods")).FullName };
        Assert.That(() => Launch(), Throws.Nothing);
    }

    [Test]
    public void An_interrupted_launch_closes_the_game()
    {
        _game.Does("exec sleep 60");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        Assert.That(() => Launch(stop: stop.Token), Throws.TypeOf<LaunchException>().With.Message.Contains("Interrupted"));
        Assert.That(TestProfile.Running(_game.Host), Is.Empty);
    }

    private LaunchedGame Launch(LaunchOptions? options = null, CancellationToken stop = default) =>
        Launcher().Launch(_mod, options ?? new(), stop);

    private GameLauncher Launcher()
    {
        var config = new SubcoreConfig();
        return new GameLauncher(_game.Host, config, new PathResolver(_game.Host, config, _paths), _ => { });
    }
}
