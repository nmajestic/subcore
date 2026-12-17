using System.Collections.Concurrent;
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

    private sealed record ActiveOperation(CancellationTokenSource Cts, TaskCompletionSource Done);

    private readonly CancellationTokenSource _shutdown = new();
    private readonly ConcurrentDictionary<string, ActiveOperation> _activeOps = new(StringComparer.Ordinal);
    private readonly Lock _signalLock = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _disposed;

    public OperationRecord StartLaunch(
        ModRepo modRepo,
        string profileName,
        bool noMap,
        bool strict,
        bool restart,
        bool showWindow,
        int timeoutSeconds)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (timeoutSeconds <= 0)
            throw new SubcoreException("timeout_seconds must be more than 0 seconds.");

        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        _ = config.Profile(profileName);
        var profile = TestProfile.Open(host, profileName);
        _ = GameLauncher.GameModsDir(paths);

        var catalog = ModCatalog.Load(paths.GameDir().Path);
        if (catalog.Find(modRepo.PackageId)?.Source != ModSource.Local)
            throw new SubcoreException($"{modRepo.PackageId} is not in {catalog.ModsDir}. Run subcore_dev(action='deploy') first.");

        var opId = NewOpId();
        var opCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        var doneTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Task? priorDoneTask = null;

        OperationRecord op;
        try
        {
            op = sessionStore.Update(state =>
            {
                if (restart)
                {
                    if (FindLiveLaunchOp(state.Operations) is { } live)
                    {
                        if (string.Equals(live.Kind, "deploy_launch", StringComparison.Ordinal)
                            && live.State is OperationStates.Building or OperationStates.Testing or OperationStates.Deploying)
                        {
                            throw new SubcoreException(
                                $"Another deploy+launch operation ('{live.Id}', state '{live.State}', mod '{live.Mod}') is currently building/deploying. Wait for deployment to finish before restarting the game.");
                        }

                        if (live.OwnerPid != Environment.ProcessId || !_activeOps.TryRemove(live.Id, out var activePrior))
                        {
                            throw new SubcoreException(
                                $"Another launch operation ('{live.Id}', mod '{live.Mod}', profile '{live.Profile ?? TestProfile.DefaultName}', pid {live.OwnerPid}) is already in progress and cannot be cancelled from this process. Wait for it to finish or check it with subcore_status.");
                        }

                        priorDoneTask = activePrior.Done.Task;

                        try
                        {
                            activePrior.Cts.Cancel();
                        }
                        catch (ObjectDisposedException)
                        {
                            // Operation completed concurrently and disposed its CTS.
                        }

                        var cancelNow = DateTimeOffset.UtcNow;
                        var liveIndex = state.Operations.FindIndex(o => string.Equals(o.Id, live.Id, StringComparison.Ordinal));
                        if (liveIndex >= 0 && !OperationStates.IsTerminal(state.Operations[liveIndex].State))
                            state.Operations[liveIndex] = MarkCancelled(state.Operations[liveIndex], cancelNow);
                    }
                }
                else
                {
                    if (state.ActiveGame is { } active)
                    {
                        throw new SubcoreException(
                            $"A test game is already running in profile '{active.Profile}' (pid {active.Pid}, mod '{active.Mod}'). Stop it with subcore_dev(action='stop') or pass restart=true.");
                    }

                    if (FindLiveLaunchOp(state.Operations) is { } live)
                    {
                        throw new SubcoreException(
                            $"Another launch operation ('{live.Id}', mod '{live.Mod}', profile '{live.Profile ?? TestProfile.DefaultName}', pid {live.OwnerPid}) is already in progress. Wait for it to finish, check it with subcore_status, or pass restart=true.");
                    }

                    if (profile.InUse)
                        throw new SubcoreException(profile.FormatLockConflict());
                }

                var now = DateTimeOffset.UtcNow;
                var created = new OperationRecord(
                    Id: opId,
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
                    Result: null,
                    ModRoot: modRepo.Root);
                state.Operations.Add(created);
                _activeOps[opId] = new ActiveOperation(opCts, doneTcs);
                return created;
            });
        }
        catch
        {
            _activeOps.TryRemove(opId, out _);
            opCts.Dispose();
            throw;
        }

        NotifyChanged();
        _ = Task.Run(() => RunLaunchAsync(op, opCts, doneTcs, priorDoneTask, config, paths, modRepo, profileName, noMap, strict, restart, showWindow, timeoutSeconds));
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
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (launch && timeoutSeconds <= 0)
            throw new SubcoreException("timeout_seconds must be more than 0 seconds.");

        var config = SubcoreConfig.Load(SubcoreConfig.FilePath(host));
        var paths = new PathResolver(host, config, new PathOverrides());
        var modsDir = paths.ModsDir().Path;
        if (launch)
        {
            _ = config.Profile(profileName);
            _ = TestProfile.Open(host, profileName);
            _ = GameLauncher.GameModsDir(paths);
        }

        var initialState = !noBuild && modRepo.BuildTargets().Count > 0
            ? OperationStates.Building
            : OperationStates.Deploying;

        var opId = NewOpId();
        var opCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        var doneTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        OperationRecord op;
        try
        {
            op = sessionStore.Update(state =>
            {
                if (launch && FindLiveLaunchOp(state.Operations) is { } live)
                {
                    throw new SubcoreException(
                        $"Another launch or deploy+launch operation ('{live.Id}', mod '{live.Mod}', profile '{live.Profile ?? TestProfile.DefaultName}') is already in progress. Wait for it to finish, check it with subcore_status, or deploy with launch=false (or stop the active game / pass restart=true via subcore_dev(action='launch')).");
                }

                ThrowIfConflictingDeploy(state.Operations, modRepo, modsDir);

                var now = DateTimeOffset.UtcNow;
                var created = new OperationRecord(
                    Id: opId,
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
                    Result: null,
                    ModRoot: modRepo.Root,
                    ModsDir: modsDir);
                state.Operations.Add(created);
                _activeOps[opId] = new ActiveOperation(opCts, doneTcs);
                return created;
            });
        }
        catch
        {
            _activeOps.TryRemove(opId, out _);
            opCts.Dispose();
            throw;
        }

        NotifyChanged();
        _ = Task.Run(() => RunDeployAsync(
            op, opCts, doneTcs, config, paths, modRepo, profileName, launch, noBuild, noTest, takeover, gameRefs, noMap, strict, showWindow, timeoutSeconds));
        return op;
    }

    public OperationRecord StartIndex(string? buildKey, bool includeMods)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var modKey = string.IsNullOrWhiteSpace(buildKey) ? "game" : buildKey;
        var opId = NewOpId();
        var opCts = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        var doneTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        OperationRecord op;
        bool startedNew;
        try
        {
            (op, startedNew) = sessionStore.Update(state =>
            {
                var existing = state.Operations.FirstOrDefault(o =>
                    !OperationStates.IsTerminal(o.State)
                    && string.Equals(o.Kind, "index", StringComparison.Ordinal)
                    && string.Equals(o.Mod, modKey, StringComparison.Ordinal));
                if (existing is not null)
                    return (existing, startedNew: false);

                var now = DateTimeOffset.UtcNow;
                var created = new OperationRecord(
                    Id: opId,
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
                _activeOps[opId] = new ActiveOperation(opCts, doneTcs);
                return (created, startedNew: true);
            });
        }
        catch
        {
            _activeOps.TryRemove(opId, out _);
            opCts.Dispose();
            throw;
        }

        if (startedNew)
        {
            NotifyChanged();
            _ = Task.Run(() => RunIndexAsync(op, opCts, doneTcs, buildKey, includeMods));
        }
        else
        {
            opCts.Dispose();
        }

        return op;
    }

    public void EnsureNoLiveLaunch()
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var state = sessionStore.Read();
        if (FindLiveLaunchOp(state.Operations) is { } live)
        {
            throw new SubcoreException(
                $"Another launch or deploy+launch operation ('{live.Id}', state '{live.State}', mod '{live.Mod}', profile '{live.Profile ?? TestProfile.DefaultName}', pid {live.OwnerPid}) is already in progress. Wait for it to finish or check it with subcore_status.");
        }
    }

    public void EnsureNoConflictingDeploy(ModRepo modRepo, string modsDir)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var state = sessionStore.Read();
        ThrowIfConflictingDeploy(state.Operations, modRepo, modsDir);
    }

    public SyncDeployLease ReserveSyncDeploy(
        ModRepo modRepo,
        string modsDir,
        bool launch = false,
        string? profileName = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var op = sessionStore.Update(state =>
        {
            if (launch && FindLiveLaunchOp(state.Operations) is { } live)
            {
                throw new SubcoreException(
                    $"Another launch or deploy+launch operation ('{live.Id}', state '{live.State}', mod '{live.Mod}', profile '{live.Profile ?? TestProfile.DefaultName}', pid {live.OwnerPid}) is already in progress. Wait for it to finish or check it with subcore_status.");
            }

            ThrowIfConflictingDeploy(state.Operations, modRepo, modsDir);

            var now = DateTimeOffset.UtcNow;
            var created = new OperationRecord(
                Id: NewOpId(),
                Kind: launch ? "deploy_launch" : "deploy",
                State: OperationStates.Deploying,
                Summary: $"deploying {modRepo.PackageId}",
                Mod: modRepo.PackageId,
                Profile: launch ? (profileName ?? TestProfile.DefaultName) : null,
                OwnerPid: Environment.ProcessId,
                GamePid: null,
                StartedAt: now,
                UpdatedAt: now,
                FinishedAt: null,
                Error: null,
                Hint: null,
                Result: null,
                ModRoot: modRepo.Root,
                ModsDir: modsDir);
            state.Operations.Add(created);
            return created;
        });

        NotifyChanged();
        return new SyncDeployLease(this, op.Id);
    }

    public bool CancelOperation(string opId)
    {
        if (!_activeOps.TryGetValue(opId, out var active))
            return false;

        var cancelled = sessionStore.Update(state =>
        {
            var index = state.Operations.FindIndex(o => string.Equals(o.Id, opId, StringComparison.Ordinal));
            if (index < 0 || OperationStates.IsTerminal(state.Operations[index].State))
                return false;

            state.Operations[index] = MarkCancelled(state.Operations[index], DateTimeOffset.UtcNow);
            return true;
        });
        if (!cancelled)
            return false;

        _activeOps.TryRemove(opId, out _);
        try
        {
            active.Cts.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Operation completed concurrently and disposed its CTS.
        }

        NotifyChanged();
        return true;
    }

    public async Task<OperationRecord?> WaitForOperationAsync(string opId, int waitSeconds, CancellationToken ct)
    {
        var clamped = Math.Clamp(waitSeconds, 0, 15);
        var changeTask = GetChangeTask();
        var op = sessionStore.GetOperation(opId);
        if (op is null || OperationStates.IsTerminal(op.State) || clamped == 0)
            return op;

        var limit = TimeSpan.FromSeconds(clamped);
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < limit && !ct.IsCancellationRequested && !_shutdown.IsCancellationRequested)
        {
            var remaining = limit - watch.Elapsed;
            if (remaining <= TimeSpan.Zero)
                break;
            var slice = remaining < PollSlice ? remaining : PollSlice;
            try
            {
                await Task.WhenAny(changeTask, Task.Delay(slice, ct));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }

            changeTask = GetChangeTask();
            op = sessionStore.GetOperation(opId);
            if (op is null || OperationStates.IsTerminal(op.State))
                return op;
        }

        return sessionStore.GetOperation(opId);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _shutdown.Cancel();
        foreach (var entry in _activeOps)
        {
            if (_activeOps.TryRemove(entry.Key, out var active))
            {
                try
                {
                    active.Cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // Operation completed concurrently.
                }
            }
        }
        NotifyChanged();
    }

    private async Task RunLaunchAsync(
        OperationRecord initial,
        CancellationTokenSource opCts,
        TaskCompletionSource doneTcs,
        Task? priorDoneTask,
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
            if (priorDoneTask is not null)
                await priorDoneTask.WaitAsync(_shutdown.Token).ConfigureAwait(false);
            opCts.Token.ThrowIfCancellationRequested();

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

            var game = launcher.Launch(modRepo, options, opCts.Token, pid =>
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
            var error = e is OperationCanceledException && opCts.IsCancellationRequested
                ? "Operation cancelled."
                : McpErrors.OneLine(e.Message);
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
        finally
        {
            _activeOps.TryRemove(initial.Id, out _);
            opCts.Dispose();
            doneTcs.TrySetResult();
        }
    }

    private void RunDeployAsync(
        OperationRecord initial,
        CancellationTokenSource opCts,
        TaskCompletionSource doneTcs,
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
            opCts.Token.ThrowIfCancellationRequested();
            var tasks = new ModTasks(
                modRepo,
                new ToolRunner(capture: true),
                gameRefs ? GameReferences.Find(paths) : null,
                () => TryGameShaders(paths));

            tasks.Starting += step =>
            {
                opCts.Token.ThrowIfCancellationRequested();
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

            var steps = CollectSteps(tasks.Deploy(paths.ModsDir().Path, build: !noBuild, test: !noTest, takeover), opCts.Token);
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

            opCts.Token.ThrowIfCancellationRequested();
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
                opCts.Token.ThrowIfCancellationRequested();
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

                game = launcher.Launch(modRepo, options, opCts.Token, pid =>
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
            catch (Exception e) when (McpErrors.IsExpected(e) || (e is OperationCanceledException && !opCts.IsCancellationRequested))
            {
                launchFailure = e;
            }

            LogSummary? summary = null;
            try
            {
                if (launchFailure is null)
                    summary = RunLog.Open(game!.Profile).ReadAfter(TimeSpan.FromSeconds(noMap ? 1 : 5), opCts.Token);
                else if (launchFailure is LaunchException { Log: not null })
                    summary = RunLog.Open(TestProfile.Open(host, profileName)).Read();
            }
            catch (Exception e) when (launchFailure is not null && McpErrors.IsExpected(e))
            {
            }

            var ok = launchFailure is null && summary is { Failed: false };
            var launchError = launchFailure is not null
                ? (launchFailure is OperationCanceledException && opCts.IsCancellationRequested
                    ? "Operation cancelled."
                    : McpErrors.OneLine(launchFailure.Message))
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
            var error = e is OperationCanceledException && opCts.IsCancellationRequested
                ? "Operation cancelled."
                : McpErrors.OneLine(e.Message);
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
        finally
        {
            _activeOps.TryRemove(initial.Id, out _);
            opCts.Dispose();
            doneTcs.TrySetResult();
        }
    }

    private void RunIndexAsync(
        OperationRecord initial,
        CancellationTokenSource opCts,
        TaskCompletionSource doneTcs,
        string? buildKey,
        bool includeMods)
    {
        try
        {
            var handle = indexProvider.EnsureReady(buildKey, includeMods, opCts.Token);
            var finishedAt = DateTimeOffset.UtcNow;
            var warnings = handle.Warnings is { Count: > 0 } ? handle.Warnings : null;
            var summary = warnings is null
                ? $"ready: indexed {handle.BuildKey}"
                : $"ready: indexed {handle.BuildKey} ({warnings.Count} warning(s))";
            UpdateOp(initial.Id, o => o with
            {
                State = OperationStates.Ready,
                Summary = summary,
                UpdatedAt = finishedAt,
                FinishedAt = finishedAt,
                Result = ToElement(new
                {
                    Ok = true,
                    Action = "index",
                    BuildKey = handle.BuildKey,
                    SymbolsDb = handle.SymbolsDbPath,
                    Warnings = warnings,
                }),
            });
        }
        catch (Exception e)
        {
            var error = e is OperationCanceledException && opCts.IsCancellationRequested
                ? "Operation cancelled."
                : McpErrors.OneLine(e.Message);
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
        finally
        {
            _activeOps.TryRemove(initial.Id, out _);
            opCts.Dispose();
            doneTcs.TrySetResult();
        }
    }

    private void UpdateOp(string opId, Func<OperationRecord, OperationRecord> mutate)
    {
        sessionStore.Update(state =>
        {
            var index = state.Operations.FindIndex(o => string.Equals(o.Id, opId, StringComparison.Ordinal));
            if (index >= 0 && !OperationStates.IsTerminal(state.Operations[index].State))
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

    private static OperationRecord MarkCancelled(OperationRecord o, DateTimeOffset now) =>
        o with
        {
            State = OperationStates.Failed,
            Error = "Operation cancelled.",
            Summary = "failed: Operation cancelled.",
            UpdatedAt = now,
            FinishedAt = now,
            Result = ToElement(new
            {
                Ok = false,
                Action = o.Kind,
                Error = "Operation cancelled.",
                Hint = o.Hint,
            }),
        };

    public sealed class SyncDeployLease : IDisposable
    {
        private readonly BackgroundOperations _ops;
        private readonly string _opId;
        private int _completed;

        internal SyncDeployLease(BackgroundOperations ops, string opId)
        {
            _ops = ops;
            _opId = opId;
        }

        public string OperationId => _opId;

        public void Complete(bool ok, string? error = null)
        {
            if (Interlocked.Exchange(ref _completed, 1) != 0)
                return;

            var now = DateTimeOffset.UtcNow;
            _ops.UpdateOp(_opId, o => ok
                ? o with
                {
                    State = OperationStates.Ready,
                    Summary = $"ready: deployed {o.Mod}",
                    UpdatedAt = now,
                    FinishedAt = now,
                    Result = ToElement(new
                    {
                        Ok = true,
                        Action = "deploy",
                        Error = (string?)null,
                        Hint = (string?)null,
                    }),
                }
                : o with
                {
                    State = OperationStates.Failed,
                    Error = error ?? "Deploy did not complete.",
                    Hint = "See the `loop` skill.",
                    Summary = $"failed: {error ?? "Deploy did not complete."}",
                    UpdatedAt = now,
                    FinishedAt = now,
                    Result = ToElement(new
                    {
                        Ok = false,
                        Action = "deploy",
                        Error = error ?? "Deploy did not complete.",
                        Hint = "See the `loop` skill.",
                    }),
                });
        }

        public void Dispose() => Complete(ok: false, error: "Deploy did not complete.");
    }

    private static OperationRecord? FindLiveLaunchOp(IEnumerable<OperationRecord> ops) =>
        ops.FirstOrDefault(o => !OperationStates.IsTerminal(o.State) && o.Kind is "launch" or "deploy_launch");

    private StringComparison PathComparison =>
        host.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string NormalizePath(string path) =>
        Path.TrimEndingDirectorySeparator(ProjectsBoundary.Canonicalize(path));

    private void ThrowIfConflictingDeploy(IEnumerable<OperationRecord> ops, ModRepo modRepo, string modsDir)
    {
        if (FindConflictingDeployOp(ops, modRepo, modsDir) is { } conflict)
        {
            throw new SubcoreException(
                $"Cannot deploy '{modRepo.PackageId}' from '{modRepo.Root}' to '{modsDir}': another deploy operation ('{conflict.Id}') is already deploying the same package ID from '{conflict.ModRoot}'. Serialize concurrent deploys or use separate ModsDir/profiles for parallel worktrees.");
        }
    }

    private OperationRecord? FindConflictingDeployOp(
        IEnumerable<OperationRecord> ops,
        ModRepo modRepo,
        string modsDir)
    {
        var normalizedModRoot = NormalizePath(modRepo.Root);
        var normalizedModsDir = NormalizePath(modsDir);
        return ops.FirstOrDefault(o =>
            !OperationStates.IsTerminal(o.State)
            && o.Kind is "deploy" or "deploy_launch"
            && string.Equals(o.Mod, modRepo.PackageId, StringComparison.OrdinalIgnoreCase)
            && (string.IsNullOrWhiteSpace(o.ModsDir)
                || string.Equals(NormalizePath(o.ModsDir), normalizedModsDir, PathComparison))
            && !string.IsNullOrWhiteSpace(o.ModRoot)
            && !string.Equals(NormalizePath(o.ModRoot), normalizedModRoot, PathComparison));
    }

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

    private static List<(StepResult Result, double Seconds)> CollectSteps(
        IEnumerable<StepResult> steps,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var results = new List<(StepResult Result, double Seconds)>();
        var watch = Stopwatch.StartNew();
        foreach (var step in steps)
        {
            ct.ThrowIfCancellationRequested();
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
