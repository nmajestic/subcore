using System.Text;
using NUnit.Framework;
using Subcore.Core.Hosts;

namespace Subcore.Tests;

public class T3CodeProviderInstancesTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private string _root = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-t3-providers-").FullName;
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Test]
    public void ReadProviderInstances_returns_empty_when_file_missing_or_path_blank()
    {
        var missingPath = Path.Combine(_root, "missing-settings.json");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(T3CodeSettings.ReadProviderInstances(missingPath), Is.Empty);
            Assert.That(T3CodeSettings.ReadProviderInstances(""), Is.Empty);
            Assert.That(T3CodeSettings.ReadProviderInstances("   "), Is.Empty);
        }
    }

    [Test]
    public void ReadProviderInstances_returns_empty_when_json_invalid_or_not_object()
    {
        var invalidJsonPath = WriteSettings("invalid.json", "{ not valid json");
        var arrayRootPath = WriteSettings("array.json", "[]");
        var missingSectionPath = WriteSettings("missing-section.json", """{"mcpServers":{}}""");
        var nonObjectSectionPath = WriteSettings("bad-section.json", """{"providerInstances":["codex"]}""");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(T3CodeSettings.ReadProviderInstances(invalidJsonPath), Is.Empty);
            Assert.That(T3CodeSettings.ReadProviderInstances(arrayRootPath), Is.Empty);
            Assert.That(T3CodeSettings.ReadProviderInstances(missingSectionPath), Is.Empty);
            Assert.That(T3CodeSettings.ReadProviderInstances(nonObjectSectionPath), Is.Empty);
        }
    }

    [Test]
    public void ReadProviderInstances_parses_real_t3code_shape_and_sorts_by_id_ordinal()
    {
        var settingsPath = WriteSettings("settings.json", """
            {
              "providerInstances": {
                "codex": {
                  "driver": "codex",
                  "enabled": false
                },
                "claudeAgent": {
                  "driver": "claudeAgent"
                },
                "antigravity": {
                  "driver": "antigravity",
                  "enabled": true
                },
                "claude-default": {
                  "driver": "claudeAgent"
                },
                "A-first": {
                  "driver": "openrouter",
                  "enabled": true
                }
              }
            }
            """);

        var instances = T3CodeSettings.ReadProviderInstances(settingsPath);

        Assert.That(instances, Is.EqualTo(new[]
        {
            new T3ProviderInstance("A-first", "openrouter", true),
            new T3ProviderInstance("antigravity", "antigravity", true),
            new T3ProviderInstance("claude-default", "claudeAgent", true),
            new T3ProviderInstance("claudeAgent", "claudeAgent", true),
            new T3ProviderInstance("codex", "codex", false),
        }));
    }

    [Test]
    public void ReadProviderInstances_handles_disabled_fallback_when_enabled_omitted()
    {
        var settingsPath = WriteSettings("disabled-fallback.json", """
            {
              "providerInstances": {
                "disabled-via-flag": {
                  "driver": "codex",
                  "disabled": true
                },
                "disabled-false-stays-enabled": {
                  "driver": "codex",
                  "disabled": false
                },
                "explicit-enabled-wins": {
                  "driver": "claudeAgent",
                  "enabled": true,
                  "disabled": true
                },
                "null-enabled-uses-disabled": {
                  "driver": "antigravity",
                  "enabled": null,
                  "disabled": true
                }
              }
            }
            """);

        var instances = T3CodeSettings.ReadProviderInstances(settingsPath);

        Assert.That(instances, Is.EqualTo(new[]
        {
            new T3ProviderInstance("disabled-false-stays-enabled", "codex", true),
            new T3ProviderInstance("disabled-via-flag", "codex", false),
            new T3ProviderInstance("explicit-enabled-wins", "claudeAgent", true),
            new T3ProviderInstance("null-enabled-uses-disabled", "antigravity", false),
        }));
    }

    [Test]
    public void ReadProviderInstances_skips_malformed_entries_without_throwing()
    {
        var settingsPath = WriteSettings("malformed.json", """
            {
              "providerInstances": {
                "not-an-object": "codex",
                "null-entry": null,
                "missing-driver": {
                  "enabled": true
                },
                "blank-driver": {
                  "driver": "   ",
                  "enabled": true
                },
                "numeric-driver": {
                  "driver": 42,
                  "enabled": true
                },
                "valid-nonbool-enabled": {
                  "driver": "codex",
                  "enabled": "false"
                }
              }
            }
            """);

        var instances = T3CodeSettings.ReadProviderInstances(settingsPath);

        Assert.That(instances, Is.EqualTo(new[]
        {
            new T3ProviderInstance("valid-nonbool-enabled", "codex", true),
        }));
    }

    [TestCase("claude", "claude")]
    [TestCase("claudeagent", "claude")]
    [TestCase("claudeAgent", "claude")]
    [TestCase("claude-agent", "claude")]
    [TestCase("claude-code", "claude")]
    [TestCase("claude_code", "claude")]
    [TestCase("claude-desktop", "claude")]
    [TestCase("claude_desktop", "claude")]
    [TestCase("anthropic", "claude")]
    [TestCase("antigravity", "antigravity")]
    [TestCase("antigravity-app", "antigravity")]
    [TestCase("antigravity_app", "antigravity")]
    [TestCase("antigravity-cli", "antigravity")]
    [TestCase("antigravity_cli", "antigravity")]
    [TestCase("agy", "antigravity")]
    [TestCase("gemini", "antigravity")]
    [TestCase("google", "antigravity")]
    [TestCase("codex", "codex")]
    [TestCase("codex-cli", "codex")]
    [TestCase("codex_cli", "codex")]
    [TestCase("openai", "codex")]
    [TestCase("cursor", "cursor")]
    [TestCase("opencode", "opencode")]
    [TestCase("open-code", "opencode")]
    [TestCase("open_code", "opencode")]
    [TestCase("vscode", "vscode")]
    [TestCase("vs-code", "vscode")]
    [TestCase("vs_code", "vscode")]
    [TestCase("copilot", "vscode")]
    [TestCase("t3-code", "t3-code")]
    [TestCase("t3_code", "t3-code")]
    [TestCase("t3code", "t3-code")]
    [TestCase("inherit", "inherit")]
    [TestCase("  ClaudeAgent  ", "claude")]
    [TestCase("OpenRouter", "openrouter")]
    [TestCase("  ollama ", "ollama")]
    [TestCase("BYOK", "byok")]
    [TestCase("", "")]
    [TestCase("   ", "")]
    public void CanonicalProviderKey_normalizes_known_aliases_and_passes_through_custom_providers(
        string input,
        string expected)
    {
        Assert.That(T3CodeSettings.CanonicalProviderKey(input), Is.EqualTo(expected));
    }

    private string WriteSettings(string fileName, string content)
    {
        var path = Path.Combine(_root, fileName);
        File.WriteAllText(path, content, Utf8NoBom);
        return path;
    }
}
