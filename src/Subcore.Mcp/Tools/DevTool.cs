using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol.Server;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.HotReload;
using Subcore.Core.Launch;
using Subcore.Core.LoadOrder;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class DevTool(HostEnvironment host, BackgroundOperations ops)
{
    [McpServerTool(Name = "subcore_dev", ReadOnly = false, Destructive = true, Idempotent = false, OpenWorld = false)]
    [Description("Mod dev: build, test, format, check, deploy, launch, stop, modlist, sync.")]
    public async Task<string> Dev(
        [Description("build|test|format|check|deploy|launch|stop|modlist|sync")] string action,
        string? mod = null,
        [Description("deploy/launch/modlist/sync (def: default).")] string? profile = null,
        [Description("deploy: launch after deploy (async, op_id).")] bool launch = false,
        [Description("deploy/sync.")] bool no_build = false,
        [Description("deploy/sync.")] bool no_test = false,
        [Description("deploy/sync: overwrite non-Subcore mod in Mods/.")] bool takeover = false,
        [Description("Local game/Harmony DLLs (not launch/stop/modlist).")] bool game_refs = false,
        [Description("build: enforce .editorconfig analyzers.")] bool code_style = false,
        [Description("format: verify only; unlike action=check, skips build/test.")] bool check_only = false,
        [Description("check: fail if glslangValidator missing.")] bool require_shaders = false,
        [Description("launch/deploy/sync: menu only, no map.")] bool no_map = false,
        [Description("launch/deploy/modlist/sync: fail if mod omits 1.7.")] bool strict = false,
        [Description("launch: stop running game and relaunch (false fails).")] bool restart = false,
        bool show_window = false,
        int timeout_seconds = 180,
        [Description("sync: Link IPC socket.")] string? socket = null,
        [Description("sync: skip restart fallback; return restart_required.")] bool no_restart = false,
        McpServer? server = null,
        CancellationToken cancellationToken = default)
    {
        var act = action.Trim().ToLowerInvariant();
        try
        {
            return act switch
            {
                "build" => await RunStepsAsync("build", server, mod, game_refs, tasks => [tasks.Build(code_style)], cancellationToken).ConfigureAwait(false),
                "test" => await RunStepsAsync("test", server, mod, game_refs, tasks => tasks.BuildAndTest(), cancellationToken).ConfigureAwait(false),
                "format" => await RunStepsAsync("format", server, mod, game_refs, tasks => [tasks.Format(check_only)], cancellationToken).ConfigureAwait(false),
                "check" => await RunStepsAsync("check", server, mod, game_refs, tasks => tasks.Check(require_shaders), cancellationToken).ConfigureAwait(false),
                "deploy" => await DeployAsync(server, mod, profile, launch, no_build, no_test, takeover, game_refs, no_map, strict, show_window, timeout_seconds, cancellationToken).ConfigureAwait(false),
                "launch" => await LaunchAsync(server, mod, profile, no_map, strict, restart, show_window, timeout_seconds, cancellationToken).ConfigureAwait(false),
                "stop" => Stop(),
                "modlist" => await ModlistAsync(server, mod, profile, strict, cancellationToken).ConfigureAwait(false),
                "sync" => await SyncAsync(server, mod, profile, socket, no_restart, no_build, no_test, takeover, game_refs, no_map, strict, show_window, timeout_seconds, cancellationToken).ConfigureAwait(false),
                _ => McpErrors.Fail(act, $"Unknown action '{action}'. Use one of: build, test, format, check, deploy, launch, stop, modlist, sync.", "loop"),
            };
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail(act, e.Message, "loop");
        }
    }

    private async Task<string> RunStepsAsync(
        string actionName,
        McpServer? server,
        string? mod,
        bool gameRefs,
        Func<ModTasks, IEnumerable<StepResult>> execute,
        CancellationToken cancellationToken)
    {
        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        var modRepo = await OpenModAsync(server, mod, paths, actionName, cancellationToken).ConfigureAwait(false);
        var steps = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tasks = CreateTasks(modRepo, paths, gameRefs, cancellationToken);
            return CollectSteps(tasks, execute(tasks), cancellationToken);
        }, cancellationToken).ConfigureAwait(false);
        var failed = steps.Where(s => s.Result.Failed).Select(s => s.Result.Name).ToList();
        var ok = failed.Count == 0;
        var error = ok ? null : BuildStepError(steps);
        return McpJson.Serialize(new
        {
            Ok = ok,
            Action = actionName,
            Error = error,
            Hint = ok ? null : "See the `loop` skill.",
            Mod = McpFormat.Mod(modRepo),
            Steps = McpFormat.Steps(steps),
        });
    }

    private async Task<string> DeployAsync(
        McpServer? server,
        string? mod,
        string? profile,
        bool launch,
        bool noBuild,
        bool noTest,
        bool takeover,
        bool gameRefs,
        bool noMap,
        bool strict,
        bool showWindow,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        var modRepo = await OpenModAsync(server, mod, paths, "deploy", cancellationToken).ConfigureAwait(false);
        var profileName = ResolveProfile(profile);

        if (launch || (!noBuild && modRepo.BuildTargets().Count > 0))
        {
            var op = ops.StartDeploy(
                modRepo, profileName, launch, noBuild, noTest, takeover, gameRefs, noMap, strict, showWindow, timeoutSeconds);
            return McpJson.Serialize(new
            {
                Ok = true,
                Action = "deploy",
                OpId = op.Id,
                op.State,
                Done = false,
                op.Summary,
                Hint = "Poll subcore_status(op_id, wait_seconds=15) for progress.",
            });
        }

        var modsDir = paths.ModsDir().Path;
        using var deployLease = ops.ReserveSyncDeploy(modRepo, modsDir);
        var steps = await Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();
            var tasks = CreateTasks(modRepo, paths, gameRefs, cancellationToken);
            var collected = CollectSteps(tasks, tasks.Deploy(modsDir, build: !noBuild, test: !noTest, takeover), cancellationToken);
            if (collected.All(s => !s.Result.Failed))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var deployedModDir = Path.Combine(modsDir, modRepo.FolderName);
                CSharpHotReloadCoordinator.TryCaptureDeployBaselines(host, modRepo, deployedModDir);
                SmartSyncService.TrySaveSyncMarker(host, modRepo, profileName);
            }

            return collected;
        }, cancellationToken).ConfigureAwait(false);
        var stepsOk = steps.All(s => !s.Result.Failed);

        var error = stepsOk ? null : BuildStepError(steps);
        deployLease.Complete(stepsOk, error);
        return McpJson.Serialize(new
        {
            Ok = stepsOk,
            Action = "deploy",
            Error = error,
            Hint = stepsOk ? null : "See the `loop` skill.",
            Mod = McpFormat.Mod(modRepo),
            Steps = McpFormat.Steps(steps),
        });
    }

    private async Task<string> SyncAsync(
        McpServer? server,
        string? mod,
        string? profile,
        string? socket,
        bool noRestart,
        bool noBuild,
        bool noTest,
        bool takeover,
        bool gameRefs,
        bool noMap,
        bool strict,
        bool showWindow,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        var modRepo = await OpenModAsync(server, mod, paths, "sync", cancellationToken).ConfigureAwait(false);
        var profileName = ResolveProfile(profile);
        var service = new SmartSyncService(
            host,
            CSharpHotReloadCoordinator.Shared,
            config,
            paths,
            fallbackRunner: (syncMod, syncOpts, _, ct) =>
                Task.Run(() => RunSyncFallback(syncMod, syncOpts, profileName, config, paths, ct), ct));
        var options = new SmartSyncOptions(
            Profile: profileName,
            SocketPath: socket,
            NoRestart: noRestart,
            NoTest: noTest,
            NoBuild: noBuild,
            Takeover: takeover,
            GameRefs: gameRefs,
            NoMap: noMap,
            Strict: strict,
            ShowWindow: showWindow,
            TimeoutSeconds: timeoutSeconds);

        var result = await service.SmartSyncAsync(modRepo, options, cancellationToken).ConfigureAwait(false);
        return McpJson.Serialize(new
        {
            result.Ok,
            Action = "sync",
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
            Error = result.Ok ? null : McpErrors.OneLine(result.Error ?? result.Summary),
            Hint = result.Ok ? null : "See the `loop` skill.",
            Mod = McpFormat.Mod(modRepo),
        });
    }

    private SmartSyncFallbackOutcome RunSyncFallback(
        ModRepo modRepo,
        SmartSyncOptions opts,
        string profileName,
        SubcoreConfig config,
        PathResolver paths,
        CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var modsDir = paths.ModsDir().Path;
            using var deployLease = ops.ReserveSyncDeploy(modRepo, modsDir, launch: true, profileName: profileName);
            var outcomeOk = false;
            string? outcomeError = null;
            try
            {
                var tasks = CreateTasks(modRepo, paths, opts.GameRefs, ct);
                foreach (var step in tasks.Deploy(modsDir, build: !opts.NoBuild, test: !opts.NoTest, takeover: opts.Takeover))
                {
                    ct.ThrowIfCancellationRequested();
                    if (step.Failed)
                    {
                        var detail = step.Detail ?? step.Output;
                        outcomeError = detail is null
                            ? $"Step '{step.Name}' failed."
                            : McpErrors.OneLine($"Step '{step.Name}' failed: {detail}");
                        return new SmartSyncFallbackOutcome(
                            Ok: false,
                            Pid: null,
                            SocketPath: null,
                            Error: outcomeError,
                            BuildFailureDetails: step.Name == ModTasks.BuildStep ? step.Output : null);
                    }
                }

                ct.ThrowIfCancellationRequested();
                var deployedModDir = Path.Combine(modsDir, modRepo.FolderName);
                CSharpHotReloadCoordinator.Shared.CaptureDeployBaselines(host, modRepo, deployedModDir);

                var launcher = new GameLauncher(host, config, paths, _ => { });
                var launchOptions = new LaunchOptions
                {
                    Profile = profileName,
                    Map = !opts.NoMap,
                    Strict = opts.Strict,
                    Restart = true,
                    ShowWindow = opts.ShowWindow,
                    Timeout = TimeSpan.FromSeconds(Math.Max(opts.TimeoutSeconds, 10)),
                };

                var game = launcher.Launch(modRepo, launchOptions, ct);
                CSharpHotReloadCoordinator.TryCaptureSessionBaselines(host, modRepo, profileName, game.Pid, game.SocketPath, deployedModDir);
                outcomeOk = true;
                return new SmartSyncFallbackOutcome(Ok: true, Pid: game.Pid, SocketPath: game.SocketPath, Error: null);
            }
            catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                outcomeError = McpErrors.OneLine(ex.Message);
                return new SmartSyncFallbackOutcome(Ok: false, Pid: null, SocketPath: null, Error: outcomeError);
            }
            finally
            {
                deployLease.Complete(outcomeOk, outcomeError);
            }
        }
        catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return new SmartSyncFallbackOutcome(Ok: false, Pid: null, SocketPath: null, Error: McpErrors.OneLine(ex.Message));
        }
    }

    private async Task<string> LaunchAsync(
        McpServer? server,
        string? mod,
        string? profile,
        bool noMap,
        bool strict,
        bool restart,
        bool showWindow,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var profileName = ResolveProfile(profile);
        var modRepo = await OpenModAsync(server, mod, cancellationToken: cancellationToken).ConfigureAwait(false);
        var op = ops.StartLaunch(modRepo, profileName, noMap, strict, restart, showWindow, timeoutSeconds);
        return McpJson.Serialize(new
        {
            Ok = true,
            Action = "launch",
            OpId = op.Id,
            op.State,
            Done = false,
            op.Summary,
            Hint = "Poll subcore_status(op_id, wait_seconds=15) for progress.",
        });
    }

    private string Stop()
    {
        var stopped = new List<(string Profile, StopResult Result)>();
        var problems = new List<string>();
        foreach (var profile in TestProfile.Running(host))
        {
            try
            {
                var result = GameStopper.Stop(profile);
                if (result.Outcome != StopOutcome.NotRunning)
                    stopped.Add((profile.Name, result));
            }
            catch (Exception e) when (McpErrors.IsExpected(e))
            {
                problems.Add(e.Message);
            }
        }

        var ok = problems.Count == 0;
        return McpJson.Serialize(new
        {
            Ok = ok,
            Action = "stop",
            Error = ok ? null : McpErrors.OneLine(string.Join("; ", problems)),
            Games = McpFormat.StopGames(stopped),
        });
    }

    private async Task<string> ModlistAsync(
        McpServer? server,
        string? mod,
        string? profile,
        bool strict,
        CancellationToken cancellationToken)
    {
        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        var profileName = ResolveProfile(profile);
        var modRepo = await OpenModAsync(server, mod, cancellationToken: cancellationToken).ConfigureAwait(false);
        var extraMods = config.Profile(profileName).Mods;
        var game = GameInstall.Read(paths.GameDir().Path);
        LinkMod.Install(GameLauncher.GameModsDir(paths));
        var catalog = ModCatalog.Load(game.Dir);

        if (catalog.Find(modRepo.PackageId)?.Source != ModSource.Local)
            throw new SubcoreException($"{modRepo.PackageId} is not in {catalog.ModsDir}. Run subcore_dev(action='deploy') first.");

        var order = LoadOrderResolver.Resolve(catalog, modRepo.PackageId, [.. extraMods, LinkMarkers.PackageId], strict);
        return McpJson.Serialize(new
        {
            Ok = true,
            Action = "modlist",
            Mod = McpFormat.Mod(modRepo),
            Profile = profileName,
            ActiveMods = order.Mods.Select(m => new
            {
                m.PackageId,
                m.ActiveId,
                m.Name,
                Source = m.Source.ToString().ToLowerInvariant(),
            })
            .ToArray(),
            order.KnownExpansions,
            Warnings = game.Warnings.Concat(order.Warnings).ToArray(),
        });
    }

    private async Task<ModRepo> OpenModAsync(
        McpServer? server,
        string? mod,
        PathResolver? paths = null,
        string? boundaryOperation = null,
        CancellationToken cancellationToken = default)
    {
        var modRepo = await ModPathResolver.ResolveModAsync(host, server, mod, cancellationToken).ConfigureAwait(false);
        if (paths is not null && boundaryOperation is not null)
            ProjectsBoundary.RequireInsideProjectsRoot(modRepo.Root, paths, boundaryOperation);
        return modRepo;
    }

    private static string ResolveProfile(string? profile) =>
        string.IsNullOrWhiteSpace(profile) ? TestProfile.DefaultName : profile;

    private static ModTasks CreateTasks(ModRepo modRepo, PathResolver paths, bool gameRefs, CancellationToken cancellationToken = default) =>
        new(modRepo, new ToolRunner(capture: true, cancellationToken), gameRefs ? GameReferences.Find(paths) : null, () => TryGameShaders(paths));

    private static List<(StepResult Result, double Seconds)> CollectSteps(
        ModTasks _,
        IEnumerable<StepResult> steps,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var results = new List<(StepResult Result, double Seconds)>();
        var watch = Stopwatch.StartNew();
        foreach (var step in steps)
        {
            cancellationToken.ThrowIfCancellationRequested();
            results.Add((step, Math.Round(watch.Elapsed.TotalSeconds, 1)));
            watch.Restart();
        }
        return results;
    }

    private static string BuildStepError(IReadOnlyList<(StepResult Result, double Seconds)> steps)
    {
        var failed = steps.Where(s => s.Result.Failed).Select(s => s.Result).ToList();
        var first = failed[0];
        var detail = first.Detail ?? first.Output;
        return detail is null
            ? $"Step '{first.Name}' failed."
            : McpErrors.OneLine($"Step '{first.Name}' failed: {detail}");
    }

    private static string? TryGameShaders(PathResolver paths)
    {
        try
        {
            return Path.Combine(paths.GameDir().Path, "Data/Core/Shaders");
        }
        catch (SubcoreException)
        {
            return null;
        }
    }
}
