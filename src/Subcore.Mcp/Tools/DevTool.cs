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
        [Description("Mod dir.")] string? mod = null,
        [Description("Profile.")] string? profile = null,
        [Description("deploy: launch.")] bool launch = false,
        [Description("deploy: no build.")] bool no_build = false,
        [Description("deploy: no tests.")] bool no_test = false,
        [Description("deploy: takeover.")] bool takeover = false,
        [Description("Game DLL refs.")] bool game_refs = false,
        [Description("build: style.")] bool code_style = false,
        [Description("format: check.")] bool check_only = false,
        [Description("check: require glslang.")] bool require_shaders = false,
        [Description("launch: menu.")] bool no_map = false,
        [Description("Require 1.7.")] bool strict = false,
        [Description("launch: restart.")] bool restart = false,
        [Description("launch: show window.")] bool show_window = false,
        [Description("Timeout s.")] int timeout_seconds = 180,
        string? socket = null,
        [Description("sync: no restart.")] bool no_restart = false,
        CancellationToken cancellationToken = default)
    {
        var act = action.Trim().ToLowerInvariant();
        try
        {
            return act switch
            {
                "build" => RunSteps("build", mod, game_refs, tasks => [tasks.Build(code_style)]),
                "test" => RunSteps("test", mod, game_refs, tasks => tasks.BuildAndTest()),
                "format" => RunSteps("format", mod, game_refs, tasks => [tasks.Format(check_only)]),
                "check" => RunSteps("check", mod, game_refs, tasks => tasks.Check(require_shaders)),
                "deploy" => Deploy(mod, profile, launch, no_build, no_test, takeover, game_refs, no_map, strict, show_window, timeout_seconds),
                "launch" => Launch(mod, profile, no_map, strict, restart, show_window, timeout_seconds),
                "stop" => Stop(),
                "modlist" => Modlist(mod, profile, strict),
                "sync" => await SyncAsync(mod, profile, socket, no_restart, no_build, no_test, takeover, game_refs, no_map, strict, show_window, timeout_seconds, cancellationToken).ConfigureAwait(false),
                _ => McpErrors.Fail(act, $"Unknown action '{action}'. Use one of: build, test, format, check, deploy, launch, stop, modlist, sync.", "loop"),
            };
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail(act, e.Message, "loop");
        }
    }

    private string RunSteps(
        string actionName,
        string? mod,
        bool gameRefs,
        Func<ModTasks, IEnumerable<StepResult>> execute)
    {
        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        var modRepo = OpenMod(mod, paths, actionName);
        var tasks = CreateTasks(modRepo, paths, gameRefs);
        var steps = CollectSteps(tasks, execute(tasks));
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

    private string Deploy(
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
        int timeoutSeconds)
    {
        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        var modRepo = OpenMod(mod, paths, "deploy");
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

        var tasks = CreateTasks(modRepo, paths, gameRefs);
        var modsDir = paths.ModsDir().Path;
        var steps = CollectSteps(tasks, tasks.Deploy(modsDir, build: !noBuild, test: !noTest, takeover));
        var stepsOk = steps.All(s => !s.Result.Failed);
        if (stepsOk)
        {
            var deployedModDir = Path.Combine(modsDir, modRepo.FolderName);
            CSharpHotReloadCoordinator.TryCaptureDeployBaselines(host, modRepo, deployedModDir);
            SmartSyncService.TrySaveSyncMarker(host, modRepo, profileName);
        }

        var error = stepsOk ? null : BuildStepError(steps);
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
        var modRepo = OpenMod(mod, paths, "sync");
        var profileName = ResolveProfile(profile);
        var service = new SmartSyncService(host, CSharpHotReloadCoordinator.Shared, config, paths);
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

    private string Launch(
        string? mod,
        string? profile,
        bool noMap,
        bool strict,
        bool restart,
        bool showWindow,
        int timeoutSeconds)
    {
        var profileName = ResolveProfile(profile);
        var modRepo = OpenMod(mod);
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

    private string Modlist(string? mod, string? profile, bool strict)
    {
        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        var profileName = ResolveProfile(profile);
        var modRepo = OpenMod(mod);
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

    private ModRepo OpenMod(string? mod, PathResolver? paths = null, string? boundaryOperation = null)
    {
        var modRepo = ModRepo.Find(Path.GetFullPath(string.IsNullOrWhiteSpace(mod) ? "." : host.FullPath(mod, Environment.CurrentDirectory)));
        if (paths is not null && boundaryOperation is not null)
            ProjectsBoundary.RequireInsideProjectsRoot(modRepo.Root, paths, boundaryOperation);
        return modRepo;
    }

    private static string ResolveProfile(string? profile) =>
        string.IsNullOrWhiteSpace(profile) ? TestProfile.DefaultName : profile;

    private static ModTasks CreateTasks(ModRepo modRepo, PathResolver paths, bool gameRefs) =>
        new(modRepo, new ToolRunner(capture: true), gameRefs ? GameReferences.Find(paths) : null, () => TryGameShaders(paths));

    private static List<(StepResult Result, double Seconds)> CollectSteps(ModTasks _, IEnumerable<StepResult> steps)
    {
        var results = new List<(StepResult Result, double Seconds)>();
        var watch = Stopwatch.StartNew();
        foreach (var step in steps)
        {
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
