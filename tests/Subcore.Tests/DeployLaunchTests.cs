using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Launch;

namespace Subcore.Tests;

// Runs `deploy --launch` from the command line, with a shell script as the game.
[SupportedOSPlatform("linux")]
[Platform("Linux")]
public class DeployLaunchTests
{
    private FakeGame _game = null!;
    private string _mod = null!;

    [SetUp]
    public void SetUp()
    {
        _game = new FakeGame();
        _mod = _game.WriteMod("repo");
    }

    [TearDown]
    public void TearDown() => _game.Dispose();

    [Test]
    public void Ends_with_a_running_game_that_a_failed_build_does_not_touch()
    {
        _game.Does(FakeGame.Ready);

        var (exitCode, json) = Deploy();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.Zero, json.ToString());
            Assert.That(json.GetProperty("steps").EnumerateArray().Last().GetProperty("name").GetString(), Is.EqualTo("deploy"));
            Assert.That(json.GetProperty("launch").GetProperty("pid").GetInt32(), Is.EqualTo(RunningPid));
            Assert.That(json.GetProperty("log").GetProperty("state").GetString(), Is.EqualTo("running"));
        }

        var pid = RunningPid;
        _game.Write("repo/Source/Mod.csproj", "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
        _game.Write("repo/Source/Code.cs", "class Code : Missing;");

        (exitCode, json) = Deploy();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(2), json.ToString());
            Assert.That(json.GetProperty("launch").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(RunningPid, Is.EqualTo(pid));
        }
    }

    // The launch sees that the menu is ready as soon as the next entry starts, which is before the late error.
    [TestCase("log 04.500 '[Subcore Link] menu-ready'; log 04.510 'More'; sleep 0.6; log 05.110 '[test.mod] Late error' Verse ERROR", 4, "Late error")]
    [TestCase("log 02.000 '[test.mod] Early error' Verse ERROR; exit 1", 3, "Early error")]
    public void Shows_the_errors_in_the_log(string script, int expected, string error)
    {
        _game.Does($"log 01.000 '[Subcore Link] active-mods=ludeon.rimworld,subcore.link,test.mod'; {script}; exec sleep 60");

        var (exitCode, json) = Deploy();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(expected), json.ToString());
            Assert.That(json.GetProperty("log").GetProperty("items")[0].GetProperty("message").GetString(), Does.Contain(error));
            Assert.That(json.GetProperty("error").ValueKind, Is.EqualTo(expected == 3 ? JsonValueKind.String : JsonValueKind.Null));
        }
    }

    [Test]
    public void Watching_restarts_the_game_after_a_change_while_it_loads_and_closes_it_at_the_end()
    {
        _game.Does($"touch '{_game.Temp}/loading'; sleep 1\n{FakeGame.Ready}");
        using var watch = Cli.Start(_game.Temp, [.. Args, "--watch"]);
        Assert.That(() => File.Exists(Path.Combine(_game.Temp, "loading")), Is.True.After(60_000, 50));
        _game.Write("repo/Defs/New.xml", "<Defs/>");

        var first = Pid(watch.StandardOutput.ReadLine());
        var second = Pid(watch.StandardOutput.ReadLine());
        using (Assert.EnterMultipleScope())
        {
            Assert.That(second, Is.EqualTo(RunningPid).And.Not.EqualTo(first));
            Assert.That(File.Exists(Path.Combine(_game.Folder, "Mods/test.mod/Defs/New.xml")));
        }

        Process.Start("kill", ["-INT", $"{watch.Id}"]).WaitForExit();
        Assert.That(watch.WaitForExit(30_000));
        Assert.That(watch.ExitCode, Is.Zero);
        Assert.That(TestProfile.Running(_game.Host), Is.Empty);

        static int Pid(string? line) => JsonDocument.Parse(line!).RootElement.GetProperty("launch").GetProperty("pid").GetInt32();
    }

    [Test]
    public void Closes_the_game_when_interrupted_before_the_log_is_read()
    {
        _game.Does(FakeGame.Ready);
        using var deploy = Cli.Start(_game.Temp, ["deploy", _mod, "--launch", "--game-dir", _game.Folder]);
        while (deploy.StandardOutput.ReadLine() is { } line && !line.StartsWith("PASS launch", StringComparison.Ordinal))
        {
        }

        Process.Start("kill", ["-INT", $"{deploy.Id}"]).WaitForExit();

        Assert.That(deploy.WaitForExit(30_000));
        Assert.That(deploy.ExitCode, Is.EqualTo(3));
        Assert.That(TestProfile.Running(_game.Host), Is.Empty);
    }

    [Test]
    public void A_profile_that_cannot_be_used_fails_before_the_deploy()
    {
        _game.Write("subcore/config.json", """{ "profiles": { "Big Mods": {} } }""");

        var (exitCode, output) = Cli.Run(_game.Temp, [.. Args, "--profile", "Big Mods"]);

        Assert.That(exitCode, Is.EqualTo(1));
        Assert.That(output, Does.Contain("not a valid profile name"));
        Assert.That(Directory.Exists(Path.Combine(_game.Folder, "Mods/test.mod")), Is.False);
    }

    [Test]
    public void The_error_leaves_out_only_what_the_log_shows()
    {
        var failure = new LaunchException("It failed. The log says:\nError: boo\n  at Foo.Bar ()\nIt could not be closed.", "Player.log");

        Assert.That(failure.WithoutEntryIn("[1] Error: boo / at Foo.Bar ()"), Is.EqualTo("It failed.\nIt could not be closed.\nLog: Player.log"));
        Assert.That(failure.WithoutEntryIn(""), Is.EqualTo(failure.Message));
    }

    private int? RunningPid => TestProfile.Running(_game.Host).Single().GamePid;

    private string[] Args => ["deploy", _mod, "--launch", "--no-map", "--game-dir", _game.Folder, "--json"];

    private (int ExitCode, JsonElement Json) Deploy()
    {
        var (exitCode, output) = Cli.Run(_game.Temp, Args);
        return (exitCode, JsonDocument.Parse(output).RootElement);
    }
}
