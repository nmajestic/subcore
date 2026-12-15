using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;

namespace Subcore.Tests;

// Runs the real command line, because agents depend on its exit codes and on what it prints.
public class CliTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() => _temp = Directory.CreateTempSubdirectory("subcore-test-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_temp, recursive: true);

    [Test]
    public void A_mod_that_does_not_build_has_its_own_exit_code()
    {
        Write("About/About.xml", "<ModMetaData><packageId>test.mod</packageId></ModMetaData>");
        // Stands in for a failing test, without needing a test framework.
        Write("Source/Test.csproj", """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <Target Name="FailingTest" BeforeTargets="VSTest"><Error Text="A test failed" /></Target>
            </Project>
            """);

        Write("Source/Code.cs", "class Code;");
        var failedTest = Run("test", _temp, "--json");
        Write("Source/Code.cs", "class Code : Missing;");
        var failedBuild = Run("test", _temp, "--json");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(failedTest.ExitCode, Is.EqualTo(1), failedTest.Output);
            Assert.That(failedBuild.ExitCode, Is.EqualTo(2), failedBuild.Output);
        }
    }

    [Test]
    public void Config_prints_one_json_object_even_when_a_folder_is_wrong()
    {
        var (exitCode, output) = Run("config", "--json", "--game-dir", _temp, "--mods-dir", _temp, "--projects-dir", _temp);

        var json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(1));
            Assert.That(json.GetProperty("command").GetString(), Is.EqualTo("config"));
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(json.GetProperty("error").GetString(), Does.Contain("is not a RimWorld 1.7 install"));
            Assert.That(json.GetProperty("game").ValueKind, Is.EqualTo(JsonValueKind.Null));
            Assert.That(json.GetProperty("mods").GetProperty("path").GetString(), Is.EqualTo(_temp));
        }
    }

    [Test]
    public void A_wrong_command_line_is_reported_as_json_too()
    {
        var (exitCode, output) = Run("config", "--wrong", "--json");

        var json = JsonDocument.Parse(output).RootElement;
        Assert.That(exitCode, Is.EqualTo(1));
        Assert.That(json.GetProperty("error").GetString(), Does.Contain("--wrong"));
    }

    [Test]
    public void Log_errors_have_their_own_exit_code()
    {
        var host = new HostEnvironment(_temp, name => name is "XDG_CACHE_HOME" or "LOCALAPPDATA" ? _temp : null);
        var profile = TestProfile.Open(host);
        var runFile = TestRun.FilePath(profile);
        Directory.CreateDirectory(Path.GetDirectoryName(runFile)!);
        File.WriteAllText(runFile, """{"Mod":"test.mod","Mods":[{"PackageId":"test.mod","Name":"Test Mod","Root":"/mods/Test"}]}""");
        // A log older than its run is ignored, so the run has to be older than this made-up date.
        File.SetLastWriteTimeUtc(runFile, new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc));
        Directory.CreateDirectory(Path.GetDirectoryName(profile.PlayerLog)!);
        File.WriteAllText(profile.PlayerLog, """
            Started:   2030-01-02 10:00:00.000 -08:00

            2030-01-02 10:00:01.000 ERROR [Verse] [Test Mod] Made-up error
            2030-01-02 10:00:02.000 ERROR [Verse] Another made-up error
            2030-01-02 10:00:03.000  INFO Log closed.
            """);

        var (exitCode, output) = Run("log", "--mod", "TEST MOD", "--json");

        var json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(4));
            Assert.That(json.GetProperty("state").GetString(), Is.EqualTo("closed_cleanly"));
            Assert.That(json.GetProperty("items").EnumerateArray().Single().GetProperty("message").GetString(), Is.EqualTo("[Test Mod] Made-up error"));
        }
    }

    [Test]
    public void Stopping_when_no_game_is_running_is_not_an_error()
    {
        var (exitCode, output) = Run("stop");
        var json = JsonDocument.Parse(Run("stop", "--json").Output).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.Zero);
            Assert.That(output.Replace("\r\n", "\n"), Is.EqualTo("No test game is running.\n"));
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("games").GetArrayLength(), Is.Zero);
        }
    }

    [Test]
    public void Compact_warnings_are_not_written_to_standard_output()
    {
        Write("About/About.xml", "<ModMetaData><packageId>test.mod</packageId></ModMetaData>");

        var (exitCode, output) = Run("check", _temp, "--compact");

        Assert.That(exitCode, Is.Zero, output);
        Assert.That(output, Does.Not.Contain("warning:"));
    }

    private (int ExitCode, string Output) Run(params string[] args) => Cli.Run(_temp, args);

    private void Write(string path, string text)
    {
        var file = Path.Combine(_temp, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }
}
