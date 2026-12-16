using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Link;
using Subcore.Link;

namespace Subcore.Tests;

[TestFixture]
[SupportedOSPlatform("linux")]
[NonParallelizable]
public class ScenarioCliTests
{
    private string _temp = null!;

    [SetUp]
    public void SetUp() =>
        _temp = Directory.CreateTempSubdirectory("subcore-scenario-cli-").FullName;

    [TearDown]
    public void TearDown() =>
        Directory.Delete(_temp, recursive: true);

    [Test]
    public void Scenario_validate_json_returns_expected_summary()
    {
        var scenarioPath = Path.Combine(Repo.Fixtures, "Storyteller", "Scenarios", "pacing.yaml");

        var (exitCode, output) = Cli.Run(_temp, "scenario", "validate", scenarioPath, "--json");

        Assert.That(exitCode, Is.EqualTo(0), output);
        using var doc = JsonDocument.Parse(output);
        var root = doc.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("command").GetString(), Is.EqualTo("validate"));
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("name").GetString(), Is.EqualTo("storyteller-pacing"));
            Assert.That(root.GetProperty("effective_run_ticks").GetInt32(), Is.EqualTo(6_000_000));
            Assert.That(root.GetProperty("seed_count").GetInt32(), Is.EqualTo(1));
            Assert.That(root.GetProperty("assertions").GetInt32(), Is.EqualTo(3));
        }
    }

    [Test]
    public void Scenario_validate_invalid_file_returns_nonzero_with_line_error()
    {
        var badPath = Path.Combine(_temp, "invalid.yaml");
        File.WriteAllText(badPath, """
            name: broken
            assertions:
              - metric: not_a_real_metric
                equals: 1
            """);

        var (exitCode, output) = Cli.Run(_temp, "scenario", "validate", badPath, "--json");

        Assert.That(exitCode, Is.Not.EqualTo(0), output);
        using var doc = JsonDocument.Parse(output);
        var root = doc.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(root.GetProperty("error").GetString(), Does.Contain("3"));
        }
    }

    [Test]
    public void Scenario_validate_without_file_discovers_valid_scenarios_in_Scenarios_directory()
    {
        CreateMinimalModRepo(_temp);
        var scenariosDir = Path.Combine(_temp, "Scenarios");
        Directory.CreateDirectory(scenariosDir);
        var fixtureScenario = File.ReadAllText(Path.Combine(Repo.Fixtures, "Storyteller", "Scenarios", "pacing.yaml"));
        File.WriteAllText(Path.Combine(scenariosDir, "01-first.yaml"), fixtureScenario);
        File.WriteAllText(Path.Combine(scenariosDir, "02-second.yml"), fixtureScenario);

        var (textExitCode, textOutput) = RunInDir(_temp, _temp, "scenario", "validate");
        Assert.That(textExitCode, Is.EqualTo(0), textOutput);
        Assert.That(textOutput, Does.Contain("[PASS] 2/2 scenarios valid"));

        var (jsonExitCode, jsonOutput) = RunInDir(_temp, _temp, "scenario", "validate", "--json");
        Assert.That(jsonExitCode, Is.EqualTo(0), jsonOutput);
        using var doc = JsonDocument.Parse(jsonOutput);
        var root = doc.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("command").GetString(), Is.EqualTo("validate"));
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("scenarios_validated").GetInt32(), Is.EqualTo(2));
            Assert.That(root.GetProperty("scenarios_passed").GetInt32(), Is.EqualTo(2));
            Assert.That(root.GetProperty("scenarios_failed").GetInt32(), Is.EqualTo(0));
            var scenarios = root.GetProperty("scenarios");
            Assert.That(scenarios.GetArrayLength(), Is.EqualTo(2));
            Assert.That(scenarios[0].GetProperty("source_path").GetString(), Does.EndWith("01-first.yaml"));
            Assert.That(scenarios[1].GetProperty("source_path").GetString(), Does.EndWith("02-second.yml"));
        }
    }

    [Test]
    public void Scenario_validate_without_file_returns_exit_1_when_discovered_scenario_is_invalid()
    {
        CreateMinimalModRepo(_temp);
        var scenariosDir = Path.Combine(_temp, "Scenarios");
        Directory.CreateDirectory(scenariosDir);
        var fixtureScenario = File.ReadAllText(Path.Combine(Repo.Fixtures, "Storyteller", "Scenarios", "pacing.yaml"));
        File.WriteAllText(Path.Combine(scenariosDir, "01-valid.yaml"), fixtureScenario);
        File.WriteAllText(Path.Combine(scenariosDir, "02-invalid.yaml"), """
            name: broken
            assertions:
              - metric: not_a_real_metric
                equals: 1
            """);

        var (textExitCode, textOutput) = RunInDir(_temp, _temp, "scenario", "validate");
        Assert.That(textExitCode, Is.EqualTo(1), textOutput);
        Assert.That(textOutput, Does.Contain("[FAIL] 1/2 scenarios valid"));
        Assert.That(textOutput, Does.Not.Contain("ArgumentNullException"));

        var (jsonExitCode, jsonOutput) = RunInDir(_temp, _temp, "scenario", "validate", "--json");
        Assert.That(jsonExitCode, Is.EqualTo(1), jsonOutput);
        using var doc = JsonDocument.Parse(jsonOutput);
        var root = doc.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("command").GetString(), Is.EqualTo("validate"));
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(root.GetProperty("scenarios_validated").GetInt32(), Is.EqualTo(2));
            Assert.That(root.GetProperty("scenarios_passed").GetInt32(), Is.EqualTo(1));
            Assert.That(root.GetProperty("scenarios_failed").GetInt32(), Is.EqualTo(1));
            Assert.That(root.GetProperty("error").GetString(), Does.Contain("02-invalid.yaml"));
        }
    }

    [Test]
    public void Scenario_validate_without_file_fails_with_actionable_message_when_no_scenarios_exist()
    {
        CreateMinimalModRepo(_temp);

        var (exitCodeMissingDir, outputMissingDir) = RunInDir(_temp, _temp, "scenario", "validate", "--json");
        Assert.That(exitCodeMissingDir, Is.EqualTo(1), outputMissingDir);
        using (var doc = JsonDocument.Parse(outputMissingDir))
        {
            var root = doc.RootElement;
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(root.GetProperty("error").GetString(), Does.Contain("No scenario files found in"));
            Assert.That(root.GetProperty("error").GetString(), Does.Contain("subcore scenario validate <file>"));
        }

        Directory.CreateDirectory(Path.Combine(_temp, "Scenarios"));
        var (exitCodeEmptyDir, outputEmptyDir) = RunInDir(_temp, _temp, "scenario", "validate", "--json");
        Assert.That(exitCodeEmptyDir, Is.EqualTo(1), outputEmptyDir);
        using (var doc = JsonDocument.Parse(outputEmptyDir))
        {
            var root = doc.RootElement;
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(root.GetProperty("error").GetString(), Does.Contain("No scenario files found in"));
            Assert.That(root.GetProperty("error").GetString(), Does.Contain("subcore scenario validate <file>"));
        }
    }

    private static void CreateMinimalModRepo(string dir)
    {
        Directory.CreateDirectory(Path.Combine(dir, "About"));
        File.WriteAllText(Path.Combine(dir, "About", "About.xml"), """
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <name>Scenario Test Mod</name>
              <author>Author</author>
              <packageId>author.scenariotest</packageId>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
            </ModMetaData>
            """);
    }

    [Test]
    public void Scenario_run_with_socket_executes_against_mock_link_server_and_passes()
    {
        var host = new HostEnvironment(_temp, name => name == "XDG_RUNTIME_DIR" ? _temp : null);
        var socketPath = LinkSocketPaths.CreateSocketPath(host, "scenario-cli");

        using var transport = CreateMockScenarioTransport(socketPath);
        transport.Start();

        var scenarioPath = Path.Combine(Repo.Fixtures, "Storyteller", "Scenarios", "pacing.yaml");
        var (exitCode, output) = Cli.Run(_temp, "scenario", "run", scenarioPath, "--socket", socketPath, "--json");

        Assert.That(exitCode, Is.EqualTo(0), output);
        using var doc = JsonDocument.Parse(output);
        var root = doc.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("command").GetString(), Is.EqualTo("run"));
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("scenario_name").GetString(), Is.EqualTo("storyteller-pacing"));
            Assert.That(root.GetProperty("seeds_run").GetInt32(), Is.EqualTo(1));
            Assert.That(root.GetProperty("seeds_passed").GetInt32(), Is.EqualTo(1));
            Assert.That(root.GetProperty("seeds_failed").GetInt32(), Is.EqualTo(0));
        }
    }

    [Test]
    public void Scenario_run_without_file_fails_with_actionable_message_when_no_scenarios_exist()
    {
        Directory.CreateDirectory(Path.Combine(_temp, "About"));
        File.WriteAllText(Path.Combine(_temp, "About", "About.xml"), """
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <name>Scenario Test Mod</name>
              <author>Author</author>
              <packageId>author.scenariotest</packageId>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
            </ModMetaData>
            """);

        var (exitCodeMissingDir, outputMissingDir) = RunInDir(_temp, _temp, "scenario", "run", "--json");
        Assert.That(exitCodeMissingDir, Is.Not.EqualTo(0), outputMissingDir);
        using (var doc = JsonDocument.Parse(outputMissingDir))
        {
            var root = doc.RootElement;
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(root.GetProperty("error").GetString(), Does.Contain("No scenario files found in"));
            Assert.That(root.GetProperty("error").GetString(), Does.Contain("subcore scenario run <file>"));
        }

        Directory.CreateDirectory(Path.Combine(_temp, "Scenarios"));
        var (exitCodeEmptyDir, outputEmptyDir) = RunInDir(_temp, _temp, "scenario", "run", "--json");
        Assert.That(exitCodeEmptyDir, Is.Not.EqualTo(0), outputEmptyDir);
        using (var doc = JsonDocument.Parse(outputEmptyDir))
        {
            var root = doc.RootElement;
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(root.GetProperty("error").GetString(), Does.Contain("No scenario files found in"));
            Assert.That(root.GetProperty("error").GetString(), Does.Contain("subcore scenario run <file>"));
        }
    }

    [Test]
    public void Scenario_run_without_file_discovers_scenarios_in_Scenarios_directory()
    {
        Directory.CreateDirectory(Path.Combine(_temp, "About"));
        File.WriteAllText(Path.Combine(_temp, "About", "About.xml"), """
            <?xml version="1.0" encoding="utf-8"?>
            <ModMetaData>
              <name>Scenario Test Mod</name>
              <author>Author</author>
              <packageId>author.scenariotest</packageId>
              <supportedVersions>
                <li>1.7</li>
              </supportedVersions>
            </ModMetaData>
            """);

        var scenariosDir = Path.Combine(_temp, "Scenarios");
        Directory.CreateDirectory(scenariosDir);
        var fixtureScenario = File.ReadAllText(Path.Combine(Repo.Fixtures, "Storyteller", "Scenarios", "pacing.yaml"));
        File.WriteAllText(Path.Combine(scenariosDir, "01-first.yaml"), fixtureScenario);
        File.WriteAllText(Path.Combine(scenariosDir, "02-second.yml"), fixtureScenario);

        var host = new HostEnvironment(_temp, name => name == "XDG_RUNTIME_DIR" ? _temp : null);
        var socketPath = LinkSocketPaths.CreateSocketPath(host, "scenario-discover-cli");

        using var transport = CreateMockScenarioTransport(socketPath);
        transport.Start();

        var (exitCode, output) = RunInDir(_temp, _temp, "scenario", "run", "--socket", socketPath, "--json");

        Assert.That(exitCode, Is.EqualTo(0), output);
        using var doc = JsonDocument.Parse(output);
        var root = doc.RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(root.GetProperty("command").GetString(), Is.EqualTo("run"));
            Assert.That(root.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(root.GetProperty("scenarios_run").GetInt32(), Is.EqualTo(2));
            Assert.That(root.GetProperty("scenarios_passed").GetInt32(), Is.EqualTo(2));
            Assert.That(root.GetProperty("scenarios_failed").GetInt32(), Is.EqualTo(0));
            var scenarios = root.GetProperty("scenarios");
            Assert.That(scenarios.GetArrayLength(), Is.EqualTo(2));
            Assert.That(scenarios[0].GetProperty("source_path").GetString(), Does.EndWith("01-first.yaml"));
            Assert.That(scenarios[1].GetProperty("source_path").GetString(), Does.EndWith("02-second.yml"));
        }
    }

    [Test]
    public void Subcore_help_contains_all_v080_and_v090_commands()
    {
        var (exitCode, output) = Cli.Run(_temp, "--help");

        Assert.That(exitCode, Is.EqualTo(0), output);

        string[] expectedCommands =
        [
            "link",
            "scenario",
            "capture",
            "diff",
            "new",
            "adopt",
            "lint",
            "docs",
            "publish",
            "update",
        ];

        using (Assert.EnterMultipleScope())
        {
            foreach (var cmd in expectedCommands)
            {
                Assert.That(output, Does.Match($@"(?m)^\s*{cmd}\b"), $"Missing command '{cmd}' in --help output.");
            }
        }
    }

    private static (int ExitCode, string Output) RunInDir(string home, string workingDir, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "subcore.dll"), .. args])
        {
            WorkingDirectory = workingDir,
            RedirectStandardOutput = true,
        };
        start.Environment["HOME"] = home;
        start.Environment["USERPROFILE"] = home;
        start.Environment["XDG_CONFIG_HOME"] = home;
        start.Environment["XDG_CACHE_HOME"] = home;
        start.Environment["XDG_RUNTIME_DIR"] = home;
        start.Environment["APPDATA"] = home;
        start.Environment["LOCALAPPDATA"] = home;

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private static LinkSocketTransport CreateMockScenarioTransport(string socketPath)
    {
        return new LinkSocketTransport(
            socketPath,
            (req, _) =>
            {
                object? result = req.Method switch
                {
                    LinkMethods.Handshake => new LinkHandshakeResult(
                        LinkMarkers.ProtocolVersion,
                        LinkMarkers.LinkVersion,
                        "1.7.5028",
                        Environment.ProcessId,
                        "Playing",
                        true,
                        ["ludeon.rimworld", LinkMarkers.PackageId],
                        [
                            LinkMethods.Handshake,
                            LinkMethods.SimSetup,
                            LinkMethods.SimAdvance,
                            LinkMethods.StateOverview,
                            LinkMethods.StateStoryteller,
                        ]),
                    LinkMethods.SimSetup => new { ok = true },
                    LinkMethods.SimAdvance => new
                    {
                        ok = true,
                        ticks_advanced = 6_000_000,
                        days_advanced = 100.0,
                        ticks_game = 6_000_000,
                        wall_seconds = 1.2,
                        mean_tps = 12000.0,
                        min_tps = 9000.0,
                        timed_out = false,
                        incident_counts = new Dictionary<string, int>
                        {
                            ["VisitorGroup"] = 5,
                        },
                    },
                    LinkMethods.StateOverview => new
                    {
                        ticks_game = 6_000_000,
                        colonist_count = 3,
                        wealth_total = 10_000.0,
                        program_state = "Playing",
                    },
                    LinkMethods.StateStoryteller => new
                    {
                        storyteller_def = "SubcoreFixture_Storyteller",
                        incident_counts = new { queued = 0 },
                    },
                    _ => throw new LinkTransportException(LinkErrorCodes.MethodNotFound, $"Unknown method '{req.Method}'."),
                };

                return Task.FromResult<object?>(result);
            });
    }
}
