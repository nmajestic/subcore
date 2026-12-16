using System.Text;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;
using Subcore.Core.Launch;

namespace Subcore.Tests;

public class ModelPlanTemplatesAndDiagnosticsTests
{
    private string _root = null!;
    private string _home = null!;
    private string _configHome = null!;
    private string _sysRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-templates-diag-").FullName;
        _home = Path.Combine(_root, "home");
        _configHome = Path.Combine(_home, ".config");
        _sysRoot = Path.Combine(_root, "sys");
        Directory.CreateDirectory(_home);
        Directory.CreateDirectory(_configHome);
        Directory.CreateDirectory(_sysRoot);
    }

    [TearDown]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    [Test]
    public void All_templates_validate_resolve_compile_and_stay_under_3200_bytes()
    {
        Assert.That(ModelPlanTemplates.All, Has.Count.EqualTo(9));
        var expectedIds = new[]
        {
            "claude-antigravity",
            "claude-max-antigravity",
            "claude-pro",
            "claude-max",
            "antigravity-only",
            "claude-codex",
            "claude-codex-antigravity",
            "opencode-byok",
            "custom-blank",
        };
        Assert.That(ModelPlanTemplates.All.Select(t => t.Id), Is.EqualTo(expectedIds));
        Assert.That(ModelPlanTemplates.Find("does-not-exist"), Is.Null);
        Assert.That(ModelPlanTemplates.Find(" "), Is.Null);

        var mcp = new McpServerCommand("dotnet", ["subcore-mcp.dll"]);

        foreach (var template in ModelPlanTemplates.All)
        {
            Assert.That(ModelPlanTemplates.Find(template.Id), Is.SameAs(template));

            var models = template.BuildConfig();
            Assert.That(models.Enabled, Is.True, $"Template '{template.Id}' must set Enabled = true.");

            if (models.Roles.TryGetValue(ModelRoutingValidator.ArchitectRoleName, out var archConfig))
                Assert.That(archConfig.ReadOnly, Is.Not.False, $"Template '{template.Id}' must never relax architect.ReadOnly.");

            var config = new SubcoreConfig { Models = models };
            Assert.DoesNotThrow(
                () => ModelRoutingValidator.ValidateGlobal(config),
                $"Template '{template.Id}' failed ValidateGlobal.");

            var resolved = ModelRoutingResolver.Resolve(config);
            var architect = resolved.Roles.Single(r => r.Role == ModelRoutingValidator.ArchitectRoleName);
            Assert.That(architect.ReadOnly, Is.True, $"Template '{template.Id}' resolved architect.ReadOnly != true.");

            var claudeLayout = PluginBundle.ClaudeCode(mcp, models: models);
            var antigravityLayout = PluginBundle.Antigravity(mcp, models: models);
            Assert.That(claudeLayout.Files, Is.Not.Empty);
            Assert.That(antigravityLayout.Files, Is.Not.Empty);

            var rulesMd = PluginBundle.RulesAgentsMarkdown(models);
            var wrapped = $"{T3CodeBundleSync.BeginMarker}\n{rulesMd.TrimEnd('\n')}\n{T3CodeBundleSync.EndMarker}\n";
            var byteCount = Encoding.UTF8.GetByteCount(wrapped);
            Assert.That(
                byteCount,
                Is.LessThan(3200),
                $"Template '{template.Id}' wrapped T3 AGENTS.md block is {byteCount} bytes (must be < 3200).");
        }
    }

    [Test]
    public void Every_template_default_slot_model_exists_in_builtin_catalog()
    {
        using (Assert.EnterMultipleScope())
        {
            foreach (var template in ModelPlanTemplates.All)
            {
                foreach (var slot in template.Slots)
                {
                    if (slot.Default is null)
                        continue;

                    Assert.That(
                        ModelCatalog.BuiltIn.Find(slot.Default.Provider, slot.Default.Model),
                        Is.Not.Null,
                        $"Template '{template.Id}' slot '{slot.Alias}' references '{slot.Default.Provider}/{slot.Default.Model}', which is missing from ModelCatalog.BuiltIn.");
                }
            }
        }
    }

    [Test]
    public void BuildConfig_with_choices_replaces_slot_and_null_choice_drops_alias_roles_and_fallbacks()
    {
        var template = ModelPlanTemplates.Find("claude-max")!;
        var customDeep = new ModelTargetConfig { Provider = "codex", Model = "gpt-6.3-astra", Tier = "deep", Effort = "high" };

        var models = template.BuildConfig(new Dictionary<string, ModelTargetConfig?>
        {
            ["deep"] = customDeep,
            ["balanced"] = null,
        });

        var resolved = ModelRoutingResolver.Resolve(new SubcoreConfig { Models = models });
        var architect = resolved.GetRole("architect")!;
        var implementer = resolved.GetRole("implementer")!;
        var navigator = resolved.GetRole("navigator")!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(models.Aliases.ContainsKey("balanced"), Is.False);
            Assert.That(models.Aliases["deep"], Is.EqualTo(customDeep));
            Assert.That(architect.Target?.Provider, Is.EqualTo("codex"));
            Assert.That(architect.Target?.Model, Is.EqualTo("gpt-6.3-astra"));
            Assert.That(architect.Fallback, Is.Null);
            Assert.That(implementer.Source, Is.EqualTo(RoleBindingSource.Inherit));
            Assert.That(implementer.Target, Is.Null);
            Assert.That(navigator.Target?.Model, Is.EqualTo("haiku"));
        }
    }

    [Test]
    public void Custom_blank_template_has_three_empty_slots_and_RolesUsing_lists_matching_roles()
    {
        var blank = ModelPlanTemplates.Find("custom-blank")!;
        var emptyConfig = blank.BuildConfig();
        var filledOne = blank.BuildConfig(new Dictionary<string, ModelTargetConfig?>
        {
            ["deep"] = new() { Provider = "claude", Model = "opus", Tier = "deep", Effort = "high" },
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(blank.Slots.Select(s => s.Alias), Is.EqualTo(new[] { "deep", "balanced", "fast" }));
            Assert.That(blank.Slots.All(s => s.Default is null), Is.True);
            Assert.That(emptyConfig.Aliases, Is.Empty);
            Assert.That(emptyConfig.Roles, Is.Empty);
            Assert.That(filledOne.Aliases.Keys, Is.EqualTo(new[] { "deep" }));
            Assert.That(filledOne.Roles.Keys, Is.EquivalentTo(blank.RolesUsing("deep")));
            Assert.That(filledOne.Roles.Values.All(r => r.Fallback is null), Is.True);

            Assert.That(blank.RolesUsing("deep"), Is.EquivalentTo(new[] { "architect", "reviewer", "designer", "artist", "migrator" }));
            Assert.That(blank.RolesUsing("fast"), Is.EquivalentTo(new[] { "navigator", "researcher" }));
            Assert.That(blank.RolesUsing("missing"), Is.Empty);
        }
    }

    [Test]
    public void EvaluateCompatibility_reports_recommended_missing_and_any_host_badges()
    {
        var claudeOnly = new HashSet<string>(["claude"], StringComparer.Ordinal);
        var agOnly = new HashSet<string>(["antigravity"], StringComparer.Ordinal);
        var claudeCodex = new HashSet<string>(["claude", "codex"], StringComparer.Ordinal);
        var empty = new HashSet<string>(StringComparer.Ordinal);

        using (Assert.EnterMultipleScope())
        {
            var proCompat = ModelPlanTemplates.Find("claude-pro")!.EvaluateCompatibility(claudeOnly);
            Assert.That(proCompat.AllProvidersAvailable, Is.True);
            Assert.That(proCompat.MissingProviders, Is.Empty);
            Assert.That(proCompat.Badge, Is.EqualTo("[recommended — providers detected]"));

            var agOnClaude = ModelPlanTemplates.Find("antigravity-only")!.EvaluateCompatibility(claudeOnly);
            Assert.That(agOnClaude.AllProvidersAvailable, Is.False);
            Assert.That(agOnClaude.MissingProviders, Is.EqualTo(new[] { "antigravity" }));
            Assert.That(agOnClaude.Badge, Is.EqualTo("[missing: antigravity]"));

            var agCompat = ModelPlanTemplates.Find("antigravity-only")!.EvaluateCompatibility(agOnly);
            Assert.That(agCompat.AllProvidersAvailable, Is.True);
            Assert.That(agCompat.Badge, Is.EqualTo("[recommended — providers detected]"));

            var ccCompat = ModelPlanTemplates.Find("claude-codex")!.EvaluateCompatibility(claudeCodex);
            Assert.That(ccCompat.AllProvidersAvailable, Is.True);

            var ccaOnCc = ModelPlanTemplates.Find("claude-codex-antigravity")!.EvaluateCompatibility(claudeCodex);
            Assert.That(ccaOnCc.AllProvidersAvailable, Is.False);
            Assert.That(ccaOnCc.MissingProviders, Is.EqualTo(new[] { "antigravity" }));
            Assert.That(ccaOnCc.Badge, Is.EqualTo("[missing: antigravity]"));

            var agOnEmpty = ModelPlanTemplates.Find("claude-codex")!.EvaluateCompatibility(empty);
            Assert.That(agOnEmpty.AllProvidersAvailable, Is.False);
            Assert.That(agOnEmpty.MissingProviders, Is.EqualTo(new[] { "claude", "codex" }));
            Assert.That(agOnEmpty.Badge, Is.EqualTo("[missing: claude, codex]"));

            var blankCompat = ModelPlanTemplates.Find("custom-blank")!.EvaluateCompatibility(empty);
            Assert.That(blankCompat.AllProvidersAvailable, Is.True);
            Assert.That(blankCompat.MissingProviders, Is.Empty);
            Assert.That(blankCompat.Badge, Is.EqualTo("[any host]"));
        }
    }

    [Test]
    public void Suggest_picks_expected_template_for_available_providers()
    {
        static HashSet<string> Providers(params string[] names) => new(names, StringComparer.Ordinal);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ModelPlanTemplates.Suggest(Providers("claude", "antigravity")).Id, Is.EqualTo("claude-antigravity"));
            Assert.That(ModelPlanTemplates.Suggest(Providers("claude", "antigravity", "codex")).Id, Is.EqualTo("claude-antigravity"));
            Assert.That(ModelPlanTemplates.Suggest(Providers("claude", "codex")).Id, Is.EqualTo("claude-codex"));
            Assert.That(ModelPlanTemplates.Suggest(Providers("antigravity")).Id, Is.EqualTo("antigravity-only"));
            Assert.That(ModelPlanTemplates.Suggest(Providers()).Id, Is.EqualTo("custom-blank"));
        }
    }

    [Test]
    public void Claude_antigravity_gives_every_builtin_role_a_fallback_and_keeps_reviewer_off_implementer_model()
    {
        var template = ModelPlanTemplates.Find("claude-antigravity")!;
        var resolved = ModelRoutingResolver.Resolve(new SubcoreConfig { Models = template.BuildConfig() });
        var implementer = resolved.GetRole("implementer")!;
        var reviewer = resolved.GetRole("reviewer")!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ModelPlanTemplates.Default, Is.SameAs(template));
            foreach (var role in BuiltInRoles.All)
            {
                var binding = resolved.GetRole(role.Name);
                Assert.That(binding, Is.Not.Null, $"Missing built-in role '{role.Name}'.");
                Assert.That(binding!.Target, Is.Not.Null, $"Role '{role.Name}' must have a target.");
                Assert.That(binding.Fallback, Is.Not.Null, $"Role '{role.Name}' must have a fallback.");
            }

            Assert.That(reviewer.Target!.Model, Is.Not.EqualTo(implementer.Target!.Model));
            Assert.That(reviewer.Fallback!.Model, Is.Not.EqualTo(implementer.Target.Model));
        }
    }

    [Test]
    public void Claude_max_antigravity_backs_up_every_role_from_the_other_plan_and_keeps_reviewer_off_implementer_models()
    {
        var template = ModelPlanTemplates.Find("claude-max-antigravity")!;
        var resolved = ModelRoutingResolver.Resolve(new SubcoreConfig { Models = template.BuildConfig() });
        var architect = resolved.GetRole("architect")!;
        var implementer = resolved.GetRole("implementer")!;
        var reviewer = resolved.GetRole("reviewer")!;

        using (Assert.EnterMultipleScope())
        {
            foreach (var role in BuiltInRoles.All)
            {
                var binding = resolved.GetRole(role.Name);
                Assert.That(binding?.Target, Is.Not.Null, $"Role '{role.Name}' must have a target.");
                Assert.That(binding?.Fallback, Is.Not.Null, $"Role '{role.Name}' must have a fallback.");
                Assert.That(
                    binding?.Fallback?.Provider,
                    Is.Not.EqualTo(binding?.Target?.Provider),
                    $"Role '{role.Name}' must fall back to the other plan.");
            }

            string?[] implementerModels = [implementer.Target!.Model, implementer.Fallback!.Model];
            Assert.That(implementerModels, Does.Not.Contain(reviewer.Target!.Model));
            Assert.That(implementerModels, Does.Not.Contain(reviewer.Fallback!.Model));

            Assert.That((architect.Target!.Model, architect.Target.Effort), Is.EqualTo(("fable", "high")));
            Assert.That((architect.Fallback!.Model, architect.Fallback.Effort), Is.EqualTo(("gemini-4-neon", "xhigh")));
            Assert.That((reviewer.Target.Model, reviewer.Target.Effort), Is.EqualTo(("fable", "medium")));
            Assert.That((reviewer.Fallback.Model, reviewer.Fallback.Effort), Is.EqualTo(("gemini-4-hydrogen", "high")));
        }
    }

    [Test]
    public void InspectProviders_detects_standalone_hosts_and_disabled_t3_or_host_plugins()
    {
        TouchFile(Path.Combine(_home, ".local", "bin", "codex"));
        TouchFile(Path.Combine(_home, ".local", "bin", "claude"));
        TouchFile(Path.Combine(_home, ".local", "bin", "agy"));
        TouchFile(Path.Combine(_home, ".t3", "bin", "t3"));

        WriteFile(
            Path.Combine(_home, ".claude", "settings.json"),
            """
            {
              "enabledPlugins": {
                "subcore@skills-dir": false
              }
            }
            """);

        WriteFile(
            Path.Combine(_home, ".gemini", "config", "config.json"),
            """
            {
              "plugins": {
                "subcore": {
                  "enabled": false
                }
              }
            }
            """);

        WriteFile(
            Path.Combine(_home, ".t3", "userdata", "settings.json"),
            """
            {
              "providerInstances": {
                "opencode-local": { "driver": "opencode", "enabled": false }
              }
            }
            """);

        var snapshot = ModelRoutingDiagnostics.InspectProviders(LinuxHost(), new SubcoreConfig(), FakeSystem());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(snapshot.IsProviderAvailable(null), Is.True);
            Assert.That(snapshot.IsProviderAvailable(""), Is.True);
            Assert.That(snapshot.IsProviderAvailable("inherit"), Is.True);
            Assert.That(snapshot.IsProviderAvailable("codex"), Is.True);
            Assert.That(snapshot.IsProviderAvailable("t3-code"), Is.True);

            Assert.That(snapshot.IsProviderAvailable("claude"), Is.False);
            Assert.That(snapshot.GetUnavailableReason("claude"), Does.Contain("disabled in ~/.claude/settings.json"));

            Assert.That(snapshot.IsProviderAvailable("antigravity"), Is.False);
            Assert.That(snapshot.GetUnavailableReason("antigravity"), Does.Contain("disabled in Antigravity config"));

            Assert.That(snapshot.IsProviderAvailable("opencode"), Is.False);
            Assert.That(snapshot.GetUnavailableReason("opencode"), Is.EqualTo("disabled in T3 Code settings.json"));

            Assert.That(snapshot.IsProviderAvailable("cursor"), Is.False);
            Assert.That(snapshot.GetUnavailableReason("cursor"), Is.EqualTo("not installed"));
        }
    }

    [Test]
    public void CheckModelRoutingOnly_is_quiet_when_disabled_and_reports_fallback_when_enabled()
    {
        var host = LinuxHost();
        var sys = FakeSystem();

        var disabledItems = ModelRoutingDiagnostics.CheckModelRoutingOnly(
            host,
            new SubcoreConfig { Models = new ModelsConfig { Enabled = false } },
            system: sys);
        Assert.That(disabledItems, Is.Empty);

        TouchFile(Path.Combine(_home, ".local", "bin", "codex"));
        var config = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["architect"] = new()
                    {
                        Provider = "claude",
                        Model = "opus",
                        Fallback = new RoleFallbackConfig { Provider = "codex", Model = "gpt-5.4" },
                    },
                },
            },
        };

        var items = ModelRoutingDiagnostics.CheckModelRoutingOnly(host, config, system: sys);
        var archItem = items.SingleOrDefault(i => i.Name == "models-role:architect");
        Assert.That(archItem, Is.Not.Null);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(archItem!.Status, Is.EqualTo(CheckStatus.Warn));
            Assert.That(archItem.Detail, Does.Contain("uses claude, which is not available here"));
            Assert.That(archItem.Detail, Does.Contain("it will use fallback 'codex/gpt-5.4' instead"));
        }
    }

    [Test]
    public void InspectHostsWithoutMcpProbe_returns_all_9_hosts_with_null_mcp_ok_on_linux_and_windows()
    {
        var fakeLinuxMcp = Path.Combine(_root, "bin", "subcore-mcp");
        TouchFile(fakeLinuxMcp);

        // Linux fake host with Codex CLI installed + registered
        TouchFile(Path.Combine(_home, ".local", "bin", "codex"));
        var linuxHost = LinuxHost();
        var linuxSys = FakeSystem();
        var linuxConfig = new SubcoreConfig { McpCommand = fakeLinuxMcp };
        var linuxMcp = McpServerLocator.Resolve(linuxHost, linuxConfig, system: linuxSys);
        HostInstaller.InstallAll(linuxHost, linuxConfig, linuxMcp, linuxSys);

        var linuxHosts = ModelRoutingDiagnostics.InspectHostsWithoutMcpProbe(linuxHost, linuxConfig, linuxSys);
        Assert.That(linuxHosts, Has.Count.EqualTo(9));
        Assert.That(linuxHosts.All(h => h.McpOk is null), Is.True);
        Assert.That(linuxHosts.All(h => !h.Detail.Contains("skipped in TUI", StringComparison.Ordinal)), Is.True);

        var linuxCodex = linuxHosts.Single(h => h.Id == "codex-cli");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(linuxCodex.Found, Is.True);
            Assert.That(linuxCodex.Registered, Is.True);
            Assert.That(linuxCodex.UpToDate, Is.True);
            Assert.That(linuxCodex.Status, Is.EqualTo(CheckStatus.Ok));
            Assert.That(linuxCodex.Detail, Is.EqualTo("official, registered & up to date"));
        }

        // Windows fake host with APPDATA, LOCALAPPDATA, and XDG_CONFIG_HOME mocked
        var winRoot = Path.Combine(_root, "win");
        var winHome = Path.Combine(winRoot, "User");
        var appData = Path.Combine(winHome, "AppData", "Roaming");
        var localAppData = Path.Combine(winHome, "AppData", "Local");
        var winXdgConfig = Path.Combine(winHome, ".config");
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(localAppData);
        Directory.CreateDirectory(winXdgConfig);

        var codexToml = Path.Combine(winHome, ".codex", "config.toml");
        WriteFile(codexToml, "# existing codex config\n");

        var fakeWinMcp = Path.Combine(winRoot, "bin", "subcore-mcp.exe");
        TouchFile(fakeWinMcp);

        var winVars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["USERPROFILE"] = winHome,
            ["APPDATA"] = appData,
            ["LOCALAPPDATA"] = localAppData,
            ["XDG_CONFIG_HOME"] = winXdgConfig,
            ["ProgramFiles"] = Path.Combine(winRoot, "ProgramFiles"),
            ["ProgramFiles(x86)"] = Path.Combine(winRoot, "ProgramFilesX86"),
        };
        var winHost = new HostEnvironment(winHome, k => winVars.GetValueOrDefault(k)) { IsWindows = true };
        var winConfig = new SubcoreConfig
        {
            McpCommand = fakeWinMcp,
            Hosts = new HostOverridesConfig
            {
                CodexCli = new HostOverride { ConfigFile = codexToml },
            },
        };
        var winSys = SystemPaths.For(winHost);

        var winHostsBeforeInstall = ModelRoutingDiagnostics.InspectHostsWithoutMcpProbe(winHost, winConfig, winSys);
        Assert.That(winHostsBeforeInstall, Has.Count.EqualTo(9));
        Assert.That(winHostsBeforeInstall.All(h => h.McpOk is null), Is.True);
        Assert.That(winHostsBeforeInstall.All(h => !h.Detail.Contains("skipped in TUI", StringComparison.Ordinal)), Is.True);

        var winCodexBefore = winHostsBeforeInstall.Single(h => h.Id == "codex-cli");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(winCodexBefore.Found, Is.True);
            Assert.That(winCodexBefore.Registered, Is.False);
            Assert.That(winCodexBefore.UpToDate, Is.False);
            Assert.That(winCodexBefore.Status, Is.EqualTo(CheckStatus.Warn));
        }

        var winMcp = McpServerLocator.Resolve(winHost, winConfig, system: winSys);
        HostInstaller.InstallAll(winHost, winConfig, winMcp, winSys);
        var winHostsAfterInstall = ModelRoutingDiagnostics.InspectHostsWithoutMcpProbe(winHost, winConfig, winSys);
        var winCodexAfter = winHostsAfterInstall.Single(h => h.Id == "codex-cli");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(winCodexAfter.Found, Is.True);
            Assert.That(winCodexAfter.Registered, Is.True);
            Assert.That(winCodexAfter.UpToDate, Is.True);
            Assert.That(winCodexAfter.McpOk, Is.Null);
            Assert.That(winCodexAfter.Status, Is.EqualTo(CheckStatus.Ok));
            Assert.That(winCodexAfter.Detail, Is.EqualTo("unknown, registered & up to date"));
        }
    }

    [Test]
    public void CheckHosts_with_skipMcpProbe_true_never_invokes_probeMcp_even_when_registered()
    {
        var fakeMcp = Path.Combine(_root, "bin", "subcore-mcp");
        TouchFile(fakeMcp);
        TouchFile(Path.Combine(_home, ".local", "bin", "codex"));

        var host = LinuxHost();
        var sys = FakeSystem();
        var config = new SubcoreConfig { McpCommand = fakeMcp };
        var expectedMcp = McpServerLocator.Resolve(host, config, system: sys);
        HostInstaller.InstallAll(host, config, expectedMcp, sys);

        var detected = HostDetector.DetectAll(host, config, sys);
        var probeCalls = 0;
        var items = DoctorChecker.CheckHosts(
            host,
            config,
            detected,
            expectedMcp,
            _ =>
            {
                probeCalls++;
                return new McpProbeResult(true, 1, "should not be called");
            },
            skipMcpProbe: true);

        Assert.That(probeCalls, Is.EqualTo(0));
        var codex = items.Single(i => i.Id == "codex-cli");
        using (Assert.EnterMultipleScope())
        {
            Assert.That(codex.Registered, Is.True);
            Assert.That(codex.McpOk, Is.Null);
            Assert.That(codex.Status, Is.EqualTo(CheckStatus.Ok));
        }
    }

    [Test]
    public void Diagnostics_handle_malformed_mcp_and_host_override_paths_without_throwing()
    {
        var host = LinuxHost();
        var sys = FakeSystem();
        var config = new SubcoreConfig
        {
            McpCommand = "/tmp/bad\0path",
            Hosts = new HostOverridesConfig
            {
                ClaudeCode = new HostOverride
                {
                    Binary = "/tmp/bad\0path",
                    PluginDir = "/tmp/bad\0path",
                },
            },
        };

        var hosts = ModelRoutingDiagnostics.InspectHostsWithoutMcpProbe(host, config, sys);
        var providers = ModelRoutingDiagnostics.InspectProviders(host, config, sys);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(hosts, Has.Count.EqualTo(9));
            Assert.That(providers.DetectedHosts, Has.Count.EqualTo(9));
        }
    }

    [TestCase("default", true)]
    [TestCase("a", true)]
    [TestCase("0", true)]
    [TestCase("my-profile_1", true)]
    [TestCase(null, false)]
    [TestCase("", false)]
    [TestCase("MyProfile", false)]
    [TestCase("-dash", false)]
    [TestCase("_under", false)]
    [TestCase("has.dot", false)]
    [TestCase("a/b", false)]
    [TestCase("has space", false)]
    public void TestProfile_IsValidName_validates_profile_names(string? name, bool expected)
    {
        Assert.That(TestProfile.IsValidName(name), Is.EqualTo(expected));
    }

    private HostEnvironment LinuxHost()
    {
        var vars = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["PATH"] = Path.Combine(_home, ".local", "bin"),
            ["XDG_CONFIG_HOME"] = _configHome,
        };
        return new HostEnvironment(_home, name => vars.GetValueOrDefault(name)) { IsWindows = false };
    }

    private SystemPaths FakeSystem() => new(
        PathDirs: [Path.Combine(_home, ".local", "bin"), Path.Combine(_sysRoot, "usr", "bin")],
        ApplicationDirs:
        [
            Path.Combine(_sysRoot, "usr", "share", "applications"),
            Path.Combine(_home, ".local", "share", "applications"),
        ],
        OptDir: Path.Combine(_sysRoot, "opt"),
        UsrBinDir: Path.Combine(_sysRoot, "usr", "bin"),
        UsrLocalBinDir: Path.Combine(_sysRoot, "usr", "local", "bin"),
        UsrLibDir: Path.Combine(_sysRoot, "usr", "lib"),
        UsrShareDocDir: Path.Combine(_sysRoot, "usr", "share", "doc"),
        UsrShareLicensesDir: Path.Combine(_sysRoot, "usr", "share", "licenses"),
        EtcDir: Path.Combine(_sysRoot, "etc"));

    private static void TouchFile(string path) => WriteFile(path, "");

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
