using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging;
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

public sealed class BackgroundOperations : IDisposable
{
    private static readonly TimeSpan PollSlice = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan LocalPollSlice = TimeSpan.FromMilliseconds(1000);
    private static readonly TimeSpan DefaultDisposeDrainTimeout = TimeSpan.FromSeconds(5);
    private const int MaxFallbackTerminalOps = 64;

    private sealed record ActiveOperation(CancellationTokenSource Cts, TaskCompletionSource Done);

    private readonly HostEnvironment host;
    private readonly RuntimeSessionStore sessionStore;
    private readonly ISourceIndexProvider indexProvider;
    private readonly ILogger<BackgroundOperations>? _logger;
    private readonly TimeSpan _disposeDrainTimeout;
    private readonly CancellationTokenSource _shutdown = new();
    private readonly CancellationToken _shutdownToken;
    private readonly ConcurrentDictionary<string, ActiveOperation> _activeOps = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, OperationRecord> _fallbackTerminalOps = new(StringComparer.Ordinal);
    private readonly Lock _lifecycleLock = new();
    private readonly Dictionary<string, Task> _workerTasks = new(StringComparer.Ordinal);
    private readonly Lock _signalLock = new();
    private TaskCompletionSource _changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _disposed;

    public BackgroundOperations(
        HostEnvironment host,
        RuntimeSessionStore sessionStore,
        ISourceIndexProvider indexProvider,
        ILogger<BackgroundOperations>? logger = null)
        : this(host, sessionStore, indexProvider, logger, DefaultDisposeDrainTimeout)
    {
    }

    internal BackgroundOperations(
        HostEnvironment host,
        RuntimeSessionStore sessionStore,
        ISourceIndexProvider indexProvider,
        ILogger<BackgroundOperations>? logger,
        TimeSpan disposeDrainTimeout)
    {
        this.host = host;
        this.sessionStore = sessionStore;
        this.indexProvider = indexProvider;
        _logger = logger;
        _disposeDrainTimeout = disposeDrainTimeout > TimeSpan.Zero ? disposeDrainTimeout : DefaultDisposeDrainTimeout;
        _shutdownToken = _shutdown.Token;
    }

    public OperationRecord StartLaunch(
        ModRepo modRepo,
        string profileName,
        bool noMap,
        bool strict,
        bool restart,
        bool showWindow,
        int timeoutSeconds)
    {
        ThrowIfDisposed();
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
        var opCts = CreateLinkedOperationCts();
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
        if (!TryStartWorker(op.Id, () => RunLaunchAsync(op, opCts, doneTcs, priorDoneTask, config, paths, modRepo, profileName, noMap, strict, restart, showWindow, timeoutSeconds)))
            AbortUnstartedOperation(op.Id, opCts, doneTcs);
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
        ThrowIfDisposed();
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
        var opCts = CreateLinkedOperationCts();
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
        if (!TryStartWorker(op.Id, () =>
            {
                RunDeploy(op, opCts, doneTcs, config, paths, modRepo, profileName, launch, noBuild, noTest, takeover, gameRefs, noMap, strict, showWindow, timeoutSeconds);
                return Task.CompletedTask;
            }))
        {
            AbortUnstartedOperation(op.Id, opCts, doneTcs);
        }

        return op;
    }

    public OperationRecord StartIndex(string? buildKey, bool includeMods)
    {
        ThrowIfDisposed();
        var modKey = string.IsNullOrWhiteSpace(buildKey) ? "game" : buildKey;
        var opId = NewOpId();
        var opCts = CreateLinkedOperationCts();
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
            if (!TryStartWorker(op.Id, () =>
                {
                    RunIndex(op, opCts, doneTcs, buildKey, includeMods);
                    return Task.CompletedTask;
                }))
            {
                AbortUnstartedOperation(op.Id, opCts, doneTcs);
            }
        }
        else
        {
            opCts.Dispose();
        }

        return op;
    }

    public void EnsureNoConflictingDeploy(ModRepo modRepo, string modsDir)
    {
        ThrowIfDisposed();
        var state = sessionStore.Read();
        ThrowIfConflictingDeploy(state.Operations, modRepo, modsDir);
    }

    public SyncDeployLease ReserveSyncDeploy(
        ModRepo modRepo,
        string modsDir,
        bool launch = false,
        string? profileName = null)
    {
        ThrowIfDisposed();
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
        var op = ReadOperation(opId);
        if ((op is null && !_activeOps.ContainsKey(opId)) || (op is not null && OperationStates.IsTerminal(op.State)) || clamped == 0)
            return op;

        var limit = TimeSpan.FromSeconds(clamped);
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < limit)
        {
            if (ct.IsCancellationRequested || _shutdownToken.IsCancellationRequested)
                return op;

            var remaining = limit - watch.Elapsed;
            if (remaining <= TimeSpan.Zero)
                break;

            var maxSlice = _activeOps.ContainsKey(opId) ? LocalPollSlice : PollSlice;
            var slice = remaining < maxSlice ? remaining : maxSlice;
            CancellationTokenSource sliceCts;
            try
            {
                sliceCts = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdownToken);
            }
            catch (ObjectDisposedException)
            {
                return op;
            }

            using (sliceCts)
            {
                var delayTask = Task.Delay(slice, sliceCts.Token);
                var completed = await Task.WhenAny(changeTask, delayTask).ConfigureAwait(false);
                if (completed != delayTask)
                    sliceCts.Cancel();
            }

            if (ct.IsCancellationRequested || _shutdownToken.IsCancellationRequested)
                return op;

            changeTask = GetChangeTask();
            op = ReadOperation(opId);
            if ((op is null && !_activeOps.ContainsKey(opId)) || (op is not null && OperationStates.IsTerminal(op.State)))
                return op;
        }

        return op;
    }

    public void Dispose()
    {
        lock (_lifecycleLock)
        {
            if (_disposed)
                return;
            _disposed = true;
        }

        try
        {
            _shutdown.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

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

        Task[] workers;
        lock (_lifecycleLock)
            workers = [.. _workerTasks.Values];

        if (workers.Length > 0)
        {
            try
            {
                if (!Task.WaitAll(workers, _disposeDrainTimeout))
                {
                    _logger?.LogWarning(
                        "BackgroundOperations.Dispose timed out after {TimeoutSeconds:0.#}s waiting for {WorkerCount} worker(s) to drain.",
                        _disposeDrainTimeout.TotalSeconds,
                        workers.Length);
                }
            }
            catch (AggregateException ex)
            {
                _logger?.LogError(ex, "One or more background workers faulted while draining during Dispose.");
            }
        }

        _shutdown.Dispose();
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
                await priorDoneTask.WaitAsync(opCts.Token).ConfigureAwait(false);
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
            var cancelled = e is OperationCanceledException && opCts.IsCancellationRequested;
            var launchDetails = e as LaunchException;
            RecordWorkerFailure(
                initial,
                action: "launch",
                hint: "See the `loop` skill.",
                failure: e,
                cancelled: cancelled,
                formatError: raw => raw.Contains("already running", StringComparison.OrdinalIgnoreCase)
                    && !raw.Contains("subcore_dev", StringComparison.OrdinalIgnoreCase)
                        ? raw + " Stop it with subcore_dev(action='stop') or pass restart=true."
                        : raw,
                buildFailureRecord: (error, now, o) => o with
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

    private void RunDeploy(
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
                new ToolRunner(capture: true, opCts.Token),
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
            var cancelled = e is OperationCanceledException && opCts.IsCancellationRequested;
            RecordWorkerFailure(
                initial,
                action: "deploy",
                hint: "See the `loop` skill.",
                failure: e,
                cancelled: cancelled,
                buildFailureRecord: (error, now, o) => o with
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

    private void RunIndex(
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
            var cancelled = e is OperationCanceledException && opCts.IsCancellationRequested;
            RecordWorkerFailure(
                initial,
                action: "index",
                hint: "See the `source` skill.",
                failure: e,
                cancelled: cancelled);
        }
        finally
        {
            _activeOps.TryRemove(initial.Id, out _);
            opCts.Dispose();
            doneTcs.TrySetResult();
        }
    }

    private void ThrowIfDisposed()
    {
        lock (_lifecycleLock)
            ObjectDisposedException.ThrowIf(_disposed, this);
    }

    private CancellationTokenSource CreateLinkedOperationCts()
    {
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        }
    }

    private bool TryStartWorker(string opId, Func<Task> worker)
    {
        Task task;
        lock (_lifecycleLock)
        {
            if (_disposed)
                return false;

            task = Task.Run(async () =>
            {
                try
                {
                    await worker().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    _logger?.LogError(ex, "Unhandled exception escaped background worker for operation {OpId}.", opId);
                }
            });
            _workerTasks[opId] = task;
        }

        DetachWorkerOnCompletion(opId, task);
        return true;
    }

    private void AbortUnstartedOperation(string opId, CancellationTokenSource opCts, TaskCompletionSource doneTcs)
    {
        _activeOps.TryRemove(opId, out _);
        opCts.Dispose();
        doneTcs.TrySetResult();
        try
        {
            UpdateOp(opId, o => MarkCancelled(o, DateTimeOffset.UtcNow));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to mark unstarted operation {OpId} as cancelled during disposal.", opId);
        }

        NotifyChanged();
        throw new ObjectDisposedException(nameof(BackgroundOperations));
    }

    private void DetachWorkerOnCompletion(string opId, Task task)
    {
        _ = task.ContinueWith(
            static (_, state) =>
            {
                var (self, id) = ((BackgroundOperations, string))state!;
                lock (self._lifecycleLock)
                    self._workerTasks.Remove(id);
            },
            (this, opId),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void RecordWorkerFailure(
        OperationRecord initial,
        string action,
        string hint,
        Exception failure,
        bool cancelled,
        Func<string, string>? formatError = null,
        Func<string, DateTimeOffset, OperationRecord, OperationRecord>? buildFailureRecord = null)
    {
        var rawError = cancelled
            ? "Operation cancelled."
            : McpErrors.OneLine(failure.Message);
        var error = formatError is not null ? formatError(rawError) : rawError;

        if (!cancelled)
            _logger?.LogError(failure, "Background {Action} operation {OpId} failed.", action, initial.Id);

        var now = DateTimeOffset.UtcNow;
        try
        {
            UpdateOp(initial.Id, o => buildFailureRecord is not null
                ? buildFailureRecord(error, now, o)
                : MarkFailed(o, action, error, hint, now));
            return;
        }
        catch (Exception updateEx)
        {
            _logger?.LogError(
                updateEx,
                "Failed to persist failure record for background {Action} operation {OpId}; retrying minimal failure update.",
                action,
                initial.Id);
        }

        var fallbackNow = DateTimeOffset.UtcNow;
        try
        {
            UpdateOp(initial.Id, o => MarkFailed(o, action, error, hint, fallbackNow));
            return;
        }
        catch (Exception retryEx)
        {
            _logger?.LogError(
                retryEx,
                "Minimal failure persistence also failed for background {Action} operation {OpId}; recording in-memory fallback failure.",
                action,
                initial.Id);
        }

        RecordFallbackTerminalOp(MarkFailed(initial, action, error, hint, fallbackNow));
        NotifyChanged();
    }

    private void RecordFallbackTerminalOp(OperationRecord failed)
    {
        if (_fallbackTerminalOps.Count >= MaxFallbackTerminalOps)
        {
            var oldestKey = _fallbackTerminalOps
                .OrderBy(kv => kv.Value.FinishedAt ?? kv.Value.UpdatedAt)
                .Select(kv => kv.Key)
                .FirstOrDefault();
            if (oldestKey is not null)
                _fallbackTerminalOps.TryRemove(oldestKey, out _);
        }

        _fallbackTerminalOps[failed.Id] = failed;
    }

    private OperationRecord? ReadOperation(string opId)
    {
        OperationRecord? stored = null;
        try
        {
            stored = sessionStore.GetOperation(opId);
        }
        catch (Exception ex) when (_fallbackTerminalOps.ContainsKey(opId))
        {
            _logger?.LogWarning(ex, "Failed to read operation {OpId} from session store; returning in-memory terminal fallback.", opId);
        }

        if (stored is not null && OperationStates.IsTerminal(stored.State))
            return stored;

        return _fallbackTerminalOps.TryGetValue(opId, out var fallback) ? fallback : stored;
    }

    private static OperationRecord MarkFailed(
        OperationRecord o,
        string action,
        string error,
        string hint,
        DateTimeOffset now) =>
        o with
        {
            State = OperationStates.Failed,
            Error = error,
            Hint = hint,
            Summary = $"failed: {error}",
            UpdatedAt = now,
            FinishedAt = now,
            Result = ToElement(new
            {
                Ok = false,
                Action = action,
                Error = error,
                Hint = hint,
            }),
        };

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

    internal static List<(StepResult Result, double Seconds)> CollectSteps(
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

    internal static string BuildStepError(IReadOnlyList<(StepResult Result, double Seconds)> steps)
    {
        var failed = steps.Where(s => s.Result.Failed).Select(s => s.Result).ToList();
        var first = failed[0];
        var detail = first.Detail ?? first.Output;
        return detail is null
            ? $"Step '{first.Name}' failed."
            : McpErrors.OneLine($"Step '{first.Name}' failed: {detail}");
    }

    internal static string? TryGameShaders(PathResolver paths)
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
