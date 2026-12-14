using System.ComponentModel;
using System.Diagnostics;
using ModelContextProtocol.Server;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.Launch;
using Subcore.Core.LoadOrder;
using Subcore.Core.Logs;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class DevTool(HostEnvironment host)
{
    [McpServerTool(Name = "subcore_dev", ReadOnly = false, Destructive = false, Idempotent = false, OpenWorld = false)]
    [Description("Run a mod dev action: build, test, format, check, deploy (optional launch), launch, stop, or modlist.")]
    public string Dev(
        [Description("Action: build, test, format, check, deploy, launch, stop, modlist.")] string action,
        [Description("Mod folder path (default: cwd).")] string? mod = null,
        [Description("Test profile name (default: default).")] string? profile = null,
        [Description("For deploy: restart test game and read initial log.")] bool launch = false,
        [Description("For deploy: skip build.")] bool no_build = false,
        [Description("For deploy: skip tests.")] bool no_test = false,
        [Description("For deploy: replace non-Subcore mod copies.")] bool takeover = false,
        [Description("Build against installed game DLLs.")] bool game_refs = false,
        [Description("For build: enforce code style rules.")] bool code_style = false,
        [Description("For format: verify only without editing.")] bool check_only = false,
        [Description("For check: fail if glslangValidator is missing.")] bool require_shaders = false,
        [Description("For launch: stop at main menu instead of map.")] bool no_map = false,
        [Description("For launch/modlist: fail if a mod lacks 1.7 support.")] bool strict = false,
        [Description("For launch: close any running test game first.")] bool restart = false,
        [Description("For launch: show the game window.")] bool show_window = false,
        [Description("For launch: load timeout in seconds (>0).")] int timeout_seconds = 180,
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
                "deploy" => Deploy(mod, profile, launch, no_build, no_test, takeover, game_refs, no_map, strict, show_window, timeout_seconds, cancellationToken),
                "launch" => Launch(mod, profile, no_map, strict, restart, show_window, timeout_seconds, cancellationToken),
                "stop" => Stop(),
                "modlist" => Modlist(mod, profile, strict),
                _ => McpErrors.Fail(act, $"Unknown action '{action}'. Use one of: build, test, format, check, deploy, launch, stop, modlist.", "loop"),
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
        var modRepo = OpenMod(mod);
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
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        if (launch && timeoutSeconds <= 0)
            throw new SubcoreException("timeout_seconds must be more than 0 seconds.");

        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        var profileName = ResolveProfile(profile);
        if (launch)
        {
            _ = config.Profile(profileName);
            _ = TestProfile.Open(host, profileName);
            _ = GameLauncher.GameModsDir(paths);
        }

        var modRepo = OpenMod(mod);
        var tasks = CreateTasks(modRepo, paths, gameRefs);
        var steps = CollectSteps(tasks, tasks.Deploy(paths.ModsDir().Path, build: !noBuild, test: !noTest, takeover));
        var stepsOk = steps.All(s => !s.Result.Failed);

        if (!launch)
        {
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

        if (!stepsOk)
        {
            return McpJson.Serialize(new
            {
                Ok = false,
                Action = "deploy",
                Error = BuildStepError(steps),
                Hint = "See the `loop` skill.",
                Mod = McpFormat.Mod(modRepo),
                Steps = McpFormat.Steps(steps),
                Launch = (object?)null,
                Log = (object?)null,
            });
        }

        var (game, launchFailure, warnings) = RunLaunch(config, paths, modRepo, profileName, noMap, strict, restart: true, showWindow, timeoutSeconds, cancellationToken);
        LogSummary? summary = null;
        try
        {
            if (launchFailure is null)
                summary = RunLog.Open(game!.Profile).ReadAfter(TimeSpan.FromSeconds(noMap ? 1 : 5), cancellationToken);
            else if (launchFailure is LaunchException { Log: not null })
                summary = RunLog.Open(TestProfile.Open(host, profileName)).Read();
        }
        catch (Exception e) when (launchFailure is not null && McpErrors.IsExpected(e))
        {
            // Best-effort log read when launch already failed.
        }

        var ok = launchFailure is null && summary is { Failed: false };
        var launchError = launchFailure is not null
            ? McpErrors.OneLine(launchFailure.Message)
            : summary is { Failed: true }
                ? McpErrors.OneLine(summary.Headline)
                : null;

        return McpJson.Serialize(new
        {
            Ok = ok,
            Action = "deploy",
            Error = launchError,
            Hint = ok ? null : "See the `loop` skill.",
            Mod = McpFormat.Mod(modRepo),
            Steps = McpFormat.Steps(steps),
            Launch = McpFormat.Launch(modRepo, profileName, warnings, game, launchFailure),
            Log = summary is null ? null : McpFormat.LogSummaryObject(summary),
        });
    }

    private string Launch(
        string? mod,
        string? profile,
        bool noMap,
        bool strict,
        bool restart,
        bool showWindow,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        if (timeoutSeconds <= 0)
            throw new SubcoreException("timeout_seconds must be more than 0 seconds.");

        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        var profileName = ResolveProfile(profile);
        var modRepo = OpenMod(mod);
        var (game, failure, warnings) = RunLaunch(config, paths, modRepo, profileName, noMap, strict, restart, showWindow, timeoutSeconds, cancellationToken);
        var launchDetails = failure as LaunchException;
        var ok = failure is null;
        var error = failure is null ? null : McpErrors.OneLine(failure.Message);
        if (error is not null && error.Contains("already running", StringComparison.OrdinalIgnoreCase))
            error += " Stop it with subcore_dev(action='stop') or pass restart=true.";

        return McpJson.Serialize(new
        {
            Ok = ok,
            Action = "launch",
            Error = error,
            Hint = ok ? null : "See the `loop` skill.",
            Mod = McpFormat.Mod(modRepo),
            Profile = profileName,
            game?.Pid,
            game?.LoadSeconds,
            Log = launchDetails?.Log ?? game?.Profile.PlayerLog,
            launchDetails?.CrashReport,
            game?.ActiveMods,
            Warnings = warnings,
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

    private (LaunchedGame? Game, Exception? Failure, IReadOnlyList<string> Warnings) RunLaunch(
        SubcoreConfig config,
        PathResolver paths,
        ModRepo modRepo,
        string profileName,
        bool noMap,
        bool strict,
        bool restart,
        bool showWindow,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        LaunchedGame? game = null;
        try
        {
            var launcher = new GameLauncher(host, config, paths, warnings.Add);
            var options = new LaunchOptions
            {
                Profile = profileName,
                Map = !noMap,
                Strict = strict,
                Restart = restart,
                ShowWindow = showWindow,
                Timeout = TimeSpan.FromSeconds(timeoutSeconds),
            };
            game = launcher.Launch(modRepo, options, cancellationToken);
            return (game, null, warnings);
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return (game, e, warnings);
        }
    }

    private ModRepo OpenMod(string? mod) =>
        ModRepo.Find(Path.GetFullPath(string.IsNullOrWhiteSpace(mod) ? "." : host.FullPath(mod, Environment.CurrentDirectory)));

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
