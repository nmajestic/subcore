using System.Text;
using Subcore.Core.Configuration;
using Subcore.Core.Mods;

namespace Subcore.Core.Scaffold;

internal static class AgentsSectionRenderer
{
    // Left out of the routing note when a repo's AGENTS.md is nearly full; the server instructions say it too.
    private const string UseSetModels = "; run each role on its set model, never your own";

    internal static string RenderManagedBlock(
        ModRepoProfile profile,
        AgentsToolMode mode,
        ModelsConfig? globalModels,
        List<string>? warnings)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var sb = new StringBuilder();
        sb.AppendLine(AgentsFileGenerator.StartMarker);
        sb.AppendLine($"# {profile.Name}");
        sb.AppendLine();

        var kindLabel = profile.Kind switch
        {
            ModTemplateKind.Harmony => "Harmony",
            ModTemplateKind.CSharp => "C#",
            _ => "XML-only",
        };
        var versions = profile.SupportedVersions.Count > 0 ? string.Join("/", profile.SupportedVersions) : "1.7";
        var authorPart = string.IsNullOrWhiteSpace(profile.Author) ? string.Empty : $", by {profile.Author}";
        sb.AppendLine($"RimWorld {versions} {kindLabel} mod (`{profile.PackageId}`{authorPart}).");
        sb.AppendLine();

        AppendModRepoSection(sb, profile);
        sb.AppendLine();
        AppendModWorkflowSection(sb, profile, mode);

        if (mode == AgentsToolMode.Mcp)
        {
            sb.AppendLine();
            sb.AppendLine(BuildCliFallbackLine(profile));
        }

        var parallelLine = BuildModParallelLine(profile.ModModels, globalModels);
        var parallelBytes = parallelLine is null ? 0 : AgentsFileGenerator.Utf8NoBom.GetByteCount(parallelLine);
        var reservedForParallel = parallelLine is not null && parallelBytes <= RemainingBudgetBytes(sb)
            ? parallelBytes + 1
            : 0;

        AppendModModelRoutingSection(sb, profile.ModModels, globalModels, mode, reservedForParallel, warnings);
        if (!AppendModParallelSection(sb, parallelLine))
            warnings?.Add("AGENTS.md has no room for this mod's parallel work setting.");

        sb.Append(AgentsFileGenerator.EndMarker);
        return AgentsFileGenerator.NormalizeLf(sb.ToString());
    }

    internal static string RenderWorkspaceManagedBlock(
        WorkspaceProfile profile,
        AgentsToolMode mode,
        ModelsConfig? globalModels,
        List<string>? warnings)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var sb = new StringBuilder();
        sb.AppendLine(AgentsFileGenerator.StartMarker);
        sb.AppendLine($"# {profile.Name} (RimWorld 1.7 Workspace)");
        sb.AppendLine();
        sb.AppendLine($"Multi-mod Subcore workspace ({profile.Mods.Count} {(profile.Mods.Count == 1 ? "mod" : "mods")}). Check each mod's own `AGENTS.md` for mod-specific rules.");
        sb.AppendLine();

        sb.AppendLine("## Mods");
        if (profile.Mods.Count == 0)
        {
            sb.AppendLine("- No mod repos detected yet (`About/About.xml`). Run `subcore new <name>` or `subcore adopt <dir>`.");
        }
        else
        {
            const int maxListed = 10;
            foreach (var mod in profile.Mods.Take(maxListed))
            {
                var k = mod.Kind switch
                {
                    ModTemplateKind.Harmony => "harmony",
                    ModTemplateKind.CSharp => "csharp",
                    _ => "xml",
                };
                sb.AppendLine($"- `{mod.FolderName}/` (`{mod.PackageId}`, {k})");
            }

            if (profile.Mods.Count > maxListed)
                sb.AppendLine($"- ... +{profile.Mods.Count - maxListed} more mods");
        }

        var hasCSharp = profile.Mods.Any(m => m.Kind is ModTemplateKind.CSharp or ModTemplateKind.Harmony);
        var hasHarmony = profile.Mods.Any(m => m.Kind == ModTemplateKind.Harmony);

        sb.AppendLine();
        sb.AppendLine("## Workspace Commands");
        switch (mode)
        {
            case AgentsToolMode.Cli:
                sb.AppendLine("- Deploy all: `subcore deploy --all`");
                sb.AppendLine("- Update impact: `subcore diff impact --all`");
                sb.AppendLine("- Sync/check docs: `subcore docs --all` (`--check` to verify)");
                sb.AppendLine("- Sync/check AGENTS: `subcore agents sync --all` / `subcore agents check --all`");
                break;
            case AgentsToolMode.Both:
                sb.AppendLine("- Deploy all: `subcore_dev(action=\"deploy\", all=true)` / `subcore deploy --all`");
                sb.AppendLine("- Update impact: `subcore_diff(action=\"impact\", all=true)` / `subcore diff impact --all`");
                sb.AppendLine("- Docs all: `subcore_project(action=\"docs_sync\", all=true)` / `subcore docs --all`");
                sb.AppendLine("- AGENTS all: `subcore_project(action=\"agents_sync\", all=true)` / `subcore agents sync --all`");
                break;
            default:
                sb.AppendLine("- Deploy all: `subcore_dev(action=\"deploy\", all=true)` (CLI: `subcore deploy --all`)");
                sb.AppendLine("- Update impact: `subcore_diff(action=\"impact\", all=true)` (CLI: `subcore diff impact --all`)");
                sb.AppendLine("- Docs all: `subcore_project(action=\"docs_sync\", all=true)` (CLI: `subcore docs --all`)");
                sb.AppendLine("- AGENTS all: `subcore_project(action=\"agents_sync\", all=true)` (CLI: `subcore agents sync --all`)");
                break;
        }

        sb.AppendLine();
        sb.AppendLine("## Workflow");
        if (mode == AgentsToolMode.Cli)
        {
            var orient = hasCSharp
                ? "Use `subcore src` (`type` outline first, then single-member `source`) and `subcore def`."
                : "Use `subcore def` (`search`, `get`, `fields`) to inspect vanilla XML.";
            if (hasHarmony)
                orient += " Use `subcore harmony il` before transpilers.";

            var gate = hasHarmony
                ? "Run `subcore build`, `subcore harmony check`, `subcore harmony conflicts`, `subcore def check`, `subcore check`."
                : hasCSharp
                    ? "Run `subcore build`, `subcore def check`, `subcore check`."
                    : "Run `subcore def check`, `subcore patch test`, `subcore check`.";

            sb.AppendLine($"1. **Orient**: {orient}");
            sb.AppendLine("2. **Implement**: Edit inside the target mod repo; never ship `0Harmony.dll` or game DLLs.");
            sb.AppendLine($"3. **Pre-Launch Gate**: {gate}");
            sb.AppendLine("4. **Live Verify / Hot Reload**: `subcore deploy --all` or `subcore deploy <mod> --launch`, inspect `subcore log`, hot-reload XML via `subcore link reload-xml`, run `subcore scenario run`.");
        }
        else
        {
            var orient = hasCSharp
                ? "Use `subcore_src` (`type` outline first, then single-member `source`—never read whole decompiled files) and `subcore_def`."
                : "Use `subcore_def` (`search`, `get`, `fields`) to inspect vanilla XML.";
            if (hasHarmony)
                orient += " Inspect IL via `subcore_harmony(action=\"il\")` before transpilers.";

            var gate = hasHarmony
                ? "`subcore_dev(action=\"build\")`, `subcore_harmony` (`patch_check`, `conflicts`), `subcore_def(action=\"check\")`, `subcore_dev(action=\"check\")`."
                : hasCSharp
                    ? "`subcore_dev(action=\"build\")`, `subcore_def(action=\"check\")`, `subcore_dev(action=\"check\")`."
                    : "`subcore_def(action=\"check\")`, `subcore_verify(action=\"patch_test\")`, `subcore_dev(action=\"check\")`.";

            sb.AppendLine($"1. **Orient**: {orient}");
            sb.AppendLine("2. **Implement**: Edit inside the target mod repo; keep `About/About.xml`, `LoadFolders.xml`, and `docs/` updated.");
            sb.AppendLine($"3. **Pre-Launch Gate**: Run {gate}");
            sb.AppendLine("4. **Live Verify / Hot Reload**: Deploy via `subcore_dev(action=\"deploy\", launch=true)`, poll `subcore_status(op_id, wait_seconds=15)`, read `subcore_log` summary first, hot-reload XML via `subcore_link_act(action=\"reload_xml\")`.");
        }

        sb.AppendLine("5. **Specialist Subagents**: Use the role that fits, never a generic agent: `architect` (read-only design), `implementer` (code/XML), `designer` (UI/docs), `artist` (art), `navigator` (C#/IL), `researcher` (defs), `reviewer` (read-only audit), `triager` (logs), `runner` (scenarios), `migrator` (diffs), `publisher` (release).");

        AppendWorkspaceModelRoutingSection(sb, globalModels, mode, warnings);

        sb.Append(AgentsFileGenerator.EndMarker);
        return AgentsFileGenerator.NormalizeLf(sb.ToString());
    }

    private static void AppendModRepoSection(StringBuilder sb, ModRepoProfile profile)
    {
        sb.AppendLine("## Repo");

        var metaParts = new List<string> { "`About/About.xml`" };
        if (profile.HasLoadFolders)
        {
            var lf = profile.LoadFoldersV17.Count > 0
                ? $"`LoadFolders.xml` (`v1.7`: {string.Join(", ", profile.LoadFoldersV17.Take(3).Select(f => $"`{f}`"))})"
                : "`LoadFolders.xml`";
            metaParts.Add(lf);
        }

        if (profile.HasSubcoreJson)
        {
            var cfgDetails = new List<string>();
            if (!string.IsNullOrWhiteSpace(profile.DocsSlug))
                cfgDetails.Add($"slug `{profile.DocsSlug}`");
            if (!string.IsNullOrWhiteSpace(profile.TestProfile))
                cfgDetails.Add($"profile `{profile.TestProfile}`");
            metaParts.Add(cfgDetails.Count > 0
                ? $"`subcore.json` ({string.Join(", ", cfgDetails)})"
                : "`subcore.json`");
        }

        sb.AppendLine($"- Metadata: {string.Join(", ", metaParts)}");

        var contentParts = new List<string>();
        if (profile.HasDefs)
            contentParts.Add(Directory.Exists(Path.Combine(profile.Root, "1.7", "Defs")) ? "`1.7/Defs`" : "`Defs`");
        if (profile.HasPatches)
            contentParts.Add(Directory.Exists(Path.Combine(profile.Root, "1.7", "Patches")) ? "`1.7/Patches`" : "`Patches`");
        if (profile.HasScenarios)
            contentParts.Add("`Scenarios/`");
        if (profile.HasDocs)
            contentParts.Add("`docs/`");

        if (contentParts.Count > 0)
        {
            var suffix = profile.Kind == ModTemplateKind.Xml ? " (XML-only)" : string.Empty;
            sb.AppendLine($"- Content: {string.Join(", ", contentParts)}{suffix}");
        }
        else if (profile.Kind == ModTemplateKind.Xml)
        {
            sb.AppendLine("- Content: XML-only (`1.7/Defs`, `1.7/Patches`)");
        }

        if (profile.Kind is ModTemplateKind.CSharp or ModTemplateKind.Harmony)
        {
            const int maxProjects = 2;
            var shown = profile.CsprojPaths.Take(maxProjects).Select(p => $"`{p}`").ToList();
            if (profile.CsprojPaths.Count > maxProjects)
                shown.Add($"+{profile.CsprojPaths.Count - maxProjects} more");

            var dlls = profile.AssemblyNames.Take(maxProjects).Select(a => $"`1.7/Assemblies/{a}.dll`").ToList();
            if (profile.AssemblyNames.Count > maxProjects)
                dlls.Add($"+{profile.AssemblyNames.Count - maxProjects} more");

            var hygiene = profile.Kind == ModTemplateKind.Harmony
                ? "never ship `0Harmony.dll` or game DLLs"
                : "never ship game DLLs";
            sb.AppendLine($"- Code: {string.Join(", ", shown)} -> {string.Join(", ", dlls)} ({hygiene})");
        }

        if (profile.Dependencies.Count > 0)
        {
            const int maxDeps = 5;
            var shownDeps = profile.Dependencies.Take(maxDeps).Select(d => $"`{d}`").ToList();
            if (profile.Dependencies.Count > maxDeps)
                shownDeps.Add($"+{profile.Dependencies.Count - maxDeps} more");
            sb.AppendLine($"- Deps: {string.Join(", ", shownDeps)}");
        }
    }

    private static void AppendModWorkflowSection(StringBuilder sb, ModRepoProfile profile, AgentsToolMode mode)
    {
        sb.AppendLine("## Workflow");
        var isXml = profile.Kind == ModTemplateKind.Xml;
        var isHarmony = profile.Kind == ModTemplateKind.Harmony;
        var hasCode = !isXml;

        sb.Append("1. **Orient**: ");
        if (isXml)
        {
            sb.AppendLine(mode switch
            {
                AgentsToolMode.Cli => "Inspect vanilla defs and fields via `subcore def` (`search`, `get`, `fields`, `tree`).",
                AgentsToolMode.Both => "Inspect vanilla defs via `subcore_def` (`subcore def`: `search`, `get`, `fields`).",
                _ => "Inspect vanilla defs and fields via `subcore_def` (`search`, `get`, `fields`, `tree`).",
            });
        }
        else
        {
            var srcRule = mode switch
            {
                AgentsToolMode.Cli => "Query vanilla C# via `subcore src` (`type` outline first, then single-member `source`—never read/grep full decompiled files) and defs via `subcore def`.",
                AgentsToolMode.Both => "Query vanilla C# via `subcore_src` (`subcore src`: `type` outline first, then single-member `source`—never read/grep full decompiled files) and defs via `subcore_def` (`subcore def`).",
                _ => "Query vanilla C# via `subcore_src` (`type` outline first, then single-member `source`—never read/grep full decompiled files) and defs via `subcore_def`.",
            };
            if (isHarmony)
            {
                srcRule += mode switch
                {
                    AgentsToolMode.Cli => " Inspect target IL with `subcore harmony il` before writing transpilers.",
                    AgentsToolMode.Both => " Inspect target IL with `subcore_harmony(action=\"il\")` (`subcore harmony il`) before transpiling.",
                    _ => " Inspect target IL with `subcore_harmony(action=\"il\")` before transpiling.",
                };
            }

            sb.AppendLine(srcRule);
        }

        sb.Append("2. **Implement**: ");
        var editTargets = new List<string>();
        if (profile.HasDefs || isXml)
            editTargets.Add("`1.7/Defs`");
        if (profile.HasPatches || isXml)
            editTargets.Add("`1.7/Patches`");
        if (hasCode)
            editTargets.Add("`Source/`");
        var impl = $"Edit {string.Join(", ", editTargets)}.";
        if (isHarmony)
        {
            impl += mode switch
            {
                AgentsToolMode.Cli => " Scaffold patches via `subcore harmony patch-new`.",
                AgentsToolMode.Both => " Scaffold patches via `subcore_harmony(action=\"patch_new\")` (`subcore harmony patch-new`).",
                _ => " Scaffold patches via `subcore_harmony(action=\"patch_new\")`.",
            };
        }

        var syncItems = new List<string> { "`About/About.xml`" };
        if (profile.HasLoadFolders)
            syncItems.Add("`LoadFolders.xml`");
        if (profile.HasDocs)
            syncItems.Add("`docs/`");
        impl += $" Keep {string.Join(", ", syncItems)} in sync.";
        sb.AppendLine(impl);

        sb.Append("3. **Pre-Launch Gate**: ");
        sb.AppendLine(BuildGateStep(profile, mode));

        sb.Append("4. **Live Verify / Hot Reload**: ");
        sb.AppendLine(BuildLiveVerifyStep(profile, mode));

        sb.Append("5. **Specialist Subagents**: ");
        sb.AppendLine(BuildSubagentsStep(profile));
    }

    private static string BuildGateStep(ModRepoProfile profile, AgentsToolMode mode)
    {
        var isXml = profile.Kind == ModTemplateKind.Xml;
        var isHarmony = profile.Kind == ModTemplateKind.Harmony;
        var steps = new List<string>();

        if (mode == AgentsToolMode.Cli)
        {
            if (!isXml)
                steps.Add("`subcore build`");
            if (!isXml && profile.HasTests)
                steps.Add("`subcore test`");
            if (isHarmony)
                steps.Add("`subcore harmony check` & `subcore harmony conflicts`");
            if (profile.HasDefs || isXml)
                steps.Add("`subcore def check`");
            if (profile.HasPatches || isXml)
                steps.Add("`subcore patch test`");
            steps.Add("`subcore check`");

            var release = profile.HasDocs ? " Before release: `subcore lint` and `subcore docs --check`." : " Before release: `subcore lint`.";
            return $"Run {string.Join(", ", steps)}.{release}";
        }

        if (mode == AgentsToolMode.Both)
        {
            if (!isXml)
                steps.Add("`subcore_dev(action=\"build\")` (`subcore build`)");
            if (!isXml && profile.HasTests)
                steps.Add("`subcore_dev(action=\"test\")` (`subcore test`)");
            if (isHarmony)
                steps.Add("`subcore_harmony` `patch_check` & `conflicts` (`subcore harmony check/conflicts`)");
            if (profile.HasDefs || isXml)
                steps.Add("`subcore_def(action=\"check\")` (`subcore def check`)");
            if (profile.HasPatches || isXml)
                steps.Add("`subcore_verify(action=\"patch_test\")` (`subcore patch test`)");
            steps.Add("`subcore_dev(action=\"check\")` (`subcore check`)");

            var release = profile.HasDocs
                ? " Release: `subcore_verify` `lint` & `docs_check` (`subcore lint`, `subcore docs --check`)."
                : " Release: `subcore_verify(action=\"lint\")` (`subcore lint`).";
            return $"Run {string.Join(", ", steps)}.{release}";
        }

        if (!isXml)
            steps.Add("`subcore_dev(action=\"build\")`");
        if (!isXml && profile.HasTests)
            steps.Add("`subcore_dev(action=\"test\")`");
        if (isHarmony)
            steps.Add("`subcore_harmony(action=\"patch_check\")` & `conflicts`");
        if (profile.HasDefs || isXml)
            steps.Add("`subcore_def(action=\"check\")`");
        if (profile.HasPatches || isXml)
            steps.Add("`subcore_verify(action=\"patch_test\")`");
        steps.Add("`subcore_dev(action=\"check\")`");

        var mcpRelease = profile.HasDocs
            ? " Before release: `subcore_verify(action=\"lint\")` and `docs_check`."
            : " Before release: `subcore_verify(action=\"lint\")`.";
        return $"Run {string.Join(", ", steps)}.{mcpRelease}";
    }

    private static string BuildLiveVerifyStep(ModRepoProfile profile, AgentsToolMode mode)
    {
        var isHarmony = profile.Kind == ModTemplateKind.Harmony;
        var profileArg = string.IsNullOrWhiteSpace(profile.TestProfile) ? string.Empty : $", profile=\"{profile.TestProfile}\"";
        var cliProfile = string.IsNullOrWhiteSpace(profile.TestProfile) ? string.Empty : $" --profile {profile.TestProfile}";

        if (mode == AgentsToolMode.Cli)
        {
            var parts = new List<string>
            {
                $"Run `subcore deploy --launch{cliProfile}`",
                "read `subcore log` summary first",
                "hot-reload XML with `subcore link reload-xml` (or `subcore deploy --watch`)",
            };
            if (isHarmony)
                parts.Add("check live patches via `subcore harmony conflicts --runtime`");
            if (profile.HasScenarios)
                parts.Add("run `subcore scenario run Scenarios/<file>.yaml`");
            return string.Join("; ", parts) + ".";
        }

        if (mode == AgentsToolMode.Both)
        {
            var parts = new List<string>
            {
                $"Deploy via `subcore_dev(action=\"deploy\", launch=true{profileArg})` (`subcore deploy --launch{cliProfile}`)",
                "poll `subcore_status(op_id, wait_seconds=15)`",
                "read `subcore_log` (`subcore log`) summary first (pass `entry_id` only for stack traces)",
                "hot-reload XML via `subcore_link_act(action=\"reload_xml\")` (`subcore link reload-xml`) & inspect via `subcore_link_read`",
            };
            if (isHarmony)
                parts.Add("verify live patches via `subcore_harmony(action=\"conflicts\", runtime=true)`");
            if (profile.HasScenarios)
                parts.Add("run scenarios via `subcore_scenario` (`subcore scenario run`)");
            return string.Join("; ", parts) + ".";
        }

        var mcpParts = new List<string>
        {
            $"Deploy via `subcore_dev(action=\"deploy\", launch=true{profileArg})` and poll `subcore_status(op_id, wait_seconds=15)`",
            "read `subcore_log` summary first (pass `entry_id` only for stack traces)",
            "hot-reload XML live via `subcore_link_act(action=\"reload_xml\")` and inspect state via `subcore_link_read`",
        };
        if (isHarmony)
            mcpParts.Add("verify live patches via `subcore_harmony(action=\"conflicts\", runtime=true)`");
        if (profile.HasScenarios)
            mcpParts.Add("run `Scenarios/` via `subcore_scenario`");
        return string.Join("; ", mcpParts) + ".";
    }

    private static string BuildSubagentsStep(ModRepoProfile profile)
    {
        var navDesc = profile.Kind == ModTemplateKind.Harmony ? "vanilla C#/IL" : "C#/IL";
        return $"Use the role that fits, never a generic agent: `architect` (read-only design), `implementer` (code/XML), `designer` (UI/docs), `artist` (art), `navigator` ({navDesc}), `researcher` (defs), `reviewer` (read-only audit), `triager` (logs), `runner` (scenarios), `migrator` (diffs), `publisher` (release).";
    }

    private static void AppendModModelRoutingSection(
        StringBuilder sb,
        ModModelsConfig? modModels,
        ModelsConfig? globalModels,
        AgentsToolMode mode,
        int reservedBytes = 0,
        List<string>? warnings = null)
    {
        if (globalModels is null && modModels is null)
            return;

        var modConfig = modModels is null ? null : new ModConfig { Models = modModels };
        var resolved = ModelRoutingResolver.Resolve(new SubcoreConfig { Models = globalModels }, modConfig);
        if (!resolved.Enabled)
            return;

        var remaining = Math.Max(0, RemainingBudgetBytes(sb) - reservedBytes);
        var modOverrides = resolved.Roles.Where(r => r.Source == RoleBindingSource.Mod).ToList();
        var modOnly = modModels?.Enabled == true && globalModels?.Enabled != true;
        var notice = modOnly
            ? "\nModel routing: enabled in `subcore.json`; run each role on its set model, never your own (inspect with `subcore config roles show --mod .`; `architect` is strictly read-only)."
            : mode == AgentsToolMode.Cli
                ? "\nModel routing: enabled via global config; run each role on its set model, never your own (inspect with `subcore config roles show`; `architect` is strictly read-only)."
                : "\nModel routing: enabled via global config; run each role on its set model, never your own (inspect with `subcore_config(action=\"get\")`; `architect` is strictly read-only).";

        if (AgentsFileGenerator.Utf8NoBom.GetByteCount(notice) > remaining)
            notice = notice.Replace(UseSetModels, string.Empty, StringComparison.Ordinal);

        void AppendNoticeOrWarn(bool hadOverrides)
        {
            if (AgentsFileGenerator.Utf8NoBom.GetByteCount(notice) <= remaining)
            {
                sb.AppendLine(notice);
                if (hadOverrides)
                    warnings?.Add("AGENTS.md has no room to list this mod's model routing overrides.");
            }
            else
            {
                warnings?.Add("AGENTS.md has no room for this mod's model routing.");
            }
        }

        if (modOverrides.Count == 0)
        {
            AppendNoticeOrWarn(hadOverrides: false);
            return;
        }

        const string header = "\n## Model Routing\n- Overrides (`architect` strictly read-only): ";
        var headerBytes = AgentsFileGenerator.Utf8NoBom.GetByteCount(header);
        if (headerBytes >= remaining)
        {
            AppendNoticeOrWarn(hadOverrides: true);
            return;
        }

        var formatted = modOverrides.Select(FormatRoleOverride).ToList();
        var included = new List<string>(formatted.Count);
        var usedBytes = headerBytes;
        var overflowTarget = "subcore config roles show --mod .";

        for (var i = 0; i < formatted.Count; i++)
        {
            var item = formatted[i];
            var separator = included.Count == 0 ? string.Empty : ", ";
            var remainingCount = formatted.Count - (i + 1);
            var overflowSuffix = remainingCount > 0 ? $" (+{remainingCount} more; see {overflowTarget})" : string.Empty;
            var candidateBytes = AgentsFileGenerator.Utf8NoBom.GetByteCount(separator + item);
            var overflowBytes = AgentsFileGenerator.Utf8NoBom.GetByteCount(overflowSuffix);

            if (usedBytes + candidateBytes + overflowBytes <= remaining)
            {
                included.Add(item);
                usedBytes += candidateBytes;
            }
            else
            {
                break;
            }
        }

        if (included.Count == 0)
        {
            AppendNoticeOrWarn(hadOverrides: true);
            return;
        }

        var omitted = formatted.Count - included.Count;
        var line = header + string.Join(", ", included) + (omitted > 0 ? $" (+{omitted} more; see {overflowTarget})" : string.Empty);
        sb.AppendLine(line);
    }

    private static string? BuildModParallelLine(ModModelsConfig? modModels, ModelsConfig? globalModels)
    {
        if (modModels?.Parallel is not { } modParallel || (modParallel.Enabled is null && modParallel.MaxAgents is null))
            return null;

        return "\n" + ParallelWork.RepoLine(ParallelWork.Resolve(globalModels?.Parallel, modParallel));
    }

    // The global setting already reaches every host through its own rules, so a repo only states its own choice.
    private static bool AppendModParallelSection(StringBuilder sb, string? parallelLine)
    {
        if (parallelLine is null)
            return true;

        if (AgentsFileGenerator.Utf8NoBom.GetByteCount(parallelLine) <= RemainingBudgetBytes(sb))
        {
            sb.AppendLine(parallelLine);
            return true;
        }

        return false;
    }

    private static void AppendWorkspaceModelRoutingSection(
        StringBuilder sb,
        ModelsConfig? globalModels,
        AgentsToolMode mode,
        List<string>? warnings = null)
    {
        if (globalModels is null)
            return;

        var resolved = ModelRoutingResolver.Resolve(new SubcoreConfig { Models = globalModels });
        if (!resolved.Enabled)
            return;

        var inspectCmd = mode == AgentsToolMode.Cli
            ? "subcore config roles show"
            : "subcore_config(action=\"get\")";
        var notice = $"\nModel routing: enabled via global config; run each role on its set model, never your own (`architect` strictly read-only; inspect via `{inspectCmd}`).";
        if (AgentsFileGenerator.Utf8NoBom.GetByteCount(notice) > RemainingBudgetBytes(sb))
            notice = notice.Replace(UseSetModels, string.Empty, StringComparison.Ordinal);

        if (AgentsFileGenerator.Utf8NoBom.GetByteCount(notice) <= RemainingBudgetBytes(sb))
            sb.AppendLine(notice);
        else
            warnings?.Add("AGENTS.md has no room for the model routing note.");
    }

    private static int RemainingBudgetBytes(StringBuilder sb)
    {
        var currentBytes = AgentsFileGenerator.Utf8NoBom.GetByteCount(AgentsFileGenerator.NormalizeLf(sb.ToString()));
        var endMarkerBytes = AgentsFileGenerator.Utf8NoBom.GetByteCount(AgentsFileGenerator.EndMarker + "\n");
        // Strictly < MaxManagedUtf8Bytes (i.e. <= MaxManagedUtf8Bytes - 1), plus 1 byte for AppendLine's trailing '\n' before EndMarker.
        return Math.Max(0, AgentsFileGenerator.MaxManagedUtf8Bytes - 1 - currentBytes - endMarkerBytes - 1);
    }

    private static string FormatRoleOverride(ResolvedRoleBinding binding)
    {
        var ro = binding.ReadOnly ? "[ro]" : string.Empty;
        var target = FormatModelTarget(binding.Target);
        var fb = binding.Fallback is null ? string.Empty : $", fb={FormatModelTarget(binding.Fallback)}";
        return $"`{binding.Role}{ro}={target}{fb}`";
    }

    private static string FormatModelTarget(ResolvedModelTarget? target)
    {
        if (target is null)
            return "inherit";

        var basePart = !string.IsNullOrWhiteSpace(target.Provider) && !string.IsNullOrWhiteSpace(target.Model)
            ? $"{target.Provider}/{target.Model}"
            : !string.IsNullOrWhiteSpace(target.Model)
                ? target.Model
                : !string.IsNullOrWhiteSpace(target.Provider)
                    ? target.Provider
                    : target.Tier ?? "inherit";

        var tierPart = !string.IsNullOrWhiteSpace(target.Tier)
            && (!string.IsNullOrWhiteSpace(target.Provider) || !string.IsNullOrWhiteSpace(target.Model))
                ? $"|{target.Tier}"
                : string.Empty;

        var effortPart = !string.IsNullOrWhiteSpace(target.Effort) ? $"({target.Effort})" : string.Empty;
        return basePart + tierPart + effortPart;
    }

    private static string BuildCliFallbackLine(ModRepoProfile profile) => profile.Kind switch
    {
        ModTemplateKind.Harmony => "CLI fallback: `subcore build`, `subcore harmony check`, `subcore check`, `subcore deploy --launch`, `subcore log`, `subcore lint`.",
        ModTemplateKind.CSharp => "CLI fallback: `subcore build`, `subcore check`, `subcore deploy --launch`, `subcore log`, `subcore lint`.",
        _ => "CLI fallback: `subcore def check`, `subcore patch test`, `subcore check`, `subcore deploy --launch`, `subcore log`, `subcore lint`.",
    };
}
