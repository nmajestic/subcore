using System.Text.RegularExpressions;
using Hex1b.Input;
using NUnit.Framework;
using Subcore.Cli.Tui;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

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
        var screen = harness.GetScreenText();
        using (Assert.EnterMultipleScope())
        {
            foreach (var text in new[]
                     {
                         "Parallel work:", "Aliases (2)", "If unavailable", "its thinking", "File access", "Reset role", "New role:",
                     })
            {
                Assert.That(screen, Does.Contain(text));
            }

            Assert.That(RightPanelText(screen, "Role: architect"), Does.Contain("Uses the session model instead."));
        }
    }

    [Test]
    public async Task Changing_alias_model_or_thinking_keeps_typed_name_until_rename()
    {
        await using var harness = Start(Config());

        await harness.ClickAsync("Aliases (2)");
        await harness.Automator.WaitUntilTextAsync("Alias: big");

        await RetypeNameAsync(harness, "big", "large");
        await harness.Automator.WaitUntilAsync(_ => harness.LineWith("Name").Contains("large", StringComparison.Ordinal));

        await harness.ChooseAsync("Model", "claude-fable-5-2");
        await harness.Automator.WaitUntilTextAsync("Claude Fable 5.2 ▼");
        Assert.That(harness.LineWith("Name"), Does.Contain("large"));

        await harness.ChooseAsync("Thinking", "xhigh");
        await harness.Automator.WaitUntilTextAsync("xhigh ▼");
        Assert.That(harness.LineWith("Name"), Does.Contain("large"));

        await harness.ClickAsync("Rename");
        await harness.Automator.WaitUntilTextAsync("Renamed alias 'big' -> 'large'");

        var saved = await SaveAsync(harness);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(saved.Aliases, Does.Not.ContainKey("big"));
            Assert.That(saved.Aliases["large"].Model, Is.EqualTo("claude-fable-5-2"));
            Assert.That(saved.Aliases["large"].Effort, Is.EqualTo("xhigh"));
        }

        // Selecting another alias still resets the Name box to that alias.
        await harness.ClickAsync("!small");
        await harness.Automator.WaitUntilTextAsync("Alias: small");
        var nameLine = harness.LineWith("Name");
        var nameField = nameLine[nameLine.IndexOf("Name", StringComparison.Ordinal)..];
        Assert.That(nameField, Does.Contain("small").And.Not.Contain("large"));
    }

    [Test]
    public async Task New_alias_flow_keeps_typed_name_when_changing_model_and_thinking()
    {
        await using var harness = Start(Config());

        await harness.ClickAsync("Aliases (2)");
        await harness.ClickAsync("New alias");
        await harness.Automator.WaitUntilTextAsync("Create alias");

        await ClickNextToAsync(harness, "Name", FormRow.LabelWidth);
        await harness.Automator.TypeAsync("middle");
        await harness.Automator.WaitUntilAsync(_ => harness.LineWith("Name").Contains("middle", StringComparison.Ordinal));

        await harness.ChooseAsync("Model", "gemini-4-carbon");
        await harness.Automator.WaitUntilTextAsync("Gemini 4 Carbon ▼");
        Assert.That(harness.LineWith("Name"), Does.Contain("middle"));

        await harness.ChooseAsync("Thinking", "medium");
        await harness.Automator.WaitUntilTextAsync("medium ▼");
        Assert.That(harness.LineWith("Name"), Does.Contain("middle"));

        await harness.ClickAsync("Create alias");
        await harness.Automator.WaitUntilTextAsync("Created alias 'middle'");

        var alias = (await SaveAsync(harness)).Aliases["middle"];
        using (Assert.EnterMultipleScope())
        {
            Assert.That(alias.Provider, Is.EqualTo("antigravity"));
            Assert.That(alias.Model, Is.EqualTo("gemini-4-carbon"));
            Assert.That(alias.Effort, Is.EqualTo("medium"));
        }
    }

    [Test]
    public async Task Every_template_fits_at_80x24_with_all_job_dropdowns_and_apply_button_visible()
    {
        await using var harness = Start(new SubcoreConfig(), width: 80, height: 24);
        await harness.Automator.WaitUntilTextAsync("Start from a template");

        foreach (var template in ModelPlanTemplates.All)
        {
            await SelectTemplateAsync(harness, template.Name);
            var screen = harness.GetScreenText();
            using (Assert.EnterMultipleScope())
            {
                Assert.That(screen, Does.Contain("Use this template"), $"Apply button missing for '{template.Name}'.");
                Assert.That(screen, Does.Not.Contain("  for "), $"Compact mode should omit role hints for '{template.Name}'.");
                foreach (var slot in template.Slots)
                {
                    var pattern = new Regex($@"{Regex.Escape(slot.Label)}\s+[^│▼]*▼");
                    Assert.That(
                        pattern.IsMatch(screen),
                        Is.True,
                        $"Slot '{slot.Label}' dropdown not visible at 80x24 for '{template.Name}':\n{screen}");
                }
            }
        }
    }

    [Test]
    public async Task Large_terminal_keeps_template_role_hints()
    {
        await using var harness = Start(new SubcoreConfig(), width: 120, height: 38);
        await harness.Automator.WaitUntilTextAsync("Start from a template");
        await harness.Automator.WaitUntilTextAsync("  for ");
    }

    [Test]
    public async Task Resizing_terminal_switches_template_layout_immediately_in_both_directions()
    {
        await using var harness = Start(new SubcoreConfig(), width: 120, height: 38);
        await harness.Automator.WaitUntilTextAsync("Start from a template");

        var template = ModelPlanTemplates.All.MaxBy(t => t.Slots.Count)!;
        await SelectTemplateAsync(harness, template.Name);
        await harness.Automator.WaitUntilTextAsync("  for ");

        harness.Resize(80, 24);
        await harness.Automator.WaitUntilNoTextAsync("  for ");

        var compactScreen = harness.GetScreenText();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(compactScreen, Does.Contain($"{template.Name} ▼"));
            Assert.That(compactScreen, Does.Contain("Use this template"));
            Assert.That(compactScreen, Does.Not.Contain("  for "));
            foreach (var slot in template.Slots)
            {
                var pattern = new Regex($@"{Regex.Escape(slot.Label)}\s+[^│▼]*▼");
                Assert.That(
                    pattern.IsMatch(compactScreen),
                    Is.True,
                    $"Slot '{slot.Label}' dropdown not visible after resizing to 80x24 for '{template.Name}':\n{compactScreen}");
            }
        }

        harness.Resize(120, 38);
        await harness.Automator.WaitUntilTextAsync("  for ");
        Assert.That(harness.GetScreenText(), Does.Contain($"{template.Name} ▼"));
    }

    [Test]
    public async Task Resizing_terminal_preserves_selected_template_focus_and_typed_text()
    {
        await using var harness = Start(new SubcoreConfig(), width: 120, height: 38);
        await harness.Automator.WaitUntilTextAsync("Start from a template");

        var template = ModelPlanTemplates.All.MaxBy(t => t.Slots.Count)!;
        await SelectTemplateAsync(harness, template.Name);
        await harness.ChooseAsync("Deep", "Type a model ID");
        await harness.Automator.WaitUntilTextAsync("Model ID");

        var idRow = harness.GetScreenText().Split('\n').ToList().FindIndex(l => l.Contains("Model ID", StringComparison.Ordinal));
        var idColumn = harness.LineWith("Model ID").IndexOf("Model ID", StringComparison.Ordinal);
        await harness.Automator.ClickAtAsync(idColumn + FormRow.LabelWidth, idRow);
        await harness.Automator.TypeAsync("gpt-7");
        await harness.Automator.WaitUntilTextAsync("gpt-7");

        harness.Resize(80, 24);
        await harness.Automator.WaitUntilNoTextAsync("  for ");
        await harness.Automator.TypeAsync("-mini");
        await harness.Automator.WaitUntilTextAsync("gpt-7-mini");

        harness.Resize(120, 38);
        await harness.Automator.WaitUntilTextAsync("  for ");
        var restoredScreen = harness.GetScreenText();
        using (Assert.EnterMultipleScope())
        {
            Assert.That(restoredScreen, Does.Contain($"{template.Name} ▼"));
            Assert.That(restoredScreen, Does.Contain("gpt-7-mini"));
        }
    }

    [Test]
    public async Task Templates_at_80x20_scroll_every_job_dropdown_into_view_on_tab()
    {
        await using var harness = Start(new SubcoreConfig(), width: 80, height: 20);
        await harness.Automator.WaitUntilTextAsync("Start from a template");

        var template = ModelPlanTemplates.Find("claude-codex")!;
        await SelectTemplateAsync(harness, template.Name);

        var seen = new HashSet<string>(StringComparer.Ordinal);
        void RecordVisibleSlots(string screen)
        {
            Assert.That(screen, Does.Contain("Use this template"));
            foreach (var slot in template.Slots)
            {
                if (Regex.IsMatch(screen, $@"{Regex.Escape(slot.Label)}\s+[^│▼]*▼"))
                    seen.Add(slot.Label);
            }
        }

        RecordVisibleSlots(harness.GetScreenText());
        for (var i = 0; i < 20 && seen.Count < template.Slots.Count; i++)
        {
            var before = harness.CaptureVisualFingerprint();
            await harness.Automator.TabAsync();
            await harness.Automator.WaitUntilAsync(
                s => ConfigTuiTestHarness.VisualFingerprint(s) != before,
                description: "tab advances focus");
            RecordVisibleSlots(harness.GetScreenText());
        }

        Assert.That(seen, Is.EquivalentTo(template.Slots.Select(s => s.Label)));
    }

    [Test]
    public async Task Providers_are_not_reinspected_on_redraw_or_model_edits()
    {
        var inspectCount = 0;
        await using var harness = ConfigTuiTestHarness.StartGlobal(
            Config(),
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab()],
            providerInspector: (host, config, system) =>
            {
                Interlocked.Increment(ref inspectCount);
                return ModelRoutingDiagnostics.InspectProviders(host, config, system);
            });

        await harness.Automator.WaitUntilTextAsync("Role: architect");
        Assert.That(Volatile.Read(ref inspectCount), Is.EqualTo(1));

        await harness.ChooseAsync("Model", "claude-opus-5-5");
        await harness.Automator.WaitUntilTextAsync("Updated role 'architect'");
        await harness.ChooseAsync("Thinking", "xhigh");
        await harness.Automator.WaitUntilTextAsync("xhigh ▼");

        await harness.ClickAsync("Aliases (2)");
        await harness.Automator.WaitUntilTextAsync("Alias: big");
        await harness.ClickAsync("!small");
        await harness.Automator.WaitUntilTextAsync("Alias: small");

        await harness.ClickAsync("Templates");
        await harness.Automator.WaitUntilTextAsync("Start from a template");
        await SelectTemplateAsync(harness, "Custom");

        await harness.ClickAsync("  Roles");
        await harness.Automator.WaitUntilTextAsync("Role: architect");
        harness.State.SetStatus("Redraw verified");
        harness.State.Invalidate?.Invoke();
        await harness.Automator.WaitUntilTextAsync("Redraw verified");

        Assert.That(Volatile.Read(ref inspectCount), Is.EqualTo(1));

        await harness.Automator.Ctrl().KeyAsync(Hex1bKey.S);
        await harness.Automator.WaitUntilTextAsync("Saved config.json");
        Assert.That(() => Volatile.Read(ref inspectCount), Is.EqualTo(2).After(5000, 10));
    }

    [Test]
    public async Task Providers_are_reinspected_when_host_override_changes_in_ai_hosts_tab()
    {
        var inspectCount = 0;
        await using var harness = ConfigTuiTestHarness.StartGlobal(
            Config(),
            width: 120,
            height: 38,
            tabs: [new ModelRolesTab(), new AiHostsTab()],
            providerInspector: (host, config, system) =>
            {
                Interlocked.Increment(ref inspectCount);
                return ModelRoutingDiagnostics.InspectProviders(host, config, system);
            });

        await harness.Automator.WaitUntilTextAsync("No AI assistant found here yet.");
        Assert.That(Volatile.Read(ref inspectCount), Is.EqualTo(1));

        // Switch to AI Hosts tab and set a Claude Code binary override.
        await harness.Automator.KeyAsync(Hex1bKey.D2);
        await harness.Automator.WaitUntilTextAsync("Host Details: Claude Code");
        await ClickNextToAsync(harness, "binary:", offset: 14);
        await harness.Automator.TypeAsync("/fake/claude");
        await harness.Automator.WaitUntilAsync(_ => harness.State.DraftConfig.Hosts?.ClaudeCode?.Binary == "/fake/claude");

        // Switch back to Model Roles tab: provider cache must refresh for the new host override.
        await harness.Automator.KeyAsync(Hex1bKey.D1);
        await harness.Automator.WaitUntilTextAsync("Set up here: Claude.");
        Assert.That(Volatile.Read(ref inspectCount), Is.EqualTo(2));

        // Subsequent model edits still reuse the refreshed cache.
        await harness.ChooseAsync("Thinking", "xhigh");
        await harness.Automator.WaitUntilTextAsync("xhigh ▼");
        Assert.That(Volatile.Read(ref inspectCount), Is.EqualTo(2));
    }

    [Test]
    public void FormatCatalogProblems_handles_empty_single_multiple_and_long_unix_and_windows_paths()
    {
        const string longUnix = "Skipped /home/example/very/deeply/nested/workspace/config/.codex/models_cache.json: not valid JSON (line 3).";
        const string longWindows = @"Skipped C:\Users\ExampleUser\AppData\Roaming\Very\Deeply\Nested\.codex\models_cache.json: not valid JSON (line 3).";

        var unixResult = ModelMenu.FormatCatalogProblems([longUnix]);
        var windowsResult = ModelMenu.FormatCatalogProblems([longWindows, "Skipped other.json: permission denied.", "Skipped third.json: could not read file."]);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ModelMenu.FormatCatalogProblems([]), Is.Null);
            Assert.That(
                ModelMenu.FormatCatalogProblems(["Skipped /a/b.json: not valid JSON."]),
                Is.EqualTo("Skipped /a/b.json: not valid JSON."));
            Assert.That(
                ModelMenu.FormatCatalogProblems(["Skipped /a/b.json: not valid JSON.", "Skipped /c/d.json: permission denied."]),
                Is.EqualTo("Skipped /a/b.json: not valid JSON. (+1 more)"));

            Assert.That(unixResult, Is.Not.Null);
            Assert.That(unixResult!.Length, Is.LessThanOrEqualTo(78));
            Assert.That(unixResult, Does.StartWith("Skipped …/"));
            Assert.That(unixResult, Does.Contain("models_cache.json: not valid JSON (line 3)."));

            Assert.That(windowsResult, Is.Not.Null);
            Assert.That(windowsResult!.Length, Is.LessThanOrEqualTo(78));
            Assert.That(windowsResult, Does.StartWith(@"Skipped …\"));
            Assert.That(windowsResult, Does.Contain("models_cache.json: not valid JSON (line 3). (+2 more)"));
        }
    }

    [Test]
    public async Task Model_roles_tab_shows_no_file_problem_when_catalog_files_are_valid()
    {
        await using var harness = Start(Config(), width: 80, height: 24);

        await harness.Automator.WaitUntilTextAsync("Role: architect");
        var screen = CollapseWhitespace(harness.GetScreenText());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(screen, Does.Contain("No AI assistant found here yet."));
            Assert.That(screen, Does.Not.Contain("Skipped "));
        }
    }

    [Test]
    public async Task Model_roles_tab_shows_single_catalog_problem_and_keeps_routing_off_status_at_80x24()
    {
        var config = Config(roles: new() { ["architect"] = new() { Use = "big" } });
        config = config with { Models = config.Models! with { Enabled = false } };

        await using var harness = ConfigTuiTestHarness.StartGlobal(
            config,
            width: 80,
            height: 24,
            tabs: [new ModelRolesTab()],
            prepareHost: host => WriteFile(
                Path.Combine(host.Home, ".codex", "models_cache.json"),
                "{\n  \"ok\": true,\n  broken\n}"));

        await harness.Automator.WaitUntilTextAsync("Role: architect");
        var screen = harness.GetScreenText();
        var normalized = CollapseWhitespace(screen);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(normalized, Does.Contain("models_cache.json: not valid JSON (line 3)."));
            Assert.That(normalized, Does.Not.Contain("more)"));
            Assert.That(normalized, Does.Contain("Routing is off, so these choices wait until you turn it on."));
            foreach (var text in new[] { "Parallel work:", "Aliases (2)", "If unavailable", "File access", "Reset role", "New role:", "Tab: Focus" })
                Assert.That(screen, Does.Contain(text));
        }
    }

    [Test]
    public async Task Model_roles_tab_shows_multiple_catalog_problems_with_long_path_and_keeps_missing_provider_status_at_80x24()
    {
        const string longCodexDir = "very/deeply/nested/workspace/directory/for/long/path/testing/.codex";
        var config = Config(roles: new() { ["architect"] = new() { Use = "big" } });

        await using var harness = ConfigTuiTestHarness.StartGlobal(
            config,
            width: 80,
            height: 24,
            tabs: [new ModelRolesTab()],
            extraEnvVars: new Dictionary<string, string>(StringComparer.Ordinal) { ["CODEX_HOME"] = longCodexDir },
            prepareHost: host =>
            {
                WriteFile(
                    Path.Combine(host.Home, longCodexDir, "models_cache.json"),
                    "{\n  \"ok\": true,\n  broken\n}");
                WriteFile(
                    Path.Combine(host.Home, ".t3", "caches", "broken.json"),
                    "{ not json");
                WriteFile(
                    Path.Combine(host.Home, ".t3", "userdata", "model-manifest.json"),
                    "{ not json");
            });

        await harness.Automator.WaitUntilTextAsync("Role: architect");
        var screen = harness.GetScreenText();
        var normalized = CollapseWhitespace(screen);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(normalized, Does.Contain("models_cache.json: not valid JSON (line 3). (+2 more)"));
            Assert.That(normalized, Does.Contain("Roles marked ! use a provider that is not (1)."));
            foreach (var text in new[] { "Parallel work:", "Aliases (2)", "If unavailable", "File access", "Reset role", "New role:", "Tab: Focus" })
                Assert.That(screen, Does.Contain(text));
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
        harness.State.InvalidateProviders();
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

    private static async Task SelectTemplateAsync(ConfigTuiTestHarness harness, string templateName)
    {
        if (harness.LineWith("Template").Contains($"{templateName} ▼", StringComparison.Ordinal))
            return;

        // "Claude + Codex" is a prefix of "Claude + Codex + Antigravity", so match the trailing padding.
        var optionText = templateName == "Claude + Codex" ? "Claude + Codex  " : templateName;
        await harness.ChooseAsync("Template", optionText);
        await harness.Automator.WaitUntilTextAsync($"{templateName} ▼");
    }

    private static async Task RetypeNameAsync(ConfigTuiTestHarness harness, string current, string next)
    {
        await ClickNextToAsync(harness, "Name", FormRow.LabelWidth);
        await harness.Automator.EndAsync();
        for (var i = 0; i < current.Length; i++)
            await harness.Automator.BackspaceAsync();
        await harness.Automator.TypeAsync(next);
    }

    private static string CollapseWhitespace(string text) =>
        Regex.Replace(text, @"\s+", " ").Trim();

    private static string RightPanelText(string screen, string title)
    {
        var lines = screen.Split('\n');
        var start = Array.FindIndex(lines, l => l.Contains(title, StringComparison.Ordinal));
        if (start < 0)
            return string.Empty;

        var col = lines[start].LastIndexOf('┌');
        if (col < 0)
            return string.Empty;

        var parts = new List<string>();
        for (var i = start + 1; i < lines.Length; i++)
        {
            if (col >= lines[i].Length)
                break;

            var slice = lines[i][col..];
            if (slice.StartsWith('└'))
                break;

            parts.Add(slice.Trim('│', ' '));
        }

        return CollapseWhitespace(string.Join(' ', parts));
    }

    private static void WriteFile(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }
}
