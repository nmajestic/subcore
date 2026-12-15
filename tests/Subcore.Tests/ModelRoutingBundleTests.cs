using System.Text;
using System.Text.Json.Nodes;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Tests;

public class ModelRoutingBundleTests
{
    private string _root = null!;
    private string _home = null!;
    private string _configHome = null!;
    private string _sysRoot = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-model-routing-bundle-").FullName;
        _home = Path.Combine(_root, "home");
        _configHome = Path.Combine(_home, ".config");
        _sysRoot = Path.Combine(_root, "sys");
        Directory.CreateDirectory(_home);
        Directory.CreateDirectory(_configHome);
        Directory.CreateDirectory(_sysRoot);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Test]
    public void Disabled_or_null_models_produces_byte_for_byte_identical_bundles_without_model_or_routing()
    {
        var mcp = new McpServerCommand("/usr/local/bin/subcore-mcp", []);
        var disabled = new ModelsConfig
        {
            Enabled = false,
            Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
            {
                ["architect"] = new() { Provider = "claude", Tier = "deep" },
                ["artist"] = new() { Provider = "antigravity", Tier = "fast" },
            },
        };

        var agNull = PluginBundle.Antigravity(mcp);
        var agDisabled = PluginBundle.Antigravity(mcp, disabled);
        var ccNull = PluginBundle.ClaudeCode(mcp);
        var ccDisabled = PluginBundle.ClaudeCode(mcp, includeMcpConfig: true, disabled);
        var t3Null = PluginBundle.T3CodePortableBundle();
        var t3Disabled = PluginBundle.T3CodePortableBundle(disabled);
        var t3CcNull = PluginBundle.T3CodeClaudeAgentFiles();
        var t3CcDisabled = PluginBundle.T3CodeClaudeAgentFiles(disabled);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(agDisabled.Files, Is.EqualTo(agNull.Files));
            Assert.That(ccDisabled.Files, Is.EqualTo(ccNull.Files));
            Assert.That(t3Disabled.Files, Is.EqualTo(t3Null.Files));
            Assert.That(t3CcDisabled, Is.EqualTo(t3CcNull));

            Assert.That(PluginBundle.RulesAgentsMarkdown(disabled), Is.EqualTo(PluginBundle.RulesAgentsMarkdown()));
            Assert.That(PluginBundle.RulesAgentsMarkdown(disabled), Does.Not.Contain("## Role Routing"));
            Assert.That(t3Null.Files["manifest.json"], Does.Not.Contain("models_fingerprint"));
            Assert.That(PluginBundle.BuildOpenCodeAgentsNode(disabled), Is.Null);

            foreach (var (rel, content) in ccDisabled.Files)
            {
                if (rel.StartsWith("agents/", StringComparison.Ordinal))
                    Assert.That(content, Does.Not.Contain("\nmodel:"));
            }

            foreach (var (rel, content) in agDisabled.Files)
            {
                if (rel.StartsWith("agents/", StringComparison.Ordinal))
                    Assert.That(content, Does.Not.Contain("\nmodel:"));
            }

            foreach (var (_, content) in t3CcDisabled)
                Assert.That(content, Does.Not.Contain("\nmodel:"));
        }
    }

    [Test]
    public void Enabled_models_compiles_claude_and_antigravity_frontmatter_and_preserves_architect_readonly()
    {
        var mcp = new McpServerCommand("/usr/local/bin/subcore-mcp", []);
        var models = new ModelsConfig
        {
            Enabled = true,
            Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
            {
                ["architect"] = new() { Provider = "claude", Tier = "deep", Effort = "high" },
                ["implementer"] = new() { Provider = "claude", Tier = "balanced" },
                ["navigator"] = new() { Provider = "claude", Tier = "fast" },
                ["reviewer"] = new() { Provider = "claude", Model = "claude-opus-4-6" },
                ["researcher"] = new()
                {
                    Provider = "codex",
                    Model = "gpt-5.4",
                    Fallback = new RoleFallbackConfig { Provider = "claude", Tier = "balanced" },
                },
                ["triager"] = new() { Provider = "codex", Model = "gpt-5.4" },
                ["artist"] = new() { Provider = "antigravity", Tier = "fast" },
                ["designer"] = new() { Provider = "antigravity", Tier = "balanced" },
                ["migrator"] = new() { Provider = "antigravity", Tier = "deep" },
                ["publisher"] = new() { Provider = "antigravity", Tier = "inherit" },
                ["runner"] = new() { Provider = "antigravity", Model = "gemini-2.5-pro" },
            },
        };

        var cc = PluginBundle.ClaudeCode(mcp, includeMcpConfig: true, models);
        var ag = PluginBundle.Antigravity(mcp, models);
        var t3Cc = PluginBundle.T3CodeClaudeAgentFiles(models);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(cc.Files["agents/architect.md"], Does.Contain("\nmodel: opus\n"));
            Assert.That(cc.Files["agents/architect.md"], Does.Contain("disallowedTools: Write, Edit, MultiEdit, Bash\n"));
            Assert.That(cc.Files["agents/architect.md"], Does.Contain("permissionMode: plan\n"));

            Assert.That(t3Cc["subcore-architect.md"], Does.Contain("\nmodel: opus\n"));
            Assert.That(t3Cc["subcore-architect.md"], Does.Contain("disallowedTools: Write, Edit, MultiEdit, Bash\n"));
            Assert.That(t3Cc["subcore-architect.md"], Does.Contain("permissionMode: plan\n"));

            Assert.That(cc.Files["agents/implementer.md"], Does.Contain("\nmodel: sonnet\n"));
            Assert.That(cc.Files["agents/navigator.md"], Does.Contain("\nmodel: haiku\n"));
            Assert.That(cc.Files["agents/reviewer.md"], Does.Contain("\nmodel: claude-opus-4-6\n"));
            Assert.That(cc.Files["agents/researcher.md"], Does.Contain("\nmodel: sonnet\n"));
            Assert.That(cc.Files["agents/triager.md"], Does.Not.Contain("\nmodel:"));

            Assert.That(ag.Files["agents/artist.md"], Does.Contain("\nmodel: flash\n"));
            Assert.That(ag.Files["agents/designer.md"], Does.Contain("\nmodel: pro\n"));
            Assert.That(ag.Files["agents/migrator.md"], Does.Contain("\nmodel: pro\n"));
            Assert.That(ag.Files["agents/publisher.md"], Does.Contain("\nmodel: inherit\n"));
            Assert.That(ag.Files["agents/runner.md"], Does.Contain("\nmodel: gemini-2.5-pro\n"));
            Assert.That(ag.Files["agents/architect.md"], Does.Not.Contain("\nmodel:"));
        }
    }

    [Test]
    public void Rules_agents_markdown_with_all_11_roles_configured_stays_under_3200_bytes_wrapped()
    {
        var roles = BuiltInRoles.All.ToDictionary(
            r => r.Name,
            r => new RoleBindingConfig
            {
                Provider = "claude",
                Model = "claude-opus-4-6",
                Effort = "high",
                Fallback = new RoleFallbackConfig { Provider = "antigravity", Tier = "balanced" },
            },
            StringComparer.Ordinal);

        var models = new ModelsConfig { Enabled = true, Roles = roles };
        var rules = PluginBundle.RulesAgentsMarkdown(models);
        var wrapped = $"{T3CodeBundleSync.BeginMarker}\n{rules.TrimEnd('\n')}\n{T3CodeBundleSync.EndMarker}\n";
        var byteCount = Encoding.UTF8.GetByteCount(wrapped);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rules, Does.Contain("## Role Routing"));
            Assert.That(rules, Does.Contain("delegate_task"));
            Assert.That(rules, Does.Contain("thought_level"));
            Assert.That(rules, Does.Contain("effort"));
            Assert.That(rules, Does.Contain("`architect`"));
            Assert.That(byteCount, Is.LessThan(3200));
        }
    }

    [Test]
    public void Rules_agents_markdown_renders_per_role_overridden_thinking_levels_under_3200_bytes()
    {
        var models = new ModelsConfig
        {
            Enabled = true,
            Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
            {
                ["neon"] = new() { Provider = "antigravity", Model = "gemini-4-neon", Effort = "medium" },
            },
            Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
            {
                ["architect"] = new() { Use = "neon", Effort = "xhigh" },
                ["reviewer"] = new() { Use = "neon", Effort = "low" },
            },
        };

        var rules = PluginBundle.RulesAgentsMarkdown(models);
        var wrapped = $"{T3CodeBundleSync.BeginMarker}\n{rules.TrimEnd('\n')}\n{T3CodeBundleSync.EndMarker}\n";
        var byteCount = Encoding.UTF8.GetByteCount(wrapped);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(rules, Does.Contain("`thought_level` for Antigravity, `effort` for Claude/Codex"));
            Assert.That(rules, Does.Contain("| `architect` | antigravity/gemini-4-neon (xhigh) |"));
            Assert.That(rules, Does.Contain("| `reviewer` | antigravity/gemini-4-neon (low) |"));
            Assert.That(byteCount, Is.LessThan(3200));
        }
    }

    [Test]
    public void OpenCode_and_CodexCli_install_idempotently_preserve_user_entries_and_clean_up_on_disable_or_uninstall()
    {
        var openCodeConfigDir = Path.Combine(_configHome, "opencode");
        Directory.CreateDirectory(openCodeConfigDir);
        var openCodePath = Path.Combine(openCodeConfigDir, "opencode.json");
        File.WriteAllText(openCodePath, """
        {
          "agent": {
            "custom-user": {
              "model": "openai/gpt-4.1",
              "description": "User agent"
            }
          }
        }
        """);

        var codexDir = Path.Combine(_home, ".codex");
        Directory.CreateDirectory(codexDir);
        File.WriteAllText(Path.Combine(codexDir, "config.toml"), "model = \"gpt-5.4\"\n");

        var host = CreateHost();
        var mcp = new McpServerCommand("/usr/local/bin/subcore-mcp", []);
        var models = new ModelsConfig
        {
            Enabled = true,
            Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
            {
                ["architect"] = new() { Provider = "claude", Model = "claude-opus-4-6", Effort = "high" },
                ["implementer"] = new() { Provider = "codex", Model = "gpt-5.4" },
                ["navigator"] = new() { Provider = "claude", Tier = "fast" },
            },
        };

        var config = new SubcoreConfig { Models = models };
        var first = HostInstaller.InstallAll(host, config, mcp);
        var openCodeFirst = first.Single(r => r.Kind == HostKind.OpenCode);
        var codexFirst = first.Single(r => r.Kind == HostKind.CodexCli);

        var openCodeRoot = JsonNode.Parse(File.ReadAllText(openCodePath))!.AsObject();
        var agentObj = openCodeRoot["agent"]!.AsObject();
        var codexAgentsMd = Path.Combine(codexDir, "AGENTS.md");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(openCodeFirst.Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(codexFirst.Status, Is.EqualTo(InstallStatus.Installed));
            Assert.That(agentObj["custom-user"]?["model"]?.GetValue<string>(), Is.EqualTo("openai/gpt-4.1"));
            Assert.That(agentObj["subcore-architect"]?["model"]?.GetValue<string>(), Is.EqualTo("anthropic/claude-opus-4-6"));
            Assert.That(agentObj["subcore-implementer"]?["model"]?.GetValue<string>(), Is.EqualTo("openai/gpt-5.4"));
            Assert.That(agentObj.ContainsKey("subcore-navigator"), Is.False);
            Assert.That(File.Exists(codexAgentsMd), Is.True);
            Assert.That(File.ReadAllText(codexAgentsMd), Does.Contain("## Role Routing"));
        }

        var second = HostInstaller.InstallAll(host, config, mcp);
        Assert.That(second.Single(r => r.Kind == HostKind.OpenCode).Status, Is.EqualTo(InstallStatus.UpToDate));
        Assert.That(second.Single(r => r.Kind == HostKind.CodexCli).Status, Is.EqualTo(InstallStatus.UpToDate));

        // Disabling models removes subcore-* agents from opencode.json while preserving custom-user
        var disabledConfig = new SubcoreConfig { Models = new ModelsConfig { Enabled = false } };
        var disabledInstall = HostInstaller.InstallAll(host, disabledConfig, mcp);
        Assert.That(disabledInstall.Single(r => r.Kind == HostKind.OpenCode).Status, Is.EqualTo(InstallStatus.Installed));

        var afterDisableRoot = JsonNode.Parse(File.ReadAllText(openCodePath))!.AsObject();
        var afterDisableAgents = afterDisableRoot["agent"]!.AsObject();
        Assert.That(afterDisableAgents.ContainsKey("custom-user"), Is.True);
        Assert.That(afterDisableAgents.ContainsKey("subcore-architect"), Is.False);

        // Re-enable and then uninstall all
        HostInstaller.InstallAll(host, config, mcp);
        var uninstall = HostUninstaller.UninstallAll(host, config, purge: false);
        Assert.That(uninstall.Single(u => u.Target == "opencode-mcp").Status, Is.EqualTo(UninstallStatus.Removed));
        Assert.That(uninstall.Single(u => u.Target == "codex-cli-mcp").Status, Is.EqualTo(UninstallStatus.Removed));

        var afterUninstallRoot = JsonNode.Parse(File.ReadAllText(openCodePath))!.AsObject();
        Assert.That(afterUninstallRoot["agent"]!.AsObject().ContainsKey("custom-user"), Is.True);
        Assert.That(afterUninstallRoot["agent"]!.AsObject().ContainsKey("subcore-architect"), Is.False);
        Assert.That(File.Exists(codexAgentsMd), Is.False);
    }

    [Test]
    public void T3CodeBundleSync_detects_model_routing_drift_and_resyncs_cleanly()
    {
        var host = CreateHost();
        var t3BaseDir = Path.Combine(_home, ".t3");
        var bundleRoot = Path.Combine(_home, ".agents", "skills", "subcore");

        var initialModels = new ModelsConfig
        {
            Enabled = true,
            Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
            {
                ["architect"] = new() { Provider = "claude", Tier = "deep" },
            },
        };

        var sync1 = T3CodeBundleSync.Sync(
            host,
            bundleRoot,
            t3BaseDir,
            includeAntigravity: true,
            includeClaude: true,
            includeCodex: true,
            models: initialModels);

        Assert.That(sync1.Changed, Is.True);

        var check1 = T3CodeBundleSync.Check(
            host,
            bundleRoot,
            t3BaseDir,
            includeAntigravity: true,
            includeClaude: true,
            includeCodex: true,
            models: initialModels);
        Assert.That(check1.UpToDate, Is.True, string.Join("; ", check1.Issues));

        var updatedModels = new ModelsConfig
        {
            Enabled = true,
            Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
            {
                ["architect"] = new() { Provider = "claude", Model = "claude-opus-4-6" },
            },
        };

        var checkDrift = T3CodeBundleSync.Check(
            host,
            bundleRoot,
            t3BaseDir,
            includeAntigravity: true,
            includeClaude: true,
            includeCodex: true,
            models: updatedModels);

        Assert.That(checkDrift.UpToDate, Is.False);
        Assert.That(checkDrift.Issues, Has.Some.Contains("model routing mismatch"));

        var sync2 = T3CodeBundleSync.Sync(
            host,
            bundleRoot,
            t3BaseDir,
            includeAntigravity: true,
            includeClaude: true,
            includeCodex: true,
            models: updatedModels);
        Assert.That(sync2.Changed, Is.True);

        var check2 = T3CodeBundleSync.Check(
            host,
            bundleRoot,
            t3BaseDir,
            includeAntigravity: true,
            includeClaude: true,
            includeCodex: true,
            models: updatedModels);
        Assert.That(check2.UpToDate, Is.True, string.Join("; ", check2.Issues));
    }

    private HostEnvironment CreateHost() => new(
        _home,
        name => name switch
        {
            "XDG_CONFIG_HOME" => _configHome,
            "PATH" => string.Empty,
            _ => null,
        });
}
