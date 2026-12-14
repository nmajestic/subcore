using System.CommandLine;
using System.Text;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Diff;
using Subcore.Core.Index;

namespace Subcore.Cli.Commands;

/// <summary>CLI commands for comparing indexed RimWorld builds and analyzing mod impact.</summary>
public static class DiffCommand
{
    public static Command Create()
    {
        var command = new Command("diff", "Compare indexed RimWorld builds for code, def, and mod impact changes.");
        command.Subcommands.Add(CreateCode());
        command.Subcommands.Add(CreateDefs());
        command.Subcommands.Add(CreateImpact());
        command.Subcommands.Add(CreateBuilds());
        return command;
    }

    private static Command CreateCode()
    {
        var fromArg = new Argument<string>("from-build") { Description = "Source (older) indexed build key." };
        var toArg = new Argument<string>("to-build") { Description = "Target (newer) indexed build key." };
        var nsOpt = new Option<string?>("--namespace", "-n") { Description = "Filter by namespace prefix.", HelpName = "prefix" };
        var typeOpt = new Option<string?>("--type") { Description = "Filter by type name or full name.", HelpName = "type" };
        var sourceOpt = new Option<bool>("--source", "--include-source") { Description = "Include compact unified C# source diffs for changed members." };
        var limitOpt = new Option<int>("--limit")
        {
            Description = "Maximum detailed changes to return (1-200).",
            DefaultValueFactory = _ => CodeDiffService.DefaultLimit,
        };
        var onlyModOpt = new Option<string?>("--only-mod") { Description = "Restrict diff to symbols touched by an indexed mod or mods-symbols.db path.", HelpName = "path" };

        var sub = new Command("code", "Diff C# types and members between two indexed builds.")
        {
            fromArg, toArg, nsOpt, typeOpt, sourceOpt, limitOpt, onlyModOpt,
        };

        sub.SetAction(args =>
        {
            var fromBuild = args.GetValue(fromArg) ?? string.Empty;
            var toBuild = args.GetValue(toArg) ?? string.Empty;
            var ns = args.GetValue(nsOpt);
            var typeFilter = args.GetValue(typeOpt);
            var includeSource = args.GetValue(sourceOpt);
            var limit = args.GetValue(limitOpt);
            var onlyMod = args.GetValue(onlyModOpt);

            var manager = CreateIndexManager(args);
            var includeMods = !string.IsNullOrWhiteSpace(onlyMod);
            var oldHandle = OpenIndexedCodeBuild(manager, fromBuild, includeMods: false);
            var newHandle = OpenIndexedCodeBuild(manager, toBuild, includeMods: includeMods);

            string? modsDbPath = null;
            if (!string.IsNullOrWhiteSpace(onlyMod) && File.Exists(onlyMod))
                modsDbPath = Path.GetFullPath(onlyMod);

            var request = new CodeDiffRequest(
                NamespaceFilter: ns,
                TypeFilter: typeFilter,
                OnlyModTouched: includeMods,
                IncludeDetails: true,
                IncludeSourceDiff: includeSource,
                Limit: limit,
                ModsSymbolsDbPath: modsDbPath);

            var result = CodeDiffService.Diff(oldHandle, newHandle, request);
            var reporter = Reporter.For(args);
            var exitCode = result.Ok ? ExitCodes.Success : ExitCodes.Failure;
            var text = result.Ok ? CodeDiffService.FormatReport(result) : null;
            return reporter.Finish(text, BuildCodePayload(result), exitCode, result.Error);
        });

        return sub;
    }

    private static Command CreateDefs()
    {
        var fromArg = new Argument<string>("from-build") { Description = "Source (older) indexed build key." };
        var toArg = new Argument<string>("to-build") { Description = "Target (newer) indexed build key." };
        var defTypeOpt = new Option<string?>("--def-type") { Description = "Filter by DefType (e.g. ThingDef).", HelpName = "def-type" };
        var nameOpt = new Option<string?>("--name") { Description = "Filter by defName or Name substring.", HelpName = "name" };
        var limitOpt = new Option<int>("--limit")
        {
            Description = "Maximum detailed changes to return (1-200).",
            DefaultValueFactory = _ => 50,
        };

        var sub = new Command("defs", "Diff XML defs between two indexed builds.")
        {
            fromArg, toArg, defTypeOpt, nameOpt, limitOpt,
        };

        sub.SetAction(args =>
        {
            var fromBuild = args.GetValue(fromArg) ?? string.Empty;
            var toBuild = args.GetValue(toArg) ?? string.Empty;
            var defType = args.GetValue(defTypeOpt);
            var name = args.GetValue(nameOpt);
            var limit = args.GetValue(limitOpt);

            var (host, config, overrides) = ReadEnv(args);
            var oldDefs = ResolveDefsHandle(host, config, overrides, fromBuild);
            var newDefs = ResolveDefsHandle(host, config, overrides, toBuild);

            var request = new DefDiffRequest(
                DefTypeFilter: defType,
                DefNameFilter: name,
                IncludeDetails: true,
                Limit: limit);

            var result = DefDiffService.Diff(oldDefs, newDefs, request);
            var reporter = Reporter.For(args);
            var exitCode = result.Ok ? ExitCodes.Success : ExitCodes.Failure;
            var text = result.Ok ? DefDiffService.FormatReport(result) : null;
            return reporter.Finish(text, BuildDefsPayload(result), exitCode, result.Error);
        });

        return sub;
    }

    private static Command CreateImpact()
    {
        var fromArg = new Argument<string>("from-build") { Description = "Source (older) indexed build key." };
        var toArg = new Argument<string>("to-build") { Description = "Target (newer) indexed build key." };
        var modArg = new Argument<string?>("mod")
        {
            Description = "Mod folder to analyze (defaults to current folder unless --all is specified).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var allOpt = new Option<bool>("--all") { Description = "Analyze all mods in the configured projects folder." };
        var limitOpt = new Option<int>("--limit")
        {
            Description = "Maximum impact items per mod to include (0 = unlimited).",
            DefaultValueFactory = _ => 50,
        };

        var sub = new Command("impact", "Analyze how build changes impact one mod or all project mods.")
        {
            fromArg, toArg, modArg, allOpt, limitOpt,
        };

        sub.SetAction(args =>
        {
            var fromBuild = args.GetValue(fromArg) ?? string.Empty;
            var toBuild = args.GetValue(toArg) ?? string.Empty;
            var modPath = args.GetValue(modArg);
            var all = args.GetValue(allOpt);
            var limit = Math.Max(0, args.GetValue(limitOpt));

            var (host, config, overrides) = ReadEnv(args);
            var manager = new IndexManager(host, config, overrides);
            var oldCode = OpenIndexedCodeBuild(manager, fromBuild, includeMods: false);
            var newCode = OpenIndexedCodeBuild(manager, toBuild, includeMods: false);

            var oldDefs = TryResolveExistingDefsHandle(host, oldCode.BuildKey);
            var newDefs = TryResolveExistingDefsHandle(host, newCode.BuildKey);
            var gameDir = TryResolveGameDir(host, config, overrides);

            var reporter = Reporter.For(args);

            if (all)
            {
                var projectsDir = new PathResolver(host, config, overrides).ProjectsDir().Path;
                var allReport = ModImpactAnalyzer.AnalyzeProjects(
                    projectsDir,
                    oldCode,
                    newCode,
                    oldDefs,
                    newDefs,
                    config.IgnoreProjects,
                    gameDir: gameDir);

                var trimmedMods = limit > 0
                    ? allReport.Mods.Select(m => m with { Items = m.Items.Take(limit).ToList() }).ToList()
                    : allReport.Mods;
                var displayReport = allReport with { Mods = trimmedMods };

                var exitCode = allReport.Ok ? ExitCodes.Success : ExitCodes.Failure;
                return reporter.Finish(
                    ModImpactAnalyzer.FormatAllReport(displayReport),
                    BuildAllImpactPayload(displayReport),
                    exitCode);
            }

            var targetMod = Path.GetFullPath(modPath ?? ".");
            var report = ModImpactAnalyzer.AnalyzeMod(
                targetMod,
                oldCode,
                newCode,
                oldDefs,
                newDefs,
                gameDir: gameDir);

            var trimmed = limit > 0 ? report with { Items = report.Items.Take(limit).ToList() } : report;
            var singleExitCode = report.Ok ? ExitCodes.Success : ExitCodes.Failure;
            var text = report.Ok ? ModImpactAnalyzer.FormatReport(trimmed) : null;
            return reporter.Finish(text, BuildSingleImpactPayload(trimmed), singleExitCode, report.Error);
        });

        return sub;
    }

    private static Command CreateBuilds()
    {
        var sub = new Command("builds", "List available indexed RimWorld builds.");
        sub.SetAction(args =>
        {
            var manager = CreateIndexManager(args);
            var builds = manager.ListBuilds();
            var reporter = Reporter.For(args);
            return reporter.Finish(FormatBuildsText(builds), new { Builds = builds });
        });
        return sub;
    }

    private static IndexManager CreateIndexManager(ParseResult args)
    {
        var (host, config, overrides) = ReadEnv(args);
        return new IndexManager(host, config, overrides);
    }

    private static SourceIndexHandle OpenIndexedCodeBuild(IndexManager manager, string buildKey, bool includeMods)
    {
        if (string.IsNullOrWhiteSpace(buildKey))
            throw new SubcoreException("Build key is required. Run `subcore diff builds` to list indexed builds.");

        return manager.EnsureReady(buildKey, includeMods);
    }

    private static DefDatabaseHandle ResolveDefsHandle(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides,
        string buildKey)
    {
        if (string.IsNullOrWhiteSpace(buildKey))
            throw new SubcoreException("Build key is required. Run `subcore diff builds` to list indexed builds.");

        var dbPath = DefCachePaths.GameDefsDbPath(host, buildKey);
        if (File.Exists(dbPath))
            return new DefDatabaseHandle(buildKey, dbPath, null, []);

        try
        {
            return new DefDatabaseManager(host, config, overrides).EnsureReady(buildKey, includeMods: false);
        }
        catch (SubcoreException)
        {
            return new DefDatabaseHandle(buildKey, dbPath, null, []);
        }
    }

    private static DefDatabaseHandle? TryResolveExistingDefsHandle(HostEnvironment host, string buildKey)
    {
        var dbPath = DefCachePaths.GameDefsDbPath(host, buildKey);
        return File.Exists(dbPath) ? new DefDatabaseHandle(buildKey, dbPath, null, []) : null;
    }

    private static string? TryResolveGameDir(HostEnvironment host, SubcoreConfig config, PathOverrides overrides)
    {
        try
        {
            return new PathResolver(host, config, overrides).GameDir().Path;
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    private static (HostEnvironment Host, SubcoreConfig Config, PathOverrides Overrides) ReadEnv(ParseResult args)
    {
        var host = HostEnvironment.Current;
        var config = GlobalOptions.Config();
        var overrides = new PathOverrides(
            args.GetValue<string?>("--projects-dir"),
            args.GetValue<string?>("--game-dir"),
            args.GetValue<string?>("--mods-dir"));
        return (host, config, overrides);
    }

    private static string FormatBuildsText(IReadOnlyList<IndexedBuildInfo> builds)
    {
        if (builds.Count == 0)
            return "No indexed builds found. Run `subcore index` to index your RimWorld installation.";

        var sb = new StringBuilder();
        sb.AppendLine($"Indexed builds ({builds.Count}):");
        foreach (var b in builds)
        {
            var current = b.IsCurrentBuild ? " (current)" : string.Empty;
            var mb = b.DiskBytes / (1024.0 * 1024.0);
            sb.AppendLine($"  {b.BuildKey}{current} — v{b.GameVersion} (asm {b.AssemblyVersion}, steam {b.SteamBuild}), {b.TypeCount} types, {b.MemberCount} members, {mb:0.1} MB");
        }

        return sb.ToString().TrimEnd();
    }

    private static object BuildCodePayload(CodeDiffResult r) => new
    {
        r.OldBuildKey,
        r.NewBuildKey,
        r.TotalTypeChanges,
        r.TotalMemberChanges,
        r.ByNamespace,
        r.TypeChanges,
        r.MemberChanges,
        r.LeftOut,
        r.Hint,
    };

    private static object BuildDefsPayload(DefDiffResult r) => new
    {
        r.OldBuildKey,
        r.NewBuildKey,
        r.TotalAdded,
        r.TotalRemoved,
        r.TotalModified,
        r.TotalXPathImpacts,
        r.ByDefType,
        r.Changes,
        r.LeftOut,
        r.Hint,
    };

    private static object BuildSingleImpactPayload(ModImpactReport r) => new
    {
        r.ModRoot,
        r.PackageId,
        r.OldBuildKey,
        r.NewBuildKey,
        OverallStatus = r.OverallStatus.ToString().ToLowerInvariant(),
        r.BrokenCount,
        r.AtRiskCount,
        r.Items,
    };

    private static object BuildAllImpactPayload(AllModsImpactReport r) => new
    {
        r.OldBuildKey,
        r.NewBuildKey,
        r.ModsAnalyzed,
        r.BrokenMods,
        r.AtRiskMods,
        r.FineMods,
        Mods = r.Mods.Select(BuildSingleImpactPayload).ToList(),
    };
}
