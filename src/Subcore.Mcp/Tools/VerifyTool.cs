using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Docs;
using Subcore.Core.Index;
using Subcore.Core.Lint;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class VerifyTool(
    HostEnvironment host,
    ISourceIndexProvider indexProvider,
    IDefDatabaseProvider defProvider,
    IPatchApplicator patchApplicator)
{
    private const int MaxSnippetChars = 400;

    private static readonly JsonSerializerOptions CompactJson = new(McpJson.Options)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    [McpServerTool(Name = "subcore_verify", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Verify preflight, XML patches, lint, compat, or docs.")]
    public async Task<string> Verify(
        [Description("preflight|patch_test|lint|compat|docs_check")] string action,
        string? mod = null,
        [Description("patch_test: single XML patch path (omit for all).")] string? patch_file = null,
        [Description("All except docs_check: include installed mods.")] bool include_mods = true,
        [Description("preflight/compat: cross-mod Harmony conflicts.")] bool include_conflicts = false,
        [Description("lint: CSV areas (about,layout,assemblies,csharp,performance,defs,patches,harmony,textures,shaders,translations,docs); compat: CSV profiles.")] string? only = null,
        [Description("lint: exclude CSV areas.")] string? skip = null,
        [Description("docs_check: Starlight path (def: config).")] string? site = null,
        [Description("docs_check: docs_slug override.")] string? slug = null,
        [Description("All except patch_test: fail on warnings.")] bool strict = false,
        McpServer? server = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = action?.Trim().ToLowerInvariant() ?? string.Empty;
        if (normalized is "patch")
            normalized = "patch_test";

        if (normalized is not ("preflight" or "patch_test" or "lint" or "compat" or "docs_check"))
        {
            return McpErrors.Fail(
                normalized.Length == 0 ? "verify" : normalized,
                $"Unknown action '{action}'. Expected: preflight, patch_test, lint, compat, docs_check.",
                "patches");
        }

        string? skill = normalized switch
        {
            "preflight" or "lint" or "compat" => null,
            "docs_check" => "docs",
            _ => "patches",
        };

        try
        {
            var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
            return normalized switch
            {
                "preflight" => await RunPreflightAsync(server, config, mod, include_mods, include_conflicts, strict, cancellationToken).ConfigureAwait(false),
                "patch_test" => await RunPatchTestAsync(server, config, mod, patch_file, include_mods, cancellationToken).ConfigureAwait(false),
                "lint" => await RunLintAsync(server, config, mod, include_mods, only, skip, strict, cancellationToken).ConfigureAwait(false),
                "compat" => await RunCompatAsync(server, config, mod, include_mods, include_conflicts, only, strict, cancellationToken).ConfigureAwait(false),
                "docs_check" => await RunDocsCheckAsync(server, config, mod, site, slug, strict, cancellationToken).ConfigureAwait(false),
                _ => McpErrors.Fail(normalized, $"Unknown action '{action}'.", skill),
            };
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail(normalized, e.Message, skill);
        }
    }

    private async Task<string> RunPreflightAsync(
        McpServer? server,
        SubcoreConfig config,
        string? mod,
        bool includeMods,
        bool includeConflicts,
        bool strict,
        CancellationToken cancellationToken)
    {
        string modRoot;
        if (ModPathResolver.IsDefaultCurrentDirectory(mod))
        {
            modRoot = await ResolveModRootAsync(server, mod, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            try
            {
                var (_, _, resolvedRoot) = DefQueryService.ResolveTargetMod(host, config, new PathOverrides(), mod);
                modRoot = resolvedRoot ?? await ResolveModRootAsync(server, mod, cancellationToken).ConfigureAwait(false);
            }
            catch (SubcoreException)
            {
                modRoot = await ResolveModRootAsync(server, mod, cancellationToken).ConfigureAwait(false);
            }
        }

        var gameDir = TryGameDir(config);
        var redirects = gameDir is not null ? AssemblyRedirects.LoadFromGameDir(gameDir) : AssemblyRedirects.Empty;

        DefDatabaseHandle? defHandle = null;
        SourceIndexHandle? sourceHandle = null;
        string? defSkipReason = null;
        string? indexSkipReason = null;
        if (gameDir is not null)
        {
            try
            {
                defHandle = defProvider.EnsureReady(includeMods: includeMods, extraModPaths: [modRoot]);
            }
            catch (SubcoreException ex)
            {
                defSkipReason = ex.Message;
            }

            try
            {
                sourceHandle = indexProvider.EnsureReady(includeMods: includeMods || includeConflicts);
            }
            catch (SubcoreException ex)
            {
                indexSkipReason = ex.Message;
            }
        }

        var report = PreflightService.Run(modRoot, new PreflightOptions(
            GameDir: gameDir,
            SourceIndex: sourceHandle,
            DefDatabase: defHandle,
            PatchApplicator: patchApplicator,
            IncludeMods: includeMods,
            IncludeConflicts: includeConflicts,
            Strict: strict,
            Redirects: redirects,
            DefSkipReason: defSkipReason,
            IndexSkipReason: indexSkipReason));

        return JsonSerializer.Serialize(new
        {
            report.Ok,
            Action = "preflight",
            report.ModRoot,
            report.PackageId,
            report.StatusLine,
            report.ErrorCount,
            report.WarningCount,
            LeftOut = report.LeftOut > 0 ? report.LeftOut : (int?)null,
            report.Sections,
            Text = PreflightService.FormatReport(report),
            Issues = report.Issues.Count > 0 ? report.Issues : null,
        }, CompactJson);
    }

    private async Task<string> RunPatchTestAsync(
        McpServer? server,
        SubcoreConfig config,
        string? mod,
        string? patchFile,
        bool includeMods,
        CancellationToken cancellationToken)
    {
        string? targetPkg;
        string? targetName;
        string? targetRoot;

        if (!string.IsNullOrWhiteSpace(patchFile) && ModPathResolver.IsDefaultCurrentDirectory(mod))
        {
            var resolved = await ModPathResolver.TryResolveModAsync(host, server, mod, cancellationToken).ConfigureAwait(false);
            targetPkg = resolved?.PackageId;
            targetName = resolved?.Name;
            targetRoot = resolved?.Root;
        }
        else
        {
            (targetPkg, targetName, targetRoot) = await ModPathResolver.ResolveTargetModAsync(
                host,
                config,
                new PathOverrides(),
                server,
                mod,
                cancellationToken).ConfigureAwait(false);
        }

        IReadOnlyList<string>? extraPaths = targetRoot is not null ? [targetRoot] : null;
        var defHandle = defProvider.EnsureReady(includeMods: includeMods, extraModPaths: extraPaths);
        var engine = patchApplicator as PatchEngine ?? new PatchEngine();

        string? resolvedPatchFile = null;
        if (!string.IsNullOrWhiteSpace(patchFile))
        {
            var trimmedPatchFile = patchFile.Trim();
            if (!Path.IsPathRooted(trimmedPatchFile) && targetRoot is not null)
            {
                var modPatchPath = Path.GetFullPath(Path.Combine(targetRoot, trimmedPatchFile));
                if (File.Exists(modPatchPath))
                {
                    resolvedPatchFile = modPatchPath;
                }
                else
                {
                    var cwdPatchPath = host.FullPath(trimmedPatchFile, Environment.CurrentDirectory);
                    resolvedPatchFile = File.Exists(cwdPatchPath) ? cwdPatchPath : modPatchPath;
                }
            }
            else if (Path.IsPathRooted(trimmedPatchFile))
            {
                resolvedPatchFile = Path.GetFullPath(trimmedPatchFile);
            }
            else
            {
                resolvedPatchFile = host.FullPath(trimmedPatchFile, Environment.CurrentDirectory);
            }
        }

        var report = DefQueryService.TestPatches(
            defHandle,
            engine,
            targetPkg,
            targetName,
            targetRoot,
            resolvedPatchFile,
            includeMods);

        return JsonSerializer.Serialize(new
        {
            report.Ok,
            Action = "patch_test",
            report.TargetMod,
            report.FilesTested,
            report.TotalOperations,
            Succeeded = report.SucceededOperations,
            Failed = report.FailedOperations,
            Skipped = report.SkippedOperations,
            Unsupported = report.UnsupportedOperations,
            Files = report.Files.Select(f => new
            {
                f.SourceFile,
                f.Ok,
                Succeeded = f.SucceededCount,
                Failed = f.FailedCount,
                Skipped = f.SkippedCount,
                Unsupported = f.UnsupportedCount,
                Warnings = f.Warnings.Count > 0 ? f.Warnings : null,
                Operations = f.Operations.Select(o => new
                {
                    o.OperationIndex,
                    o.OperationType,
                    o.XPath,
                    Status = o.Status.ToString().ToLowerInvariant(),
                    o.MatchedCount,
                    BeforeSnippet = Cap(o.BeforeSnippet),
                    AfterSnippet = Cap(o.AfterSnippet),
                    Warnings = o.Warnings.Count > 0 ? o.Warnings : null,
                }),
            }),
        }, CompactJson);
    }

    private async Task<string> RunLintAsync(
        McpServer? server,
        SubcoreConfig config,
        string? mod,
        bool includeMods,
        string? only,
        string? skip,
        bool strict,
        CancellationToken cancellationToken)
    {
        var modRoot = await ResolveModRootAsync(server, mod, cancellationToken).ConfigureAwait(false);
        var gameDir = TryGameDir(config);
        var report = ModLinter.Lint(modRoot, new ModLintOptions(
            GameDir: gameDir,
            IncludeMods: includeMods));

        var onlySet = ParseCsvSet(only);
        var skipSet = ParseCsvSet(skip);
        if (onlySet is not null || skipSet is not null)
        {
            var filtered = report.Issues
                .Where(i => onlySet is null || onlySet.Contains(i.Area))
                .Where(i => skipSet is null || !skipSet.Contains(i.Area))
                .ToList();
            var errors = filtered.Count(i => i.Severity == LintSeverity.Error);
            var warnings = filtered.Count(i => i.Severity == LintSeverity.Warning);
            var countsByArea = filtered
                .GroupBy(i => i.Area, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
            report = new ModLintReport(errors == 0, report.ModRoot, report.PackageId, errors, warnings, filtered, countsByArea);
        }

        var ok = report.Ok && (!strict || report.WarningCount == 0);
        return JsonSerializer.Serialize(new
        {
            Ok = ok,
            Action = "lint",
            report.ModRoot,
            report.PackageId,
            report.ErrorCount,
            report.WarningCount,
            report.CountsByArea,
            Text = ModLinter.FormatReport(report),
            Issues = report.Issues.Count > 0 ? report.Issues : null,
        }, CompactJson);
    }

    private async Task<string> RunCompatAsync(
        McpServer? server,
        SubcoreConfig config,
        string? mod,
        bool includeMods,
        bool includeConflicts,
        string? profilesCsv,
        bool strict,
        CancellationToken cancellationToken)
    {
        var modRoot = await ResolveModRootAsync(server, mod, cancellationToken).ConfigureAwait(false);
        var profiles = ParseCsvSet(profilesCsv)?.ToList();
        var gameDir = TryGameDir(config);

        DefDatabaseHandle? defHandle = null;
        SourceIndexHandle? sourceHandle = null;
        if (gameDir is not null)
        {
            try
            {
                defHandle = defProvider.EnsureReady(includeMods: includeMods, extraModPaths: [modRoot]);
            }
            catch (SubcoreException)
            {
                // Best-effort: compat still runs without a cached DefDatabase.
            }

            try
            {
                sourceHandle = indexProvider.EnsureReady(includeMods: includeMods || includeConflicts);
            }
            catch (SubcoreException)
            {
                // Best-effort: compat still runs without a cached SourceIndex.
            }
        }

        var report = ModCompatService.Analyze(
            modRoot,
            new ModCompatOptions(
                Profiles: profiles,
                Config: config,
                GameDir: gameDir,
                SourceIndex: sourceHandle,
                DefDatabase: defHandle,
                PatchApplicator: patchApplicator));

        var ok = report.Ok && (!strict || report.WarningCount == 0);
        return JsonSerializer.Serialize(new
        {
            Ok = ok,
            Action = "compat",
            report.ModRoot,
            report.PackageId,
            report.ErrorCount,
            report.WarningCount,
            report.Profiles,
            Text = ModCompatService.FormatReport(report),
            Issues = report.Issues.Count > 0 ? report.Issues : null,
        }, CompactJson);
    }

    private async Task<string> RunDocsCheckAsync(
        McpServer? server,
        SubcoreConfig config,
        string? mod,
        string? site,
        string? slug,
        bool strict,
        CancellationToken cancellationToken)
    {
        var modRoot = await ResolveModRootAsync(server, mod, cancellationToken).ConfigureAwait(false);
        var rawSite = !string.IsNullOrWhiteSpace(site) ? site.Trim() : config.DocsSitePath;
        var resolvedSite = string.IsNullOrWhiteSpace(rawSite)
            ? null
            : host.FullPath(rawSite.Trim(), Environment.CurrentDirectory);
        var result = ModDocsService.ProcessMod(
            modRoot,
            new ModDocsOptions(
                CheckOnly: true,
                DocsSitePath: resolvedSite,
                DocsSlugOverride: string.IsNullOrWhiteSpace(slug) ? null : slug.Trim()));

        var ok = result.Ok && (!strict || result.Issues.Count == 0);
        return JsonSerializer.Serialize(new
        {
            Ok = ok,
            Action = "docs_check",
            result.ModRoot,
            result.PackageId,
            result.DocsSlug,
            result.PagesChecked,
            result.UpdatedPages,
            result.Synced,
            result.SyncTargetDir,
            Issues = result.Issues.Count > 0 ? result.Issues : null,
        }, CompactJson);
    }

    private async Task<string> ResolveModRootAsync(McpServer? server, string? mod, CancellationToken cancellationToken)
    {
        var repo = await ModPathResolver.ResolveModAsync(host, server, mod, cancellationToken).ConfigureAwait(false);
        return repo.Root;
    }

    private string? TryGameDir(SubcoreConfig config)
    {
        try
        {
            return new PathResolver(host, config, new PathOverrides()).GameDir().Path;
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    private static HashSet<string>? ParseCsvSet(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
            return null;

        var set = new HashSet<string>(
            csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries),
            StringComparer.OrdinalIgnoreCase);
        return set.Count > 0 ? set : null;
    }

    private static string? Cap(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= MaxSnippetChars)
            return text;
        return text[..MaxSnippetChars] + "...";
    }
}
