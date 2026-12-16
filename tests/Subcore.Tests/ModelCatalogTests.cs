using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Tests;

public class ModelCatalogTests
{
    private static readonly string[] ValidTiers = ["fast", "balanced", "deep"];

    private string _root = null!;
    private string _home = null!;
    private string _configHome = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-model-catalog-").FullName;
        _home = Path.Combine(_root, "home");
        _configHome = Path.Combine(_home, ".config");
        Directory.CreateDirectory(_home);
        Directory.CreateDirectory(_configHome);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Test]
    public void BuiltIn_models_are_valid_tiered_and_unique()
    {
        var seen = new HashSet<(string, string)>();

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ModelCatalog.BuiltIn.Providers, Is.SupersetOf(new[] { "claude", "codex", "antigravity", "opencode" }));
            Assert.That(ModelCatalog.BuiltIn.Problems, Is.Empty);

            foreach (var model in ModelCatalog.BuiltIn.Models)
            {
                Assert.That(ModelRoutingValidator.IsValidProvider(model.Provider), Is.True, $"Invalid provider '{model.Provider}'.");
                Assert.That(ModelRoutingValidator.IsValidModelId(model.Id), Is.True, $"Invalid model ID '{model.Id}'.");
                Assert.That(ValidTiers, Does.Contain(model.Tier), $"Unexpected tier '{model.Tier}' on '{model.Provider}/{model.Id}'.");
                Assert.That(seen.Add((model.Provider, model.Id.ToLowerInvariant())), Is.True, $"Duplicate model '{model.Provider}/{model.Id}'.");
            }
        }
    }

    [Test]
    public void Load_with_empty_home_offers_all_core_providers_without_t3()
    {
        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            foreach (var provider in new[] { "claude", "codex", "antigravity", "opencode" })
            {
                Assert.That(catalog.Providers, Does.Contain(provider));
                Assert.That(catalog.Models.Any(m => m.Provider == provider), Is.True, $"No models for '{provider}'.");
            }

            Assert.That(catalog.Models, Has.Count.EqualTo(ModelCatalog.BuiltIn.Models.Count));
            Assert.That(catalog.Problems, Is.Empty);
        }
    }

    [Test]
    public void Load_merges_optional_codex_opencode_and_t3_files_without_duplicates_or_legacy()
    {
        WriteFile(
            Path.Combine(_home, ".codex", "models_cache.json"),
            """
            {
              "models": [
                { "slug": "gpt-6.1-sol", "display_name": "Duplicate Sol" },
                { "slug": "gpt-6.4-custom", "display_name": "GPT-6.4 Custom" },
                { "slug": "gpt-hidden", "display_name": "Hidden", "visibility": "hide" }
              ]
            }
            """);

        WriteFile(
            Path.Combine(_configHome, "opencode", "opencode.json"),
            """
            {
              "provider": {
                "anthropic": {
                  "models": {
                    "claude-opus-5-5": { "name": "Duplicate Opus" },
                    "claude-custom-fast-mini": { "name": "Custom Mini" }
                  }
                }
              }
            }
            """);

        WriteFile(
            Path.Combine(_home, ".t3", "caches", "claude.json"),
            """
            {
              "driver": "claudeAgent",
              "models": [
                { "slug": "opus", "name": "Duplicate Opus" },
                { "slug": "claude-sonnet-6", "name": "Claude Sonnet 6" }
              ]
            }
            """);

        WriteFile(
            Path.Combine(_home, ".t3", "userdata", "model-manifest.json"),
            """
            {
              "manifest": {
                "providers": {
                  "antigravity": {
                    "models": [
                      { "slug": "gemini-4-neon", "name": "Duplicate Neon", "status": "active" },
                      { "slug": "gemini-5-flash", "name": "Gemini 5 Flash", "status": "active" },
                      { "slug": "gemini-1-old", "name": "Old Gemini", "status": "legacy" }
                    ]
                  }
                }
              }
            }
            """);

        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            foreach (var builtIn in ModelCatalog.BuiltIn.Models)
                Assert.That(catalog.Find(builtIn.Provider, builtIn.Id), Is.Not.Null);

            Assert.That(catalog.Find("codex", "gpt-6.4-custom")?.Name, Is.EqualTo("GPT-6.4 Custom"));
            Assert.That(catalog.Find("codex", "gpt-hidden"), Is.Null);
            Assert.That(catalog.Find("opencode", "anthropic/claude-custom-fast-mini")?.Tier, Is.EqualTo("fast"));
            Assert.That(catalog.Find("claude", "claude-sonnet-6")?.Tier, Is.EqualTo("balanced"));
            Assert.That(catalog.Find("antigravity", "gemini-5-flash")?.Tier, Is.EqualTo("fast"));
            Assert.That(catalog.Find("antigravity", "gemini-1-old"), Is.Null);

            var keys = catalog.Models.Select(m => (m.Provider, m.Id.ToLowerInvariant())).ToList();
            Assert.That(keys, Is.Unique);
        }
    }

    [Test]
    public void Load_uses_CODEX_HOME_override_instead_of_default_codex_dir()
    {
        var customCodex = Path.Combine(_root, "custom-codex");
        WriteFile(
            Path.Combine(_home, ".codex", "models_cache.json"),
            """{ "models": [{ "slug": "from-default", "display_name": "Default" }] }""");
        WriteFile(
            Path.Combine(customCodex, "models_cache.json"),
            """{ "models": [{ "slug": "from-env", "display_name": "From Env" }] }""");

        var catalog = ModelCatalog.Load(CreateHost(new Dictionary<string, string> { ["CODEX_HOME"] = customCodex }));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(catalog.Find("codex", "from-env"), Is.Not.Null);
            Assert.That(catalog.Find("codex", "from-default"), Is.Null);
        }
    }

    [Test]
    public void Load_ignores_broken_json_and_wrong_shapes()
    {
        var codexPath = Path.Combine(_home, ".codex", "models_cache.json");
        WriteFile(codexPath, "{ not json");
        WriteFile(Path.Combine(_configHome, "opencode", "opencode.json"), """{ "provider": [1, 2, 3] }""");
        WriteFile(Path.Combine(_home, ".t3", "caches", "broken.json"), """[1, 2, 3]""");
        WriteFile(Path.Combine(_home, ".t3", "caches", "shape.json"), """{ "driver": 42, "models": "nope" }""");
        WriteFile(Path.Combine(_home, ".t3", "userdata", "model-manifest.json"), """{ "manifest": "bad" }""");

        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(catalog.Models, Has.Count.EqualTo(ModelCatalog.BuiltIn.Models.Count));
            Assert.That(catalog.Problems, Has.Count.EqualTo(1));
            Assert.That(catalog.Problems[0], Does.Contain(codexPath));
            Assert.That(catalog.Problems[0], Does.Contain("not valid JSON"));
        }
    }

    [TestCase("codex")]
    [TestCase("opencode-json")]
    [TestCase("opencode-jsonc")]
    [TestCase("t3-cache")]
    [TestCase("t3-manifest")]
    public void Load_records_problem_for_invalid_json_in_any_source_and_loads_other_sources(string brokenSource)
    {
        var invalidJson = "{\n  \"ok\": true,\n  broken\n}";
        var brokenPath = brokenSource switch
        {
            "codex" => Path.Combine(_home, ".codex", "models_cache.json"),
            "opencode-json" => Path.Combine(_configHome, "opencode", "opencode.json"),
            "opencode-jsonc" => Path.Combine(_configHome, "opencode", "opencode.jsonc"),
            "t3-cache" => Path.Combine(_home, ".t3", "caches", "broken.json"),
            "t3-manifest" => Path.Combine(_home, ".t3", "userdata", "model-manifest.json"),
            _ => throw new ArgumentOutOfRangeException(nameof(brokenSource)),
        };

        WriteFile(brokenPath, invalidJson);

        if (brokenSource != "codex")
        {
            WriteFile(
                Path.Combine(_home, ".codex", "models_cache.json"),
                """{ "models": [{ "slug": "codex-survivor", "display_name": "Codex Survivor" }] }""");
        }
        else
        {
            WriteFile(
                Path.Combine(_configHome, "opencode", "opencode.json"),
                """{ "provider": { "anthropic": { "models": { "opencode-survivor": { "name": "OpenCode Survivor" } } } } }""");
        }

        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(catalog.Problems, Has.Count.EqualTo(1));
            Assert.That(catalog.Problems[0], Is.EqualTo($"Skipped {brokenPath}: not valid JSON (line 3)."));

            if (brokenSource != "codex")
                Assert.That(catalog.Find("codex", "codex-survivor")?.Name, Is.EqualTo("Codex Survivor"));
            else
                Assert.That(catalog.Find("opencode", "anthropic/opencode-survivor")?.Name, Is.EqualTo("OpenCode Survivor"));
        }
    }

    [Test]
    public void Load_uses_last_value_for_opencode_top_level_and_nested_duplicate_keys()
    {
        WriteFile(
            Path.Combine(_configHome, "opencode", "opencode.json"),
            """
            {
              "provider": {
                "openrouter": {
                  "models": {
                    "a/b": { "name": "Ignored Top" }
                  }
                }
              },
              "provider": {
                "openrouter": {
                  "models": {
                    "stale/one": { "name": "Ignored Provider" }
                  }
                },
                "openrouter": {
                  "models": {
                    "c/d": { "name": "First Model" },
                    "c/d": { "name": "First Name", "name": "Last Name" }
                  }
                }
              }
            }
            """);

        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(catalog.Problems, Is.Empty);
            Assert.That(catalog.Find("opencode", "openrouter/a/b"), Is.Null);
            Assert.That(catalog.Find("opencode", "openrouter/stale/one"), Is.Null);
            Assert.That(catalog.Find("opencode", "openrouter/c/d")?.Name, Is.EqualTo("Last Name"));
        }
    }

    [Test]
    public void Load_uses_last_value_for_codex_cache_duplicate_keys()
    {
        WriteFile(
            Path.Combine(_home, ".codex", "models_cache.json"),
            """
            {
              "models": [
                { "slug": "gpt-ignored", "display_name": "Ignored" }
              ],
              "models": [
                { "slug": "gpt-6.4-custom", "display_name": "First", "display_name": "Second", "visibility": "hide", "visibility": "list" },
                { "slug": "gpt-hidden-last", "display_name": "Hidden", "visibility": "list", "visibility": "hide" }
              ]
            }
            """);

        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(catalog.Problems, Is.Empty);
            Assert.That(catalog.Find("codex", "gpt-ignored"), Is.Null);
            Assert.That(catalog.Find("codex", "gpt-6.4-custom")?.Name, Is.EqualTo("Second"));
            Assert.That(catalog.Find("codex", "gpt-hidden-last"), Is.Null);
        }
    }

    [Test]
    public void Load_uses_last_value_for_t3_cache_duplicate_keys()
    {
        WriteFile(
            Path.Combine(_home, ".t3", "caches", "claude.json"),
            """
            {
              "driver": "codex",
              "driver": "claudeAgent",
              "models": [
                { "slug": "ignored-model", "name": "Ignored" }
              ],
              "models": [
                { "slug": "claude-sonnet-6", "name": "First", "name": "Last" }
              ]
            }
            """);

        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(catalog.Problems, Is.Empty);
            Assert.That(catalog.Find("codex", "ignored-model"), Is.Null);
            Assert.That(catalog.Find("claude", "ignored-model"), Is.Null);
            Assert.That(catalog.Find("claude", "claude-sonnet-6")?.Name, Is.EqualTo("Last"));
        }
    }

    [Test]
    public void Load_uses_last_value_for_t3_manifest_duplicate_keys()
    {
        WriteFile(
            Path.Combine(_home, ".t3", "userdata", "model-manifest.json"),
            """
            {
              "manifest": {
                "providers": {
                  "antigravity": {
                    "models": [{ "slug": "ignored-top", "name": "Ignored", "status": "active" }]
                  }
                }
              },
              "manifest": {
                "providers": {
                  "antigravity": {
                    "models": [{ "slug": "ignored-provider", "name": "Ignored", "status": "active" }]
                  },
                  "antigravity": {
                    "models": [
                      { "slug": "gemini-5-flash", "name": "First", "name": "Last", "status": "legacy", "status": "active" },
                      { "slug": "gemini-old", "name": "Old", "status": "active", "status": "legacy" }
                    ]
                  }
                }
              }
            }
            """);

        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(catalog.Problems, Is.Empty);
            Assert.That(catalog.Find("antigravity", "ignored-top"), Is.Null);
            Assert.That(catalog.Find("antigravity", "ignored-provider"), Is.Null);
            Assert.That(catalog.Find("antigravity", "gemini-5-flash")?.Name, Is.EqualTo("Last"));
            Assert.That(catalog.Find("antigravity", "gemini-old"), Is.Null);
        }
    }

    [Test]
    public void Load_skips_only_wrongly_typed_entries_across_all_sources()
    {
        WriteFile(
            Path.Combine(_home, ".codex", "models_cache.json"),
            """
            {
              "models": [
                { "slug": "codex-before", "display_name": "Codex Before" },
                42,
                "not-an-object",
                { "slug": 123, "display_name": "Bad Slug" },
                { "slug": "codex-after", "display_name": "Codex After" }
              ]
            }
            """);

        WriteFile(
            Path.Combine(_configHome, "opencode", "opencode.json"),
            """
            {
              "provider": {
                "broken-provider": "not-an-object",
                "anthropic": {
                  "models": {
                    "good-before": { "name": "Good Before" },
                    "bad-number": 42,
                    "bad-string": "nope",
                    "bad-null": null,
                    "good-after": { "name": "Good After" }
                  }
                }
              }
            }
            """);

        WriteFile(
            Path.Combine(_home, ".t3", "caches", "claude.json"),
            """
            {
              "driver": "claudeAgent",
              "models": [
                { "slug": "cache-before", "name": "Cache Before" },
                null,
                "bad",
                { "slug": 99, "name": "Bad Slug" },
                { "slug": "cache-after", "name": "Cache After" }
              ]
            }
            """);

        WriteFile(
            Path.Combine(_home, ".t3", "userdata", "model-manifest.json"),
            """
            {
              "manifest": {
                "providers": {
                  "broken-provider": 42,
                  "antigravity": {
                    "models": [
                      { "slug": "manifest-before", "name": "Manifest Before", "status": "active" },
                      "not-an-object",
                      { "slug": 77, "name": "Bad Slug", "status": "active" },
                      { "slug": "manifest-after", "name": "Manifest After", "status": "active" }
                    ]
                  }
                }
              }
            }
            """);

        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(catalog.Problems, Is.Empty);
            Assert.That(catalog.Find("codex", "codex-before")?.Name, Is.EqualTo("Codex Before"));
            Assert.That(catalog.Find("codex", "codex-after")?.Name, Is.EqualTo("Codex After"));
            Assert.That(catalog.Find("opencode", "anthropic/good-before")?.Name, Is.EqualTo("Good Before"));
            Assert.That(catalog.Find("opencode", "anthropic/bad-number"), Is.Null);
            Assert.That(catalog.Find("opencode", "anthropic/bad-string"), Is.Null);
            Assert.That(catalog.Find("opencode", "anthropic/bad-null"), Is.Null);
            Assert.That(catalog.Find("opencode", "anthropic/good-after")?.Name, Is.EqualTo("Good After"));
            Assert.That(catalog.Find("claude", "cache-before")?.Name, Is.EqualTo("Cache Before"));
            Assert.That(catalog.Find("claude", "cache-after")?.Name, Is.EqualTo("Cache After"));
            Assert.That(catalog.Find("antigravity", "manifest-before")?.Name, Is.EqualTo("Manifest Before"));
            Assert.That(catalog.Find("antigravity", "manifest-after")?.Name, Is.EqualTo("Manifest After"));
        }
    }

    [Test]
    public void Load_reads_opencode_jsonc_with_comments_and_trailing_commas()
    {
        WriteFile(
            Path.Combine(_configHome, "opencode", "opencode.jsonc"),
            """
            {
              // Line comment
              "provider": {
                /* Block comment */
                "anthropic": {
                  "models": {
                    "claude-jsonc-fast": {
                      "name": "Claude JSONC Fast",
                    },
                  },
                },
              },
            }
            """);

        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(catalog.Problems, Is.Empty);
            Assert.That(catalog.Find("opencode", "anthropic/claude-jsonc-fast")?.Name, Is.EqualTo("Claude JSONC Fast"));
        }
    }

    [Test]
    public void Load_merges_opencode_json_and_jsonc_without_duplicates()
    {
        WriteFile(
            Path.Combine(_configHome, "opencode", "opencode.json"),
            """
            {
              "provider": {
                "anthropic": {
                  "models": {
                    "shared-model": { "name": "Shared From Json" },
                    "only-json": { "name": "Only Json" }
                  }
                }
              }
            }
            """);

        WriteFile(
            Path.Combine(_configHome, "opencode", "opencode.jsonc"),
            """
            {
              // Comments and trailing commas in .jsonc
              "provider": {
                "anthropic": {
                  "models": {
                    "shared-model": { "name": "Shared From Jsonc", },
                    "only-jsonc": { "name": "Only Jsonc", },
                  },
                },
              },
            }
            """);

        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(catalog.Problems, Is.Empty);
            Assert.That(catalog.Find("opencode", "anthropic/only-json")?.Name, Is.EqualTo("Only Json"));
            Assert.That(catalog.Find("opencode", "anthropic/only-jsonc")?.Name, Is.EqualTo("Only Jsonc"));
            Assert.That(catalog.Find("opencode", "anthropic/shared-model")?.Name, Is.EqualTo("Shared From Jsonc"));
            Assert.That(
                catalog.Models.Count(m => m.Provider == "opencode" && m.Id == "anthropic/shared-model"),
                Is.EqualTo(1));
        }
    }

    [Test]
    public void Load_ignores_opencode_config_with_unpaired_surrogate_key()
    {
        var path = Path.Combine(_configHome, "opencode", "opencode.json");
        WriteFile(
            path,
            """{"x":{"\ud800":1},"provider":{"openrouter":{"models":{"a/b":{}}}}}""");

        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(catalog.Models, Is.EqualTo(ModelCatalog.BuiltIn.Models));
            Assert.That(catalog.Problems, Is.EqualTo(new[] { $"Skipped {path}: not valid JSON." }));
        }
    }

    [Test]
    public void Load_skips_unpaired_surrogate_name_in_opencode_config()
    {
        WriteFile(
            Path.Combine(_configHome, "opencode", "opencode.json"),
            """{"provider":{"openrouter":{"models":{"a/b":{"name":"\ud800"}}}}}""");

        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            foreach (var builtIn in ModelCatalog.BuiltIn.Models)
                Assert.That(catalog.Find(builtIn.Provider, builtIn.Id), Is.Not.Null);

            Assert.That(catalog.Find("opencode", "openrouter/a/b")?.Name, Is.EqualTo("openrouter/a/b"));
        }
    }

    [Test]
    public void Load_skips_unpaired_surrogate_values_in_codex_cache()
    {
        WriteFile(
            Path.Combine(_home, ".codex", "models_cache.json"),
            """
            {
              "models": [
                { "slug": "\ud800", "display_name": "Bad Slug" },
                { "slug": "gpt-6.4-custom", "display_name": "\ud800" }
              ]
            }
            """);

        var catalog = ModelCatalog.Load(CreateHost());

        using (Assert.EnterMultipleScope())
        {
            foreach (var builtIn in ModelCatalog.BuiltIn.Models)
                Assert.That(catalog.Find(builtIn.Provider, builtIn.Id), Is.Not.Null);

            Assert.That(catalog.Find("codex", "gpt-6.4-custom")?.Name, Is.EqualTo("gpt-6.4-custom"));
        }
    }

    [Test]
    public void Find_matches_canonical_provider_and_case_insensitive_id()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ModelCatalog.BuiltIn.Find("claude", "OPUS")?.Id, Is.EqualTo("opus"));
            Assert.That(ModelCatalog.BuiltIn.Find("claudeAgent", "sonnet")?.Provider, Is.EqualTo("claude"));
            Assert.That(ModelCatalog.BuiltIn.Find("google", "GEMINI-4-NEON")?.Provider, Is.EqualTo("antigravity"));
            Assert.That(ModelCatalog.BuiltIn.Find("claude", "no-such-model"), Is.Null);
            Assert.That(ModelCatalog.BuiltIn.Find(null, "opus"), Is.Null);
            Assert.That(ModelCatalog.BuiltIn.Find("claude", " "), Is.Null);
        }
    }

    [TestCase("haiku", "fast")]
    [TestCase("gemini-4-hydrogen", "fast")]
    [TestCase("gpt-6-luna", "fast")]
    [TestCase("gemini-2.5-flash", "fast")]
    [TestCase("gpt-5-mini", "fast")]
    [TestCase("model-nano", "fast")]
    [TestCase("flash-lite", "fast")]
    [TestCase("spark-1", "fast")]
    [TestCase("CLAUDE-SONNET-5-5", "balanced")]
    [TestCase("carbon-4", "balanced")]
    [TestCase("gpt-6.1-sol", "balanced")]
    [TestCase("terra-v2", "balanced")]
    [TestCase("opus", "deep")]
    [TestCase("gpt-6.3-astra", "deep")]
    [TestCase("claude-fable-5-2", "deep")]
    [TestCase("gemini-4-neon", "deep")]
    [TestCase("gemini-4-carbon", "balanced")]
    public void GuessTier_classifies_model_ids(string modelId, string expectedTier)
    {
        Assert.That(ModelCatalog.GuessTier(modelId), Is.EqualTo(expectedTier));
    }

    [Test]
    public void Load_skips_models_whose_provider_name_is_not_valid()
    {
        WriteFile(
            Path.Combine(_home, ".t3", "userdata", "model-manifest.json"),
            """{ "manifest": { "providers": { "bad/provider": { "models": [ { "slug": "custom-1", "name": "Custom" } ] } } } }""");

        Assert.That(ModelCatalog.Load(CreateHost()).Models.Select(m => m.Id), Does.Not.Contain("custom-1"));
    }

    [Test]
    public void Antigravity_hydrogen_without_a_tier_compiles_to_flash()
    {
        var models = new ModelsConfig
        {
            Enabled = true,
            Roles = new Dictionary<string, RoleBindingConfig>
            {
                ["navigator"] = new() { Provider = "antigravity", Model = "gemini-4-hydrogen" },
            },
        };

        var role = ModelRoutingCompiler.Resolve(models).GetRole("navigator")!;

        Assert.That(ModelRoutingCompiler.ResolveAntigravityModel(role), Is.EqualTo("flash"));
    }

    private HostEnvironment CreateHost(IReadOnlyDictionary<string, string>? extraVars = null)
    {
        var vars = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["XDG_CONFIG_HOME"] = _configHome,
            ["APPDATA"] = _configHome,
            ["LOCALAPPDATA"] = _configHome,
        };
        if (extraVars is not null)
        {
            foreach (var (k, v) in extraVars)
                vars[k] = v;
        }

        return new HostEnvironment(_home, name => vars.GetValueOrDefault(name)) { IsWindows = false };
    }

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
