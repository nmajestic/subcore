using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using ModelContextProtocol.Server;
using NUnit.Framework;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;
using Subcore.Core.Mods;
using Subcore.Core.Scaffold;
using Subcore.Mcp;

namespace Subcore.Tests;

public class ParallelWorkTests
{
    private const int MaxInstructionsLength = 4000;

    private string _root = null!;
    private string _home = null!;
    private string _configHome = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-parallel-work-").FullName;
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
    public void Off_by_default_with_default_max_agents()
    {
        var direct = ParallelWork.Resolve(null);
        var resolved = ModelRoutingResolver.Resolve(new SubcoreConfig());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(direct.Enabled, Is.False);
            Assert.That(direct.MaxAgents, Is.EqualTo(ParallelWork.DefaultMaxAgents));
            Assert.That(resolved.Parallel, Is.EqualTo(direct));
        }
    }

    [Test]
    public void Global_and_mod_configs_round_trip_parallel_json()
    {
        var globalPath = Path.Combine(_root, "config.json");
        new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Parallel = new ParallelConfig { Enabled = true, MaxAgents = 6 },
            },
        }.Save(globalPath);

        var modPath = Path.Combine(_root, ModConfig.FileName);
        new ModConfig
        {
            Models = new ModModelsConfig
            {
                Parallel = new ParallelConfig { Enabled = false, MaxAgents = 8 },
            },
        }.Save(modPath);

        var loadedGlobal = SubcoreConfig.Load(globalPath);
        var loadedMod = ModConfig.Load(modPath);

        using var globalDoc = JsonDocument.Parse(File.ReadAllText(globalPath));
        var globalParallelJson = globalDoc.RootElement.GetProperty("models").GetProperty("parallel");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(globalParallelJson.GetProperty("enabled").GetBoolean(), Is.True);
            Assert.That(globalParallelJson.GetProperty("max_agents").GetInt32(), Is.EqualTo(6));
            Assert.That(loadedGlobal.Models?.Parallel, Is.EqualTo(new ParallelConfig { Enabled = true, MaxAgents = 6 }));
            Assert.That(loadedMod.Models?.Parallel, Is.EqualTo(new ParallelConfig { Enabled = false, MaxAgents = 8 }));
        }
    }

    [TestCase(true, 6, null, 3, true, 3)]
    [TestCase(true, 6, false, null, false, 6)]
    [TestCase(false, 6, true, null, true, 6)]
    [TestCase(null, null, null, 8, false, 8)]
    public void Mod_overrides_global_parallel_field_by_field(
        bool? globalEnabled,
        int? globalMax,
        bool? modEnabled,
        int? modMax,
        bool expectedEnabled,
        int expectedMax)
    {
        var global = new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Parallel = globalEnabled is null && globalMax is null
                    ? null
                    : new ParallelConfig { Enabled = globalEnabled, MaxAgents = globalMax },
            },
        };
        var mod = new ModConfig
        {
            Models = new ModModelsConfig
            {
                Parallel = new ParallelConfig { Enabled = modEnabled, MaxAgents = modMax },
            },
        };

        var resolved = ModelRoutingResolver.Resolve(global, mod);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(resolved.Parallel.Enabled, Is.EqualTo(expectedEnabled));
            Assert.That(resolved.Parallel.MaxAgents, Is.EqualTo(expectedMax));
        }
    }

    [TestCase(0)]
    [TestCase(1)]
    [TestCase(-3)]
    [TestCase(17)]
    public void Out_of_range_max_agents_is_rejected_in_global_and_mod_config(int invalidMax)
    {
        var global = new SubcoreConfig
        {
            Models = new ModelsConfig { Parallel = new ParallelConfig { Enabled = true, MaxAgents = invalidMax } },
        };
        var mod = new ModConfig
        {
            Models = new ModModelsConfig { Parallel = new ParallelConfig { Enabled = true, MaxAgents = invalidMax } },
        };

        using (Assert.EnterMultipleScope())
        {
            var globalEx = Assert.Throws<SubcoreException>(() => ModelRoutingValidator.ValidateGlobal(global));
            Assert.That(globalEx!.Message, Does.Contain("max_agents").And.Contain("2 to 16"));

            var modEx = Assert.Throws<SubcoreException>(() => ModelRoutingValidator.ValidateMod(mod));
            Assert.That(modEx!.Message, Does.Contain("max_agents").And.Contain("2 to 16"));
        }
    }

    [TestCase(ParallelWork.MinAgents)]
    [TestCase(ParallelWork.MaxAgentsLimit)]
    public void Boundary_max_agents_values_are_accepted(int validMax)
    {
        var global = new SubcoreConfig
        {
            Models = new ModelsConfig { Parallel = new ParallelConfig { Enabled = true, MaxAgents = validMax } },
        };
        var mod = new ModConfig
        {
            Models = new ModModelsConfig { Parallel = new ParallelConfig { Enabled = true, MaxAgents = validMax } },
        };

        Assert.DoesNotThrow(() => ModelRoutingValidator.ValidateGlobal(global));
        Assert.DoesNotThrow(() => ModelRoutingValidator.ValidateMod(mod));
    }

    [Test]
    public void Parallel_rules_and_t3_bundle_work_when_model_routing_is_disabled()
    {
        var models = new ModelsConfig
        {
            Enabled = false,
            Parallel = new ParallelConfig { Enabled = true, MaxAgents = 6 },
        };

        var rulesOff = PluginBundle.RulesAgentsMarkdown(new ModelsConfig { Enabled = false });
        var rulesOn = PluginBundle.RulesAgentsMarkdown(models);

        var host = CreateHost();
        var t3Base = Path.Combine(_home, ".t3");
        var bundleRoot = Path.Combine(_home, ".agents", "skills", "subcore");
        T3CodeBundleSync.Sync(host, bundleRoot, t3Base, includeAntigravity: false, includeClaude: false, includeCodex: true, models: models);
        var check = T3CodeBundleSync.Check(host, bundleRoot, t3Base, includeAntigravity: false, includeClaude: false, includeCodex: true, models: models);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ModelRoutingCompiler.HasManagedOutput(models), Is.True);
            Assert.That(rulesOff, Does.Not.Contain("## Parallel Work"));
            Assert.That(rulesOn, Does.Contain("## Parallel Work").And.Contain("up to 6 subagents"));
            Assert.That(rulesOn, Does.Not.Contain("## Role Routing"));
            Assert.That(check.UpToDate, Is.True, string.Join("; ", check.Issues));
            Assert.That(File.ReadAllText(Path.Combine(_home, ".codex", "AGENTS.md")), Does.Contain("## Parallel Work"));
        }
    }

    [Test]
    public void Fingerprint_changes_when_parallel_changes()
    {
        var routing = new ModelsConfig
        {
            Enabled = true,
            Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
            {
                ["architect"] = new() { Provider = "claude", Model = "opus" },
            },
        };

        var offNoRouting = ModelRoutingCompiler.ComputeConfigFingerprint(null);
        var on4NoRouting = ModelRoutingCompiler.ComputeConfigFingerprint(new ModelsConfig
        {
            Enabled = false,
            Parallel = new ParallelConfig { Enabled = true, MaxAgents = 4 },
        });
        var on8NoRouting = ModelRoutingCompiler.ComputeConfigFingerprint(new ModelsConfig
        {
            Enabled = false,
            Parallel = new ParallelConfig { Enabled = true, MaxAgents = 8 },
        });
        var routingOffParallel = ModelRoutingCompiler.ComputeConfigFingerprint(routing);
        var routingOn4 = ModelRoutingCompiler.ComputeConfigFingerprint(routing with
        {
            Parallel = new ParallelConfig { Enabled = true, MaxAgents = 4 },
        });
        var routingOn8 = ModelRoutingCompiler.ComputeConfigFingerprint(routing with
        {
            Parallel = new ParallelConfig { Enabled = true, MaxAgents = 8 },
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(offNoRouting, Is.EqualTo("disabled"));
            Assert.That(new[] { offNoRouting, on4NoRouting, on8NoRouting, routingOffParallel, routingOn4, routingOn8 }, Is.Unique);
        }
    }

    [Test]
    public void Server_instructions_mention_parallel_only_when_enabled()
    {
        var host = CreateHost();
        var configPath = SubcoreConfig.FilePath(host);

        var instructionsDefault = ReadServerInstructions(host);

        new SubcoreConfig
        {
            Models = new ModelsConfig { Parallel = new ParallelConfig { Enabled = false, MaxAgents = 5 } },
        }.Save(configPath);
        var instructionsOff = ReadServerInstructions(host);

        new SubcoreConfig
        {
            Models = new ModelsConfig { Parallel = new ParallelConfig { Enabled = true, MaxAgents = 5 } },
        }.Save(configPath);
        var instructionsOn = ReadServerInstructions(host);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(instructionsDefault, Is.EqualTo(SubcoreServer.Instructions));
            Assert.That(instructionsDefault, Does.Not.Contain("Parallel work"));
            Assert.That(instructionsOff, Is.EqualTo(SubcoreServer.Instructions));
            Assert.That(instructionsOn, Does.Contain("Parallel work: on").And.Contain("up to 5 subagents"));
        }
    }

    [Test]
    public void Server_instructions_keep_valid_parallel_when_routing_is_invalid_and_fall_back_on_bad_parallel_or_json()
    {
        var host = CreateHost();
        var configPath = SubcoreConfig.FilePath(host);
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)!);

        File.WriteAllText(configPath, """
            {
              "models": {
                "enabled": true,
                "parallel": { "enabled": true, "max_agents": 6 },
                "roles": {
                  "architect": { "use": "missing_alias" }
                }
              }
            }
            """);
        var withInvalidRouting = ReadServerInstructions(host);

        File.WriteAllText(configPath, """
            {
              "models": {
                "parallel": { "enabled": true, "max_agents": 99 }
              }
            }
            """);
        var withInvalidParallel = ReadServerInstructions(host);

        File.WriteAllText(configPath, "{ not valid json");
        var withBrokenJson = ReadServerInstructions(host);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(withInvalidRouting, Does.Contain("Parallel work: on").And.Contain("up to 6 subagents"));
            Assert.That(withInvalidRouting, Does.Not.Contain("Model routing:"));
            Assert.That(withInvalidParallel, Is.EqualTo(SubcoreServer.Instructions));
            Assert.That(withBrokenJson, Is.EqualTo(SubcoreServer.Instructions));
        }
    }

    [Test]
    public void Parallel_summary_and_rules_always_split_and_tell_subagents_to_do_their_part_themselves()
    {
        var resolved = ParallelWork.Resolve(new ParallelConfig { Enabled = true, MaxAgents = 6 });
        var summary = ParallelWork.Summary(resolved);
        var rules = ParallelWork.RulesSection(resolved);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(summary, Does.Contain("always split"));
            Assert.That(summary, Does.Contain("If you are a subagent"));
            Assert.That(summary, Does.Not.Contain("Do small tasks yourself"));

            Assert.That(rules, Does.Contain("always split"));
            Assert.That(rules, Does.Contain("If you are a subagent"));
            Assert.That(rules, Does.Not.Contain("Do small tasks yourself"));
        }
    }

    [Test]
    public void Server_instructions_with_routing_on_lists_roles_after_parallel_and_fits_claude_antigravity_template()
    {
        var host = CreateHost();
        var configPath = SubcoreConfig.FilePath(host);

        new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Parallel = new ParallelConfig { Enabled = true, MaxAgents = 6 },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new()
                    {
                        Provider = "antigravity",
                        Model = "gemini-4-neon",
                        Effort = "medium",
                        Fallback = new RoleFallbackConfig { Provider = "claude", Model = "sonnet", Effort = "medium" },
                    },
                },
            },
        }.Save(configPath);

        var singleRoleInstructions = ReadServerInstructions(host);

        var templateModels = ModelPlanTemplates.Find("claude-antigravity")!.BuildConfig() with
        {
            Parallel = new ParallelConfig { Enabled = true, MaxAgents = 6 },
        };
        new SubcoreConfig { Models = templateModels }.Save(configPath);

        var templateInstructions = ReadServerInstructions(host);
        var resolvedTemplate = ModelRoutingResolver.Resolve(new SubcoreConfig { Models = templateModels });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(singleRoleInstructions, Does.Contain("`implementer` antigravity/gemini-4-neon (medium), else claude/sonnet (medium)"));
            Assert.That(singleRoleInstructions, Does.Contain("delegate_task"));
            Assert.That(
                singleRoleInstructions.IndexOf("Parallel work:", StringComparison.Ordinal),
                Is.LessThan(singleRoleInstructions.IndexOf("Model routing:", StringComparison.Ordinal)));

            Assert.That(templateInstructions.Length, Is.LessThanOrEqualTo(MaxInstructionsLength));
            Assert.That(templateInstructions, Does.Contain("delegate_task"));
            Assert.That(templateInstructions, Does.Not.Contain("more, run"));
            Assert.That(
                templateInstructions.IndexOf("Parallel work:", StringComparison.Ordinal),
                Is.LessThan(templateInstructions.IndexOf("Model routing:", StringComparison.Ordinal)));

            foreach (var role in BuiltInRoles.All)
            {
                var binding = resolvedTemplate.GetRole(role.Name)!;
                Assert.That(
                    templateInstructions,
                    Does.Contain($"`{role.Name}` {binding.Target!.Provider}/{binding.Target.Model}"),
                    $"Missing role '{role.Name}' in server instructions.");
                Assert.That(
                    templateInstructions,
                    Does.Contain($"else {binding.Fallback!.Provider}/{binding.Fallback.Model}"),
                    $"Missing fallback for '{role.Name}' in server instructions.");
            }
        }
    }

    [Test]
    public void Server_instructions_truncates_many_long_custom_roles_under_limit_with_more_note()
    {
        var host = CreateHost();
        var configPath = SubcoreConfig.FilePath(host);

        var roles = Enumerable.Range(1, 60).ToDictionary(
            i => $"custom-role-specialist-number-{i:D2}",
            i => new RoleBindingConfig
            {
                Provider = "antigravity",
                Model = $"gemini-4-neon-extended-context-variant-{i:D2}",
                Effort = "medium",
                Fallback = new RoleFallbackConfig
                {
                    Provider = "claude",
                    Model = $"claude-sonnet-4-6-fallback-variant-{i:D2}",
                    Effort = "medium",
                },
            },
            StringComparer.Ordinal);

        new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Parallel = new ParallelConfig { Enabled = true, MaxAgents = 6 },
                Roles = roles,
            },
        }.Save(configPath);

        var instructions = ReadServerInstructions(host);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(instructions.Length, Is.LessThanOrEqualTo(MaxInstructionsLength));
            Assert.That(instructions, Does.Contain("Parallel work: on."));
            Assert.That(instructions, Does.Contain("Model routing: on."));
            Assert.That(instructions, Does.Match(@"\+\d+ more, run `subcore_config\(action=""get""\)`\.$"));
        }
    }

    [Test]
    public void Server_instructions_with_routing_on_and_parallel_off_lists_roles_without_parallel_text()
    {
        var host = CreateHost();
        var configPath = SubcoreConfig.FilePath(host);

        new SubcoreConfig
        {
            Models = new ModelsConfig
            {
                Enabled = true,
                Parallel = new ParallelConfig { Enabled = false, MaxAgents = 6 },
                Roles = new Dictionary<string, RoleBindingConfig>(StringComparer.Ordinal)
                {
                    ["implementer"] = new()
                    {
                        Provider = "antigravity",
                        Model = "gemini-4-neon",
                        Effort = "medium",
                    },
                },
            },
        }.Save(configPath);

        var instructions = ReadServerInstructions(host);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(instructions, Does.Contain("Model routing: on."));
            Assert.That(instructions, Does.Contain("`implementer` antigravity/gemini-4-neon (medium)"));
            Assert.That(instructions, Does.Not.Contain("Parallel work:"));
        }
    }

    [Test]
    public void Mod_agents_file_includes_parallel_line_only_when_mod_sets_it()
    {
        var globalOn = new ModelsConfig { Parallel = new ParallelConfig { Enabled = true, MaxAgents = 6 } };

        var noOverride = AgentsFileGenerator.RenderManagedBlock(CreateProfile(modModels: null), globalModels: globalOn);
        var modTurnsOff = AgentsFileGenerator.RenderManagedBlock(
            CreateProfile(new ModModelsConfig { Parallel = new ParallelConfig { Enabled = false } }),
            globalModels: globalOn);
        var modChangesMax = AgentsFileGenerator.RenderManagedBlock(
            CreateProfile(new ModModelsConfig { Parallel = new ParallelConfig { MaxAgents = 3 } }),
            globalModels: globalOn);
        var modTurnsOn = AgentsFileGenerator.RenderManagedBlock(
            CreateProfile(new ModModelsConfig { Parallel = new ParallelConfig { Enabled = true, MaxAgents = 5 } }),
            globalModels: null);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(noOverride, Does.Not.Contain("Parallel work:"));
            Assert.That(modTurnsOff, Does.Contain("Parallel work: off"));
            Assert.That(modChangesMax, Does.Contain("Parallel work: on").And.Contain("up to 3 subagents"));
            Assert.That(modTurnsOn, Does.Contain("Parallel work: on").And.Contain("up to 5 subagents"));
        }
    }

    private HostEnvironment CreateHost()
    {
        var vars = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["XDG_CONFIG_HOME"] = _configHome,
            ["XDG_CACHE_HOME"] = Path.Combine(_root, "cache"),
            ["APPDATA"] = _configHome,
            ["LOCALAPPDATA"] = _configHome,
        };
        return new HostEnvironment(_home, name => vars.GetValueOrDefault(name)) { IsWindows = false };
    }

    private static string ReadServerInstructions(HostEnvironment host)
    {
        using var app = SubcoreServer.CreateBuilder([], host).Build();
        return app.Services.GetRequiredService<IOptions<McpServerOptions>>().Value.ServerInstructions ?? string.Empty;
    }

    private static ModRepoProfile CreateProfile(ModModelsConfig? modModels) => new(
        Root: "/tmp/sample-mod",
        FolderName: "SampleMod",
        PackageId: "author.samplemod",
        Name: "Sample Mod",
        Author: "Author",
        SupportedVersions: ["1.7"],
        Dependencies: [],
        Kind: ModTemplateKind.Xml,
        HasLoadFolders: false,
        LoadFoldersV17: [],
        CsprojPaths: [],
        AssemblyNames: [],
        HasDefs: true,
        HasPatches: false,
        HasScenarios: false,
        HasDocs: false,
        HasTests: false,
        HasSubcoreJson: modModels is not null,
        DocsSlug: null,
        TestProfile: null,
        ModModels: modModels);
}
