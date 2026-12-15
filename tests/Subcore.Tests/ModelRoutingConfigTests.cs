using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Mods;

namespace Subcore.Tests;

public class ModelRoutingConfigTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp() => _tempDir = Directory.CreateTempSubdirectory("subcore-models-test-").FullName;

    [TearDown]
    public void TearDown() => Directory.Delete(_tempDir, recursive: true);

    [Test]
    public void Default_config_has_null_models_and_resolves_all_built_in_roles_as_inherit()
    {
        var config = new SubcoreConfig();
        Assert.That(config.Models, Is.Null);

        var resolved = ModelRoutingResolver.Resolve(config);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(resolved.Enabled, Is.False);
            Assert.That(resolved.HasGlobalConfig, Is.False);
            Assert.That(resolved.HasModOverride, Is.False);
            Assert.That(resolved.HasAnyModRoleOverrides, Is.False);
            Assert.That(resolved.Aliases, Is.Empty);
            Assert.That(resolved.Roles.Select(r => r.Role), Is.EqualTo(new[]
            {
                "architect",
                "implementer",
                "designer",
                "artist",
                "navigator",
                "researcher",
                "reviewer",
                "triager",
                "runner",
                "migrator",
                "publisher",
            }));
            Assert.That(resolved.Roles.All(r => r.IsBuiltIn), Is.True);
            Assert.That(resolved.Roles.All(r => r.Source == RoleBindingSource.Inherit), Is.True);
            Assert.That(resolved.Roles.All(r => r.Target is null && r.Fallback is null), Is.True);
            Assert.That(resolved.GetRole("architect")!.ReadOnly, Is.True);
            Assert.That(resolved.GetRole("implementer")!.ReadOnly, Is.False);
            Assert.That(resolved.GetRole("navigator")!.ReadOnly, Is.True);
            Assert.That(resolved.GetRole("researcher")!.ReadOnly, Is.True);
            Assert.That(resolved.GetRole("reviewer")!.ReadOnly, Is.True);
            Assert.That(resolved.GetRole("triager")!.ReadOnly, Is.True);
            Assert.That(resolved.GetRole("publisher")!.ReadOnly, Is.True);
            Assert.That(resolved.GetRole("runner")!.ReadOnly, Is.False);
            Assert.That(resolved.GetRole("nonexistent"), Is.Null);
        }
    }

    [Test]
    public void Subcore_config_models_round_trips_through_save_and_load()
    {
        var path = Path.Combine(_tempDir, "config.json");
        var original = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["deep_opus"] = new() { Provider = "claudeAgent", Model = "anthropic/claude-opus-4-6", Tier = "deep", Effort = "xhigh" },
                    ["fast_claude"] = new() { Provider = "claude", Model = "claude-haiku-4-5", Tier = "fast", Effort = "low" },
                    ["primary_arch"] = new() { Use = "deep_opus" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["architect"] = new()
                    {
                        Use = "primary_arch",
                        Fallback = new RoleFallbackConfig { Use = "fast_claude" },
                    },
                    ["implementer"] = new()
                    {
                        Provider = "codex",
                        Model = "gpt-5.4",
                        Tier = "balanced",
                        Effort = "high",
                        Fallback = new RoleFallbackConfig { Provider = "gemini", Model = "gemini-4-neon", Tier = "fast", Effort = "medium" },
                        ReadOnly = false,
                    },
                    ["custom_auditor"] = new()
                    {
                        Use = "fast_claude",
                        ReadOnly = true,
                    },
                },
            },
        };

        original.Save(path);
        var json = File.ReadAllText(path);
        var reloaded = SubcoreConfig.Load(path);
        var resolved = ModelRoutingResolver.Resolve(reloaded);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(json, Does.Contain("\"fallback\": \"fast_claude\""));
            Assert.That(reloaded.Models, Is.Not.Null);
            Assert.That(reloaded.Models!.Enabled, Is.True);
            Assert.That(reloaded.Models.Aliases["primary_arch"].Use, Is.EqualTo("deep_opus"));
            Assert.That(reloaded.Models.Roles["architect"].Fallback!.Use, Is.EqualTo("fast_claude"));
            Assert.That(reloaded.Models.Roles["implementer"].Fallback!.Model, Is.EqualTo("gemini-4-neon"));

            var arch = resolved.GetRole("architect")!;
            Assert.That(arch.ReadOnly, Is.True);
            Assert.That(arch.Source, Is.EqualTo(RoleBindingSource.Global));
            Assert.That(arch.Target, Is.EqualTo(new ResolvedModelTarget("claudeAgent", "anthropic/claude-opus-4-6", "deep", "xhigh", "primary_arch")));
            Assert.That(arch.Fallback, Is.EqualTo(new ResolvedModelTarget("claude", "claude-haiku-4-5", "fast", "low", "fast_claude")));

            var custom = resolved.GetRole("custom_auditor")!;
            Assert.That(custom.IsBuiltIn, Is.False);
            Assert.That(custom.ReadOnly, Is.True);
            Assert.That(custom.Source, Is.EqualTo(RoleBindingSource.Global));
        }
    }

    [Test]
    public void Mod_config_with_global_alias_reference_loads_standalone_and_resolves_with_global()
    {
        var globalPath = Path.Combine(_tempDir, "config.json");
        var modPath = Path.Combine(_tempDir, ModConfig.FileName);

        var global = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = false,
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["global_fast"] = new() { Provider = "claude", Tier = "fast" },
                },
            },
        };
        global.Save(globalPath);

        var mod = new ModConfig
        {
            Folder = "MyMod",
            Models = new ModModelsConfig
            {
                Enabled = true,
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["reviewer"] = new() { Use = "global_fast" },
                },
            },
        };
        mod.Save(modPath);

        var loadedGlobal = SubcoreConfig.Load(globalPath);
        var loadedMod = ModConfig.Load(modPath);
        var resolved = ModelRoutingResolver.Resolve(loadedGlobal, loadedMod);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(resolved.Enabled, Is.True);
            Assert.That(resolved.HasGlobalConfig, Is.True);
            Assert.That(resolved.HasModOverride, Is.True);
            Assert.That(resolved.HasAnyModRoleOverrides, Is.True);

            var reviewer = resolved.GetRole("reviewer")!;
            Assert.That(reviewer.Source, Is.EqualTo(RoleBindingSource.Mod));
            Assert.That(reviewer.ReadOnly, Is.True);
            Assert.That(reviewer.Target, Is.EqualTo(new ResolvedModelTarget("claude", null, "fast", null, "global_fast")));
        }
    }

    [Test]
    public void Precedence_prefers_mod_over_global_over_inherit_and_sorts_custom_roles()
    {
        var global = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["shared_alias"] = new() { Provider = "claude", Model = "claude-sonnet-4-5", Tier = "balanced" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["implementer"] = new() { Use = "shared_alias" },
                    ["reviewer"] = new() { Provider = "codex", Tier = "balanced" },
                    ["zeta_role"] = new() { Tier = "fast" },
                },
            },
        };

        var mod = new ModConfig
        {
            Models = new ModModelsConfig
            {
                Enabled = false,
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["shared_alias"] = new() { Provider = "gemini", Model = "gemini-4-neon", Tier = "deep" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["reviewer"] = new() { Use = "shared_alias", ReadOnly = false },
                    ["alpha_role"] = new() { Tier = "deep", ReadOnly = true },
                },
            },
        };

        var resolved = ModelRoutingResolver.Resolve(global, mod);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(resolved.Enabled, Is.False);
            Assert.That(resolved.GetRole("implementer")!.Source, Is.EqualTo(RoleBindingSource.Mod));
            Assert.That(resolved.GetRole("implementer")!.Target!.Model, Is.EqualTo("gemini-4-neon"));
            Assert.That(resolved.GetRole("reviewer")!.Source, Is.EqualTo(RoleBindingSource.Mod));
            Assert.That(resolved.GetRole("reviewer")!.ReadOnly, Is.False);
            Assert.That(resolved.GetRole("navigator")!.Source, Is.EqualTo(RoleBindingSource.Inherit));
            Assert.That(resolved.Roles.Skip(BuiltInRoles.All.Count).Select(r => r.Role), Is.EqualTo(new[] { "alpha_role", "zeta_role" }));
        }
    }

    [Test]
    public void Disabled_models_still_resolve_and_validate_cleanly()
    {
        var global = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = false,
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["architect"] = new() { Provider = "claude", Tier = "deep" },
                },
            },
        };

        var resolved = ModelRoutingResolver.Resolve(global);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(resolved.Enabled, Is.False);
            Assert.That(resolved.HasGlobalConfig, Is.True);
            Assert.That(resolved.GetRole("architect")!.Source, Is.EqualTo(RoleBindingSource.Global));
            Assert.That(resolved.GetRole("architect")!.Target!.Tier, Is.EqualTo("deep"));
        }
    }

    [Test]
    public void Existing_configs_without_models_and_null_collections_load_cleanly()
    {
        var globalPath = Path.Combine(_tempDir, "config.json");
        var modPath = Path.Combine(_tempDir, ModConfig.FileName);

        File.WriteAllText(globalPath, """{ "game_dir": "/games/RimWorld" }""");
        File.WriteAllText(modPath, """{ "folder": "MyMod", "extra_files": null }""");

        var global = SubcoreConfig.Load(globalPath);
        var mod = ModConfig.Load(modPath);
        var resolved = ModelRoutingResolver.Resolve(global, mod);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(global.Models, Is.Null);
            Assert.That(mod.Models, Is.Null);
            Assert.That(mod.ExtraFiles, Is.Empty);
            Assert.That(resolved.HasGlobalConfig, Is.False);
            Assert.That(resolved.HasModOverride, Is.False);
            Assert.That(resolved.HasAnyModRoleOverrides, Is.False);
        }
    }

    [TestCase("""{ "models": { "unknown_key": true } }""", "unknown_key")]
    [TestCase("""{ "models": { "aliases": { "fast": { "tier": "fast", "extra": 1 } } } }""", "extra")]
    [TestCase("""{ "models": { "roles": { "architect": { "tier": "deep", "bogus": "x" } } } }""", "bogus")]
    [TestCase("""{ "models": { "roles": { "architect": { "tier": "deep", "fallback": { "tier": "fast", "bad": "x" } } } } }""", "bad")]
    [TestCase("""{ "models": { "roles": { "architect": { "tier": "deep", "fallback": 123 } } } }""", "RoleFallbackConfig")]
    [TestCase("""{ "models": { "roles": { "architect": { "tier": "deep", "fallback": { "provider": 42 } } } } }""", "RoleFallbackConfig")]
    public void Unknown_keys_and_invalid_fallback_json_are_rejected(string json, string expectedFragment)
    {
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, json);

        Assert.That(
            () => SubcoreConfig.Load(path),
            Throws.TypeOf<SubcoreException>().With.Message.Contains(expectedFragment));
    }

    [TestCase("""{ "models": { "aliases": { "a": { "use": "missing" } } } }""")]
    [TestCase("""{ "models": { "roles": { "architect": { "use": "missing" } } } }""")]
    [TestCase("""{ "models": { "roles": { "architect": { "tier": "deep", "fallback": "missing" } } } }""")]
    [TestCase("""{ "models": { "roles": { "architect": { "tier": "deep", "fallback": { "use": "missing" } } } } }""")]
    public void Missing_alias_references_in_global_config_are_rejected(string json)
    {
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, json);

        Assert.That(() => SubcoreConfig.Load(path), Throws.TypeOf<SubcoreException>().With.Message.Contains("missing"));
    }

    [Test]
    public void Missing_alias_reference_in_mod_config_is_rejected_during_resolve()
    {
        var global = new SubcoreConfig();
        var mod = new ModConfig
        {
            Models = new ModModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["implementer"] = new() { Use = "nonexistent_alias" },
                },
            },
        };

        Assert.That(
            () => ModelRoutingResolver.Resolve(global, mod),
            Throws.TypeOf<SubcoreException>().With.Message.Contains("nonexistent_alias"));
    }

    [Test]
    public void Circular_alias_chains_are_rejected_in_global_mod_and_cross_config()
    {
        var selfCycle = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["a"] = new() { Use = "a" },
                },
            },
        };
        Assert.That(() => selfCycle.Validate(), Throws.TypeOf<SubcoreException>().With.Message.Contains("Circular"));

        var twoCycle = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["a"] = new() { Use = "b" },
                    ["b"] = new() { Use = "a" },
                },
            },
        };
        Assert.That(() => twoCycle.Validate(), Throws.TypeOf<SubcoreException>().With.Message.Contains("Circular"));

        var modCycle = new ModConfig
        {
            Models = new ModModelsConfig
            {
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["a"] = new() { Use = "b" },
                    ["b"] = new() { Use = "a" },
                },
            },
        };
        Assert.That(() => modCycle.Validate(), Throws.TypeOf<SubcoreException>().With.Message.Contains("Circular"));

        var crossGlobal = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["a"] = new() { Use = "b" },
                    ["b"] = new() { Tier = "fast" },
                },
            },
        };
        var crossMod = new ModConfig
        {
            Models = new ModModelsConfig
            {
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["b"] = new() { Use = "a" },
                },
            },
        };
        Assert.That(
            () => ModelRoutingResolver.Resolve(crossGlobal, crossMod),
            Throws.TypeOf<SubcoreException>().With.Message.Contains("Circular"));
    }

    [TestCase("""{ "models": { "aliases": { "bad": {} } } }""")]
    [TestCase("""{ "models": { "aliases": { "bad": { "effort": "high" } } } }""")]
    [TestCase("""{ "models": { "roles": { "implementer": {} } } }""")]
    [TestCase("""{ "models": { "roles": { "implementer": { "effort": "high" } } } }""")]
    [TestCase("""{ "models": { "roles": { "implementer": { "tier": "fast", "fallback": {} } } } }""")]
    [TestCase("""{ "models": { "roles": { "implementer": { "tier": "fast", "fallback": { "effort": "low" } } } } }""")]
    public void Empty_targets_are_rejected(string json)
    {
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, json);

        Assert.That(() => SubcoreConfig.Load(path), Throws.TypeOf<SubcoreException>().With.Message.Contains("Empty target"));
    }

    [TestCase("""{ "models": { "aliases": { "a": { "tier": "fast" }, "b": { "use": "a", "tier": "deep" } } } }""")]
    [TestCase("""{ "models": { "aliases": { "a": { "tier": "fast" } }, "roles": { "implementer": { "use": "a", "model": "gpt-5.4" } } } }""")]
    [TestCase("""{ "models": { "aliases": { "a": { "tier": "fast" } }, "roles": { "implementer": { "tier": "deep", "fallback": { "use": "a", "provider": "claude" } } } } }""")]
    public void Mixing_use_with_inline_fields_is_rejected(string json)
    {
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, json);

        Assert.That(() => SubcoreConfig.Load(path), Throws.TypeOf<SubcoreException>().With.Message.Contains("Cannot mix 'use'"));
    }

    [TestCase("Architect")]
    [TestCase("bad role")]
    [TestCase("1role")]
    [TestCase("role.name")]
    [TestCase("")]
    public void Invalid_role_and_alias_names_are_rejected(string invalidName)
    {
        var badRole = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    [invalidName] = new() { Tier = "fast" },
                },
            },
        };
        Assert.That(() => badRole.Validate(), Throws.TypeOf<SubcoreException>());

        var badAlias = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    [invalidName] = new() { Tier = "fast" },
                },
            },
        };
        Assert.That(() => badAlias.Validate(), Throws.TypeOf<SubcoreException>());
    }

    [TestCase("FAST")]
    [TestCase("turbo")]
    [TestCase("")]
    public void Invalid_tier_values_are_rejected(string invalidTier)
    {
        var config = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["implementer"] = new() { Tier = invalidTier },
                },
            },
        };

        Assert.That(
            () => config.Validate(),
            Throws.TypeOf<SubcoreException>().With.Message.Contains("fast, balanced, deep, inherit"));
    }

    [TestCase("HIGH")]
    [TestCase("ultra")]
    [TestCase("")]
    public void Invalid_effort_values_are_rejected(string invalidEffort)
    {
        var config = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["implementer"] = new() { Tier = "balanced", Effort = invalidEffort },
                },
            },
        };

        Assert.That(
            () => config.Validate(),
            Throws.TypeOf<SubcoreException>().With.Message.Contains("none, low, medium, high, xhigh, max, ultrathink"));
    }

    [Test]
    public void Invalid_provider_and_model_values_are_rejected()
    {
        var badProvider = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["implementer"] = new() { Provider = "bad provider" },
                },
            },
        };
        Assert.That(() => badProvider.Validate(), Throws.TypeOf<SubcoreException>().With.Message.Contains("Invalid provider"));

        var badModel = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["implementer"] = new() { Model = "bad model" },
                },
            },
        };
        Assert.That(() => badModel.Validate(), Throws.TypeOf<SubcoreException>().With.Message.Contains("Invalid model"));
    }

    [Test]
    public void Architect_cannot_set_read_only_false_in_global_or_mod_config()
    {
        var global = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["architect"] = new() { Tier = "deep", ReadOnly = false },
                },
            },
        };
        Assert.That(
            () => global.Validate(),
            Throws.TypeOf<SubcoreException>().With.Message.Contains("strictly read-only"));

        var mod = new ModConfig
        {
            Models = new ModModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["architect"] = new() { Tier = "deep", ReadOnly = false },
                },
            },
        };
        Assert.That(
            () => mod.Validate(),
            Throws.TypeOf<SubcoreException>().With.Message.Contains("strictly read-only"));
    }

    [Test]
    public void Role_cannot_use_same_alias_for_primary_and_fallback()
    {
        var global = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["fast"] = new() { Tier = "fast" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["implementer"] = new()
                    {
                        Use = "fast",
                        Fallback = new RoleFallbackConfig { Use = "fast" },
                    },
                },
            },
        };

        Assert.That(
            () => global.Validate(),
            Throws.TypeOf<SubcoreException>().With.Message.Contains("both its primary target and its fallback"));
    }

    [Test]
    public void Null_entries_in_aliases_or_roles_are_rejected()
    {
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, """{ "models": { "aliases": { "a": null } } }""");
        Assert.That(() => SubcoreConfig.Load(path), Throws.TypeOf<SubcoreException>().With.Message.Contains("cannot be null"));

        File.WriteAllText(path, """{ "models": { "roles": { "implementer": null } } }""");
        Assert.That(() => SubcoreConfig.Load(path), Throws.TypeOf<SubcoreException>().With.Message.Contains("cannot be null"));
    }

    [Test]
    public void Use_with_effort_round_trips_and_overrides_alias_default_without_mutating_other_roles()
    {
        var path = Path.Combine(_tempDir, "config.json");
        var original = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["neon"] = new() { Provider = "antigravity", Model = "gemini-4-neon", Effort = "medium" },
                    ["neon_deep"] = new() { Use = "neon", Effort = "xhigh" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["architect"] = new()
                    {
                        Use = "neon",
                        Effort = "ultrathink",
                        Fallback = new RoleFallbackConfig { Use = "neon", Effort = "none" },
                    },
                    ["reviewer"] = new()
                    {
                        Use = "neon",
                        Effort = "low",
                    },
                    ["navigator"] = new()
                    {
                        Use = "neon",
                    },
                    ["implementer"] = new()
                    {
                        Use = "neon_deep",
                    },
                },
            },
        };

        original.Save(path);
        var json = File.ReadAllText(path);
        var reloaded = SubcoreConfig.Load(path);
        var resolved = ModelRoutingResolver.Resolve(reloaded);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(json, Does.Contain("\"fallback\": {"));
            Assert.That(json, Does.Contain("\"use\": \"neon\""));
            Assert.That(json, Does.Contain("\"effort\": \"none\""));

            Assert.That(resolved.Aliases["neon"].Effort, Is.EqualTo("medium"));
            Assert.That(resolved.Aliases["neon_deep"].Effort, Is.EqualTo("xhigh"));

            Assert.That(resolved.GetRole("architect")!.Target!.Effort, Is.EqualTo("ultrathink"));
            Assert.That(resolved.GetRole("architect")!.Fallback!.Effort, Is.EqualTo("none"));
            Assert.That(resolved.GetRole("reviewer")!.Target!.Effort, Is.EqualTo("low"));
            Assert.That(resolved.GetRole("navigator")!.Target!.Effort, Is.EqualTo("medium"));
            Assert.That(resolved.GetRole("implementer")!.Target!.Effort, Is.EqualTo("xhigh"));
        }
    }

    [Test]
    public void Invalid_effort_alongside_use_is_rejected()
    {
        var config = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["neon"] = new() { Provider = "antigravity", Model = "gemini-4-neon" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["architect"] = new() { Use = "neon", Effort = "turbo" },
                },
            },
        };

        Assert.That(
            () => config.Validate(),
            Throws.TypeOf<SubcoreException>().With.Message.Contains("Invalid effort 'turbo'"));
    }

    [TestCase("model`backtick")]
    [TestCase("model|pipe")]
    [TestCase("[leading-bracket")]
    [TestCase("{leading-brace")]
    [TestCase("#leading-hash")]
    [TestCase("*leading-star")]
    [TestCase("&leading-amp")]
    [TestCase("\"leading-double-quote")]
    [TestCase("'leading-single-quote")]
    [TestCase("bad model")]
    [TestCase("model,comma")]
    [TestCase("claude-opus:")]
    [TestCase("gemini-2.5:")]
    public void Model_ids_with_markdown_or_yaml_metacharacters_are_rejected(string invalidModel)
    {
        var config = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["implementer"] = new() { Model = invalidModel },
                },
            },
        };

        Assert.That(
            () => config.Validate(),
            Throws.TypeOf<SubcoreException>().With.Message.Contains("Invalid model"));
    }

    [TestCase("anthropic/claude-opus-4-6")]
    [TestCase("qwen2.5-coder:32b")]
    [TestCase("claude-sonnet-4@20250514")]
    [TestCase("openai/gpt-5.4")]
    [TestCase("meta-llama/llama-3.3-70b-instruct+free")]
    [TestCase("a")]
    public void Valid_complex_model_ids_are_accepted(string validModel)
    {
        var config = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["implementer"] = new() { Model = validModel },
                },
            },
        };

        Assert.DoesNotThrow(() => config.Validate());
        var resolved = ModelRoutingResolver.Resolve(config);
        Assert.That(resolved.GetRole("implementer")!.Target!.Model, Is.EqualTo(validModel));
    }

    [Test]
    public void Same_alias_with_different_effective_effort_is_accepted_and_resolves()
    {
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, """
            {
              "models": {
                "enabled": true,
                "aliases": {
                  "neon": { "provider": "antigravity", "model": "gemini-4-neon", "effort": "high" }
                },
                "roles": {
                  "architect": {
                    "use": "neon",
                    "effort": "xhigh",
                    "fallback": "neon"
                  }
                }
              }
            }
            """);

        var loaded = SubcoreConfig.Load(path);
        var resolved = ModelRoutingResolver.Resolve(loaded);
        var architect = resolved.GetRole("architect")!;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(architect.Target!.Effort, Is.EqualTo("xhigh"));
            Assert.That(architect.Fallback!.Effort, Is.EqualTo("high"));
        }
    }

    [TestCase("""{ "use": "neon", "fallback": { "use": "neon", "effort": "high" } }""")]
    [TestCase("""{ "use": "neon", "fallback": "neon" }""")]
    public void Same_alias_with_same_resolved_effective_effort_is_rejected_on_load_and_resolve(string roleJson)
    {
        var path = Path.Combine(_tempDir, "config.json");
        File.WriteAllText(path, $$"""
            {
              "models": {
                "aliases": {
                  "neon": { "provider": "antigravity", "model": "gemini-4-neon", "effort": "high" }
                },
                "roles": {
                  "architect": {{roleJson}}
                }
              }
            }
            """);

        Assert.That(
            () => SubcoreConfig.Load(path),
            Throws.TypeOf<SubcoreException>().With.Message.Contains("both its primary target and its fallback"));

        var globalWithDefaultEffort = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["neon"] = new() { Provider = "antigravity", Model = "gemini-4-neon", Effort = "high" },
                },
            },
        };
        var modSameEffort = new ModConfig
        {
            Models = new ModModelsConfig
            {
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["architect"] = roleJson.Contains("\"effort\"", StringComparison.Ordinal)
                        ? new() { Use = "neon", Fallback = new RoleFallbackConfig { Use = "neon", Effort = "high" } }
                        : new() { Use = "neon", Fallback = new RoleFallbackConfig { Use = "neon" } },
                },
            },
        };

        Assert.That(
            () => ModelRoutingResolver.Resolve(globalWithDefaultEffort, modSameEffort),
            Throws.TypeOf<SubcoreException>().With.Message.Contains("both its primary target and its fallback"));
    }

    [Test]
    public void Mod_alias_only_override_attributes_affected_global_roles_to_mod_source()
    {
        var global = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["coder"] = new() { Provider = "codex", Model = "gpt-5.4", Tier = "balanced" },
                    ["coder_deep"] = new() { Use = "coder", Effort = "xhigh" },
                    ["untouched"] = new() { Provider = "gemini", Model = "gemini-4-neon", Tier = "fast" },
                },
                Roles = new Dictionary<string, RoleBindingConfig>
                {
                    ["implementer"] = new() { Use = "coder" },
                    ["designer"] = new() { Use = "coder_deep" },
                    ["reviewer"] = new()
                    {
                        Provider = "codex",
                        Model = "gpt-5.4",
                        Fallback = new RoleFallbackConfig { Use = "coder" },
                    },
                    ["navigator"] = new() { Use = "untouched" },
                    ["architect"] = new() { Provider = "codex", Model = "gpt-5.4", Tier = "deep" },
                },
            },
        };

        var mod = new ModConfig
        {
            Models = new ModModelsConfig
            {
                Aliases = new Dictionary<string, ModelTargetConfig>
                {
                    ["coder"] = new() { Provider = "claude", Model = "opus", Effort = "high" },
                },
            },
        };

        var resolved = ModelRoutingResolver.Resolve(global, mod);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(resolved.HasAnyModRoleOverrides, Is.True);

            var implementer = resolved.GetRole("implementer")!;
            Assert.That(implementer.Source, Is.EqualTo(RoleBindingSource.Mod));
            Assert.That(implementer.Target, Is.EqualTo(new ResolvedModelTarget("claude", "opus", null, "high", "coder")));

            var designer = resolved.GetRole("designer")!;
            Assert.That(designer.Source, Is.EqualTo(RoleBindingSource.Mod));
            Assert.That(designer.Target, Is.EqualTo(new ResolvedModelTarget("claude", "opus", null, "xhigh", "coder_deep")));

            var reviewer = resolved.GetRole("reviewer")!;
            Assert.That(reviewer.Source, Is.EqualTo(RoleBindingSource.Mod));
            Assert.That(reviewer.Fallback, Is.EqualTo(new ResolvedModelTarget("claude", "opus", null, "high", "coder")));

            var navigator = resolved.GetRole("navigator")!;
            Assert.That(navigator.Source, Is.EqualTo(RoleBindingSource.Global));
            Assert.That(navigator.Target, Is.EqualTo(new ResolvedModelTarget("gemini", "gemini-4-neon", "fast", null, "untouched")));

            var architect = resolved.GetRole("architect")!;
            Assert.That(architect.Source, Is.EqualTo(RoleBindingSource.Global));
        }
    }
}
