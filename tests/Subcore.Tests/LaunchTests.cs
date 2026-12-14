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
    private int _hour = 10;

    [SetUp]
    public void SetUp()
    {
        _temp = Directory.CreateTempSubdirectory("subcore-test-").FullName;
        _game = Path.Combine(_temp, "game");
        _host = new HostEnvironment(_temp, _ => null);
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
    }

    [Test]
    public void Only_launches_a_mod_that_is_deployed()
    {
        Directory.Delete(Path.Combine(_game, "Mods/test.mod"), recursive: true);

        Assert.That(() => Launch(), Throws.TypeOf<SubcoreException>().With.Message.Contains($"subcore deploy {_mod.Root}"));
    }

    [Test]
    public void An_interrupted_launch_closes_the_game()
    {
        Game("exec sleep 60");
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(1));

        Assert.That(() => Launch(stop: stop.Token), Throws.TypeOf<LaunchException>().With.Message.Contains("Interrupted"));
        Assert.That(TestProfile.Running(_host), Is.Empty);
    }

    private LaunchedGame Launch(LaunchOptions? options = null, CancellationToken stop = default)
    {
        var config = new SubcoreConfig();
        var launcher = new GameLauncher(_host, config, new PathResolver(_host, config, new PathOverrides(GameDir: _game)), _ => { });
        return launcher.Launch(_mod, options ?? new(), stop);
    }

    /// <summary>Sets what the game does, and starts its log an hour after that of the last one. <c>log</c> takes the second, the message, and optionally the category.</summary>
    private void Game(string script, bool log = true, string before = "")
    {
        _hour++;
        var file = Write("game/RimWorld", $$"""
            #!/bin/sh
            log() { echo "2026-12-14 {{_hour}}:00:$1  INFO [${3:-Verse}] $2" >> Player.log; }
            cd "$XDG_CONFIG_HOME/unity3d/Ludeon Studios/RimWorld by Ludeon Studios" && mkdir -p Logs && cd Logs || exit 1
            {{before}}
            {{(log ? $$"""printf 'Started:   2026-12-14 {{_hour}}:00:00.000 +00:00\nProcess:   pid %s\n\n' $$ > Player.log""" : "")}}
            {{script}}
            """);
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private string WriteMod(string folder)
    {
        Write($"{folder}/About/About.xml", """
            <ModMetaData><packageId>test.mod</packageId><supportedVersions><li>1.7</li></supportedVersions></ModMetaData>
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
