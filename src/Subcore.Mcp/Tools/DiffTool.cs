using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelContextProtocol.Server;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Diff;
using Subcore.Core.Index;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class DiffTool(
    HostEnvironment host,
    ISourceIndexProvider indexProvider,
    IDefDatabaseProvider defProvider)
{
    private static readonly JsonSerializerOptions CompactJson = new(McpJson.Options)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly HashSet<string> ValidActions = new(StringComparer.Ordinal)
    {
        "builds", "code", "defs", "impact",
    };

    [McpServerTool(Name = "subcore_diff", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Diff two indexed RimWorld builds.")]
    public async Task<string> Diff(
        [Description("builds|code|defs|impact")] string action,
        string? from_build = null,
        string? to_build = null,
        string? mod = null,
        bool all = false,
        string? ns = null,
        string? type = null,
        string? def_type = null,
        bool include_source = false,
        int limit = 50,
        McpServer? server = null,
        CancellationToken cancellationToken = default)
    {
        var normalized = action?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!ValidActions.Contains(normalized))
        {
            return McpErrors.Fail(
                normalized.Length == 0 ? "diff" : normalized,
                $"Unknown action '{action}'. Expected: builds, code, defs, impact.",
                "migrate");
        }

        try
        {
            var manager = new IndexManager(host);
            if (normalized == "builds")
            {
                var builds = manager.ListBuilds();
                return JsonSerializer.Serialize(new
                {
                    Ok = true,
                    Action = "builds",
                    Builds = builds,
                }, CompactJson);
            }

            SubcoreConfig? impactConfig = null;
            string? impactModRoot = null;
            if (normalized == "impact" && !all)
            {
                impactConfig = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
                (_, _, impactModRoot) = await ModPathResolver.ResolveTargetModAsync(
                    host,
                    impactConfig,
                    new PathOverrides(),
                    server,
                    mod,
                    cancellationToken).ConfigureAwait(false);
                if (impactModRoot is null)
                    return McpErrors.Fail("impact", $"Mod not found: {mod}", "migrate");
            }

            if (!TryResolveBuildPair(manager, from_build, to_build, out var fromKey, out var toKey, out var pairError))
                return McpErrors.Fail(normalized, pairError!, "migrate");

            return normalized switch
            {
                "code" => RunCodeDiff(fromKey!, toKey!, ns, type, include_source, limit, cancellationToken),
                "defs" => RunDefDiff(fromKey!, toKey!, def_type, limit, cancellationToken),
                "impact" => RunImpact(fromKey!, toKey!, all, impactConfig, impactModRoot, cancellationToken),
                _ => McpErrors.Fail(normalized, $"Unknown action '{action}'.", "migrate"),
            };
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail(normalized, e.Message, "migrate");
        }
    }

    private string RunCodeDiff(
        string fromKey,
        string toKey,
        string? ns,
        string? type,
        bool includeSource,
        int limit,
        CancellationToken ct)
    {
        var oldCode = indexProvider.EnsureReady(fromKey, includeMods: false, ct);
        var newCode = indexProvider.EnsureReady(toKey, includeMods: false, ct);
        var result = CodeDiffService.Diff(
            oldCode,
            newCode,
            new CodeDiffRequest(
                NamespaceFilter: ns,
                TypeFilter: type,
                IncludeSourceDiff: includeSource,
                Limit: limit));

        return JsonSerializer.Serialize(new
        {
            result.Ok,
            Action = "code",
            result.OldBuildKey,
            result.NewBuildKey,
            result.TotalTypeChanges,
            result.TotalMemberChanges,
            LeftOut = result.LeftOut > 0 ? result.LeftOut : (int?)null,
            result.ByNamespace,
            result.TypeChanges,
            result.MemberChanges,
            Text = CodeDiffService.FormatReport(result),
            result.Error,
        }, CompactJson);
    }

    private string RunDefDiff(
        string fromKey,
        string toKey,
        string? defType,
        int limit,
        CancellationToken ct)
    {
        var oldDefs = defProvider.EnsureReady(fromKey, includeMods: false, cancellationToken: ct);
        var newDefs = defProvider.EnsureReady(toKey, includeMods: false, cancellationToken: ct);
        var result = DefDiffService.Diff(
            oldDefs,
            newDefs,
            new DefDiffRequest(DefTypeFilter: defType, Limit: limit));

        return JsonSerializer.Serialize(new
        {
            result.Ok,
            Action = "defs",
            result.OldBuildKey,
            result.NewBuildKey,
            result.TotalAdded,
            result.TotalRemoved,
            result.TotalModified,
            LeftOut = result.LeftOut > 0 ? result.LeftOut : (int?)null,
            result.ByDefType,
            result.Changes,
            Text = DefDiffService.FormatReport(result),
            result.Error,
        }, CompactJson);
    }

    private string RunImpact(
        string fromKey,
        string toKey,
        bool all,
        SubcoreConfig? preloadedConfig,
        string? resolvedModRoot,
        CancellationToken ct)
    {
        var oldCode = indexProvider.EnsureReady(fromKey, includeMods: false, ct);
        var newCode = indexProvider.EnsureReady(toKey, includeMods: false, ct);
        var oldDefs = TryEnsureDefs(fromKey, ct);
        var newDefs = TryEnsureDefs(toKey, ct);
        var config = preloadedConfig ?? SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        var gameDir = TryGameDir(paths);
        var redirects = gameDir is not null ? AssemblyRedirects.LoadFromGameDir(gameDir) : AssemblyRedirects.Empty;

        if (all)
        {
            var projectsDir = paths.ProjectsDir().Path;
            var allReport = ModImpactAnalyzer.AnalyzeProjects(
                projectsDir,
                oldCode,
                newCode,
                oldDefs,
                newDefs,
                config.IgnoreProjects,
                redirects,
                gameDir);

            return JsonSerializer.Serialize(new
            {
                allReport.Ok,
                Action = "impact",
                All = true,
                allReport.OldBuildKey,
                allReport.NewBuildKey,
                allReport.ModsAnalyzed,
                allReport.BrokenMods,
                allReport.AtRiskMods,
                allReport.FineMods,
                allReport.Mods,
            }, CompactJson);
        }

        var report = ModImpactAnalyzer.AnalyzeMod(resolvedModRoot!, oldCode, newCode, oldDefs, newDefs, redirects, gameDir);
        return JsonSerializer.Serialize(new
        {
            report.Ok,
            Action = "impact",
            All = false,
            report.PackageId,
            report.OldBuildKey,
            report.NewBuildKey,
            OverallStatus = report.OverallStatus.ToString().ToLowerInvariant(),
            report.BrokenCount,
            report.AtRiskCount,
            report.Items,
            Text = ModImpactAnalyzer.FormatReport(report),
            report.Error,
        }, CompactJson);
    }

    private DefDatabaseHandle? TryEnsureDefs(string buildKey, CancellationToken ct)
    {
        try
        {
            return defProvider.EnsureReady(buildKey, includeMods: false, cancellationToken: ct);
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    private static string? TryGameDir(PathResolver paths)
    {
        try
        {
            return paths.GameDir().Path;
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    private static bool TryResolveBuildPair(
        IndexManager manager,
        string? fromBuild,
        string? toBuild,
        out string? fromKey,
        out string? toKey,
        out string? error)
    {
        fromKey = string.IsNullOrWhiteSpace(fromBuild) ? null : fromBuild.Trim();
        toKey = string.IsNullOrWhiteSpace(toBuild) ? null : toBuild.Trim();

        if (fromKey is not null && toKey is not null)
        {
            error = null;
            return true;
        }

        var builds = manager.ListBuilds();
        if (builds.Count < 2)
        {
            error = "Need at least two indexed builds (specify from_build and to_build, or run action='builds').";
            return false;
        }

        toKey ??= builds.FirstOrDefault(b => b.IsCurrentBuild)?.BuildKey ?? builds[0].BuildKey;
        var resolvedTo = toKey;
        fromKey ??= builds.FirstOrDefault(b => !string.Equals(b.BuildKey, resolvedTo, StringComparison.Ordinal))?.BuildKey;

        if (fromKey is null || toKey is null)
        {
            error = "Could not resolve two distinct indexed builds; pass from_build and to_build.";
            return false;
        }

        error = null;
        return true;
    }
}
