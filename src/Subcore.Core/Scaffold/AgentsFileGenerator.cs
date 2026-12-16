using System.Text;
using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Configuration;
using Subcore.Core.Mods;

namespace Subcore.Core.Scaffold;

public static class AgentsFileGenerator
{
    public const string StartMarker = "<!-- subcore:agents:start -->";
    public const string EndMarker = "<!-- subcore:agents:end -->";
    public const int MaxManagedUtf8Bytes = 3200;

    public static readonly IReadOnlyList<AgentsHostShim> DefaultShims = [AgentsHostShim.Claude];

    private const string SimpleShimContent = "@AGENTS.md\n";
    private const string CursorShimContent =
        """
        ---
        description: RimWorld 1.7 modding workflow and repo rules
        alwaysApply: true
        ---
        Follow `@AGENTS.md` for this repository's RimWorld 1.7 modding workflow and rules.
        """;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private static readonly string[] SkippedSourceFolders = ["bin", "obj", "artifacts"];

    public static bool TryParseMode(string? raw, out AgentsToolMode mode, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            mode = AgentsToolMode.Mcp;
            return true;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "mcp":
                mode = AgentsToolMode.Mcp;
                return true;
            case "cli":
                mode = AgentsToolMode.Cli;
                return true;
            case "both":
                mode = AgentsToolMode.Both;
                return true;
            default:
                mode = AgentsToolMode.Mcp;
                error = $"Unknown mode '{raw}'. Expected: mcp, cli, both.";
                return false;
        }
    }

    public static AgentsToolMode DetectExistingMode(string agentsPath)
    {
        if (string.IsNullOrWhiteSpace(agentsPath) || !File.Exists(agentsPath))
            return AgentsToolMode.Mcp;

        string content;
        try
        {
            content = NormalizeLf(File.ReadAllText(agentsPath));
        }
        catch (IOException)
        {
            return AgentsToolMode.Mcp;
        }
        catch (UnauthorizedAccessException)
        {
            return AgentsToolMode.Mcp;
        }

        var startIdx = content.IndexOf(StartMarker, StringComparison.Ordinal);
        var endIdx = startIdx >= 0 ? content.IndexOf(EndMarker, startIdx, StringComparison.Ordinal) : -1;
        var block = startIdx >= 0 && endIdx > startIdx
            ? content.Substring(startIdx, endIdx + EndMarker.Length - startIdx)
            : content;

        if (block.Contains("(`subcore ", StringComparison.Ordinal) ||
            block.Contains(" / `subcore ", StringComparison.Ordinal))
            return AgentsToolMode.Both;

        if (block.Contains("subcore_dev", StringComparison.Ordinal) ||
            block.Contains("subcore_def", StringComparison.Ordinal) ||
            block.Contains("subcore_src", StringComparison.Ordinal))
            return AgentsToolMode.Mcp;

        if (block.Contains("`subcore ", StringComparison.Ordinal))
            return AgentsToolMode.Cli;

        return AgentsToolMode.Mcp;
    }

    public static bool TryParseShims(string? raw, out IReadOnlyList<AgentsHostShim> shims, out string? error)
    {
        error = null;
        if (raw is null)
        {
            shims = DefaultShims;
            return true;
        }

        var trimmed = raw.Trim();
        if (trimmed.Length == 0 || trimmed.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            shims = [];
            return true;
        }

        var list = new List<AgentsHostShim>();
        foreach (var part in trimmed.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            AgentsHostShim parsed;
            switch (part.ToLowerInvariant())
            {
                case "claude":
                    parsed = AgentsHostShim.Claude;
                    break;
                case "gemini":
                    parsed = AgentsHostShim.Gemini;
                    break;
                case "cursor":
                    parsed = AgentsHostShim.Cursor;
                    break;
                case "none":
                    continue;
                default:
                    shims = [];
                    error = $"Unknown shim '{part}'. Expected comma-separated values from: claude, gemini, cursor, none.";
                    return false;
            }

            if (!list.Contains(parsed))
                list.Add(parsed);
        }

        shims = list;
        return true;
    }

    public static string ShimRelativePath(AgentsHostShim shim) => shim switch
    {
        AgentsHostShim.Claude => "CLAUDE.md",
        AgentsHostShim.Gemini => "GEMINI.md",
        AgentsHostShim.Cursor => ".cursor/rules/subcore.mdc",
        _ => throw new ArgumentOutOfRangeException(nameof(shim), shim, "Unsupported host shim."),
    };

    public static string ExpectedShimContent(AgentsHostShim shim) => shim switch
    {
        AgentsHostShim.Claude => SimpleShimContent,
        AgentsHostShim.Gemini => SimpleShimContent,
        AgentsHostShim.Cursor => CursorShimContent.Replace("\r\n", "\n") + "\n",
        _ => throw new ArgumentOutOfRangeException(nameof(shim), shim, "Unsupported host shim."),
    };

    public static AgentsActionResult Init(AgentsRequest request) => ExecuteWrite("init", request);

    public static AgentsActionResult Sync(AgentsRequest request) => ExecuteWrite("sync", request);

    public static AgentsActionResult Check(AgentsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var targetDir = NormalizeDir(request.TargetDir);
        var agentsPath = Path.Combine(targetDir, "AGENTS.md");
        var requestedShims = request.Shims ?? DefaultShims;

        if (!TryBuildManagedBlock(request, targetDir, out var managedBlock, out var packageId, out var kind, out var buildWarnings, out var buildError))
            return Fail("check", targetDir, request, agentsPath, buildError!);

        var managedBytes = Utf8NoBom.GetByteCount(managedBlock + "\n");
        var reasons = new List<string>();
        var warnings = new List<string>(buildWarnings);
        string? diffSummary = null;
        AgentsCheckStatus status;
        int totalBytes = 0;

        if (!File.Exists(agentsPath))
        {
            status = AgentsCheckStatus.Missing;
            reasons.Add("AGENTS.md is missing.");
        }
        else
        {
            var existingRaw = NormalizeLf(File.ReadAllText(agentsPath));
            totalBytes = Utf8NoBom.GetByteCount(existingRaw);

            var startIdx = existingRaw.IndexOf(StartMarker, StringComparison.Ordinal);
            var lastStartIdx = existingRaw.LastIndexOf(StartMarker, StringComparison.Ordinal);
            var endIdx = existingRaw.IndexOf(EndMarker, StringComparison.Ordinal);
            var lastEndIdx = existingRaw.LastIndexOf(EndMarker, StringComparison.Ordinal);

            if (startIdx < 0 && endIdx < 0)
            {
                status = AgentsCheckStatus.Drifted;
                reasons.Add("AGENTS.md does not contain Subcore managed markers.");
            }
            else if (startIdx < 0 || endIdx < 0 || endIdx < startIdx || startIdx != lastStartIdx || endIdx != lastEndIdx)
            {
                status = AgentsCheckStatus.Drifted;
                reasons.Add("AGENTS.md has malformed or duplicate Subcore managed markers.");
            }
            else
            {
                var currentBlock = existingRaw.Substring(startIdx, endIdx + EndMarker.Length - startIdx);
                if (string.Equals(currentBlock, managedBlock, StringComparison.Ordinal))
                {
                    status = AgentsCheckStatus.UpToDate;
                }
                else
                {
                    status = AgentsCheckStatus.Drifted;
                    diffSummary = BuildDiffSummary(currentBlock, managedBlock);
                    reasons.Add("AGENTS.md managed block is out of sync with repository metadata.");
                }
            }
        }

        var shimResults = new List<AgentsShimResult>(requestedShims.Count);
        foreach (var shim in requestedShims)
        {
            var relPath = ShimRelativePath(shim);
            var fullPath = Path.Combine(targetDir, relPath);
            var expected = ExpectedShimContent(shim);

            if (!File.Exists(fullPath))
            {
                shimResults.Add(new AgentsShimResult(shim, relPath, AgentsShimStatus.Missing, "Shim file is missing."));
                reasons.Add($"Missing host shim '{relPath}'.");
                if (status == AgentsCheckStatus.UpToDate)
                    status = AgentsCheckStatus.Drifted;
            }
            else
            {
                var actual = NormalizeLf(File.ReadAllText(fullPath));
                if (string.Equals(actual, expected, StringComparison.Ordinal))
                {
                    shimResults.Add(new AgentsShimResult(shim, relPath, AgentsShimStatus.UpToDate));
                }
                else
                {
                    var referencesAgents = actual.Contains("AGENTS.md", StringComparison.Ordinal);
                    var note = referencesAgents
                        ? $"Custom '{relPath}' preserved (references AGENTS.md)."
                        : $"Custom '{relPath}' preserved (does not reference AGENTS.md; add @AGENTS.md or use --overwrite).";
                    shimResults.Add(new AgentsShimResult(shim, relPath, AgentsShimStatus.CustomPreserved, note));
                    if (!referencesAgents)
                        warnings.Add(note);
                }
            }
        }

        if (managedBytes > MaxManagedUtf8Bytes)
            warnings.Add($"Managed AGENTS.md block is {managedBytes} bytes (exceeds {MaxManagedUtf8Bytes}-byte budget).");

        var ok = status == AgentsCheckStatus.UpToDate && reasons.Count == 0;
        return new AgentsActionResult(
            Ok: ok,
            Operation: "check",
            TargetDir: targetDir,
            Workspace: request.Workspace,
            Mode: request.Mode,
            Status: status,
            Changed: false,
            AgentsPath: agentsPath,
            ManagedByteCount: managedBytes,
            TotalByteCount: totalBytes,
            PackageId: packageId,
            Kind: kind,
            Shims: shimResults,
            Reasons: reasons,
            Warnings: warnings,
            DiffSummary: diffSummary,
            Error: null);
    }

    public static AllAgentsResult SyncAll(
        string projectsDir,
        IReadOnlyList<string>? ignoreProjects = null,
        AgentsToolMode mode = AgentsToolMode.Mcp,
        IReadOnlyList<AgentsHostShim>? shims = null,
        bool includeWorkspace = false,
        bool overwrite = false,
        bool t3 = false,
        ModelsConfig? globalModels = null) =>
        RunAll("sync", projectsDir, ignoreProjects, mode, shims, includeWorkspace, overwrite, t3, globalModels);

    public static AllAgentsResult CheckAll(
        string projectsDir,
        IReadOnlyList<string>? ignoreProjects = null,
        AgentsToolMode mode = AgentsToolMode.Mcp,
        IReadOnlyList<AgentsHostShim>? shims = null,
        bool includeWorkspace = false,
        ModelsConfig? globalModels = null) =>
        RunAll("check", projectsDir, ignoreProjects, mode, shims, includeWorkspace, overwrite: false, t3: false, globalModels);

    public static ModRepoProfile InspectMod(string modRoot)
    {
        if (!TryInspectMod(modRoot, out var profile, out var error))
            throw new SubcoreException(error!);
        return profile!;
    }

    public static WorkspaceProfile InspectWorkspace(string workspaceRoot, IReadOnlyList<string>? ignoreProjects = null)
    {
        var root = NormalizeDir(workspaceRoot);
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
            throw new SubcoreException($"Workspace directory '{workspaceRoot}' does not exist.");

        var ignoreSet = new HashSet<string>(ignoreProjects ?? [], StringComparer.OrdinalIgnoreCase);
        var mods = new List<ModRepoProfile>();
        var ignored = new List<string>();

        foreach (var dir in Directory.GetDirectories(root).OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase))
        {
            var name = Path.GetFileName(dir);
            if (name.StartsWith('.'))
                continue;

            if (!ModRepo.IsRepo(dir))
                continue;

            if (ignoreSet.Contains(name))
            {
                ignored.Add(name);
                continue;
            }

            if (TryInspectMod(dir, out var modProfile, out _))
                mods.Add(modProfile!);
        }

        var workspaceName = Path.GetFileName(root);
        if (string.IsNullOrWhiteSpace(workspaceName))
            workspaceName = "RimWorld Mod Workspace";

        return new WorkspaceProfile(root, workspaceName, mods, ignored);
    }

    public static string RenderManagedBlock(
        ModRepoProfile profile,
        AgentsToolMode mode = AgentsToolMode.Mcp,
        ModelsConfig? globalModels = null) =>
        RenderManagedBlock(profile, mode, globalModels, warnings: null);

    private static string RenderManagedBlock(
        ModRepoProfile profile,
        AgentsToolMode mode,
        ModelsConfig? globalModels,
        List<string>? warnings)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var sb = new StringBuilder();
        sb.AppendLine(StartMarker);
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
        var parallelBytes = parallelLine is null ? 0 : Utf8NoBom.GetByteCount(parallelLine);
        var reservedForParallel = parallelLine is not null && parallelBytes <= RemainingBudgetBytes(sb)
            ? parallelBytes + 1
            : 0;

        AppendModModelRoutingSection(sb, profile.ModModels, globalModels, mode, reservedForParallel, warnings);
        if (!AppendModParallelSection(sb, parallelLine))
            warnings?.Add("AGENTS.md has no room for this mod's parallel work setting.");

        sb.Append(EndMarker);
        return NormalizeLf(sb.ToString());
    }

    public static string RenderWorkspaceManagedBlock(
        WorkspaceProfile profile,
        AgentsToolMode mode = AgentsToolMode.Mcp,
        ModelsConfig? globalModels = null) =>
        RenderWorkspaceManagedBlock(profile, mode, globalModels, warnings: null);

    private static string RenderWorkspaceManagedBlock(
        WorkspaceProfile profile,
        AgentsToolMode mode,
        ModelsConfig? globalModels,
        List<string>? warnings)
    {
        ArgumentNullException.ThrowIfNull(profile);

        var sb = new StringBuilder();
        sb.AppendLine(StartMarker);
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

        sb.Append(EndMarker);
        return NormalizeLf(sb.ToString());
    }

    public static string FormatReport(AgentsActionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(result.Error))
        {
            sb.AppendLine($"subcore agents {result.Operation} failed: {result.Error}");
            return sb.ToString().TrimEnd();
        }

        var label = result.Workspace ? "workspace" : (result.PackageId ?? Path.GetFileName(result.TargetDir));
        var state = result.Operation == "check"
            ? result.Status.ToString().ToLowerInvariant()
            : result.Changed ? "updated" : "up_to_date";

        sb.AppendLine($"{(result.Ok ? "OK" : "FAIL")} agents {result.Operation} [{label}] ({state}, {result.ManagedByteCount} B managed, mode={result.Mode.ToString().ToLowerInvariant()})");
        sb.AppendLine($"  AGENTS.md: {result.AgentsPath}");

        foreach (var shim in result.Shims)
        {
            var note = string.IsNullOrEmpty(shim.Note) ? string.Empty : $" - {shim.Note}";
            sb.AppendLine($"  shim {shim.RelativePath}: {shim.Status.ToString().ToLowerInvariant()}{note}");
        }

        foreach (var reason in result.Reasons)
            sb.AppendLine($"  reason: {reason}");

        if (!string.IsNullOrEmpty(result.DiffSummary))
        {
            sb.AppendLine("  diff:");
            foreach (var line in result.DiffSummary.Split('\n'))
                sb.AppendLine($"    {line}");
        }

        foreach (var warning in result.Warnings)
            sb.AppendLine($"  warning: {warning}");

        return sb.ToString().TrimEnd();
    }

    public static string FormatAllReport(AllAgentsResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var sb = new StringBuilder();
        if (!string.IsNullOrEmpty(result.Error))
        {
            sb.AppendLine($"subcore agents {result.Operation} --all failed: {result.Error}");
            return sb.ToString().TrimEnd();
        }

        sb.AppendLine($"{(result.Ok ? "OK" : "FAIL")} agents {result.Operation} --all: {result.ModsProcessed} mods ({result.ModsChanged} changed, {result.ModsFailed} failed)");
        if (result.WorkspaceResult is not null)
            sb.AppendLine(FormatReport(result.WorkspaceResult));

        foreach (var mod in result.Mods)
            sb.AppendLine(FormatReport(mod));

        return sb.ToString().TrimEnd();
    }

    private static AgentsActionResult ExecuteWrite(string operation, AgentsRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var targetDir = NormalizeDir(request.TargetDir);
        var agentsPath = Path.Combine(targetDir, "AGENTS.md");
        var requestedShims = request.Shims ?? DefaultShims;

        if (!TryBuildManagedBlock(request, targetDir, out var managedBlock, out var packageId, out var kind, out var buildWarnings, out var buildError))
            return Fail(operation, targetDir, request, agentsPath, buildError!);

        string? existingContent = File.Exists(agentsPath) ? NormalizeLf(File.ReadAllText(agentsPath)) : null;
        var merged = MergeManagedContent(existingContent, managedBlock, request.Overwrite, out var mergeError);
        if (mergeError is not null)
            return Fail(operation, targetDir, request, agentsPath, mergeError);

        if (request.T3)
        {
            try
            {
                T3PresetGenerator.ValidateOrPlan(targetDir, overwrite: request.Overwrite);
            }
            catch (SubcoreException ex)
            {
                return Fail(operation, targetDir, request, agentsPath, ex.Message);
            }
        }

        var agentsChanged = !string.Equals(existingContent, merged, StringComparison.Ordinal);
        if (agentsChanged)
            WriteFileAtomic(agentsPath, merged);

        var warnings = new List<string>(buildWarnings);
        var shimResults = new List<AgentsShimResult>(requestedShims.Count);
        var anyShimChanged = false;

        foreach (var shim in requestedShims)
        {
            var relPath = ShimRelativePath(shim);
            var fullPath = Path.Combine(targetDir, relPath);
            var expected = ExpectedShimContent(shim);

            if (!File.Exists(fullPath))
            {
                WriteFileAtomic(fullPath, expected);
                shimResults.Add(new AgentsShimResult(shim, relPath, AgentsShimStatus.Created));
                anyShimChanged = true;
            }
            else
            {
                var actual = NormalizeLf(File.ReadAllText(fullPath));
                if (string.Equals(actual, expected, StringComparison.Ordinal))
                {
                    shimResults.Add(new AgentsShimResult(shim, relPath, AgentsShimStatus.UpToDate));
                }
                else if (request.Overwrite)
                {
                    WriteFileAtomic(fullPath, expected);
                    shimResults.Add(new AgentsShimResult(shim, relPath, AgentsShimStatus.Updated, "Replaced existing file (--overwrite)."));
                    anyShimChanged = true;
                }
                else
                {
                    var note = $"Preserved custom '{relPath}' (use --overwrite to replace with shim).";
                    shimResults.Add(new AgentsShimResult(shim, relPath, AgentsShimStatus.CustomPreserved, note));
                    warnings.Add(note);
                }
            }
        }

        var t3Changed = false;
        if (request.T3)
        {
            try
            {
                t3Changed = T3PresetGenerator.Apply(targetDir, overwrite: request.Overwrite).Changed;
            }
            catch (SubcoreException ex)
            {
                return Fail(operation, targetDir, request, agentsPath, ex.Message);
            }
        }

        var managedBytes = Utf8NoBom.GetByteCount(managedBlock + "\n");
        var totalBytes = Utf8NoBom.GetByteCount(merged);
        if (managedBytes > MaxManagedUtf8Bytes)
            warnings.Add($"Managed AGENTS.md block is {managedBytes} bytes (exceeds {MaxManagedUtf8Bytes}-byte budget).");

        return new AgentsActionResult(
            Ok: true,
            Operation: operation,
            TargetDir: targetDir,
            Workspace: request.Workspace,
            Mode: request.Mode,
            Status: AgentsCheckStatus.UpToDate,
            Changed: agentsChanged || anyShimChanged || t3Changed,
            AgentsPath: agentsPath,
            ManagedByteCount: managedBytes,
            TotalByteCount: totalBytes,
            PackageId: packageId,
            Kind: kind,
            Shims: shimResults,
            Reasons: [],
            Warnings: warnings,
            DiffSummary: null,
            Error: null);
    }

    private static AllAgentsResult RunAll(
        string operation,
        string projectsDir,
        IReadOnlyList<string>? ignoreProjects,
        AgentsToolMode mode,
        IReadOnlyList<AgentsHostShim>? shims,
        bool includeWorkspace,
        bool overwrite,
        bool t3,
        ModelsConfig? globalModels)
    {
        var root = NormalizeDir(projectsDir);
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
        {
            return new AllAgentsResult(
                Ok: false,
                Operation: operation,
                ProjectsDir: root,
                ModsProcessed: 0,
                ModsChanged: 0,
                ModsFailed: 0,
                Mods: [],
                WorkspaceResult: null,
                Error: $"Projects directory '{projectsDir}' does not exist.");
        }

        var discovered = ProjectMods.Find(root, ignoreProjects ?? []);
        var results = new List<AgentsActionResult>();

        foreach (var entry in discovered.Mods)
        {
            var req = new AgentsRequest(
                TargetDir: entry.Folder,
                Mode: mode,
                Shims: shims,
                Workspace: false,
                Overwrite: overwrite,
                T3: t3,
                GlobalModels: globalModels);

            var res = operation == "check" ? Check(req) : Sync(req);
            results.Add(res);
        }

        AgentsActionResult? workspaceResult = null;
        if (includeWorkspace)
        {
            var wsReq = new AgentsRequest(
                TargetDir: root,
                Mode: mode,
                Shims: shims,
                Workspace: true,
                Overwrite: overwrite,
                IgnoreProjects: ignoreProjects,
                T3: t3,
                GlobalModels: globalModels);

            workspaceResult = operation == "check" ? Check(wsReq) : Sync(wsReq);
        }

        var modsFailed = results.Count(r => !r.Ok);
        var modsChanged = results.Count(r => r.Changed);
        var ok = modsFailed == 0 && (workspaceResult is null || workspaceResult.Ok);

        return new AllAgentsResult(
            Ok: ok,
            Operation: operation,
            ProjectsDir: root,
            ModsProcessed: results.Count,
            ModsChanged: modsChanged,
            ModsFailed: modsFailed,
            Mods: results,
            WorkspaceResult: workspaceResult,
            Error: null);
    }

    private static bool TryBuildManagedBlock(
        AgentsRequest request,
        string targetDir,
        out string managedBlock,
        out string? packageId,
        out string? kind,
        out List<string> warnings,
        out string? error)
    {
        managedBlock = string.Empty;
        packageId = null;
        kind = null;
        warnings = [];
        error = null;

        try
        {
            if (request.Workspace)
            {
                if (string.IsNullOrEmpty(targetDir) || !Directory.Exists(targetDir))
                {
                    error = $"Workspace directory '{request.TargetDir}' does not exist.";
                    return false;
                }

                var ws = InspectWorkspace(targetDir, request.IgnoreProjects);
                managedBlock = RenderWorkspaceManagedBlock(ws, request.Mode, request.GlobalModels, warnings);
                kind = "workspace";
                return true;
            }

            if (!TryInspectMod(targetDir, out var profile, out error))
                return false;

            managedBlock = RenderManagedBlock(profile!, request.Mode, request.GlobalModels, warnings);
            packageId = profile!.PackageId;
            kind = profile.Kind.ToString().ToLowerInvariant();
            return true;
        }
        catch (SubcoreException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    private static bool TryInspectMod(string modRoot, out ModRepoProfile? profile, out string? error)
    {
        profile = null;
        error = null;

        var root = NormalizeDir(modRoot);
        var aboutPath = Path.Combine(root, "About", "About.xml");
        if (string.IsNullOrEmpty(root) || !Directory.Exists(root) || !File.Exists(aboutPath))
        {
            error = $"Folder '{root}' is not a RimWorld mod repo (missing About/About.xml).";
            return false;
        }

        XDocument aboutDoc;
        try
        {
            aboutDoc = XDocument.Load(aboutPath);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            error = $"Could not read {aboutPath}: {ex.Message}";
            return false;
        }

        var aboutRoot = aboutDoc.Root;
        if (aboutRoot is null)
        {
            error = $"{aboutPath} is empty.";
            return false;
        }

        var packageId = ElementText(aboutRoot, "packageId");
        if (string.IsNullOrWhiteSpace(packageId))
        {
            error = $"{aboutPath} has no packageId.";
            return false;
        }

        var name = ElementText(aboutRoot, "name") ?? packageId;
        var author = ElementText(aboutRoot, "author");
        var supportedVersions = ReadListValues(aboutRoot, "supportedVersions");
        var deps = ReadDependencies(aboutRoot);

        var loadFoldersPath = Directory.GetFiles(root)
            .FirstOrDefault(f => Path.GetFileName(f).Equals("LoadFolders.xml", StringComparison.OrdinalIgnoreCase));
        var hasLoadFolders = loadFoldersPath is not null;
        var loadFoldersV17 = hasLoadFolders ? ReadLoadFoldersV17(loadFoldersPath!) : [];

        var sourceDir = Path.Combine(root, "Source");
        var csprojFullPaths = Directory.Exists(sourceDir)
            ? FindProjects(sourceDir).OrderBy(p => p, StringComparer.Ordinal).ToList()
            : [];

        var csprojRelPaths = new List<string>(csprojFullPaths.Count);
        var assemblyNames = new List<string>(csprojFullPaths.Count);
        var hasHarmonyRef = deps.Any(d => d.Equals(ModScaffoldGenerator.HarmonyPackageId, StringComparison.OrdinalIgnoreCase));

        foreach (var csproj in csprojFullPaths)
        {
            var rel = Path.GetRelativePath(root, csproj).Replace('\\', '/');
            csprojRelPaths.Add(rel);
            InspectCsproj(csproj, out var asmName, out var refsHarmony);
            assemblyNames.Add(asmName);
            if (refsHarmony)
                hasHarmonyRef = true;
        }

        var hasCSharp = csprojRelPaths.Count > 0;
        var kind = hasHarmonyRef && hasCSharp
            ? ModTemplateKind.Harmony
            : hasCSharp
                ? ModTemplateKind.CSharp
                : ModTemplateKind.Xml;

        var hasDefs = Directory.Exists(Path.Combine(root, "1.7", "Defs")) || Directory.Exists(Path.Combine(root, "Defs"));
        var hasPatches = Directory.Exists(Path.Combine(root, "1.7", "Patches")) || Directory.Exists(Path.Combine(root, "Patches"));
        var hasScenarios = Directory.Exists(Path.Combine(root, "Scenarios"));
        var hasDocs = Directory.Exists(Path.Combine(root, "docs"));
        var testsDir = Path.Combine(root, "Tests");
        var hasTests = Directory.Exists(testsDir) && FindProjects(testsDir).Any();

        var subcoreJsonPath = Path.Combine(root, ModConfig.FileName);
        var hasSubcoreJson = File.Exists(subcoreJsonPath);
        ModConfig? modConfig = null;
        if (hasSubcoreJson)
        {
            try
            {
                modConfig = ConfigFile.Load<ModConfig>(subcoreJsonPath);
            }
            catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
            {
                error = ex.Message;
                return false;
            }
        }

        profile = new ModRepoProfile(
            Root: root,
            FolderName: Path.GetFileName(root),
            PackageId: packageId,
            Name: name,
            Author: author,
            SupportedVersions: supportedVersions,
            Dependencies: deps,
            Kind: kind,
            HasLoadFolders: hasLoadFolders,
            LoadFoldersV17: loadFoldersV17,
            CsprojPaths: csprojRelPaths,
            AssemblyNames: assemblyNames,
            HasDefs: hasDefs,
            HasPatches: hasPatches,
            HasScenarios: hasScenarios,
            HasDocs: hasDocs,
            HasTests: hasTests,
            HasSubcoreJson: hasSubcoreJson,
            DocsSlug: modConfig?.DocsSlug,
            TestProfile: modConfig?.TestProfile,
            ModModels: modConfig?.Models);
        return true;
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

    // Left out of the routing note when a repo's AGENTS.md is nearly full; the server instructions say it too.
    private const string UseSetModels = "; run each role on its set model, never your own";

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

        if (Utf8NoBom.GetByteCount(notice) > remaining)
            notice = notice.Replace(UseSetModels, string.Empty, StringComparison.Ordinal);

        void AppendNoticeOrWarn(bool hadOverrides)
        {
            if (Utf8NoBom.GetByteCount(notice) <= remaining)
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
        var headerBytes = Utf8NoBom.GetByteCount(header);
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
            var candidateBytes = Utf8NoBom.GetByteCount(separator + item);
            var overflowBytes = Utf8NoBom.GetByteCount(overflowSuffix);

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

        if (Utf8NoBom.GetByteCount(parallelLine) <= RemainingBudgetBytes(sb))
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
        if (Utf8NoBom.GetByteCount(notice) > RemainingBudgetBytes(sb))
            notice = notice.Replace(UseSetModels, string.Empty, StringComparison.Ordinal);

        if (Utf8NoBom.GetByteCount(notice) <= RemainingBudgetBytes(sb))
            sb.AppendLine(notice);
        else
            warnings?.Add("AGENTS.md has no room for the model routing note.");
    }

    private static int RemainingBudgetBytes(StringBuilder sb)
    {
        var currentBytes = Utf8NoBom.GetByteCount(NormalizeLf(sb.ToString()));
        var endMarkerBytes = Utf8NoBom.GetByteCount(EndMarker + "\n");
        // Strictly < MaxManagedUtf8Bytes (i.e. <= MaxManagedUtf8Bytes - 1), plus 1 byte for AppendLine's trailing '\n' before EndMarker.
        return Math.Max(0, MaxManagedUtf8Bytes - 1 - currentBytes - endMarkerBytes - 1);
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

    internal static string MergeManagedContent(
        string? existingContent,
        string managedBlock,
        bool overwrite,
        out string? error)
    {
        error = null;
        var normalizedBlock = NormalizeLf(managedBlock).TrimEnd('\n');

        if (overwrite || existingContent is null)
            return normalizedBlock + "\n";

        var normalizedExisting = NormalizeLf(existingContent);
        if (string.IsNullOrWhiteSpace(normalizedExisting))
            return normalizedBlock + "\n";

        var startIdx = normalizedExisting.IndexOf(StartMarker, StringComparison.Ordinal);
        var lastStartIdx = normalizedExisting.LastIndexOf(StartMarker, StringComparison.Ordinal);
        var endIdx = normalizedExisting.IndexOf(EndMarker, StringComparison.Ordinal);
        var lastEndIdx = normalizedExisting.LastIndexOf(EndMarker, StringComparison.Ordinal);

        if ((startIdx >= 0) != (endIdx >= 0)
            || (startIdx >= 0 && endIdx < startIdx)
            || startIdx != lastStartIdx
            || endIdx != lastEndIdx)
        {
            error = "AGENTS.md has malformed or duplicate Subcore managed markers; fix markers or run with --overwrite.";
            return normalizedExisting;
        }

        if (startIdx >= 0)
        {
            var before = normalizedExisting[..startIdx];
            var after = normalizedExisting[(endIdx + EndMarker.Length)..];
            var combined = before + normalizedBlock + after;
            return combined.EndsWith('\n') ? combined : combined + "\n";
        }

        var trimmedBody = normalizedExisting.TrimStart('\n');
        var prepended = normalizedBlock + "\n\n" + trimmedBody;
        return prepended.EndsWith('\n') ? prepended : prepended + "\n";
    }

    private static string BuildDiffSummary(string currentBlock, string expectedBlock)
    {
        var currentLines = NormalizeLf(currentBlock).Split('\n');
        var expectedLines = NormalizeLf(expectedBlock).Split('\n');
        var currentSet = new HashSet<string>(currentLines, StringComparer.Ordinal);
        var expectedSet = new HashSet<string>(expectedLines, StringComparer.Ordinal);

        var removed = currentLines.Where(l => !expectedSet.Contains(l)).Take(4).ToList();
        var added = expectedLines.Where(l => !currentSet.Contains(l)).Take(4).ToList();

        var sb = new StringBuilder();
        var curBytes = Utf8NoBom.GetByteCount(currentBlock);
        var expBytes = Utf8NoBom.GetByteCount(expectedBlock);
        sb.AppendLine($"managed bytes: actual={curBytes}, expected={expBytes}");
        foreach (var line in removed)
            sb.AppendLine($"- {line}");
        foreach (var line in added)
            sb.AppendLine($"+ {line}");

        return sb.ToString().TrimEnd();
    }

    private static void InspectCsproj(string csprojPath, out string assemblyName, out bool referencesHarmony)
    {
        assemblyName = Path.GetFileNameWithoutExtension(csprojPath);
        referencesHarmony = false;

        try
        {
            var doc = XDocument.Load(csprojPath);
            var root = doc.Root;
            if (root is null)
                return;

            var asmEl = root.Descendants()
                .FirstOrDefault(e => e.Name.LocalName.Equals("AssemblyName", StringComparison.OrdinalIgnoreCase));
            if (asmEl is not null && !string.IsNullOrWhiteSpace(asmEl.Value))
                assemblyName = asmEl.Value.Trim();

            referencesHarmony = root.Descendants().Any(e =>
            {
                var local = e.Name.LocalName;
                if (local.Equals("PackageReference", StringComparison.OrdinalIgnoreCase)
                    || local.Equals("Reference", StringComparison.OrdinalIgnoreCase))
                {
                    var include = e.Attribute("Include")?.Value ?? string.Empty;
                    var hintPath = e.Attribute("HintPath")?.Value
                        ?? e.Elements().FirstOrDefault(c => c.Name.LocalName.Equals("HintPath", StringComparison.OrdinalIgnoreCase))?.Value
                        ?? string.Empty;

                    return ContainsHarmonyToken(include) || ContainsHarmonyToken(hintPath);
                }

                return false;
            });
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
        }
    }

    private static bool ContainsHarmonyToken(string value) =>
        value.Contains("Lib.Harmony", StringComparison.OrdinalIgnoreCase)
        || value.Contains("0Harmony", StringComparison.OrdinalIgnoreCase);

    private static IReadOnlyList<string> ReadLoadFoldersV17(string loadFoldersPath)
    {
        try
        {
            var doc = XDocument.Load(loadFoldersPath);
            var v17 = doc.Root?.Elements()
                .FirstOrDefault(e => e.Name.LocalName.Equals("v1.7", StringComparison.OrdinalIgnoreCase));
            if (v17 is null)
                return [];

            return v17.Elements()
                .Where(e => e.Name.LocalName.Equals("li", StringComparison.OrdinalIgnoreCase))
                .Select(e => e.Value.Trim())
                .Where(v => v.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IReadOnlyList<string> ReadDependencies(XElement aboutRoot)
    {
        var deps = new List<string>();
        var modDeps = aboutRoot.Elements()
            .FirstOrDefault(e => e.Name.LocalName.Equals("modDependencies", StringComparison.OrdinalIgnoreCase));
        if (modDeps is not null)
        {
            foreach (var li in modDeps.Elements().Where(e => e.Name.LocalName.Equals("li", StringComparison.OrdinalIgnoreCase)))
            {
                var pkg = ElementText(li, "packageId");
                if (!string.IsNullOrWhiteSpace(pkg) && !deps.Contains(pkg, StringComparer.OrdinalIgnoreCase))
                    deps.Add(pkg);
            }
        }

        return deps;
    }

    private static IReadOnlyList<string> ReadListValues(XElement root, string elementName)
    {
        var el = root.Elements()
            .FirstOrDefault(e => e.Name.LocalName.Equals(elementName, StringComparison.OrdinalIgnoreCase));
        if (el is null)
            return [];

        return el.Elements()
            .Where(e => e.Name.LocalName.Equals("li", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Value.Trim())
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    private static IEnumerable<string> FindProjects(string folder)
    {
        return Directory.GetFiles(folder, "*.csproj").Concat(
            Directory.GetDirectories(folder)
                .Where(dir => !Path.GetFileName(dir).StartsWith('.')
                    && !SkippedSourceFolders.Contains(Path.GetFileName(dir), StringComparer.OrdinalIgnoreCase))
                .SelectMany(FindProjects));
    }

    private static string? ElementText(XElement root, string name)
    {
        var el = root.Elements()
            .FirstOrDefault(e => e.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase));
        var value = el?.Value.Trim();
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static string NormalizeDir(string? path) =>
        string.IsNullOrWhiteSpace(path)
            ? string.Empty
            : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static void WriteFileAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = Path.Combine(dir ?? ".", $".{Path.GetFileName(path)}.tmp.{Guid.NewGuid():N}");
        try
        {
            File.WriteAllText(tmp, content, Utf8NoBom);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tmp))
                    File.Delete(tmp);
            }
            catch
            {
            }

            throw;
        }
    }

    private static string NormalizeLf(string value) => value.Replace("\r\n", "\n");

    private static AgentsActionResult Fail(
        string operation,
        string targetDir,
        AgentsRequest request,
        string agentsPath,
        string error) =>
        new(
            Ok: false,
            Operation: operation,
            TargetDir: targetDir,
            Workspace: request.Workspace,
            Mode: request.Mode,
            Status: AgentsCheckStatus.Missing,
            Changed: false,
            AgentsPath: agentsPath,
            ManagedByteCount: 0,
            TotalByteCount: 0,
            PackageId: null,
            Kind: null,
            Shims: [],
            Reasons: [error],
            Warnings: [],
            DiffSummary: null,
            Error: error);
}
