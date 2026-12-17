using System.Text;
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

    internal static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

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
        if (!AgentsRepoInspector.TryInspectMod(modRoot, out var profile, out var error))
            throw new SubcoreException(error!);
        return profile!;
    }

    public static WorkspaceProfile InspectWorkspace(string workspaceRoot, IReadOnlyList<string>? ignoreProjects = null) =>
        AgentsRepoInspector.InspectWorkspace(workspaceRoot, ignoreProjects);

    public static string RenderManagedBlock(
        ModRepoProfile profile,
        AgentsToolMode mode = AgentsToolMode.Mcp,
        ModelsConfig? globalModels = null) =>
        AgentsSectionRenderer.RenderManagedBlock(profile, mode, globalModels, warnings: null);

    public static string RenderWorkspaceManagedBlock(
        WorkspaceProfile profile,
        AgentsToolMode mode = AgentsToolMode.Mcp,
        ModelsConfig? globalModels = null) =>
        AgentsSectionRenderer.RenderWorkspaceManagedBlock(profile, mode, globalModels, warnings: null);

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

                var ws = AgentsRepoInspector.InspectWorkspace(targetDir, request.IgnoreProjects);
                managedBlock = AgentsSectionRenderer.RenderWorkspaceManagedBlock(ws, request.Mode, request.GlobalModels, warnings);
                kind = "workspace";
                return true;
            }

            if (!AgentsRepoInspector.TryInspectMod(targetDir, out var profile, out error))
                return false;

            managedBlock = AgentsSectionRenderer.RenderManagedBlock(profile!, request.Mode, request.GlobalModels, warnings);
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

    internal static string NormalizeDir(string? path) =>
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

    internal static string NormalizeLf(string value) => value.Replace("\r\n", "\n");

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
