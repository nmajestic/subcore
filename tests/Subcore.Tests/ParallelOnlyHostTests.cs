using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Tests;

/// <summary>Parallel work reaches Codex even when model routing is off.</summary>
[TestFixture]
public sealed class ParallelOnlyHostTests
{
    // Doctor resolves mcp_command to a full path, which adds a drive letter on Windows.
    private static readonly McpServerCommand Mcp = new(Path.GetFullPath("/usr/local/bin/subcore-mcp"), []);

    private string _home = null!;
    private string _agentsFile = null!;
    private HostEnvironment _host = null!;
    private SystemPaths _system = null!;

    [SetUp]
    public void SetUp()
    {
        _home = Path.Combine(Path.GetTempPath(), $"subcore-parallel-hosts-{Guid.NewGuid():N}");
        var codex = Path.Combine(_home, ".codex");
        Directory.CreateDirectory(codex);
        File.WriteAllText(Path.Combine(codex, "config.toml"), string.Empty);
        _agentsFile = Path.Combine(codex, "AGENTS.md");
        _host = new HostEnvironment(_home, _ => null);
        var empty = Path.Combine(_home, "empty");
        _system = new SystemPaths([], [], empty, empty, empty, empty, empty, empty, empty);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_home, recursive: true);

    [Test]
    public void Codex_gets_the_parallel_rules_and_doctor_notices_when_they_are_missing()
    {
        var config = Config(routing: false, parallel: true);
        HostInstaller.InstallAll(_host, Config(routing: false, parallel: false), Mcp, _system);
        Assert.That(CodexIsUpToDate(config), Is.False);

        HostInstaller.InstallAll(_host, config, Mcp, _system);

        Assert.That(File.ReadAllText(_agentsFile), Does.Contain("## Parallel Work"));
        Assert.That(CodexIsUpToDate(config), Is.True);
    }

    [Test]
    public void Codex_keeps_the_parallel_rules_when_routing_is_turned_off()
    {
        HostInstaller.InstallAll(_host, Config(routing: true, parallel: true), Mcp, _system);
        HostInstaller.InstallAll(_host, Config(routing: false, parallel: true), Mcp, _system);

        Assert.That(File.ReadAllText(_agentsFile), Does.Contain("## Parallel Work"));
    }

    [Test]
    public void Doctor_keeps_parallel_setting_when_routing_config_is_invalid()
    {
        var installedConfig = Config(routing: false, parallel: true);
        HostInstaller.InstallAll(_host, installedConfig, Mcp, _system);

        var invalidRoutingConfig = new SubcoreConfig
        {
            McpCommand = Mcp.Command,
            Models = new ModelsConfig
            {
                Enabled = true,
                Parallel = new ParallelConfig { Enabled = true, MaxAgents = 6 },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Use = "missing_alias" },
                },
            },
        };

        var report = DoctorChecker.Run(
            _host,
            invalidRoutingConfig,
            new PathOverrides(),
            _system,
            new DoctorProbes(
                ProbeMcp: _ => new McpProbeResult(true, 10, "ok"),
                RunCommand: (_, _) => (false, -1, string.Empty),
                HasVulkanLoader: () => true,
                VulkanIcdDirs: []));

        var codex = report.Hosts.Single(i => i.Id == "codex-cli");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(report.ModelRouting!.Any(i => i.Name == "models-config" && i.Status == CheckStatus.Fail), Is.True);
            Assert.That(codex.UpToDate, Is.True);
            Assert.That(codex.Status, Is.EqualTo(CheckStatus.Ok));
        }
    }

    [Test]
    public void InspectHostsWithoutMcpProbe_keeps_parallel_setting_when_routing_config_is_invalid()
    {
        var installedConfig = Config(routing: false, parallel: true);
        HostInstaller.InstallAll(_host, installedConfig, Mcp, _system);

        var invalidRoutingConfig = new SubcoreConfig
        {
            McpCommand = Mcp.Command,
            Models = new ModelsConfig
            {
                Enabled = true,
                Parallel = new ParallelConfig { Enabled = true, MaxAgents = 6 },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new() { Use = "missing_alias" },
                },
            },
        };

        var hosts = ModelRoutingDiagnostics.InspectHostsWithoutMcpProbe(_host, invalidRoutingConfig, _system);
        var codex = hosts.Single(i => i.Id == "codex-cli");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(codex.UpToDate, Is.True);
            Assert.That(codex.Status, Is.EqualTo(CheckStatus.Ok));
        }
    }

    private static SubcoreConfig Config(bool routing, bool parallel) => new()
    {
        Models = new ModelsConfig { Enabled = routing, Parallel = new ParallelConfig { Enabled = parallel, MaxAgents = 6 } },
    };

    private bool CodexIsUpToDate(SubcoreConfig config)
    {
        var detected = HostDetector.DetectAll(_host, config, _system);
        return DoctorChecker.CheckHosts(_host, config, detected, Mcp, _ => new McpProbeResult(true, 1, "ok"), skipMcpProbe: true)
            .Single(i => i.Id == "codex-cli")
            .UpToDate == true;
    }
}
