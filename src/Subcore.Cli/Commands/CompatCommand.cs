using System.CommandLine;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Index;
using Subcore.Core.Lint;

namespace Subcore.Cli.Commands;

/// <summary>CLI command for running cross-mod compatibility matrix checks across named profiles.</summary>
public static class CompatCommand
{
    public static Command Create()
    {
        var modArg = new Argument<string?>("mod")
        {
            Description = "The mod's folder, packageId, or name (defaults to the current folder).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var profilesOpt = new Option<string?>("--profiles")
        {
            Description = "Comma-separated profiles to test (built-ins: core-only, all-dlc, harmony, plus config profiles).",
            HelpName = "csv",
        };
        var strictOpt = new Option<bool>("--strict")
        {
            Description = "Fail on warnings as well as errors.",
        };

        var command = new Command("compat", "Run cross-mod compatibility matrix checks across modlist profiles.")
        {
            modArg,
            profilesOpt,
            strictOpt,
        };

        command.SetAction(args =>
        {
            var reporter = Reporter.For(args);
            try
            {
                var host = HostEnvironment.Current;
                var config = GlobalOptions.Config();
                var overrides = new PathOverrides(
                    args.GetValue<string?>("--projects-dir"),
                    args.GetValue<string?>("--game-dir"),
                    args.GetValue<string?>("--mods-dir"));

                var modRoot = ResolveModRoot(host, config, overrides, args.GetValue(modArg));
                var profileNames = ParseCsvList(args.GetValue(profilesOpt));
                var strict = args.GetValue(strictOpt);

                var gameDir = TryResolveGameDir(host, config, overrides);
                var sourceIndex = TryOpenExistingSourceIndex(host, config, overrides);
                var defDatabase = TryOpenExistingDefDatabase(host, config, overrides);

                var options = new ModCompatOptions(
                    Profiles: profileNames,
                    Config: config,
                    GameDir: gameDir,
                    SourceIndex: sourceIndex,
                    DefDatabase: defDatabase);

                var report = ModCompatService.Analyze(modRoot, options);

                var passed = report.Ok && (!strict || report.WarningCount == 0);
                var exitCode = passed ? ExitCodes.Success : ExitCodes.Failure;
                var error = !passed && strict && report.Ok && report.WarningCount > 0
                    ? $"Compat check failed in --strict mode with {report.WarningCount} warning(s)."
                    : null;

                return reporter.Finish(ModCompatService.FormatReport(report), BuildPayload(report), exitCode, error);
            }
            catch (Exception e) when (Reporter.IsExpected(e))
            {
                return reporter.Error(e.Message);
            }
        });

        return command;
    }

    private static string ResolveModRoot(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides,
        string? modArg)
    {
        if (string.IsNullOrWhiteSpace(modArg))
        {
            var (_, _, cwdRoot) = DefQueryService.ResolveTargetMod(host, config, overrides, null);
            return cwdRoot ?? Path.GetFullPath(".");
        }

        var trimmed = modArg.Trim();
        if (Directory.Exists(trimmed))
            return Path.GetFullPath(trimmed);

        var (_, _, resolvedRoot) = DefQueryService.ResolveTargetMod(host, config, overrides, trimmed);
        return resolvedRoot ?? Path.GetFullPath(trimmed);
    }

    private static List<string>? ParseCsvList(string? csv)
    {
        if (string.IsNullOrWhiteSpace(csv))
            return null;

        var list = csv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0)
            .ToList();

        return list.Count > 0 ? list : null;
    }

    private static string? TryResolveGameDir(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides)
    {
        try
        {
            return new PathResolver(host, config, overrides).GameDir().Path;
        }
        catch (SubcoreException)
        {
            return overrides.GameDir;
        }
    }

    private static SourceIndexHandle? TryOpenExistingSourceIndex(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides)
    {
        try
        {
            var manager = new IndexManager(host, config, overrides);
            if (!manager.IsBuildIndexed())
                return null;

            var handle = manager.EnsureReady(includeMods: false);
            if (handle.ModsSymbolsDbPath is null)
            {
                var modsDbPath = BuildCache.ModsSymbolsDbPath(host);
                if (File.Exists(modsDbPath))
                    handle = handle with { ModsSymbolsDbPath = modsDbPath };
            }

            return handle;
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    private static DefDatabaseHandle? TryOpenExistingDefDatabase(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides)
    {
        try
        {
            var indexManager = new IndexManager(host, config, overrides);
            var (_, buildKey, _) = indexManager.ResolveCurrentBuild();
            var gameDefsDb = DefCachePaths.GameDefsDbPath(host, buildKey);
            if (!File.Exists(gameDefsDb))
                return null;

            return new DefDatabaseManager(host, config, overrides).EnsureReady(buildKey, includeMods: true);
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    private static object BuildPayload(ModCompatReport r) => new
    {
        r.ModRoot,
        r.PackageId,
        r.ModName,
        r.ProfileCount,
        r.ErrorCount,
        r.WarningCount,
        r.Profiles,
        r.Issues,
    };
}
