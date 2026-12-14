using System.Diagnostics;
using System.Text.Json;
using NUnit.Framework;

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
    public void Stopping_when_no_game_is_running_is_not_an_error()
    {
        var (exitCode, output) = Run("stop");
        var json = JsonDocument.Parse(Run("stop", "--json").Output).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.Zero);
            Assert.That(output, Is.EqualTo("No test game is running.\n"));
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("games").GetArrayLength(), Is.Zero);
        }
    }

    private (int ExitCode, string Output) Run(params string[] args)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "subcore.dll"), .. args])
        {
            RedirectStandardOutput = true,
        };
        // Keeps the user's own config file and test games out of the tests.
        start.Environment["XDG_CONFIG_HOME"] = _temp;
        start.Environment["XDG_CACHE_HOME"] = _temp;
        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private void Write(string path, string text)
    {
        var file = Path.Combine(_temp, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
    }
}
