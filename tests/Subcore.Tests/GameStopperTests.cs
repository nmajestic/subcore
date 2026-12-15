using System.Diagnostics;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;

namespace Subcore.Tests;

// Uses shell scripts in place of the game. They show up as ready once they can be stopped.
[Platform("Linux")]
public class GameStopperTests
{
    private static readonly TimeSpan Short = TimeSpan.FromSeconds(0.5), Long = TimeSpan.FromSeconds(20);

    private string _home = null!;
    private TestProfile _profile = null!;
    private int? _game;

    [SetUp]
    public void SetUp()
    {
        _home = Directory.CreateTempSubdirectory("subcore-test-").FullName;
        _profile = TestProfile.Open(new HostEnvironment(_home, _ => null));
        _game = null;
        Directory.CreateDirectory(Path.Combine(_profile.DataFolder, "Crashes"));
        Directory.CreateDirectory(Path.Combine(_profile.DataFolder, "Logs"));
    }

    [TearDown]
    public void TearDown()
    {
        if (_game is not null && _profile.InUse)
            Run($"kill -s KILL -- -{_game}");

        Directory.Delete(_home, recursive: true);
    }

    [Test]
    public void Closes_a_game_that_listens()
    {
        // A crash of an earlier game does not count.
        File.WriteAllText(_profile.PlayerLog, Log("1"));
        File.WriteAllText(InCrashes("old.zip"), "");
        File.SetLastWriteTimeUtc(InCrashes("old.zip"), DateTime.UtcNow.AddMinutes(-1));
        Start("trap 'exit 0' TERM; touch ready; while :; do sleep 0.05; done");

        Assert.That(GameStopper.Stop(_profile, exitTimeout: Long), Is.EqualTo(new StopResult(StopOutcome.Normal, null)));
        Assert.That(_profile.InUse, Is.False);
    }

    [Test]
    public void Kills_a_game_that_hangs()
    {
        Start("trap '' TERM; touch ready; while :; do sleep 0.05; done");

        Assert.That(GameStopper.Stop(_profile, exitTimeout: Short), Is.EqualTo(new StopResult(StopOutcome.Forced, null)));
        Assert.That(_profile.InUse, Is.False);
    }

    [Test]
    public void Leaves_a_crashed_game_alone_until_its_report_is_complete()
    {
        // The handler is in a session of its own and outlives the game, like the real one.
        Start($$"""
            cat > ../Logs/Player.log <<END
            {{Log("$$")}}
            END
            trap 'touch signalled' TERM
            setsid sh -c 'trap "touch signalled" TERM; touch report.zip.tmp ready; sleep 1; mv report.zip.tmp report.zip' &
            """);

        var report = InCrashes("report.zip");
        Assert.That(GameStopper.Stop(_profile, crashTimeout: Long), Is.EqualTo(new StopResult(StopOutcome.Crashed, report)));
        Assert.That(_profile.InUse, Is.False);
        Assert.That(File.Exists(InCrashes("signalled")), Is.False);
    }

    [Test]
    public void Kills_a_crash_handler_that_hangs()
    {
        // A crash in native code is not in the log, so only the handler's name gives it away.
        Start("""
            printf '#!/bin/sh\ntouch ready\nsleep 60\n' > Waylith.CrashHandler
            chmod +x Waylith.CrashHandler
            setsid ./Waylith.CrashHandler &
            """);

        var result = GameStopper.Stop(_profile, exitTimeout: Short, crashTimeout: Short);

        Assert.That(result, Is.EqualTo(new StopResult(StopOutcome.Crashed, null, CrashKilled: true)));
        Assert.That(_profile.InUse, Is.False);
    }

    [Test]
    public void Never_signals_a_process_that_is_not_the_game()
    {
        Assert.That(GameStopper.Stop(_profile).Outcome, Is.EqualTo(StopOutcome.NotRunning));

        // As if the game had ended and something unrelated got its process id.
        using var other = Process.Start("/bin/sh", ["-c", "exec sleep 60"]);
        using (_profile.TryLock())
        {
            Run($"echo {other.Id} > '{_profile.Root}.lock'");
            Assert.That(() => GameStopper.Stop(_profile, startTimeout: Short), Throws.TypeOf<SubcoreException>().With.Message.Contains("no game is running in it"));
        }

        Assert.That(other.HasExited, Is.False);
        other.Kill();
    }

    private static void Run(string script)
    {
        using var shell = Process.Start("/bin/sh", ["-c", script]);
        shell.WaitForExit();
    }

    private string InCrashes(string file) => Path.Combine(_profile.DataFolder, "Crashes", file);

    private static string Log(string pid) => $"""
        === Waylith log ===
        Process:   pid {pid}

        2026-12-14 03:54:32.629  CRIT [Crash] === CRASH ===
        System.InvalidOperationException: made up
        """;

    private void Start(string script)
    {
        using (var held = _profile.TryLock()!)
            _game = held.Start("/bin/sh", ["-c", script], Path.Combine(_profile.DataFolder, "Crashes"));
        Assert.That(() => File.Exists(InCrashes("ready")), Is.True.After(5000, 20));
    }
}
