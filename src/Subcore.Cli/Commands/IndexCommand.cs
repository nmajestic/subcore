using System.CommandLine;
using System.Globalization;
using Subcore.Core.Configuration;
using Subcore.Core.Index;

namespace Subcore.Cli.Commands;

internal static class IndexCommand
{
    private static readonly Option<bool> StatusOption = new("--status") { Description = "Show indexed builds, size, age, and mode." };
    private static readonly Option<bool> PruneOption = new("--prune") { Description = "Remove older indexed builds." };
    private static readonly Option<int> KeepOption = new("--keep") { Description = "Builds to keep when pruning (current build is always kept).", DefaultValueFactory = _ => 1 };
    private static readonly Option<string?> BuildOption = new("--build") { Description = "Specific build key to remove when used with --prune.", HelpName = "build-key" };
    private static readonly Option<bool> LazyOption = new("--lazy") { Description = "Build fast IL index and defs snapshot only (decompile types on demand)." };
    private static readonly Option<bool> ForceOption = new("--force") { Description = "Rebuild the current build's index even if already cached." };
    private static readonly Option<bool> ModsOption = new("--mods") { Description = "Also incrementally index 1.7-active mod assemblies." };

    public static Command Create()
    {
        var command = new Command("index", "Build, inspect, or prune the RimWorld symbol graph and decompile cache.");
        command.Options.Add(StatusOption);
        command.Options.Add(PruneOption);
        command.Options.Add(KeepOption);
        command.Options.Add(BuildOption);
        command.Options.Add(LazyOption);
        command.Options.Add(ForceOption);
        command.Options.Add(ModsOption);
        command.SetAction(Run);
        return command;
    }

    private static int Run(ParseResult args)
    {
        var host = HostEnvironment.Current;
        var config = GlobalOptions.Config();
        var overrides = new PathOverrides(
            args.GetValue<string?>("--projects-dir"),
            args.GetValue<string?>("--game-dir"),
            args.GetValue<string?>("--mods-dir"));

        var manager = new IndexManager(host, config, overrides);
        var reporter = Reporter.For(args);
        var wantsJson = GlobalOptions.WantsJson(args);

        if (args.GetValue(StatusOption))
            return RunStatus(manager, reporter);

        if (args.GetValue(PruneOption))
            return RunPrune(manager, reporter, args.GetValue(KeepOption), args.GetValue(BuildOption));

        var fullDecompile = !args.GetValue(LazyOption);
        var force = args.GetValue(ForceOption);
        var includeMods = args.GetValue(ModsOption);

        string? lastPhase = null;
        int lastDecompilePercent = -1;

        Action<IndexProgress>? progress = wantsJson
            ? null
            : p =>
            {
                if (p.Phase == "decompile" && p.Total is > 0 && p.Completed is not null)
                {
                    var pct = (int)(p.Completed.Value * 100L / p.Total.Value);
                    var bucket = pct / 25 * 25;
                    if (lastPhase != p.Phase)
                    {
                        lastPhase = p.Phase;
                        lastDecompilePercent = bucket;
                        Console.Error.WriteLine($"[index] {p.Message}");
                    }
                    else if (bucket > lastDecompilePercent)
                    {
                        lastDecompilePercent = bucket;
                        Console.Error.WriteLine($"[index] {p.Message} ({pct}%)");
                    }

                    return;
                }

                if (lastPhase != p.Phase)
                {
                    lastPhase = p.Phase;
                    Console.Error.WriteLine($"[index] {p.Message}");
                }
            };

        var result = manager.BuildIndex(fullDecompile, force, includeMods, progress);
        var mode = result.Manifest.FullDecompileComplete ? "full" : "lazy";
        var state = result.Rebuilt ? "indexed" : "cached";
        var lines = new List<string>
        {
            $"{result.Manifest.BuildKey}: {state} ({mode}) — {result.Manifest.TypeCount} types, {result.Manifest.MemberCount} members, {result.Manifest.EdgeCount} edges ({result.TotalSeconds:0.00}s)",
            $"  db: {result.Paths.SymbolsDb}",
            $"  defs: {result.Paths.DefsSnapshotDir}",
        };

        if (result.Mods is { } mods)
        {
            lines.Add($"  mods: {mods.AssembliesIndexed} indexed, {mods.AssembliesSkipped} skipped, {mods.AssembliesRemoved} removed ({mods.ModsScanned} mods scanned)");
        }

        var warnings = result.Warnings ?? [];
        if (warnings.Count > 0)
        {
            lines.Add($"  warnings ({warnings.Count}):");
            foreach (var warning in warnings)
                lines.Add($"    - {warning}");
        }

        return reporter.Finish(
            string.Join('\n', lines),
            new
            {
                result.Manifest,
                Paths = new
                {
                    result.Paths.Root,
                    result.Paths.SymbolsDb,
                    result.Paths.SourceDir,
                    result.Paths.DefsSnapshotDir,
                },
                result.Rebuilt,
                result.DefsSnapshot,
                result.Decompile,
                result.Mods,
                Warnings = warnings,
                result.TotalSeconds,
            });
    }

    private static int RunStatus(IndexManager manager, Reporter reporter)
    {
        var builds = manager.ListBuilds();
        var text = builds.Count == 0
            ? "No indexed builds found."
            : string.Join('\n', builds.Select(b =>
            {
                var mode = b.FullDecompileComplete ? "full" : "lazy";
                var current = b.IsCurrentBuild ? " (current)" : string.Empty;
                var size = FormatBytes(b.DiskBytes);
                var age = FormatAge(DateTimeOffset.UtcNow - b.IndexedAt);
                return $"{b.BuildKey}{current}: {mode}, {b.TypeCount} types, {size}, {age} ago";
            }));

        return reporter.Finish(
            text,
            new
            {
                Builds = builds.Select(b => new
                {
                    b.BuildKey,
                    b.GameVersion,
                    b.AssemblyVersion,
                    b.SteamBuild,
                    b.IndexedAt,
                    b.IsCurrentBuild,
                    b.FullDecompileComplete,
                    Mode = b.FullDecompileComplete ? "full" : "lazy",
                    b.TypeCount,
                    b.MemberCount,
                    b.EdgeCount,
                    b.DiskBytes,
                    b.RootPath,
                }),
            });
    }

    private static int RunPrune(IndexManager manager, Reporter reporter, int keep, string? buildKey)
    {
        var result = manager.PruneBuilds(keep, buildKey);
        var text = result.RemovedBuildKeys.Count == 0
            ? $"No builds removed ({result.KeptBuildKeys.Count} kept)."
            : $"Removed {result.RemovedBuildKeys.Count} build(s) ({FormatBytes(result.BytesFreed)} freed): {string.Join(", ", result.RemovedBuildKeys)}";

        return reporter.Finish(
            text,
            new
            {
                result.RemovedBuildKeys,
                result.KeptBuildKeys,
                result.BytesFreed,
            });
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
            return $"{bytes} B";
        if (bytes < 1024 * 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.0} KB");
        if (bytes < 1024 * 1024 * 1024)
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.0} MB");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0 * 1024.0):0.00} GB");
    }

    private static string FormatAge(TimeSpan age)
    {
        if (age.TotalMinutes < 1)
            return $"{Math.Max(0, (int)age.TotalSeconds)}s";
        if (age.TotalHours < 1)
            return $"{(int)age.TotalMinutes}m";
        if (age.TotalDays < 1)
            return $"{(int)age.TotalHours}h";
        return $"{(int)age.TotalDays}d";
    }
}
