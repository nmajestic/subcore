using System.ComponentModel;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Docs;
using Subcore.Core.Publish;
using Subcore.Core.Scaffold;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class ProjectTool(HostEnvironment host)
{
    private static readonly JsonSerializerOptions CompactJson = new(McpJson.Options)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly HashSet<string> ValidActions = new(StringComparer.Ordinal)
    {
        "new", "adopt", "docs_sync", "publish", "agents_sync", "agents_check",
    };

    [McpServerTool(Name = "subcore_project", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Scaffold, adopt, sync docs/AGENTS.md, or publish a mod.")]
    public async Task<string> Project(
        [Description("new|adopt|docs_sync|publish|agents_sync|agents_check")] string action,
        string? mod = null,
        string? name = null,
        [Description("xml|csharp|harmony")] string? template = null,
        string? author = null,
        string? package_id = null,
        string? dir = null,
        string? site = null,
        string? slug = null,
        [Description("none|patch|minor|major")] string? bump = null,
        string? version = null,
        [Description("mcp|cli|both")] string? mode = null,
        string? shims = null,
        bool workspace = false,
        bool? dry_run = null,
        bool all = false,
        bool overwrite = false,
        McpServer? server = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = action?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!ValidActions.Contains(normalized))
        {
            return McpErrors.Fail(
                normalized.Length == 0 ? "project" : normalized,
                $"Unknown action '{action}'. Expected: new, adopt, docs_sync, publish, agents_sync, agents_check.",
                "new");
        }

        var skill = SkillFor(normalized);
        try
        {
            var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
            var paths = new PathResolver(host, config, new PathOverrides());

            return normalized switch
            {
                "new" => RunNew(config, paths, name, template, author, package_id, dir, overwrite),
                "adopt" => await RunAdoptAsync(server, config, paths, mod, dry_run ?? true, cancellationToken).ConfigureAwait(false),
                "docs_sync" => await RunDocsSyncAsync(server, config, paths, mod, site, slug, dry_run ?? false, all, cancellationToken).ConfigureAwait(false),
                "publish" => await RunPublishAsync(server, paths, mod, bump, version, dry_run ?? false, cancellationToken).ConfigureAwait(false),
                "agents_sync" => await RunAgentsAsync(server, config, paths, normalized, mod, dir, mode, shims, workspace, dry_run ?? false, all, overwrite, cancellationToken).ConfigureAwait(false),
                "agents_check" => await RunAgentsAsync(server, config, paths, normalized, mod, dir, mode, shims, workspace, dryRun: true, all, overwrite: false, cancellationToken).ConfigureAwait(false),
                _ => McpErrors.Fail(normalized, $"Unknown action '{action}'.", skill),
            };
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail(normalized, e.Message, skill);
        }
    }

    private string RunNew(
        SubcoreConfig config,
        PathResolver paths,
        string? name,
        string? template,
        string? author,
        string? packageId,
        string? dir,
        bool overwrite)
    {
        if (string.IsNullOrWhiteSpace(name))
            return McpErrors.Fail("new", "name is required for action 'new'.", "new");

        var trimmedName = name.Trim();
        var resolvedAuthor = string.IsNullOrWhiteSpace(author) ? "Author" : author.Trim();
        var resolvedPackageId = string.IsNullOrWhiteSpace(packageId)
            ? $"{SanitizeIdSegment(resolvedAuthor)}.{SanitizeIdSegment(trimmedName)}"
            : packageId.Trim();

        if (!TryParseTemplate(template, out var templateKind, out var templateErr))
            return McpErrors.Fail("new", templateErr!, "new");

        string targetDir;
        if (!string.IsNullOrWhiteSpace(dir))
        {
            targetDir = host.FullPath(dir.Trim(), Environment.CurrentDirectory);
            ProjectsBoundary.RequireInsideProjectsRoot(targetDir, paths, "new");
        }
        else
        {
            var root = TryProjectsDir(paths) ?? Environment.CurrentDirectory;
            targetDir = Path.Combine(root, ToKebab(trimmedName));
        }

        var result = ModScaffoldGenerator.Generate(new ModScaffoldRequest(
            OutputDir: targetDir,
            Name: trimmedName,
            Author: resolvedAuthor,
            PackageId: resolvedPackageId,
            Template: templateKind,
            InitGit: true,
            Overwrite: overwrite,
            GlobalModels: config.Models));

        if (!result.Ok)
            return McpErrors.Fail("new", result.Error ?? "Mod scaffolding failed.", "new");

        return JsonSerializer.Serialize(new
        {
            result.Ok,
            Action = "new",
            result.ModRoot,
            result.PackageId,
            Template = result.Template.ToString().ToLowerInvariant(),
            result.CreatedFiles,
            result.GitInitialized,
            Warnings = result.Warnings.Count > 0 ? result.Warnings : null,
        }, CompactJson);
    }

    private async Task<string> RunAdoptAsync(McpServer? server, SubcoreConfig config, PathResolver paths, string? mod, bool dryRun, CancellationToken cancellationToken)
    {
        var modRoot = await ResolveModRootAsync(server, mod, cancellationToken).ConfigureAwait(false);
        ProjectsBoundary.RequireInsideProjectsRoot(modRoot, paths, "adopt");

        var result = ModAdoptService.Adopt(new ModAdoptRequest(
            RepoRoot: modRoot,
            DryRun: dryRun,
            Confirm: !dryRun,
            GlobalModels: config.Models));

        if (!result.Ok)
            return McpErrors.Fail("adopt", result.Error ?? "Adopt failed.", "adopt");

        return JsonSerializer.Serialize(new
        {
            result.Ok,
            Action = "adopt",
            result.RepoRoot,
            result.PackageId,
            result.DryRun,
            NextStep = result.DryRun
                ? "Preview only (no files were modified). Call subcore_project(action=\"adopt\", dry_run=false) to apply."
                : null,
            result.BranchName,
            result.Plan,
            result.DeletedPaths,
            result.UnknownTopLevelItems,
            result.RegeneratedFiles,
            Warnings = result.Warnings.Count > 0 ? result.Warnings : null,
        }, CompactJson);
    }

    private async Task<string> RunDocsSyncAsync(
        McpServer? server,
        SubcoreConfig config,
        PathResolver paths,
        string? mod,
        string? site,
        string? slug,
        bool dryRun,
        bool all,
        CancellationToken cancellationToken)
    {
        var options = new ModDocsOptions(
            CheckOnly: dryRun,
            DocsSitePath: string.IsNullOrWhiteSpace(site) ? null : host.FullPath(site.Trim(), Environment.CurrentDirectory),
            DocsSlugOverride: string.IsNullOrWhiteSpace(slug) ? null : slug.Trim());

        if (all)
        {
            var projectsDir = paths.ProjectsDir().Path;
            var allResult = ModDocsService.ProcessAll(projectsDir, config.IgnoreProjects, options);
            return JsonSerializer.Serialize(new
            {
                allResult.Ok,
                Action = "docs_sync",
                All = true,
                allResult.ModsProcessed,
                allResult.ModsFailed,
                allResult.Mods,
            }, CompactJson);
        }

        var modRoot = await ResolveModRootAsync(server, mod, cancellationToken).ConfigureAwait(false);
        ProjectsBoundary.RequireInsideProjectsRoot(modRoot, paths, "docs_sync");

        var result = ModDocsService.ProcessMod(modRoot, options);
        return JsonSerializer.Serialize(new
        {
            result.Ok,
            Action = "docs_sync",
            result.ModRoot,
            result.PackageId,
            result.DocsSlug,
            result.PagesChecked,
            result.UpdatedPages,
            result.Synced,
            result.SyncTargetDir,
            result.SyncedFileCount,
            result.RemovedStaleFiles,
            Issues = result.Issues.Count > 0 ? result.Issues : null,
        }, CompactJson);
    }

    private async Task<string> RunPublishAsync(
        McpServer? server,
        PathResolver paths,
        string? mod,
        string? bump,
        string? version,
        bool dryRun,
        CancellationToken cancellationToken)
    {
        var modRoot = await ResolveModRootAsync(server, mod, cancellationToken).ConfigureAwait(false);
        ProjectsBoundary.RequireInsideProjectsRoot(modRoot, paths, "publish");

        if (!TryParseBump(bump, out var bumpKind, out var bumpErr))
            return McpErrors.Fail("publish", bumpErr!, "publish");

        var result = PublishPrepService.Prepare(new PublishPrepRequest(
            ModRoot: modRoot,
            Bump: bumpKind,
            ExplicitVersion: string.IsNullOrWhiteSpace(version) ? null : version.Trim(),
            DryRun: dryRun));

        return JsonSerializer.Serialize(new
        {
            result.Ok,
            Action = "publish",
            result.ModRoot,
            result.PackageId,
            result.OldVersion,
            result.NewVersion,
            DryRun = dryRun,
            result.ReleaseFolder,
            result.ZipPath,
            result.FileCount,
            result.UpdatedFiles,
            result.Checklist,
            Errors = result.Errors.Count > 0 ? result.Errors : null,
            Warnings = result.Warnings.Count > 0 ? result.Warnings : null,
        }, CompactJson);
    }

    private async Task<string> RunAgentsAsync(
        McpServer? server,
        SubcoreConfig config,
        PathResolver paths,
        string actionName,
        string? mod,
        string? dir,
        string? mode,
        string? shims,
        bool workspace,
        bool dryRun,
        bool all,
        bool overwrite,
        CancellationToken cancellationToken)
    {
        if (!AgentsFileGenerator.TryParseMode(mode, out var parsedMode, out var modeErr))
            return McpErrors.Fail(actionName, modeErr!, "new");

        if (!AgentsFileGenerator.TryParseShims(shims, out var parsedShims, out var shimsErr))
            return McpErrors.Fail(actionName, shimsErr!, "new");

        if (all)
        {
            var projectsDir = paths.ProjectsDir().Path;
            var allResult = dryRun
                ? AgentsFileGenerator.CheckAll(projectsDir, config.IgnoreProjects, parsedMode, parsedShims, includeWorkspace: workspace, globalModels: config.Models)
                : AgentsFileGenerator.SyncAll(projectsDir, config.IgnoreProjects, parsedMode, parsedShims, includeWorkspace: workspace, overwrite: overwrite, globalModels: config.Models);

            if (!string.IsNullOrEmpty(allResult.Error))
                return McpErrors.Fail(actionName, allResult.Error, "new");

            return JsonSerializer.Serialize(new
            {
                allResult.Ok,
                Action = actionName,
                All = true,
                allResult.ProjectsDir,
                allResult.ModsProcessed,
                allResult.ModsChanged,
                allResult.ModsFailed,
                Workspace = allResult.WorkspaceResult is null ? null : ToAgentsSummary(allResult.WorkspaceResult),
                Mods = allResult.Mods.Select(ToAgentsSummary).ToList(),
            }, CompactJson);
        }

        string targetDir;
        if (workspace)
        {
            var raw = !string.IsNullOrWhiteSpace(mod) ? mod.Trim() : !string.IsNullOrWhiteSpace(dir) ? dir.Trim() : null;
            targetDir = raw is not null
                ? host.FullPath(raw, Environment.CurrentDirectory)
                : paths.ProjectsDir().Path;
            ProjectsBoundary.RequireInsideProjectsRoot(targetDir, paths, actionName);
        }
        else
        {
            targetDir = await ResolveModRootAsync(server, string.IsNullOrWhiteSpace(mod) ? dir : mod, cancellationToken).ConfigureAwait(false);
            ProjectsBoundary.RequireInsideProjectsRoot(targetDir, paths, actionName);
        }

        var request = new AgentsRequest(
            TargetDir: targetDir,
            Mode: parsedMode,
            Shims: parsedShims,
            Workspace: workspace,
            Overwrite: overwrite,
            IgnoreProjects: workspace ? config.IgnoreProjects : null,
            GlobalModels: config.Models);

        var result = dryRun ? AgentsFileGenerator.Check(request) : AgentsFileGenerator.Sync(request);
        if (!string.IsNullOrEmpty(result.Error))
            return McpErrors.Fail(actionName, result.Error, "new");

        return JsonSerializer.Serialize(new
        {
            result.Ok,
            Action = actionName,
            result.TargetDir,
            result.Workspace,
            Mode = result.Mode.ToString().ToLowerInvariant(),
            Status = FormatAgentsStatus(result.Status),
            result.Changed,
            result.AgentsPath,
            result.ManagedByteCount,
            result.TotalByteCount,
            result.PackageId,
            result.Kind,
            Shims = result.Shims.Select(s => new
            {
                Shim = s.Shim.ToString().ToLowerInvariant(),
                s.RelativePath,
                Status = FormatShimStatus(s.Status),
                s.Note,
            }).ToList(),
            Reasons = result.Reasons.Count > 0 ? result.Reasons : null,
            Warnings = result.Warnings.Count > 0 ? result.Warnings : null,
            result.DiffSummary,
        }, CompactJson);
    }

    private static object ToAgentsSummary(AgentsActionResult r) => new
    {
        r.Ok,
        r.TargetDir,
        r.PackageId,
        r.Kind,
        Status = FormatAgentsStatus(r.Status),
        r.Changed,
        r.ManagedByteCount,
        Reasons = r.Reasons.Count > 0 ? r.Reasons : null,
        Warnings = r.Warnings.Count > 0 ? r.Warnings : null,
    };

    private static string FormatAgentsStatus(AgentsCheckStatus status) => status switch
    {
        AgentsCheckStatus.UpToDate => "up_to_date",
        AgentsCheckStatus.Drifted => "drifted",
        AgentsCheckStatus.Missing => "missing",
        _ => status.ToString().ToLowerInvariant(),
    };

    private static string FormatShimStatus(AgentsShimStatus status) => status switch
    {
        AgentsShimStatus.UpToDate => "up_to_date",
        AgentsShimStatus.Created => "created",
        AgentsShimStatus.Updated => "updated",
        AgentsShimStatus.Missing => "missing",
        AgentsShimStatus.CustomPreserved => "custom_preserved",
        _ => status.ToString().ToLowerInvariant(),
    };

    private async Task<string> ResolveModRootAsync(McpServer? server, string? mod, CancellationToken cancellationToken)
    {
        var repo = await ModPathResolver.ResolveModAsync(host, server, mod, cancellationToken).ConfigureAwait(false);
        return repo.Root;
    }

    private static string? TryProjectsDir(PathResolver paths)
    {
        try
        {
            return paths.ProjectsDir().Path;
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    private static bool TryParseTemplate(string? raw, out ModTemplateKind kind, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            kind = ModTemplateKind.CSharp;
            return true;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "xml":
                kind = ModTemplateKind.Xml;
                return true;
            case "csharp":
            case "cs":
            case "c#":
                kind = ModTemplateKind.CSharp;
                return true;
            case "harmony":
                kind = ModTemplateKind.Harmony;
                return true;
            default:
                kind = ModTemplateKind.CSharp;
                error = $"Unknown template '{raw}'. Expected: xml, csharp, harmony.";
                return false;
        }
    }

    private static bool TryParseBump(string? raw, out VersionBumpKind bump, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            bump = VersionBumpKind.None;
            return true;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "none":
                bump = VersionBumpKind.None;
                return true;
            case "patch":
                bump = VersionBumpKind.Patch;
                return true;
            case "minor":
                bump = VersionBumpKind.Minor;
                return true;
            case "major":
                bump = VersionBumpKind.Major;
                return true;
            default:
                bump = VersionBumpKind.None;
                error = $"Unknown bump '{raw}'. Expected: none, patch, minor, major.";
                return false;
        }
    }

    private static string SanitizeIdSegment(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToLowerInvariant(ch));
        }

        return sb.Length > 0 ? sb.ToString() : "mod";
    }

    private static string ToKebab(string value)
    {
        var sb = new StringBuilder(value.Length);
        var lastDash = false;
        foreach (var ch in value.Trim())
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
                lastDash = false;
            }
            else if (!lastDash && sb.Length > 0)
            {
                sb.Append('-');
                lastDash = true;
            }
        }

        return sb.ToString().Trim('-');
    }

    private static string SkillFor(string action) => action switch
    {
        "new" => "new",
        "adopt" => "adopt",
        "docs_sync" => "docs",
        "publish" => "publish",
        "agents_sync" => "new",
        "agents_check" => "new",
        _ => "new",
    };
}
