using Hex1b.Input;
using NUnit.Framework;
using Subcore.Cli.Tui;
using Subcore.Core.Configuration;

namespace Subcore.Tests.Tui;

public class ConfigTuiModelRolesTests
{
    [Test]
    public async Task Turning_routing_on_is_saved()
    {
        await using var harness = Start(new SubcoreConfig());

        await harness.Automator.WaitUntilTextAsync("Model Routing Disabled (opt-in)");
        await harness.ClickAsync("▢");
        await harness.Automator.WaitUntilTextAsync("Model Routing Enabled");

        Assert.That((await SaveAsync(harness)).Enabled, Is.True);
    }

    [Test]
    public async Task A_new_config_opens_on_the_templates()
    {
        await using var harness = Start(new SubcoreConfig());

        await harness.Automator.WaitUntilTextAsync("Start from a template");
        await harness.Automator.WaitUntilTextAsync("● Templates");
    }

    [Test]
    public async Task Template_list_says_which_ones_are_ready()
    {
        await using var harness = Start(new SubcoreConfig());
        await AddClaudeAsync(harness);

        await harness.OpenDropdownAsync("Template");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(harness.LineWith("Claude Only (Max)"), Does.Contain("ready"));
            Assert.That(harness.LineWith("Claude + Codex "), Does.Contain("needs Codex"));
        }
    }

    [Test]
    public async Task Template_can_be_changed_before_it_is_applied()
    {
        await using var harness = Start(new SubcoreConfig());
        await AddClaudeAsync(harness);

        await harness.ChooseAsync("Template", "Claude Only (Max)");
        await harness.ChooseAsync("Deep", "claude-fable-5-2");
        await harness.Automator.WaitUntilTextAsync("Claude Fable 5.2 ▼");
        await harness.ClickAsync("Use this template");
        await harness.Automator.WaitUntilTextAsync("Applied template 'Claude Only (Max)'");

        var saved = await SaveAsync(harness);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(saved.Enabled, Is.True);
            Assert.That(saved.Aliases["deep"].Model, Is.EqualTo("claude-fable-5-2"));
            Assert.That(saved.Aliases["deep"].Effort, Is.EqualTo("high"));
            Assert.That(saved.Aliases["balanced"].Model, Is.EqualTo("sonnet"));
            Assert.That(saved.Roles["architect"].Use, Is.EqualTo("deep"));
        }
    }

    [Test]
    public async Task Custom_template_needs_a_model_and_leaves_empty_jobs_on_the_session_model()
    {
        await using var harness = Start(new SubcoreConfig());

        await harness.ChooseAsync("Template", "Custom");
        await harness.ClickAsync("Use this template");
        await harness.Automator.WaitUntilTextAsync("Pick a model for at least one job first.");

        await harness.ChooseAsync("Fast", "gpt-6-luna");
        await harness.ClickAsync("Use this template");
        await harness.Automator.WaitUntilTextAsync("Applied template 'Custom'");

        var saved = await SaveAsync(harness);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(saved.Aliases.Keys, Is.EqualTo(new[] { "fast" }));
            Assert.That(saved.Roles.Keys, Is.EquivalentTo(new[] { "navigator", "researcher" }));
        }
    }

    [Test]
    public async Task Applying_a_template_keeps_the_parallel_setting()
    {
        await using var harness = Start(new SubcoreConfig());

        await harness.ChooseAsync("Parallel work:", "Up to 6 at once");
        await harness.Automator.WaitUntilTextAsync("Up to 6 at once ▼");
        await harness.ChooseAsync("Template", "Claude Only (Max)");
        await harness.ClickAsync("Use this template");
        await harness.Automator.WaitUntilTextAsync("Applied template");

        Assert.That((await SaveAsync(harness)).Parallel, Is.EqualTo(new ParallelConfig { Enabled = true, MaxAgents = 6 }));
    }

    [Test]
    public async Task Role_model_dropdown_lists_models_when_no_assistant_is_installed()
    {
        await using var harness = Start(Config());

        await harness.Automator.WaitUntilTextAsync("No AI assistant found here yet.");
        await harness.ChooseAsync("Model", "claude-opus-5-5");
        await harness.Automator.WaitUntilTextAsync("Updated role 'architect'");

        var architect = (await SaveAsync(harness)).Roles["architect"];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(architect.Provider, Is.EqualTo("claude"));
            Assert.That(architect.Model, Is.EqualTo("claude-opus-5-5"));
            Assert.That(architect.Tier, Is.EqualTo("deep"));
            Assert.That(architect.Use, Is.Null);
        }
    }

    [Test]
    public async Task A_model_id_that_is_not_listed_can_be_typed_in()
    {
        await using var harness = Start(Config());

        await harness.ChooseAsync("Model", "Type a model ID");
        await harness.Automator.WaitUntilTextAsync("Speed class");
        await harness.ChooseAsync("Provider", "Codex");
        await harness.ClickAsync("Use this model");
        await harness.Automator.WaitUntilTextAsync("Type the model's ID first.");

        var idRow = harness.GetScreenText().Split('\n').ToList().FindIndex(l => l.Contains("Model ID", StringComparison.Ordinal));
        var idColumn = harness.LineWith("Model ID").IndexOf("Model ID", StringComparison.Ordinal);
        await harness.Automator.ClickAtAsync(idColumn + FormRow.LabelWidth, idRow);
        await harness.Automator.TypeAsync("gpt-7-mini");
        await harness.ChooseAsync("Speed class", "balanced");
        await harness.ClickAsync("Use this model");
        await harness.Automator.WaitUntilTextAsync("Updated role 'architect'");
        await harness.Automator.WaitUntilNoTextAsync("Speed class");

        var architect = (await SaveAsync(harness)).Roles["architect"];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(architect.Provider, Is.EqualTo("codex"));
            Assert.That(architect.Model, Is.EqualTo("gpt-7-mini"));
            Assert.That(architect.Tier, Is.EqualTo("balanced"));
        }
    }

    [Test]
    public async Task Role_thinking_and_fallback_are_saved_and_the_session_model_clears_the_fallback()
    {
        await using var harness = Start(Config());

        await harness.ChooseAsync("Model", "big");
        await harness.ChooseAsync("Thinking", "xhigh");
        await harness.ChooseAsync("If unavailable", "small");
        await harness.ChooseAsync("its thinking", "low");
        await harness.Automator.WaitUntilTextAsync("low ▼");

        var architect = (await SaveAsync(harness)).Roles["architect"];
        Assert.That(architect, Is.EqualTo(new RoleBindingConfig
        {
            Use = "big",
            Effort = "xhigh",
            Fallback = new RoleFallbackConfig { Use = "small", Effort = "low" },
        }));

        await harness.ChooseAsync("Model", "Session model");
        await harness.Automator.WaitUntilNoTextAsync("If unavailable");
        Assert.That(harness.State.DraftConfig.Models!.Roles["architect"].Fallback, Is.Null);
    }

    [Test]
    public async Task Role_on_a_missing_provider_says_what_runs_instead()
    {
        await using var harness = Start(Config(roles: new()
        {
            ["architect"] = new() { Use = "big", Fallback = new RoleFallbackConfig { Use = "small" } },
        }));
        await harness.Automator.WaitUntilTextAsync("Claude is not available here");
        await harness.Automator.WaitUntilTextAsync("!architect");
        await AddClaudeAsync(harness);

        await harness.Automator.WaitUntilTextAsync("Ready to use.");
        await harness.Automator.WaitUntilNoTextAsync("!architect");
    }

    [Test]
    public async Task Architect_file_access_is_fixed()
    {
        await using var harness = Start(Config());

        await harness.Automator.WaitUntilTextAsync("Read-only (fixed)");
    }

    [Test]
    public async Task Custom_role_can_be_added_and_deleted()
    {
        await using var harness = Start(Config());

        await ClickNextToAsync(harness, "New role:");
        await harness.Automator.TypeAsync("Bad Name");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("'Bad Name' is not a valid name");
        for (var i = 0; i < "Bad Name".Length; i++)
            await harness.Automator.BackspaceAsync();

        await harness.Automator.TypeAsync("balancer");
        await harness.Automator.EnterAsync();
        await harness.Automator.WaitUntilTextAsync("Role: balancer");
        Assert.That(harness.LineWith("New role:"), Does.Not.Contain("balancer"));

        await harness.ChooseAsync("File access", "Read-only");
        await harness.Automator.WaitUntilTextAsync("Read-only ▼");
        Assert.That(harness.State.DraftConfig.Models!.Roles["balancer"].ReadOnly, Is.True);

        await harness.ClickAsync("Delete role");
        await harness.Automator.WaitUntilNoTextAsync("balancer ");
        Assert.That(harness.State.DraftConfig.Models!.Roles, Does.Not.ContainKey("balancer"));
    }

    [Test]
    public async Task Alias_can_be_created_from_the_model_dropdown()
    {
        await using var harness = Start(Config());

        await harness.ClickAsync("Aliases (2)");
        await harness.ClickAsync("New alias");
        await harness.Automator.WaitUntilTextAsync("Create alias");
        await harness.ChooseAsync("Model", "gemini-4-carbon");
        await ClickNextToAsync(harness, "Name", FormRow.LabelWidth);
        await harness.Automator.TypeAsync("middle");
        await harness.ClickAsync("Create alias");
        await harness.Automator.WaitUntilTextAsync("Created alias 'middle'");

        var alias = (await SaveAsync(harness)).Aliases["middle"];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(alias.Provider, Is.EqualTo("antigravity"));
            Assert.That(alias.Model, Is.EqualTo("gemini-4-carbon"));
        }
    }

    [Test]
    public async Task Renaming_an_alias_updates_the_roles_that_use_it_and_refuses_a_taken_name()
    {
        await using var harness = Start(Config(roles: new()
        {
            ["architect"] = new() { Use = "big", Fallback = new RoleFallbackConfig { Use = "small" } },
            ["reviewer"] = new() { Use = "small", Fallback = new RoleFallbackConfig { Use = "big" } },
        }));

        await harness.ClickAsync("Aliases (2)");
        await harness.Automator.WaitUntilTextAsync("Alias: big");
        await RetypeNameAsync(harness, "big", "small");
        await harness.ClickAsync("Rename");
        await harness.Automator.WaitUntilTextAsync("Alias 'small' already exists.");

        await RetypeNameAsync(harness, "small", "large");
        await harness.ClickAsync("Rename");
        await harness.Automator.WaitUntilTextAsync("Renamed alias 'big' -> 'large'");

        var saved = await SaveAsync(harness);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(saved.Aliases.Keys, Is.EquivalentTo(new[] { "large", "small" }));
            Assert.That(saved.Roles["architect"].Use, Is.EqualTo("large"));
            Assert.That(saved.Roles["reviewer"].Fallback!.Use, Is.EqualTo("large"));
        }
    }

    [Test]
    public async Task Alias_in_use_cannot_be_deleted()
    {
        await using var harness = Start(Config(roles: new() { ["architect"] = new() { Use = "big" } }));

        await harness.ClickAsync("Aliases (2)");
        await harness.Automator.WaitUntilTextAsync("Alias: big");
        await harness.ClickAsync("Delete");
        await harness.Automator.WaitUntilTextAsync("Cannot delete 'big': used by architect.");

        await harness.ClickAsync("!small");
        await harness.Automator.WaitUntilTextAsync("Alias: small");
        await harness.ClickAsync("Delete");
        await harness.Automator.WaitUntilTextAsync("Deleted alias 'small'");
        Assert.That((await SaveAsync(harness)).Aliases.Keys, Is.EqualTo(new[] { "big" }));
    }

    [Test]
    public async Task Everything_on_the_role_panel_fits_at_80x24()
    {
        await using var harness = Start(
            Config(roles: new() { ["architect"] = new() { Use = "big", Fallback = new RoleFallbackConfig { Use = "small" } } }),
            width: 80,
            height: 24);

        await harness.Automator.WaitUntilTextAsync("Role: architect");
        foreach (var text in new[]
                 {
                     "Parallel work:", "Aliases (2)", "If unavailable", "its thinking", "File access", "Reset role", "New role:",
                     "session", "model instead.",
                 })
        {
            Assert.That(harness.GetScreenText(), Does.Contain(text));
        }
    }

    private static ConfigTuiTestHarness Start(SubcoreConfig config, int width = 120, int height = 38) =>
        ConfigTuiTestHarness.StartGlobal(config, width, height, tabs: [new ModelRolesTab()]);

    private static SubcoreConfig Config(Dictionary<string, RoleBindingConfig>? roles = null) => new()
    {
        Models = new ModelsConfig
        {
            Enabled = true,
            Aliases = new Dictionary<string, ModelTargetConfig>(StringComparer.Ordinal)
            {
                ["big"] = new() { Provider = "claude", Model = "opus", Tier = "deep", Effort = "high" },
                ["small"] = new() { Provider = "claude", Model = "haiku", Tier = "fast" },
            },
            Roles = roles ?? [],
        },
    };

    private static async Task AddClaudeAsync(ConfigTuiTestHarness harness)
    {
        await File.WriteAllTextAsync(Path.Combine(harness.Host.Home, ".claude.json"), "{}");
        harness.State.Invalidate?.Invoke();
        await harness.Automator.WaitUntilTextAsync("Set up here: Claude.");
    }

    private static async Task<ModelsConfig> SaveAsync(ConfigTuiTestHarness harness)
    {
        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");
        return SubcoreConfig.Load(harness.State.GlobalConfigPath).Models!;
    }

    private static async Task ClickNextToAsync(ConfigTuiTestHarness harness, string label, int offset = 12)
    {
        await harness.Automator.WaitUntilTextAsync(label);
        var lines = harness.GetScreenText().Split('\n').ToList();
        var y = lines.FindIndex(l => l.Contains(label, StringComparison.Ordinal));
        await harness.Automator.ClickAtAsync(lines[y].LastIndexOf(label, StringComparison.Ordinal) + offset, y);
    }

    private static async Task RetypeNameAsync(ConfigTuiTestHarness harness, string current, string next)
    {
        await ClickNextToAsync(harness, "Name", FormRow.LabelWidth);
        await harness.Automator.EndAsync();
        for (var i = 0; i < current.Length; i++)
            await harness.Automator.BackspaceAsync();
        await harness.Automator.TypeAsync(next);
    }
}
