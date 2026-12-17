using System.ComponentModel;
using ModelContextProtocol.Server;
using Subcore.Core.Scaffold;

namespace Subcore.Mcp.Prompts;

[McpServerPromptType]
public sealed class SubcorePrompts
{
    [McpServerPrompt(Name = "test")]
    [Description("Deploy and launch the current RimWorld 1.7 mod and report its errors.")]
    public string Test(
        [Description("Optional mod folder path.")] string? mod = null,
        [Description("Optional test profile name.")] string? profile = null,
        [Description("Stop at main menu instead of loading a map.")] bool no_map = false)
    {
        var args = new List<string> { "action=\"deploy\"", "launch=true" };
        if (!string.IsNullOrWhiteSpace(mod))
            args.Add($"mod=\"{mod}\"");
        if (!string.IsNullOrWhiteSpace(profile))
            args.Add($"profile=\"{profile}\"");
        if (no_map)
            args.Add("no_map=true");

        return $"""
            Run the mod test loop:
            1. Call `subcore_dev({string.Join(", ", args)})`.
            2. If an `op_id` is returned, poll `subcore_status(op_id=..., wait_seconds=15)` until complete.
            3. Read the compact `log` summary first (or call `subcore_log`). Only call `subcore_log(entry_id=N)` for entries needing full stack traces.
            4. Report build/deploy status, load time, and tested-mod errors/warnings concisely.
            """;
    }

    [McpServerPrompt(Name = "scenario")]
    [Description("Validate and run a deterministic RimWorld scenario.")]
    public string Scenario(
        [Description("Scenario YAML file path.")] string file,
        [Description("Optional mod path.")] string? mod = null,
        [Description("Use already-running test game.")] bool running = false)
    {
        var modArg = string.IsNullOrWhiteSpace(mod) ? "" : $", mod=\"{mod}\"";
        var runArg = running ? ", running=true" : "";
        return $"""
            Run the RimWorld scenario:
            1. Validate first: `subcore_scenario(action="validate", file="{file}")`.
            2. Execute: `subcore_scenario(action="run", file="{file}"{modArg}{runArg})`.
            3. Report pass/fail per seed, ticks/days elapsed, TPS, and any failed assertions.
            """;
    }

    [McpServerPrompt(Name = "new")]
    [Description("Scaffold a new RimWorld 1.7 mod repository.")]
    public string New(
        [Description("Mod display name.")] string name,
        [Description("Template: xml, csharp, or harmony.")] string template = ModScaffoldRequestResolver.DefaultTemplateName,
        [Description("Author name.")] string? author = null,
        [Description("Package ID (e.g. author.modname).")] string? package_id = null,
        [Description("Generate t3.json preset for T3 Code.")] bool t3 = false)
    {
        var resolvedTemplate = ModScaffoldRequestResolver.TryParseTemplate(template, out var parsedTemplate, out _)
            ? parsedTemplate.ToString().ToLowerInvariant()
            : template.Trim();
        var extra = new List<string> { $"name=\"{name}\"", $"template=\"{resolvedTemplate}\"" };
        if (!string.IsNullOrWhiteSpace(author))
            extra.Add($"author=\"{author}\"");
        if (!string.IsNullOrWhiteSpace(package_id))
            extra.Add($"package_id=\"{package_id}\"");
        if (t3)
            extra.Add("t3=true");

        return $"""
            Scaffold a new RimWorld 1.7 mod:
            1. Call `subcore_project(action="new", {string.Join(", ", extra)})`.
            2. Run `subcore_verify(action="lint", mod=...)` on the created directory.
            3. Summarize created files and next steps.
            """;
    }

    [McpServerPrompt(Name = "adopt")]
    [Description("Adopt an existing RimWorld mod into Subcore on a dedicated branch.")]
    public string Adopt(
        [Description("Mod repository path.")] string? mod = null,
        [Description("Preview changes without writing.")] bool dry_run = true)
    {
        var modArg = string.IsNullOrWhiteSpace(mod) ? "" : $", mod=\"{mod}\"";
        return $"""
            Adopt an existing mod into Subcore:
            1. Preview first: `subcore_project(action="adopt"{modArg}, dry_run=true)`.
            2. {(dry_run ? "Show the planned kept/wiped/generated files and ask before applying with dry_run=false." : $"Apply adoption: `subcore_project(action=\"adopt\"{modArg}, dry_run=false)`.")}
            3. Verify with `subcore_verify(action="lint"{modArg})`.
            """;
    }

    [McpServerPrompt(Name = "docs")]
    [Description("Validate or sync Starlight documentation for a mod.")]
    public string Docs(
        [Description("Optional mod path.")] string? mod = null,
        [Description("Optional Starlight site directory.")] string? site = null,
        [Description("Check only without writing.")] bool check_only = false)
    {
        var args = new List<string>();
        if (!string.IsNullOrWhiteSpace(mod))
            args.Add($"mod=\"{mod}\"");
        if (!string.IsNullOrWhiteSpace(site))
            args.Add($"site=\"{site}\"");
        var suffix = args.Count > 0 ? ", " + string.Join(", ", args) : "";

        return check_only
            ? $"Check mod docs: call `subcore_verify(action=\"docs_check\"{suffix})` and report any issues."
            : $"Sync mod docs: call `subcore_project(action=\"docs_sync\"{suffix})` (or `subcore_verify(action=\"docs_check\"{suffix})` first) and summarize updated/synced pages.";
    }

    [McpServerPrompt(Name = "migrate")]
    [Description("Analyze RimWorld build diff and mod migration impact.")]
    public string Migrate(
        [Description("Old build key.")] string? from_build = null,
        [Description("New build key.")] string? to_build = null,
        [Description("Optional mod path or ID.")] string? mod = null)
    {
        var buildArgs = new List<string>();
        if (!string.IsNullOrWhiteSpace(from_build))
            buildArgs.Add($"from_build=\"{from_build}\"");
        if (!string.IsNullOrWhiteSpace(to_build))
            buildArgs.Add($"to_build=\"{to_build}\"");
        if (!string.IsNullOrWhiteSpace(mod))
            buildArgs.Add($"mod=\"{mod}\"");
        var suffix = buildArgs.Count > 0 ? ", " + string.Join(", ", buildArgs) : "";

        return $"""
            Analyze RimWorld update impact:
            1. List available builds if needed: `subcore_diff(action="builds")`.
            2. Run impact analysis: `subcore_diff(action="impact"{suffix})`.
            3. Inspect specific C# or Def breaks with `subcore_diff(action="code", ...)` and `subcore_diff(action="defs", ...)`.
            """;
    }

    [McpServerPrompt(Name = "publish")]
    [Description("Run pre-publish checks and stage a Workshop release.")]
    public string Publish(
        [Description("Optional mod path.")] string? mod = null,
        [Description("Version bump: none, patch, minor, major.")] string bump = "none",
        [Description("Dry run without writing release files.")] bool dry_run = true)
    {
        var modArg = string.IsNullOrWhiteSpace(mod) ? "" : $", mod=\"{mod}\"";
        return $"""
            Prepare mod for Workshop release:
            1. Run `subcore_verify(action="lint"{modArg}, strict=true)` and `subcore_verify(action="docs_check"{modArg})`.
            2. Run `subcore_project(action="publish"{modArg}, bump="{bump}", dry_run={dry_run.ToString().ToLowerInvariant()})`.
            3. Report checklist, version, and any errors/warnings.
            """;
    }

    [McpServerPrompt(Name = "tutorial")]
    [Description("Guided RimWorld 1.7 modding walkthrough with Subcore.")]
    public string Tutorial(
        [Description("Topic: setup, xml, harmony, live, or publish.")] string topic = "setup") =>
        $"""
        Guide the user through Subcore RimWorld 1.7 modding (topic: {topic}):
        - Setup/New: `subcore_config(action="get")`, `subcore_project(action="new")`, `subcore_dev(action="test")`.
        - XML/Defs: `subcore_def`, `subcore_verify(action="patch_test")`.
        - C#/Harmony: `subcore_src`, `subcore_harmony`.
        - Live & Scenarios: `subcore_dev(action="launch")`, `subcore_link_read`, `subcore_link_act`, `subcore_scenario`, `subcore_capture`.
        - Quality & Release: `subcore_verify(action="lint")`, `subcore_project(action="docs_sync")`, `subcore_project(action="publish")`.
        """;
}
