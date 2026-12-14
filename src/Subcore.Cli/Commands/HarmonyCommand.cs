using System.CommandLine;
using System.Globalization;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Index;
using Subcore.Core.Link;
using Subcore.Core.Patching;
using Subcore.Link;

namespace Subcore.Cli.Commands;

public static class HarmonyCommand
{
    public static Command Create()
    {
        var command = new Command("harmony", "Inspect IL, generate Harmony 3.0 patches, check targets, detect conflicts, and test transpilers.");
        command.Subcommands.Add(CreateIl());
        command.Subcommands.Add(CreatePatch());
        command.Subcommands.Add(CreateConflicts());
        command.Subcommands.Add(CreateTranspile());
        return command;
    }

    private static Command CreateIl()
    {
        var targetArg = new Argument<string>("target")
        {
            Description = "Target method name, Type.Member, or DocID.",
        };
        var searchOpt = new Option<string?>("--search") { Description = "Multi-step IL search pattern (e.g. \"callvirt Thing.Kill; stloc\").", HelpName = "pattern" };
        var lineOpt = new Option<int?>("--line") { Description = "C# source line to center around.", HelpName = "int" };
        var startOffsetOpt = new Option<string?>("--start-offset") { Description = "Start IL byte offset (decimal, 0x..., or IL_...).", HelpName = "offset" };
        var endOffsetOpt = new Option<string?>("--end-offset") { Description = "End IL byte offset (decimal, 0x..., or IL_...).", HelpName = "offset" };
        var startIndexOpt = new Option<int?>("--start-index") { Description = "Start instruction index.", HelpName = "int" };
        var endIndexOpt = new Option<int?>("--end-index") { Description = "End instruction index.", HelpName = "int" };
        var contextOpt = new Option<int>("--context")
        {
            Description = "Context instructions around matches or target line.",
            DefaultValueFactory = _ => 5,
        };
        var limitOpt = new Option<int>("--limit")
        {
            Description = "Maximum instructions to return.",
            DefaultValueFactory = _ => 80,
        };
        var stateMachineOpt = new Option<bool>("--state-machine") { Description = "Follow iterator/async state machine MoveNext()." };
        var includeModsOpt = new Option<bool>("--include-mods") { Description = "Include indexed mod assemblies." };
        var buildOpt = new Option<string?>("--build") { Description = "Indexed build key (defaults to current RimWorld install).", HelpName = "key" };

        var sub = new Command("il", "Inspect compact IL for a method.")
        {
            targetArg,
            searchOpt,
            lineOpt,
            startOffsetOpt,
            endOffsetOpt,
            startIndexOpt,
            endIndexOpt,
            contextOpt,
            limitOpt,
            stateMachineOpt,
            includeModsOpt,
            buildOpt,
        };

        sub.SetAction(args =>
        {
            var target = args.GetValue(targetArg) ?? string.Empty;
            var startOffset = ParseOffset(args.GetValue(startOffsetOpt), "--start-offset");
            var endOffset = ParseOffset(args.GetValue(endOffsetOpt), "--end-offset");
            var includeMods = args.GetValue(includeModsOpt);
            var buildKey = args.GetValue(buildOpt);

            var (host, config, overrides) = ReadEnv(args);
            var handle = new IndexManager(host, config, overrides).EnsureReady(buildKey, includeMods);
            var (_, redirects) = TryLoadRedirects(host, config, overrides);

            var request = new IlViewRequest(
                Target: target,
                StartOffset: startOffset,
                EndOffset: endOffset,
                StartIndex: args.GetValue(startIndexOpt),
                EndIndex: args.GetValue(endIndexOpt),
                CSharpLine: args.GetValue(lineOpt),
                Search: args.GetValue(searchOpt),
                Context: args.GetValue(contextOpt),
                Limit: args.GetValue(limitOpt),
                IncludeMods: includeMods,
                FollowStateMachine: args.GetValue(stateMachineOpt));

            var result = CompactIlReader.Read(handle, request, redirects);
            var reporter = Reporter.For(args);
            var exitCode = result.Ok ? ExitCodes.Success : ExitCodes.Failure;
            return reporter.Finish(
                CompactIlReader.FormatText(result),
                BuildIlPayload(result),
                exitCode,
                result.Error);
        });

        return sub;
    }

    private static Command CreatePatch()
    {
        var command = new Command("patch", "Generate and validate Harmony 3.0 C# patches.");
        command.Subcommands.Add(CreatePatchNew());
        command.Subcommands.Add(CreatePatchCheck());
        return command;
    }

    private static Command CreatePatchNew()
    {
        var targetArg = new Argument<string>("target")
        {
            Description = "Target method name, Type.Member, or DocID.",
        };
        var kindOpt = new Option<string>("--kind")
        {
            Description = "Patch kind: prefix, postfix, transpiler, or finalizer.",
            DefaultValueFactory = _ => SkeletonPatchKinds.Postfix,
            HelpName = "kind",
        };
        var nsOpt = new Option<string?>("--namespace") { Description = "Namespace for the generated patch class.", HelpName = "ns" };
        var classNameOpt = new Option<string?>("--class-name") { Description = "Class name for the generated patch.", HelpName = "name" };
        var modOpt = new Option<string?>("--mod") { Description = "Optional mod root for namespace/style detection.", HelpName = "path" };
        var paramOpt = new Option<string[]>("--param") { Description = "Target parameter name to inject (repeatable).", HelpName = "name" };
        var fieldOpt = new Option<string[]>("--field") { Description = "Private field name to generate AccessTools.FieldRef for (repeatable).", HelpName = "name" };
        var stateOpt = new Option<bool>("--state") { Description = "Include __state parameter." };
        var genericArgsOpt = new Option<string?>("--generic-args") { Description = "Comma-separated generic type arguments.", HelpName = "csv" };
        var includeModsOpt = new Option<bool>("--include-mods") { Description = "Include indexed mod assemblies." };
        var buildOpt = new Option<string?>("--build") { Description = "Indexed build key (defaults to current RimWorld install).", HelpName = "key" };

        var sub = new Command("new", "Generate a Harmony 3.0 C# patch skeleton.")
        {
            targetArg,
            kindOpt,
            nsOpt,
            classNameOpt,
            modOpt,
            paramOpt,
            fieldOpt,
            stateOpt,
            genericArgsOpt,
            includeModsOpt,
            buildOpt,
        };

        sub.SetAction(args =>
        {
            var target = args.GetValue(targetArg) ?? string.Empty;
            var includeMods = args.GetValue(includeModsOpt);
            var buildKey = args.GetValue(buildOpt);

            var (host, config, overrides) = ReadEnv(args);
            var handle = new IndexManager(host, config, overrides).EnsureReady(buildKey, includeMods);
            if (handle.ModsSymbolsDbPath is null)
            {
                var modsDbPath = BuildCache.ModsSymbolsDbPath(host);
                if (File.Exists(modsDbPath))
                    handle = handle with { ModsSymbolsDbPath = modsDbPath };
            }

            var (_, redirects) = TryLoadRedirects(host, config, overrides);

            var request = new PatchSkeletonRequest(
                Target: target,
                PatchKind: args.GetValue(kindOpt) ?? SkeletonPatchKinds.Postfix,
                Namespace: args.GetValue(nsOpt),
                ClassName: args.GetValue(classNameOpt),
                ModRoot: args.GetValue(modOpt),
                IncludeParams: args.GetValue(paramOpt),
                PrivateFields: args.GetValue(fieldOpt),
                IncludeState: args.GetValue(stateOpt),
                GenericTypeArgs: args.GetValue(genericArgsOpt),
                IncludeMods: includeMods);

            var result = PatchSkeletonGenerator.Generate(handle, request, redirects);
            var reporter = Reporter.For(args);
            var exitCode = result.Ok ? ExitCodes.Success : ExitCodes.Failure;
            return reporter.Finish(
                FormatPatchNewText(result),
                BuildPatchNewPayload(result),
                exitCode,
                result.Error);
        });

        return sub;
    }

    private static Command CreatePatchCheck()
    {
        var targetArg = new Argument<string?>("target")
        {
            Description = "Mod folder, packageId, name, or .dll path (defaults to current mod repo).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var modOpt = new Option<string?>("--mod") { Description = "Mod folder, packageId, or name.", HelpName = "mod" };
        var buildOpt = new Option<string?>("--build") { Description = "Indexed build key (defaults to current RimWorld install).", HelpName = "key" };

        var sub = new Command("check", "Validate compiled Harmony patches against the symbol graph.")
        {
            targetArg,
            modOpt,
            buildOpt,
        };

        sub.SetAction(args =>
        {
            var target = args.GetValue(targetArg);
            var modOptVal = args.GetValue(modOpt);
            var modArg = !string.IsNullOrWhiteSpace(target) ? target : modOptVal;
            var buildKey = args.GetValue(buildOpt);

            var (host, config, overrides) = ReadEnv(args);
            var handle = new IndexManager(host, config, overrides).EnsureReady(buildKey, includeMods: false);
            var (gameDir, redirects) = TryLoadRedirects(host, config, overrides);
            var reporter = Reporter.For(args);

            PatchCheckReport report;
            if (!string.IsNullOrWhiteSpace(modArg) &&
                modArg.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
                File.Exists(modArg))
            {
                var fullDll = Path.GetFullPath(modArg);
                report = HarmonyPatchChecker.CheckAssemblies(
                    handle,
                    [fullDll],
                    Path.GetFileNameWithoutExtension(fullDll),
                    gameDir,
                    redirects: redirects);
            }
            else
            {
                var (targetPkg, _, targetRoot) = DefQueryService.ResolveTargetMod(host, config, overrides, modArg);
                if (targetRoot is null)
                {
                    var message = string.IsNullOrWhiteSpace(modArg)
                        ? "No target mod found in current directory. Pass a mod path, packageId, name, or .dll path."
                        : $"Mod '{modArg}' not found.";
                    return reporter.Error(message);
                }

                report = HarmonyPatchChecker.CheckMod(handle, targetRoot, gameDir, targetPkg, redirects);
            }

            var exitCode = report.Ok ? ExitCodes.Success : ExitCodes.Failure;
            return reporter.Finish(
                HarmonyPatchChecker.FormatReport(report),
                BuildPatchCheckPayload(report),
                exitCode);
        });

        return sub;
    }

    private static Command CreateConflicts()
    {
        var targetArg = new Argument<string?>("target")
        {
            Description = "Mod folder, packageId, or name (defaults to current mod repo unless --all is set).",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var allOpt = new Option<bool>("--all") { Description = "Summarize most-patched methods across all installed mods." };
        var modOpt = new Option<string?>("--mod") { Description = "Mod folder, packageId, or name.", HelpName = "mod" };
        var limitOpt = new Option<int>("--limit")
        {
            Description = "Maximum conflict or hot-method entries to return.",
            DefaultValueFactory = _ => 25,
        };
        var buildOpt = new Option<string?>("--build") { Description = "Indexed build key (defaults to current RimWorld install).", HelpName = "key" };
        var runtimeOpt = new Option<bool>("--runtime") { Description = "Inspect live Harmony patches from a running test game via Subcore Link." };
        var profileOpt = new Option<string?>("--profile") { Description = "Test profile name when using --runtime.", HelpName = "name" };

        var sub = new Command("conflicts", "Detect Harmony patch conflicts with installed mods.")
        {
            targetArg,
            allOpt,
            modOpt,
            limitOpt,
            buildOpt,
            runtimeOpt,
            profileOpt,
        };

        sub.SetAction(args =>
        {
            var target = args.GetValue(targetArg);
            var all = args.GetValue(allOpt);
            var modOptVal = args.GetValue(modOpt);
            var modArg = !string.IsNullOrWhiteSpace(target) ? target : modOptVal;
            var limit = args.GetValue(limitOpt);
            var buildKey = args.GetValue(buildOpt);
            var runtime = args.GetValue(runtimeOpt);
            var profile = args.GetValue(profileOpt);

            var (host, config, overrides) = ReadEnv(args);
            var reporter = Reporter.For(args);

            if (runtime)
            {
                string? targetPkg = null;
                if (!all)
                {
                    try
                    {
                        var (resolvedPkg, _, _) = DefQueryService.ResolveTargetMod(host, config, overrides, modArg);
                        targetPkg = resolvedPkg;
                    }
                    catch (SubcoreException) when (!string.IsNullOrWhiteSpace(modArg))
                    {
                        // In --runtime mode, a packageId may exist in the live game even without a local project/mods folder.
                    }

                    if (string.IsNullOrWhiteSpace(targetPkg))
                        targetPkg = modArg?.Trim();
                    if (string.IsNullOrWhiteSpace(targetPkg))
                        return reporter.Error("No target mod found in current directory. Pass a mod path, packageId, name, or --all.");
                }

                using var client = LinkClient.ConnectActiveAsync(host, profile).GetAwaiter().GetResult();
                var json = client.CallAsync(LinkMethods.HarmonyPatches, new { limit = 500 }).GetAwaiter().GetResult();
                var snapshot = RuntimeHarmonyConflicts.ParseSnapshot(json);
                var runtimeReport = RuntimeHarmonyConflicts.Analyze(snapshot, targetPkg, all, limit);
                var runtimeExitCode = runtimeReport.Ok ? ExitCodes.Success : ExitCodes.Failure;
                var header = snapshot.HarmonyVersion is not null
                    ? $"Live runtime Harmony patches (Harmony {snapshot.HarmonyVersion}):"
                    : "Live runtime Harmony patches:";
                var formatted = $"{header}\n{HarmonyConflictDetector.FormatReport(runtimeReport)}";
                return reporter.Finish(
                    formatted,
                    BuildConflictPayload(runtimeReport),
                    runtimeExitCode,
                    runtimeReport.Error);
            }

            var handle = new IndexManager(host, config, overrides).EnsureReady(buildKey, includeMods: true);
            var (gameDir, redirects) = TryLoadRedirects(host, config, overrides);

            HarmonyConflictReport report;
            if (all)
            {
                report = HarmonyConflictDetector.AnalyzeAll(handle, gameDir, redirects, limit);
            }
            else
            {
                var (targetPkg, _, targetRoot) = DefQueryService.ResolveTargetMod(host, config, overrides, modArg);
                if (targetRoot is null)
                {
                    var message = string.IsNullOrWhiteSpace(modArg)
                        ? "No target mod found in current directory. Pass a mod path, packageId, name, or --all."
                        : $"Mod '{modArg}' not found.";
                    return reporter.Error(message);
                }

                report = HarmonyConflictDetector.DetectForMod(handle, targetRoot, gameDir, targetPkg, redirects, limit);
            }

            var exitCode = report.Ok ? ExitCodes.Success : ExitCodes.Failure;
            return reporter.Finish(
                HarmonyConflictDetector.FormatReport(report),
                BuildConflictPayload(report),
                exitCode,
                report.Error);
        });

        return sub;
    }

    private static Command CreateTranspile()
    {
        var command = new Command("transpile", "Verify IL patterns and dry-run Harmony transpilers.");
        command.Subcommands.Add(CreateTranspileMatch());
        return command;
    }

    private static Command CreateTranspileMatch()
    {
        var targetArg = new Argument<string?>("target")
        {
            Description = "Target method name or DocID.",
            Arity = ArgumentArity.ZeroOrOne,
        };
        var patternOpt = new Option<string?>("--pattern") { Description = "IL search pattern to verify a unique 1-hit match.", HelpName = "pattern" };
        var modOpt = new Option<string?>("--mod") { Description = "Mod folder or .dll path to dry-run compiled transpiler(s).", HelpName = "path" };
        var transpilerOpt = new Option<string?>("--transpiler") { Description = "Specific transpiler Type.Method in --mod.", HelpName = "Type.Method" };
        var contextOpt = new Option<int>("--context")
        {
            Description = "Context instructions around matches.",
            DefaultValueFactory = _ => 3,
        };
        var stateMachineOpt = new Option<bool>("--state-machine") { Description = "Follow iterator/async state machine MoveNext()." };
        var includeModsOpt = new Option<bool>("--include-mods") { Description = "Include indexed mod assemblies." };
        var timeoutOpt = new Option<int>("--timeout")
        {
            Description = "Timeout in seconds for transpiler dry-run.",
            DefaultValueFactory = _ => 15,
        };
        var buildOpt = new Option<string?>("--build") { Description = "Indexed build key (defaults to current RimWorld install).", HelpName = "key" };

        var sub = new Command("match", "Match an IL pattern or dry-run compiled transpiler(s).")
        {
            targetArg,
            patternOpt,
            modOpt,
            transpilerOpt,
            contextOpt,
            stateMachineOpt,
            includeModsOpt,
            timeoutOpt,
            buildOpt,
        };

        sub.SetAction(args =>
        {
            var target = args.GetValue(targetArg);
            var pattern = args.GetValue(patternOpt);
            var modArg = args.GetValue(modOpt);
            var transpiler = args.GetValue(transpilerOpt);
            var context = args.GetValue(contextOpt);
            var stateMachine = args.GetValue(stateMachineOpt);
            var includeMods = args.GetValue(includeModsOpt);
            var timeout = args.GetValue(timeoutOpt);
            var buildKey = args.GetValue(buildOpt);

            var (host, config, overrides) = ReadEnv(args);
            var handle = new IndexManager(host, config, overrides).EnsureReady(buildKey, includeMods);
            var (gameDir, redirects) = TryLoadRedirects(host, config, overrides);
            var reporter = Reporter.For(args);

            if (!string.IsNullOrWhiteSpace(pattern))
            {
                if (string.IsNullOrWhiteSpace(target))
                    return reporter.Error("Target method is required when --pattern is specified.");

                var request = new TranspileMatchRequest(
                    Target: target,
                    Pattern: pattern,
                    Context: context,
                    IncludeMods: includeMods,
                    FollowStateMachine: stateMachine);
                var result = TranspilerMatchService.MatchPattern(handle, request, redirects);
                var exitCode = result.Ok ? ExitCodes.Success : ExitCodes.Failure;
                return reporter.Finish(
                    TranspilerMatchService.FormatMatchResult(result),
                    BuildTranspileMatchPayload(result),
                    exitCode,
                    result.Error);
            }

            if (!string.IsNullOrWhiteSpace(modArg) || !string.IsNullOrWhiteSpace(transpiler))
            {
                var assemblyPaths = ResolveModAssemblies(host, config, overrides, modArg, out var resolveError);
                if (resolveError is not null)
                    return reporter.Error(resolveError);

                var searchDirs = gameDir is not null && Directory.Exists(gameDir)
                    ? new[] { Path.GetFullPath(gameDir) }
                    : null;

                if (!string.IsNullOrWhiteSpace(transpiler) && !string.IsNullOrWhiteSpace(target))
                {
                    var (typeFullName, methodName) = SplitTranspilerSpec(transpiler);
                    var selectedAssembly = FindAssemblyContainingType(assemblyPaths, typeFullName, redirects, searchDirs)
                        ?? assemblyPaths[0];

                    var dryRun = TranspilerMatchService.DryRunTranspiler(
                        handle,
                        target,
                        selectedAssembly,
                        typeFullName,
                        methodName,
                        gameDir,
                        timeout,
                        includeMods);

                    var exitCode = dryRun.Ok ? ExitCodes.Success : ExitCodes.Failure;
                    return reporter.Finish(
                        TranspilerMatchService.FormatDryRunResult(dryRun),
                        BuildDryRunPayload(handle.BuildKey, [dryRun]),
                        exitCode,
                        dryRun.Error);
                }

                var transpilerPatches = new List<DiscoveredHarmonyPatch>();
                foreach (var asmPath in assemblyPaths)
                {
                    var scan = HarmonyPatchReader.ReadAssembly(asmPath, redirects: redirects, additionalSearchDirs: searchDirs);
                    foreach (var patch in scan.Patches)
                    {
                        if (patch.Kind != HarmonyPatchKind.Transpiler)
                            continue;

                        if (!string.IsNullOrWhiteSpace(transpiler))
                        {
                            var (typeFullName, methodName) = SplitTranspilerSpec(transpiler);
                            if (!MatchesTypeAndMethod(patch, typeFullName, methodName))
                                continue;
                        }

                        if (!string.IsNullOrWhiteSpace(target) && !MatchesTargetFilter(patch, target))
                            continue;

                        transpilerPatches.Add(patch);
                    }
                }

                if (transpilerPatches.Count == 0)
                    return reporter.Error("No matching Harmony transpiler patches found.");

                var dryRuns = new List<TranspilerDryRunResult>(transpilerPatches.Count);
                foreach (var patch in transpilerPatches)
                {
                    var patchTarget = FormatPatchTarget(patch);
                    if (string.IsNullOrWhiteSpace(patchTarget))
                    {
                        dryRuns.Add(new TranspilerDryRunResult(
                            Ok: false,
                            TargetSignature: patch.PatchClassFullName + "." + patch.PatchMethodName,
                            TranspilerFullName: $"{patch.PatchClassFullName}.{patch.PatchMethodName}",
                            OriginalInstructionCount: 0,
                            ResultInstructionCount: 0,
                            ChangedInstructionCount: 0,
                            FirstChangedIndex: null,
                            DiffSummary: [],
                            ValidationErrors: [],
                            ExceptionType: null,
                            Error: "Transpiler patch has a dynamic or unresolved target method; pass <target> explicitly."));
                        continue;
                    }

                    dryRuns.Add(TranspilerMatchService.DryRunTranspiler(
                        handle,
                        patchTarget,
                        patch.AssemblyPath,
                        patch.PatchClassFullName,
                        patch.PatchMethodName,
                        gameDir,
                        timeout,
                        includeMods));
                }

                var allOk = dryRuns.All(r => r.Ok);
                var text = string.Join("\n\n", dryRuns.Select(TranspilerMatchService.FormatDryRunResult));
                return reporter.Finish(
                    text,
                    BuildDryRunPayload(handle.BuildKey, dryRuns),
                    allOk ? ExitCodes.Success : ExitCodes.Failure);
            }

            return reporter.Error("Provide --pattern <il-pattern> (with a target method) or --mod <mod> to dry-run compiled transpilers.");
        });

        return sub;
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

    private static (string? GameDir, AssemblyRedirects Redirects) TryLoadRedirects(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides)
    {
        try
        {
            var gameDir = new PathResolver(host, config, overrides).GameDir().Path;
            return (gameDir, AssemblyRedirects.LoadFromGameDir(gameDir));
        }
        catch (SubcoreException)
        {
            return (null, AssemblyRedirects.Empty);
        }
    }

    private static int? ParseOffset(string? raw, string optionName)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("IL_", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(trimmed[3..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var ilOffset) && ilOffset >= 0)
                return ilOffset;
            throw new SubcoreException($"Invalid {optionName} value '{raw}'. Expected a non-negative integer, 0x... hex offset, or IL_... label.");
        }

        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(trimmed[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hexOffset) && hexOffset >= 0)
                return hexOffset;
            throw new SubcoreException($"Invalid {optionName} value '{raw}'. Expected a non-negative integer, 0x... hex offset, or IL_... label.");
        }

        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var decOffset) && decOffset >= 0)
            return decOffset;

        throw new SubcoreException($"Invalid {optionName} value '{raw}'. Expected a non-negative integer, 0x... hex offset, or IL_... label.");
    }

    private static IReadOnlyList<string> ResolveModAssemblies(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides,
        string? modArg,
        out string? error)
    {
        if (!string.IsNullOrWhiteSpace(modArg) &&
            modArg.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) &&
            File.Exists(modArg))
        {
            error = null;
            return [Path.GetFullPath(modArg)];
        }

        var (_, _, targetRoot) = DefQueryService.ResolveTargetMod(host, config, overrides, modArg);
        if (targetRoot is null)
        {
            error = string.IsNullOrWhiteSpace(modArg)
                ? "No target mod found in current directory. Pass --mod <path|packageId|name|.dll>."
                : $"Mod '{modArg}' not found.";
            return [];
        }

        var assemblies = ModAssemblyIndexer.ResolveActiveAssemblyPaths(targetRoot);
        if (assemblies.Count == 0)
        {
            error = $"No active assemblies found for mod '{targetRoot}'.";
            return [];
        }

        error = null;
        return assemblies;
    }

    private static (string TypeFullName, string MethodName) SplitTranspilerSpec(string spec)
    {
        var trimmed = spec.Trim();
        var lastDot = trimmed.LastIndexOf('.');
        if (lastDot <= 0 || lastDot == trimmed.Length - 1)
            return (trimmed, "Transpiler");

        return (trimmed[..lastDot], trimmed[(lastDot + 1)..]);
    }

    private static string? FindAssemblyContainingType(
        IReadOnlyList<string> assemblyPaths,
        string typeFullName,
        AssemblyRedirects redirects,
        string[]? searchDirs)
    {
        foreach (var path in assemblyPaths)
        {
            var scan = HarmonyPatchReader.ReadAssembly(path, redirects: redirects, additionalSearchDirs: searchDirs);
            if (scan.Patches.Any(p =>
                    p.PatchClassFullName.Equals(typeFullName, StringComparison.Ordinal) ||
                    p.PatchClassFullName.EndsWith("." + typeFullName, StringComparison.Ordinal)))
            {
                return path;
            }
        }

        return null;
    }

    private static bool MatchesTypeAndMethod(DiscoveredHarmonyPatch patch, string typeFullName, string methodName)
    {
        var typeMatches = patch.PatchClassFullName.Equals(typeFullName, StringComparison.Ordinal)
            || patch.PatchClassFullName.EndsWith("." + typeFullName, StringComparison.Ordinal);
        return typeMatches && patch.PatchMethodName.Equals(methodName, StringComparison.Ordinal);
    }

    private static bool MatchesTargetFilter(DiscoveredHarmonyPatch patch, string targetFilter)
    {
        var combined = FormatPatchTarget(patch);
        if (combined is not null && combined.Contains(targetFilter, StringComparison.OrdinalIgnoreCase))
            return true;

        return (patch.TargetTypeFullName?.Contains(targetFilter, StringComparison.OrdinalIgnoreCase) ?? false)
            || (patch.TargetMethodName?.Contains(targetFilter, StringComparison.OrdinalIgnoreCase) ?? false);
    }

    private static string? FormatPatchTarget(DiscoveredHarmonyPatch patch)
    {
        if (string.IsNullOrWhiteSpace(patch.TargetTypeFullName) || string.IsNullOrWhiteSpace(patch.TargetMethodName))
            return null;

        return $"{patch.TargetTypeFullName}.{patch.TargetMethodName}";
    }

    private static string FormatPatchNewText(PatchSkeletonResult result)
    {
        if (!result.Ok)
        {
            var errLines = new List<string>();
            if (!string.IsNullOrWhiteSpace(result.Error))
                errLines.Add($"Error: {result.Error}");
            if (result.AmbiguousMatches is { Count: > 0 })
            {
                errLines.Add("Candidates:");
                foreach (var candidate in result.AmbiguousMatches)
                    errLines.Add($"  - {candidate}");
            }
            return string.Join('\n', errLines);
        }

        var lines = new List<string>();
        foreach (var warning in result.Warnings)
            lines.Add($"WARN: {warning}");

        if (!string.IsNullOrWhiteSpace(result.Code))
            lines.Add(result.Code);

        if (!string.IsNullOrWhiteSpace(result.BootstrapSnippet))
            lines.Add($"# Bootstrap: {result.BootstrapSnippet}");

        return string.Join('\n', lines);
    }

    private static object BuildIlPayload(IlViewResult r) => new
    {
        r.BuildKey,
        r.Target,
        r.MemberId,
        r.Signature,
        r.AssemblyName,
        r.SourceFile,
        r.StartLine,
        r.EndLine,
        r.IsStateMachineBody,
        r.StateMachineNote,
        r.Locals,
        r.TotalInstructions,
        r.LeftOut,
        r.Instructions,
        r.Matches,
        r.Hint,
        r.AmbiguousMatches,
    };

    private static object BuildPatchNewPayload(PatchSkeletonResult r) => new
    {
        r.BuildKey,
        r.Target,
        r.PatchKind,
        r.ResolvedMemberId,
        r.ResolvedSignature,
        r.TargetAssembly,
        r.SuggestedFileName,
        r.Code,
        r.BootstrapSnippet,
        r.Warnings,
        r.AmbiguousMatches,
    };

    private static object BuildPatchCheckPayload(PatchCheckReport r) => new
    {
        r.BuildKey,
        r.TargetMod,
        r.TotalPatches,
        r.OkCount,
        r.ErrorCount,
        r.WarningCount,
        r.DynamicCount,
        r.Items,
        r.ObsoleteApiCalls,
        r.ScanWarnings,
    };

    private static object BuildConflictPayload(HarmonyConflictReport r) => new
    {
        r.BuildKey,
        r.AllMode,
        r.TargetMod,
        r.InstalledModsScanned,
        r.InstalledAssembliesScanned,
        r.TargetModPatchCount,
        r.ConflictingMethodCount,
        r.HighRiskCount,
        r.LeftOut,
        r.Conflicts,
        r.HotMethods,
        r.Warnings,
        r.Hint,
    };

    private static object BuildTranspileMatchPayload(TranspileMatchResult r) => new
    {
        r.BuildKey,
        r.Target,
        r.MemberId,
        r.Signature,
        r.Pattern,
        r.Status,
        r.MatchCount,
        r.Matches,
        r.CodeMatcherSnippet,
        r.Hint,
        r.AmbiguousMatches,
    };

    private static object BuildDryRunPayload(string buildKey, IReadOnlyList<TranspilerDryRunResult> results) => new
    {
        BuildKey = buildKey,
        Mode = "dry_run",
        Total = results.Count,
        Passed = results.Count(r => r.Ok),
        Failed = results.Count(r => !r.Ok),
        Results = results,
    };
}
