using System.Diagnostics;
using System.Text.Json;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.HotReload;
using Subcore.Core.Index;
using Subcore.Core.Launch;
using Subcore.Core.LoadOrder;
using Subcore.Core.Logs;
using Subcore.Core.Mods;

namespace Subcore.Mcp;

public sealed class BackgroundOperations(
    HostEnvironment host,
    RuntimeSessionStore sessionStore,
    ISourceIndexProvider indexProvider) : IDisposable
{
    private static readonly TimeSpan PollSlice = TimeSpan.FromMilliseconds(150);

    private readonly CancellationTokenSource _shutdown = new();
    private readonly Lock _signalLock = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public OperationRecord StartLaunch(
        ModRepo modRepo,
        string profileName,
        bool noMap,
        bool strict,
        bool restart,
        bool showWindow,
        int timeoutSeconds)
    {
        if (timeoutSeconds <= 0)
            throw new SubcoreException("timeout_seconds must be more than 0 seconds.");

        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        _ = config.Profile(profileName);
        _ = TestProfile.Open(host, profileName);
        _ = GameLauncher.GameModsDir(paths);

        var catalog = ModCatalog.Load(paths.GameDir().Path);
        if (catalog.Find(modRepo.PackageId)?.Source != ModSource.Local)
            throw new SubcoreException($"{modRepo.PackageId} is not in {catalog.ModsDir}. Run subcore_dev(action='deploy') first.");

        var op = sessionStore.Update(state =>
        {
            if (!restart)
            {
                if (state.ActiveGame is { } active)
                {
                    throw new SubcoreException(
                        $"A test game is already running in profile '{active.Profile}' (pid {active.Pid}). Stop it with subcore_dev(action='stop') or pass restart=true.");
                }

                if (FindLiveLaunchOp(state.Operations) is { } live)
                {
                    throw new SubcoreException(
                        $"Another launch operation ('{live.Id}') is already in progress. Check it with subcore_status or pass restart=true.");
                }
            }

            var now = DateTimeOffset.UtcNow;
            var created = new OperationRecord(
                Id: NewOpId(),
                Kind: "launch",
                State: OperationStates.Loading,
                Summary: $"loading {modRepo.PackageId} (profile {profileName})",
                Mod: modRepo.PackageId,
                Profile: profileName,
                OwnerPid: Environment.ProcessId,
                GamePid: null,
                StartedAt: now,
                UpdatedAt: now,
                FinishedAt: null,
                Error: null,
                Hint: null,
                Result: null);
            state.Operations.Add(created);
            return created;
        });

        NotifyChanged();
        _ = Task.Run(() => RunLaunchAsync(op, config, paths, modRepo, profileName, noMap, strict, restart, showWindow, timeoutSeconds));
        return op;
    }

    public OperationRecord StartDeploy(
        ModRepo modRepo,
        string profileName,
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
        if (launch && timeoutSeconds <= 0)
            throw new SubcoreException("timeout_seconds must be more than 0 seconds.");

        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        if (launch)
        {
            _ = config.Profile(profileName);
            _ = TestProfile.Open(host, profileName);
            _ = GameLauncher.GameModsDir(paths);
        }

        var initialState = !noBuild && modRepo.BuildTargets().Count > 0
            ? OperationStates.Building
            : OperationStates.Deploying;

        var op = sessionStore.Update(state =>
        {
            if (launch && FindLiveLaunchOp(state.Operations) is not null)
                throw new SubcoreException("Another launch or deploy+launch operation is already in progress. Check it with subcore_status or wait for it to finish.");

            var now = DateTimeOffset.UtcNow;
            var created = new OperationRecord(
                Id: NewOpId(),
                Kind: launch ? "deploy_launch" : "deploy",
                State: initialState,
                Summary: $"{initialState} {modRepo.PackageId}",
                Mod: modRepo.PackageId,
                Profile: launch ? profileName : null,
                OwnerPid: Environment.ProcessId,
                GamePid: null,
                StartedAt: now,
                UpdatedAt: now,
                FinishedAt: null,
                Error: null,
                Hint: null,
                Result: null);
            state.Operations.Add(created);
            return created;
        });

        NotifyChanged();
        _ = Task.Run(() => RunDeployAsync(
            op, config, paths, modRepo, profileName, launch, noBuild, noTest, takeover, gameRefs, noMap, strict, showWindow, timeoutSeconds));
        return op;
    }

    public OperationRecord StartIndex(string? buildKey, bool includeMods)
    {
        var modKey = string.IsNullOrWhiteSpace(buildKey) ? "game" : buildKey;
        var (op, startedNew) = sessionStore.Update(state =>
        {
            var existing = state.Operations.FirstOrDefault(o =>
                !OperationStates.IsTerminal(o.State)
                && string.Equals(o.Kind, "index", StringComparison.Ordinal)
                && string.Equals(o.Mod, modKey, StringComparison.Ordinal));
            if (existing is not null)
                return (existing, startedNew: false);

            var now = DateTimeOffset.UtcNow;
            var created = new OperationRecord(
                Id: NewOpId(),
                Kind: "index",
                State: OperationStates.Indexing,
                Summary: $"indexing {(string.IsNullOrWhiteSpace(buildKey) ? "installed RimWorld build" : buildKey)}...",
                Mod: modKey,
                Profile: null,
                OwnerPid: Environment.ProcessId,
                GamePid: null,
                StartedAt: now,
                UpdatedAt: now,
                FinishedAt: null,
                Error: null,
                Hint: null,
                Result: null);
            state.Operations.Add(created);
            return (created, startedNew: true);
        });

        if (startedNew)
        {
            NotifyChanged();
            _ = Task.Run(() => RunIndexAsync(op, buildKey, includeMods));
        }

        return op;
    }

    public async Task<OperationRecord?> WaitForOperationAsync(string opId, int waitSeconds, CancellationToken ct)
    {
        var clamped = Math.Clamp(waitSeconds, 0, 15);
        var op = sessionStore.GetOperation(opId);
        if (op is null || OperationStates.IsTerminal(op.State) || clamped == 0)
            return op;

        var limit = TimeSpan.FromSeconds(clamped);
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < limit && !ct.IsCancellationRequested)
        {
            var remaining = limit - watch.Elapsed;
            if (remaining <= TimeSpan.Zero)
                break;
            var slice = remaining < PollSlice ? remaining : PollSlice;
            var changeTask = GetChangeTask();
            try
            {
                await Task.WhenAny(changeTask, Task.Delay(slice, ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }

            op = sessionStore.GetOperation(opId);
            if (op is null || OperationStates.IsTerminal(op.State))
                return op;
        }

        return sessionStore.GetOperation(opId);
    }

    public void Dispose() => _shutdown.Cancel();

    private void RunLaunchAsync(
        OperationRecord initial,
        SubcoreConfig config,
        PathResolver paths,
        ModRepo modRepo,
        string profileName,
        bool noMap,
        bool strict,
        bool restart,
        bool showWindow,
        int timeoutSeconds)
    {
        var warnings = new List<string>();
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

            var game = launcher.Launch(modRepo, options, _shutdown.Token, pid =>
            {
                UpdateOp(initial.Id, o => o with
                {
                    GamePid = pid,
                    State = OperationStates.Loading,
                    Summary = $"loading {modRepo.PackageId} (profile {profileName}, pid {pid})",
                    UpdatedAt = DateTimeOffset.UtcNow,
                });
            });

            var result = ToElement(new
            {
                Ok = true,
                Action = "launch",
                Error = (string?)null,
                Hint = (string?)null,
                Mod = McpFormat.Mod(modRepo),
                Profile = profileName,
                game.Pid,
                game.LoadSeconds,
                Log = game.Profile.PlayerLog,
                CrashReport = (string?)null,
                game.ActiveMods,
                Warnings = warnings,
            });

            var now = DateTimeOffset.UtcNow;
            UpdateOp(initial.Id, o => o with
            {
                State = OperationStates.Ready,
                GamePid = game.Pid,
                Summary = $"ready: {modRepo.PackageId} {(noMap ? "menu" : "map")} ready in {game.LoadSeconds:0.0}s (pid {game.Pid}, profile {profileName})",
                UpdatedAt = now,
                FinishedAt = now,
                Result = result,
            });
        }
        catch (Exception e)
        {
            var launchDetails = e as LaunchException;
            var error = McpErrors.OneLine(e.Message);
            if (error.Contains("already running", StringComparison.OrdinalIgnoreCase)
                && !error.Contains("subcore_dev", StringComparison.OrdinalIgnoreCase))
            {
                error += " Stop it with subcore_dev(action='stop') or pass restart=true.";
            }

            var result = ToElement(new
            {
                Ok = false,
                Action = "launch",
                Error = error,
                Hint = "See the `loop` skill.",
                Mod = McpFormat.Mod(modRepo),
                Profile = profileName,
                Pid = (int?)null,
                LoadSeconds = (double?)null,
                Log = launchDetails?.Log,
                launchDetails?.CrashReport,
                ActiveMods = (IReadOnlyList<string>?)null,
                Warnings = warnings,
            });

            var now = DateTimeOffset.UtcNow;
            UpdateOp(initial.Id, o => o with
            {
                State = OperationStates.Failed,
                Error = error,
                Hint = "See the `loop` skill.",
                Summary = $"failed: {error}",
                UpdatedAt = now,
                FinishedAt = now,
                Result = result,
            });
        }
    }

    private void RunDeployAsync(
        OperationRecord initial,
        SubcoreConfig config,
        PathResolver paths,
        ModRepo modRepo,
        string profileName,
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
        try
        {
            var tasks = new ModTasks(
                modRepo,
                new ToolRunner(capture: true),
                gameRefs ? GameReferences.Find(paths) : null,
                () => TryGameShaders(paths));

            tasks.Starting += step =>
            {
                var nextState = step switch
                {
                    "build" => OperationStates.Building,
                    "test" => OperationStates.Testing,
                    "deploy" or "hygiene" => OperationStates.Deploying,
                    _ => OperationStates.Deploying,
                };
                UpdateOp(initial.Id, o => o with
                {
                    State = nextState,
                    Summary = $"{nextState} {modRepo.PackageId}",
                    UpdatedAt = DateTimeOffset.UtcNow,
                });
            };

            var steps = CollectSteps(tasks.Deploy(paths.ModsDir().Path, build: !noBuild, test: !noTest, takeover));
            var stepsOk = steps.All(s => !s.Result.Failed);

            if (!stepsOk)
            {
                var error = BuildStepError(steps);
                var result = launch
                    ? ToElement(new
                    {
                        Ok = false,
                        Action = "deploy",
                        Error = error,
                        Hint = "See the `loop` skill.",
                        Mod = McpFormat.Mod(modRepo),
                        Steps = McpFormat.Steps(steps),
                        Launch = (object?)null,
                        Log = (object?)null,
                    })
                    : ToElement(new
                    {
                        Ok = false,
                        Action = "deploy",
                        Error = error,
                        Hint = "See the `loop` skill.",
                        Mod = McpFormat.Mod(modRepo),
                        Steps = McpFormat.Steps(steps),
                    });

                var now = DateTimeOffset.UtcNow;
                UpdateOp(initial.Id, o => o with
                {
                    State = OperationStates.Failed,
                    Error = error,
                    Hint = "See the `loop` skill.",
                    Summary = $"failed: {error}",
                    UpdatedAt = now,
                    FinishedAt = now,
                    Result = result,
                });
                return;
            }

            var deployedModDir = Path.Combine(paths.ModsDir().Path, modRepo.FolderName);
            CSharpHotReloadCoordinator.TryCaptureDeployBaselines(host, modRepo, deployedModDir);
            SmartSyncService.TrySaveSyncMarker(host, modRepo, profileName);

            if (!launch)
            {
                var result = ToElement(new
                {
                    Ok = true,
                    Action = "deploy",
                    Error = (string?)null,
                    Hint = (string?)null,
                    Mod = McpFormat.Mod(modRepo),
                    Steps = McpFormat.Steps(steps),
                });

                var now = DateTimeOffset.UtcNow;
                UpdateOp(initial.Id, o => o with
                {
                    State = OperationStates.Ready,
                    Summary = $"ready: deployed {modRepo.PackageId}",
                    UpdatedAt = now,
                    FinishedAt = now,
                    Result = result,
                });
                return;
            }

            UpdateOp(initial.Id, o => o with
            {
                State = OperationStates.Loading,
                Summary = $"loading {modRepo.PackageId} (profile {profileName})",
                UpdatedAt = DateTimeOffset.UtcNow,
            });

            var warnings = new List<string>();
            LaunchedGame? game = null;
            Exception? launchFailure = null;
            try
            {
                var launcher = new GameLauncher(host, config, paths, warnings.Add);
                var options = new LaunchOptions
                {
                    Profile = profileName,
                    Map = !noMap,
                    Strict = strict,
                    Restart = true,
                    ShowWindow = showWindow,
                    Timeout = TimeSpan.FromSeconds(timeoutSeconds),
                };

                game = launcher.Launch(modRepo, options, _shutdown.Token, pid =>
                {
                    UpdateOp(initial.Id, o => o with
                    {
                        GamePid = pid,
                        State = OperationStates.Loading,
                        Summary = $"loading {modRepo.PackageId} (profile {profileName}, pid {pid})",
                        UpdatedAt = DateTimeOffset.UtcNow,
                    });
                });
            }
            catch (Exception e) when (McpErrors.IsExpected(e) || e is OperationCanceledException)
            {
                launchFailure = e;
            }

            LogSummary? summary = null;
            try
            {
                if (launchFailure is null)
                    summary = RunLog.Open(game!.Profile).ReadAfter(TimeSpan.FromSeconds(noMap ? 1 : 5), _shutdown.Token);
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

            var deployResult = ToElement(new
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

            var finishedAt = DateTimeOffset.UtcNow;
            if (launchFailure is null)
            {
                UpdateOp(initial.Id, o => o with
                {
                    State = OperationStates.Ready,
                    GamePid = game!.Pid,
                    Summary = $"ready: {modRepo.PackageId} {(noMap ? "menu" : "map")} ready in {game.LoadSeconds:0.0}s (pid {game.Pid}, {FormatLogCounts(summary!)})",
                    UpdatedAt = finishedAt,
                    FinishedAt = finishedAt,
                    Result = deployResult,
                });
            }
            else
            {
                UpdateOp(initial.Id, o => o with
                {
                    State = OperationStates.Failed,
                    Error = launchError,
                    Hint = "See the `loop` skill.",
                    Summary = $"failed: {launchError}",
                    UpdatedAt = finishedAt,
                    FinishedAt = finishedAt,
                    Result = deployResult,
                });
            }
        }
        catch (Exception e)
        {
            var error = McpErrors.OneLine(e.Message);
            var now = DateTimeOffset.UtcNow;
            UpdateOp(initial.Id, o => o with
            {
                State = OperationStates.Failed,
                Error = error,
                Hint = "See the `loop` skill.",
                Summary = $"failed: {error}",
                UpdatedAt = now,
                FinishedAt = now,
                Result = ToElement(new
                {
                    Ok = false,
                    Action = "deploy",
                    Error = error,
                    Hint = "See the `loop` skill.",
                    Mod = McpFormat.Mod(modRepo),
                }),
            });
        }
    }

    private void RunIndexAsync(OperationRecord initial, string? buildKey, bool includeMods)
    {
        try
        {
            var handle = indexProvider.EnsureReady(buildKey, includeMods, _shutdown.Token);
            var finishedAt = DateTimeOffset.UtcNow;
            UpdateOp(initial.Id, o => o with
            {
                State = OperationStates.Ready,
                Summary = $"ready: indexed {handle.BuildKey}",
                UpdatedAt = finishedAt,
                FinishedAt = finishedAt,
                Result = ToElement(new
                {
                    Ok = true,
                    Action = "index",
                    BuildKey = handle.BuildKey,
                    SymbolsDb = handle.SymbolsDbPath,
                }),
            });
        }
        catch (Exception e)
        {
            var error = McpErrors.OneLine(e.Message);
            var finishedAt = DateTimeOffset.UtcNow;
            UpdateOp(initial.Id, o => o with
            {
                State = OperationStates.Failed,
                Error = error,
                Hint = "See the `source` skill.",
                Summary = $"failed: {error}",
                UpdatedAt = finishedAt,
                FinishedAt = finishedAt,
                Result = ToElement(new
                {
                    Ok = false,
                    Action = "index",
                    Error = error,
                    Hint = "See the `source` skill.",
                }),
            });
        }
    }

    private void UpdateOp(string opId, Func<OperationRecord, OperationRecord> mutate)
    {
        sessionStore.Update(state =>
        {
            var index = state.Operations.FindIndex(o => string.Equals(o.Id, opId, StringComparison.Ordinal));
            if (index >= 0)
                state.Operations[index] = mutate(state.Operations[index]);
        });
        NotifyChanged();
    }

    private void NotifyChanged()
    {
        lock (_signalLock)
        {
            var current = _changed;
            _changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            current.TrySetResult();
        }
    }

    private Task GetChangeTask()
    {
        lock (_signalLock)
            return _changed.Task;
    }

    private static OperationRecord? FindLiveLaunchOp(IEnumerable<OperationRecord> ops) =>
        ops.FirstOrDefault(o => !OperationStates.IsTerminal(o.State) && o.Kind is "launch" or "deploy_launch");

    private static string NewOpId() => $"op_{Guid.NewGuid().ToString("N")[..12]}";

    private static JsonElement ToElement(object value) =>
        JsonSerializer.SerializeToElement(value, McpJson.Options);

    private static string FormatLogCounts(LogSummary summary)
    {
        var tested = summary.TestedMod;
        return tested.Errors == 0 && tested.Warnings == 0
            ? "0 mod errors"
            : $"{tested.Errors} error{(tested.Errors == 1 ? "" : "s")}, {tested.Warnings} warning{(tested.Warnings == 1 ? "" : "s")}";
    }

    private static List<(StepResult Result, double Seconds)> CollectSteps(IEnumerable<StepResult> steps)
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
