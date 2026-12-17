using System.Diagnostics;
using NUnit.Framework;
using Subcore.Core.Logs;

namespace Subcore.Tests;

public class FakeRimWorldStubTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() =>
        _temp = Directory.CreateTempSubdirectory("subcore-stub-test-").FullName;

    [TearDown]
    public void TearDown() =>
        FakeGame.DeleteDirectoryWithRetry(_temp);

    [Test]
    public void Stub_executes_log_echo_touch_wait_and_exit_directives()
    {
        var gameDir = Path.Combine(_temp, "game");
        FakeGame.InstallStubInto(gameDir);

        var dataDir = Path.Combine(_temp, "profile", "unity3d", "Ludeon Studios", "RimWorld by Ludeon Studios");
        var logPath = Path.Combine(dataDir, "Logs", "Player.log");
        var argsOut = Path.Combine(_temp, "captured-args.txt");
        var closeFlag = Path.Combine(dataDir, "Logs", "close");

        FakeGame.WriteStubScript(
            gameDir,
            year: 2999,
            hour: 11,
            writeLogHeader: true,
            before: "",
            script: $"""
                echo "$* $SUBCORE_LINK $SUBCORE_LINK_SOCKET" > "{argsOut}"
                log 01.000 "[Subcore Link] active-mods=ludeon.rimworld,subcore.link,test.mod"
                log 04.500 "[Subcore Link] menu-ready"
                log 05.100 "[test.mod] Broken def" Verse ERROR
                touch "../Crashes/report.zip"
                while [ ! -e close ]; do sleep 0.02; done
                echo '2999-12-14 23:00:00.000  INFO Log closed.' >> Player.log
                exit 0
                """);

        var exe = Path.Combine(gameDir, OperatingSystem.IsWindows() ? "RimWorldWin64.exe" : "RimWorldWin64");
        var psi = new ProcessStartInfo(exe)
        {
            WorkingDirectory = gameDir,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-NoCrashDialog");
        psi.ArgumentList.Add("-NoWindow");
        psi.ArgumentList.Add("-logFile");
        psi.ArgumentList.Add(logPath);
        psi.Environment["SUBCORE_LINK"] = "1";
        psi.Environment["SUBCORE_LINK_SOCKET"] = Path.Combine(_temp, "link.sock");

        using var proc = Process.Start(psi)!;
        var reportPath = Path.Combine(dataDir, "Crashes", "report.zip");
        Assert.That(() => File.Exists(reportPath), Is.True.After(5000, 20));

        // Verify Player.log can be read concurrently while the stub is still alive.
        var reader = new LogReader(logPath, new ModIndex([new LogMod("test.mod", "Test", _temp)]));
        var entries = reader.Read(flush: true).ToList();
        Assert.That(reader.Pid, Is.EqualTo(proc.Id));
        Assert.That(entries.Any(e => e.Message.Contains("Broken def", StringComparison.Ordinal)), Is.True);

        File.WriteAllText(closeFlag, "");
        Assert.That(proc.WaitForExit(5000), Is.True);
        Assert.That(proc.ExitCode, Is.Zero);

        var finalReader = new LogReader(logPath, new ModIndex([]));
        _ = finalReader.Read(flush: true).ToList();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(finalReader.ClosedCleanly, Is.True);
            Assert.That(File.ReadAllText(argsOut).Trim(), Does.Contain("-NoCrashDialog -NoWindow"));
            Assert.That(File.ReadAllText(argsOut).Trim(), Does.Contain("1 " + Path.Combine(_temp, "link.sock")));
        }
    }

    [Test]
    public void Stub_sleep_seconds_mode_runs_and_can_be_killed()
    {
        using var proc = FakeGame.StartIdleProcess(seconds: 60);
        try
        {
            Assert.That(proc.HasExited, Is.False);
            FakeGame.KillProcess(proc.Id);
            Assert.That(proc.WaitForExit(5000), Is.True);
        }
        finally
        {
            if (!proc.HasExited)
                proc.Kill(entireProcessTree: true);
        }
    }
}
