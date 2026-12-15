using System.CommandLine;
using System.Diagnostics;
using System.Text.Json.Nodes;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.HotReload;
using Subcore.Core.Launch;
using Subcore.Core.Link;
using Subcore.Core.Logs;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Cli.Commands;

/// <summary>Mutable per-watch-session state for incremental XML and C# hot reload.</summary>
public sealed class HotReloadWatchState
{
    public IReadOnlySet<DefKey>? PreviousDefs { get; set; }

    public CSharpHotReloadSession? CSharpSession { get; set; }

    public bool HarmonyLoaded { get; set; }
}

/// <summary>Outcome of a single hot-reload batch in <c>subcore deploy --watch</c>.</summary>
public sealed record HotReloadBatchResult(
    bool Ok,
    bool RestartRequired,
    string Summary,
    IReadOnlyList<string> Errors,
    IReadOnlyList<string> RestartReasons);

/// <summary><c>subcore deploy</c>, for one mod or for every mod in the projects folder.</summary>
public static class DeployCommand
{
    private static readonly Option<bool> All =
        ModCommands.Flag("--all", "Deploy every mod in the projects folder. One that fails does not stop the rest.");

    private static readonly Option<bool> Watch =
        ModCommands.Flag("--watch", "Keep running, and deploy again when the mod's files change. Prints like --compact.");

    private static readonly Option<bool> HotReload =
        ModCommands.Flag("--hot-reload", "With --watch, push XML, texture, and C# changes to a connected test game without restarting.");

    private static readonly Option<bool> Hot =
        ModCommands.Flag("--hot", "Smart delta sync (XML, textures, C# hot reload) against a running test game, falling back to restart on rude edits.");

    private static readonly Option<bool> NoRestart =
        ModCommands.Flag("--no-restart", "With --hot, report restart_required instead of falling back to build, deploy, and restart.");

    private static readonly Option<string?> Socket = new("--socket")
    {
        Description = "With --hot, direct Subcore Link Unix socket path to connect to.",
        HelpName = "path",
    };

    private static readonly Option<bool> Takeover =
        ModCommands.Flag("--takeover", "Delete copies of the mod that Subcore did not make, and deploy in their place.");

    private static readonly Option<bool> Launch = ModCommands.Flag(
        "--launch",
        $"Then restart the test game with the mod, and show the errors in its log. Goes with {string.Join(", ", LaunchCommand.Shared.Select(option => option.Name))}.");

    public static Command Create()
    {
        var command = new Command("deploy", "Build and test the mod, and install it in the game's mods folder.")
        {
            ModCommands.Folder, All, Watch, HotReload, Hot, NoRestart, Socket, Takeover,
            ModCommands.GameRefs, ModCommands.NoBuild, ModCommands.NoTest, ModCommands.Compact, Launch,
        };
        foreach (var option in LaunchCommand.Shared)
            command.Options.Add(option);
        command.Validators.Add(result =>
        {
            if (result.GetValue(All) && result.GetResult(ModCommands.Folder) is { Implicit: false })
                result.AddError("Pass a mod or --all, not both.");
            if (result.GetValue(All) && result.GetValue(Watch))
                result.AddError("--watch works on one mod, so it cannot be combined with --all.");
            if (result.GetValue(All) && result.GetValue(Launch))
                result.AddError("--launch works on one mod, so it cannot be combined with --all.");
            if (result.GetValue(All) && result.GetValue(Hot))
                result.AddError("--hot works on one mod, so it cannot be combined with --all.");
            if (result.GetValue(Watch) && result.GetValue(Hot))
                result.AddError("Use --watch --hot-reload instead of combining --watch and --hot.");
            if (result.GetValue(HotReload) && !result.GetValue(Watch))
                result.AddError("--hot-reload only works together with --watch.");
            if (result.GetValue(NoRestart) && !result.GetValue(Hot))
                result.AddError("--no-restart only works together with --hot.");
            if (result.GetResult(Socket) is { Implicit: false } && !result.GetValue(Hot))
                result.AddError("--socket only works together with --hot.");
            if (!result.GetValue(Launch) && !result.GetValue(Hot))
            {
                foreach (var option in LaunchCommand.Shared.Where(option => result.GetResult(option) is { Implicit: false }))
                    result.AddError($"{option.Name} only works together with --launch or --hot.");
            }
        });
        command.SetAction((args, ct) =>
        {
            if (args.GetValue(All))
                return Task.FromResult(DeployAll(args));
            if (args.GetValue(Hot))
                return DeployHotAsync(args, ct);
            if (args.GetValue(Launch))
                LaunchCommand.CheckSetup(args);
            if (args.GetValue(Watch))
                return Task.FromResult(DeployOnChanges(args));
            return Task.FromResult(DeployOne(args, Reporter.For(args), () => ModCommands.Tasks(args, ModCommands.FindMod(args)), rebuild: true, (reporter, mod) =>
            {
                using var signals = new StopSignals();
                return LaunchAndReadLog(args, reporter, mod, signals.Token);
            }));
        });
        return command;
    }

    /// <summary>Deploys one mod, and goes on with <paramref name="launch"/> when that worked and <c>--launch</c> was given.</summary>
    private static int DeployOne(
        ParseResult args, Reporter reporter, Func<ModTasks> prepare, bool rebuild, Func<Reporter, ModRepo, NextResult> launch)
    {
        var launches = args.GetValue(Launch);
        if (launches)
        {
            // So the JSON object has them too when it does not get that far.
            reporter.SetPart("launch", null);
            reporter.SetPart("log", null);
        }

        var modsDir = GlobalOptions.Paths(args).ModsDir().Path;
        ModRepo? deployedMod = null;
        var exitCode = reporter.Run(
            () =>
            {
                var tasks = prepare();
                deployedMod = tasks.Mod;
                return tasks;
            },
            tasks => Steps(args, tasks, modsDir, rebuild),
            launches ? mod => launch(reporter, mod) : null);

        if (exitCode == ExitCodes.Success && deployedMod is not null)
        {
            var deployedModDir = Path.Combine(modsDir, deployedMod.FolderName);
            CSharpHotReloadCoordinator.TryCaptureDeployBaselines(HostEnvironment.Current, deployedMod, deployedModDir);
        }

        return exitCode;
    }

    private static async Task<int> DeployHotAsync(ParseResult args, CancellationToken ct)
    {
        var reporter = Reporter.For(args);
        try
        {
            var mod = ModCommands.FindMod(args);
            var options = new SmartSyncOptions(
                Profile: args.GetValue<string>("--profile"),
                SocketPath: args.GetValue(Socket),
                NoRestart: args.GetValue(NoRestart),
                NoTest: args.GetValue(ModCommands.NoTest),
                NoBuild: args.GetValue(ModCommands.NoBuild),
                Takeover: args.GetValue(Takeover),
                GameRefs: args.GetValue(ModCommands.GameRefs),
                NoMap: args.GetValue<bool>("--no-map"),
                Strict: args.GetValue<bool>("--strict"),
                ShowWindow: args.GetValue<string>("--window") == "visible",
                TimeoutSeconds: args.GetValue<int>("--timeout"));

            var service = new SmartSyncService(
                HostEnvironment.Current,
                CSharpHotReloadCoordinator.Shared,
                GlobalOptions.Config(),
                GlobalOptions.Paths(args));

            var result = await service.SmartSyncAsync(mod, options, ct).ConfigureAwait(false);
            var exitCode = result.Ok ? ExitCodes.Success : ExitCodes.Failure;
            return reporter.Finish(
                result.Summary,
                new
                {
                    Mod = new { mod.PackageId, mod.Version, Path = mod.Root },
                    result.Mode,
                    result.HotReloaded,
                    result.RestartRequired,
                    result.Restarted,
                    result.ChangedXmlCount,
                    result.ChangedTextureCount,
                    result.ChangedCSharpCount,
                    result.UpdatedMethodsCount,
                    result.RudeEdits,
                    result.RestartReasons,
                    result.ElapsedSeconds,
                    result.Summary,
                    result.Pid,
                },
                exitCode,
                result.Ok ? null : result.Error ?? result.Summary);
        }
        catch (Exception ex) when (Reporter.IsExpected(ex) || ex is OperationCanceledException or TimeoutException)
        {
            return reporter.Error(ex.Message);
        }
    }

    /// <summary>Closes the running test game, starts a new one, and shows what its log says once it has loaded.</summary>
    /// <param name="started">Gets the game when it is ready, before its log is read, because reading that can fail.</param>
    private static NextResult LaunchAndReadLog(
        ParseResult args, Reporter reporter, ModRepo mod, CancellationToken stop, Action<LaunchedGame>? started = null)
    {
        var launch = LaunchCommand.Launch(args, mod, restart: true, stop);
        if (launch.Game is { } game)
            started?.Invoke(game);
        reporter.SetPart("launch", launch.Details);

        LogSummary? summary = null;
        try
        {
            // Without a path the game did not start, and the log is the one of an earlier run.
            if (launch.Failure is null)
                summary = RunLog.Open(TestProfile.Open(HostEnvironment.Current, launch.Profile)).ReadAfter(LaunchCommand.TimeBeforeLog(args), stop);
            else if (launch.Failure is LaunchException { Log: not null })
                summary = RunLog.Open(TestProfile.Open(HostEnvironment.Current, launch.Profile)).Read();
        }
        catch (Exception e) when (launch.Failure is not null && Reporter.IsExpected(e))
        {
            // The game ended before it wrote a log. The launch's own problem says more.
        }

        reporter.SetPart("log", summary is null ? null : LogCommand.Details(summary));
        if (launch.Failure is not null)
        {
            var text = summary?.ToText() ?? "";
            var error = launch.Failure is LaunchException failure ? failure.WithoutEntryIn(text) : launch.Failure.Message;
            return new NextResult($"FAIL launch {mod.FolderName}\n{text}".TrimEnd(), launch.ExitCode, error);
        }

        if (stop.IsCancellationRequested)
        {
            GameStopper.Stop(launch.Game!.Profile, launch.Game.Pid);
            return new NextResult(
                $"FAIL launch {mod.FolderName}", ExitCodes.LaunchFailed, "Interrupted before the log was complete, so the game was closed.");
        }

        return new NextResult(summary!.ToText(), LogCommand.ExitCode(summary));
    }

    private static int DeployAll(ParseResult args)
    {
        var mode = ModCommands.Mode(args);
        var total = Stopwatch.StartNew();
        var paths = GlobalOptions.Paths(args);
        var modsDir = paths.ModsDir().Path;
        var projectsDir = paths.ProjectsDir().Path;
        var projects = ProjectMods.Find(projectsDir, GlobalOptions.Config().IgnoreProjects);
        if (projects.Mods.Count == 0)
            throw new SubcoreException($"There are no mods to deploy in {projectsDir}. A mod is a folder with About/About.xml.");

        List<string> deployed = [], failed = [];
        List<JsonObject> results = [];
        var exitCode = ExitCodes.Success;
        foreach (var project in projects.Mods)
        {
            var name = Path.GetFileName(project.Folder);
            if (mode == OutputMode.Full)
                Console.WriteLine($"=== {name}");

            var result = Reporter.For(args, results.Add).Run(
                () => ModCommands.Tasks(args, project.Mod ?? throw new SubcoreException(project.Problem!)),
                tasks => Steps(args, tasks, modsDir));
            (result == ExitCodes.Success ? deployed : failed).Add(name);

            // One mod that does not build decides the exit code, whatever else failed.
            if (exitCode != ExitCodes.BuildFailed && result != ExitCodes.Success)
                exitCode = result;
            if (mode == OutputMode.Full)
                Console.WriteLine();
        }

        var lists = new[] { ("deployed", deployed), ("failed", failed), ("ignored", projects.Ignored) }
            .Where(list => list.Item2.Count > 0)
            .Select(list => $"{list.Item1} {string.Join(", ", list.Item2)}");
        return Reporter.For(args).Finish(
            $"{(failed.Count == 0 ? "PASS" : "FAIL")} deploy --all: {string.Join("; ", lists)} ({total.Elapsed.TotalSeconds:0.0}s)",
            new { Mods = results, projects.Ignored },
            exitCode);
    }

    private sealed record CSharpReloadRpcResult(
        bool Ok,
        bool Applied,
        bool RestartRequired,
        int RegeneratedPatches,
        double ElapsedMs,
        string Summary,
        string? RestartReason);

    private static int DeployOnChanges(ParseResult args)
    {
        var mode = GlobalOptions.WantsJson(args) ? OutputMode.Json : OutputMode.Compact;
        var launches = args.GetValue(Launch);
        var hotReloadRequested = args.GetValue(HotReload);
        using var signals = launches ? new StopSignals() : null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(signals?.Token ?? CancellationToken.None);
        if (!launches)
        {
            Console.CancelKeyPress += (_, e) =>
            {
                // The terminal also sends Ctrl+C to a running build, which ends it. An install in progress
                // gets to finish, unless Ctrl+C is pressed again.
                e.Cancel = !stop.IsCancellationRequested;
                stop.Cancel();
            };
        }

        var root = ModCommands.FindMod(args).Root;
        if (mode == OutputMode.Compact)
            Console.WriteLine($"Watching {root}. Press Ctrl+C to stop{(launches ? " and close the test game" : "")}.");

        var hotReloadState = new HotReloadWatchState();
        LaunchedGame? game = null;
        try
        {
            new ModWatcher(root, Redeploy, builds: !args.GetValue(ModCommands.NoBuild)).Run(stop.Token);
        }
        finally
        {
            hotReloadState.CSharpSession?.Dispose();
            // Not a game that someone else started since then.
            if (game is not null)
                GameStopper.Stop(game.Profile, game.Pid);
        }

        // A failed deploy does not end the watch, so it does not decide the exit code either.
        return ExitCodes.Success;

        bool Redeploy(WatchBatch batch)
        {
            var mod = ModRepo.Open(root);
            var modsDir = GlobalOptions.Paths(args).ModsDir().Path;
            var deployedModDir = Path.Combine(modsDir, mod.FolderName);

            if (batch.Changes.Count > 0)
            {
                var socketPath = LinkSocketPaths.ResolveActiveSocketPath(HostEnvironment.Current, game?.Profile.Name);
                if (socketPath is not null)
                {
                    if (hotReloadState.PreviousDefs is null)
                        hotReloadState.PreviousDefs = XmlHotReloader.SnapshotModDefs(mod.Root);

                    try
                    {
                        using var linkClient = LinkClient.ConnectAsync(socketPath, ct: stop.Token).GetAwaiter().GetResult();
                        var result = TryHotReloadChangesAsync(
                            mod, deployedModDir, batch.Changes, linkClient, hotReloadState, stop.Token)
                            .GetAwaiter().GetResult();

                        if (result is not null)
                        {
                            var reporter = new Reporter(args.CommandResult.Command.Name, mode);
                            var exit = result.Ok && !result.RestartRequired ? ExitCodes.Success : ExitCodes.Failure;
                            reporter.Finish(
                                result.Summary,
                                new
                                {
                                    HotReload = true,
                                    result.RestartRequired,
                                    result.Errors,
                                    result.RestartReasons,
                                },
                                exit,
                                exit == ExitCodes.Success ? null : result.Summary);
                            return result.Ok && !result.RestartRequired;
                        }
                    }
                    catch (Exception ex) when (Reporter.IsExpected(ex) && !stop.IsCancellationRequested)
                    {
                        if (mode == OutputMode.Compact)
                            Console.WriteLine($"Hot reload failed ({ex.Message}); falling back to full deploy.");
                    }
                }
                else if (hotReloadRequested && mode == OutputMode.Compact)
                {
                    Console.WriteLine("Hot reload skipped (no active Link socket); falling back to full deploy.");
                }
            }

            var deployed = false;
            // The mod is opened again each time, because its config and load folders can change too.
            var exitCode = DeployOne(
                args, new Reporter(args.CommandResult.Command.Name, mode),
                () => ModCommands.Tasks(args, ModRepo.Open(root), capture: true), batch.Rebuild, (reporter, deployedMod) =>
                {
                    deployed = true;
                    // A launch that fails early leaves the game from before running.
                    return LaunchAndReadLog(args, reporter, deployedMod, stop.Token, started => game = started);
                });

            if (exitCode == ExitCodes.Success)
                TryCaptureHotReloadBaseline(mod, deployedModDir, hotReloadState);

            return deployed || exitCode == ExitCodes.Success;
        }
    }

    /// <summary>
    /// Attempts to hot-reload changed XML, texture, and C# files over an active Subcore Link connection.
    /// Returns <see langword="null"/> if none of <paramref name="changedPaths"/> are hot-reloadable.
    /// </summary>
    public static async Task<HotReloadBatchResult?> TryHotReloadChangesAsync(
        ModRepo mod,
        string deployedModDir,
        IReadOnlyList<string> changedPaths,
        LinkClient linkClient,
        HotReloadWatchState state,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mod);
        ArgumentException.ThrowIfNullOrWhiteSpace(deployedModDir);
        ArgumentNullException.ThrowIfNull(changedPaths);
        ArgumentNullException.ThrowIfNull(linkClient);
        ArgumentNullException.ThrowIfNull(state);

        var xmlAndTextures = changedPaths.Where(IsXmlOrTextureChange).ToList();
        var csharpFiles = changedPaths.Where(IsCSharpSourceChange).ToList();
        if (xmlAndTextures.Count == 0 && csharpFiles.Count == 0)
            return null;

        var summaries = new List<string>();
        var errors = new List<string>();
        var restartReasons = new List<string>();
        var restartRequired = false;
        var ok = true;

        if (xmlAndTextures.Count > 0)
        {
            var harmonyLoaded = linkClient.HandshakeInfo?.HarmonyLoaded ?? state.HarmonyLoaded;
            var plan = XmlHotReloader.PlanReload(mod.Root, state.PreviousDefs, xmlAndTextures, harmonyLoaded);

            if (plan.ParseErrors.Count > 0)
            {
                ok = false;
                errors.AddRange(plan.ParseErrors);
                summaries.Add($"XML parse error(s); reload skipped: {string.Join("; ", plan.ParseErrors)}");
            }
            else if (plan.RestartRequired)
            {
                ok = false;
                restartRequired = true;
                restartReasons.AddRange(plan.RestartReasons);
                summaries.Add($"restart required: {string.Join("; ", plan.RestartReasons)}");
            }
            else
            {
                var textureReplacements = CopyChangedXmlAndTextures(mod.Root, deployedModDir, xmlAndTextures);
                var xmlParams = new
                {
                    mod_package_id = mod.PackageId,
                    changed_xml_files = plan.ChangedXmlFiles,
                    changed_textures = textureReplacements,
                    allow_new_defs = harmonyLoaded,
                };

                var xmlResult = await linkClient
                    .CallAsync<XmlHotReloadResult>(LinkMethods.ReloadXml, xmlParams, ct: ct)
                    .ConfigureAwait(false);

                if (xmlResult.RestartRequired)
                {
                    ok = false;
                    restartRequired = true;
                    restartReasons.AddRange(xmlResult.RestartReasons);
                    summaries.Add($"restart required: {string.Join("; ", xmlResult.RestartReasons)}");
                }
                else if (!xmlResult.Ok)
                {
                    ok = false;
                    errors.AddRange(xmlResult.Errors);
                    summaries.Add(xmlResult.Summary);
                }
                else
                {
                    state.PreviousDefs = XmlHotReloader.SnapshotModDefs(mod.Root);
                    summaries.Add(xmlResult.Summary);
                }
            }
        }

        if (csharpFiles.Count > 0)
        {
            if (state.CSharpSession?.Baseline is null)
            {
                ok = false;
                restartRequired = true;
                const string reason = "C# hot reload baseline is not initialized; restart required.";
                restartReasons.Add(reason);
                summaries.Add($"restart required: {reason}");
            }
            else
            {
                var updatedSources = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var rawPath in csharpFiles)
                {
                    var fullPath = Path.IsPathRooted(rawPath)
                        ? Path.GetFullPath(rawPath)
                        : Path.GetFullPath(Path.Combine(mod.Root, rawPath));
                    if (File.Exists(fullPath))
                        updatedSources[fullPath] = await File.ReadAllTextAsync(fullPath, ct).ConfigureAwait(false);
                }

                var delta = state.CSharpSession.EmitDelta(updatedSources, ct);
                if (delta.RestartRequired)
                {
                    ok = false;
                    restartRequired = true;
                    var reasons = delta.RudeEdits.Count > 0
                        ? delta.RudeEdits
                        : [delta.Error ?? "C# edit requires restart."];
                    restartReasons.AddRange(reasons);
                    summaries.Add($"restart required: {string.Join("; ", reasons)}");
                }
                else if (!delta.Ok)
                {
                    ok = false;
                    var errorMessage = delta.Error ?? "C# hot reload compilation failed.";
                    errors.Add(errorMessage);
                    summaries.Add($"C# compile error: {errorMessage}");
                }
                else
                {
                    var csharpParams = new
                    {
                        assembly_name = delta.AssemblyName,
                        expected_mvid = delta.ExpectedMvid.ToString("D"),
                        metadata_delta_base64 = Convert.ToBase64String(delta.MetadataDelta ?? []),
                        il_delta_base64 = Convert.ToBase64String(delta.IlDelta ?? []),
                        pdb_delta_base64 = Convert.ToBase64String(delta.PdbDelta ?? []),
                        updated_method_tokens = delta.UpdatedMethodTokens,
                    };

                    var csharpResult = await linkClient
                        .CallAsync<CSharpReloadRpcResult>(LinkMethods.ReloadCSharp, csharpParams, ct: ct)
                        .ConfigureAwait(false);

                    if (csharpResult.RestartRequired)
                    {
                        ok = false;
                        restartRequired = true;
                        var reason = csharpResult.RestartReason ?? csharpResult.Summary;
                        restartReasons.Add(reason);
                        summaries.Add($"restart required: {reason}");
                    }
                    else if (!csharpResult.Ok)
                    {
                        ok = false;
                        errors.Add(csharpResult.Summary);
                        summaries.Add(csharpResult.Summary);
                    }
                    else
                    {
                        summaries.Add(csharpResult.Summary);
                    }
                }
            }
        }

        return new HotReloadBatchResult(
            Ok: ok,
            RestartRequired: restartRequired,
            Summary: string.Join(" | ", summaries),
            Errors: errors,
            RestartReasons: restartReasons);
    }

    private static bool IsXmlOrTextureChange(string relativePath)
    {
        var ext = Path.GetExtension(relativePath);
        if (!ext.Equals(".xml", StringComparison.OrdinalIgnoreCase)
            && !ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
            && !ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
            && !ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
            && !ext.Equals(".dds", StringComparison.OrdinalIgnoreCase)
            && !ext.Equals(".tga", StringComparison.OrdinalIgnoreCase)
            && !ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        return ContainsContentSegment(normalized, "Defs/")
            || ContainsContentSegment(normalized, "Patches/")
            || ContainsContentSegment(normalized, "Textures/");
    }

    private static bool ContainsContentSegment(string normalizedPath, string segment) =>
        normalizedPath.StartsWith(segment, StringComparison.OrdinalIgnoreCase)
        || normalizedPath.Contains("/" + segment, StringComparison.OrdinalIgnoreCase);

    private static bool IsCSharpSourceChange(string relativePath)
    {
        if (!Path.GetExtension(relativePath).Equals(".cs", StringComparison.OrdinalIgnoreCase))
            return false;

        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        return ContainsContentSegment(normalized, "Source/");
    }

    private static List<object> CopyChangedXmlAndTextures(
        string modRoot,
        string deployedModDir,
        IReadOnlyList<string> changedPaths)
    {
        var fullRoot = Path.GetFullPath(modRoot);
        var textureReplacements = new List<object>();

        foreach (var rawPath in changedPaths)
        {
            var src = Path.IsPathRooted(rawPath)
                ? Path.GetFullPath(rawPath)
                : Path.GetFullPath(Path.Combine(fullRoot, rawPath));
            if (!File.Exists(src))
                continue;

            var rel = Path.GetRelativePath(fullRoot, src);
            if (rel.StartsWith("..", StringComparison.Ordinal))
                continue;

            var dst = Path.Combine(deployedModDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(src, dst, overwrite: true);

            var ext = Path.GetExtension(rel);
            if ((ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase))
                && TryExtractTexturePath(rel, out var texPath))
            {
                textureReplacements.Add(new { tex_path = texPath, file_path = dst });
            }
        }

        return textureReplacements;
    }

    private static bool TryExtractTexturePath(string relativePath, out string texPath)
    {
        texPath = string.Empty;
        var unified = relativePath.Replace('\\', '/');
        var idx = unified.IndexOf("/Textures/", StringComparison.OrdinalIgnoreCase);
        string afterTextures;
        if (idx >= 0)
            afterTextures = unified[(idx + "/Textures/".Length)..];
        else if (unified.StartsWith("Textures/", StringComparison.OrdinalIgnoreCase))
            afterTextures = unified["Textures/".Length..];
        else
            return false;

        var dot = afterTextures.LastIndexOf('.');
        if (dot <= 0)
            return false;

        texPath = afterTextures[..dot].TrimStart('/');
        return texPath.Length > 0;
    }

    private static void TryCaptureHotReloadBaseline(ModRepo mod, string deployedModDir, HotReloadWatchState state)
    {
        state.PreviousDefs = XmlHotReloader.SnapshotModDefs(mod.Root);

        var targets = mod.BuildTargets();
        if (targets.Count != 1 || !targets[0].EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            return;

        var projectPath = targets[0];
        var assemblyName = Path.GetFileNameWithoutExtension(projectPath);
        var dllPath = FindDeployedFile(deployedModDir, $"{assemblyName}.dll");
        var pdbPath = FindDeployedFile(deployedModDir, $"{assemblyName}.pdb");
        if (dllPath is null || pdbPath is null)
            return;

        try
        {
            var inputs = CSharpHotReloadSession.ExtractCompilerInputs(projectPath, "Release");
            var baselineDir = Path.Combine(Path.GetTempPath(), "subcore-hotreload-baseline", mod.FolderName);
            state.CSharpSession?.Dispose();
            state.CSharpSession = new CSharpHotReloadSession();
            state.CSharpSession.CaptureBaseline(projectPath, dllPath, pdbPath, baselineDir, inputs);
        }
        catch
        {
            // Non-fatal: C# edits will report restart required if baseline capture fails.
        }
    }

    private static string? FindDeployedFile(string deployedModDir, string fileName) =>
        Directory.Exists(deployedModDir)
            ? Directory.EnumerateFiles(deployedModDir, fileName, SearchOption.AllDirectories).FirstOrDefault()
            : null;

    /// <param name="rebuild">False when no C# code changed, so the build and the tests have nothing new to do.</param>
    private static IEnumerable<StepResult> Steps(ParseResult args, ModTasks tasks, string modsDir, bool rebuild = true) =>
        tasks.Deploy(
            modsDir,
            build: rebuild && !args.GetValue(ModCommands.NoBuild),
            test: rebuild && !args.GetValue(ModCommands.NoTest),
            takeover: args.GetValue(Takeover));
}
