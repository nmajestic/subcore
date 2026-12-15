using System.Diagnostics;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.HotReload;
using Subcore.Core.Link;
using Subcore.Core.LoadOrder;
using Subcore.Core.Logs;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Core.Launch;

/// <summary>
/// Starts test games and watches them load. A game does not need Subcore after that, so it stays
/// open when Subcore exits. The recipe is in docs/findings/v0.1.0.md, under "Test runs".
/// </summary>
/// <param name="warn">Gets each problem that does not stop the launch, as soon as it is found.</param>
/// <param name="findTool">Optional PATH lookup override for testing external tool detection (e.g. <c>xvfb-run</c> / <c>Xvfb</c>).</param>
public sealed class GameLauncher(
    HostEnvironment host,
    SubcoreConfig config,
    PathResolver paths,
    Action<string> warn,
    Func<string, string?>? findTool = null)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);
    private readonly RuntimeSessionStore _session = new(host);

    /// <summary>
    /// Starts the game with the deployed copy of the mod, and returns once it is ready. Throws
    /// <see cref="LaunchException"/> for a problem with the game itself, and then leaves no game running.
    /// </summary>
    /// <param name="stop">Gives up, and closes the game.</param>
    /// <param name="onStarted">Called with the game's process id as soon as it starts.</param>
    public LaunchedGame Launch(ModRepo mod, LaunchOptions options, CancellationToken stop, Action<int>? onStarted = null)
    {
        var profile = TestProfile.Open(host, options.Profile);
        var extraMods = config.Profile(options.Profile).Mods;
        if (!options.Restart)
            RequireNoGame();

        var game = GameInstall.Read(paths.GameDir().Path);
        foreach (var warning in game.Warnings)
            warn(warning);
        var order = Resolve(mod, game.Dir, extraMods, options.Strict);
        var run = new TestRun(mod.PackageId, [.. order.Mods.Select(active => new LogMod(active.PackageId, active.Name, active.Root))]);

        // Only now, so a mistake in what to launch does not cost the running game.
        ThrowIfInterrupted(stop);
        if (options.Restart)
        {
            foreach (var running in TestProfile.Running(host))
                GameStopper.Stop(running);
        }

        var before = DateTimeOffset.UtcNow;
        var (pid, socketPath, usesVirtualDisplay) = Start(profile, game, order, run, mod, options, stop, onStarted);
        try
        {
            return WaitUntilReady(profile, pid, socketPath, usesVirtualDisplay, before, order, run, options, stop);
        }
        catch (Exception e)
        {
            var problem = e.Message;
            try
            {
                GameStopper.Stop(profile, pid);
            }
            catch (SubcoreException stopping)
            {
                problem += $"\n{stopping.Message}";
            }

            LinkClient.TryCleanupSocketFile(socketPath);

            if (e is SubcoreException or IOException)
                throw new LaunchException(problem, profile.PlayerLog, GameStopper.FindReport(profile));
            throw;
        }
    }

    /// <summary>
    /// Returns once the game has closed. Throws <see cref="LaunchException"/> when it crashed or was killed.
    /// </summary>
    /// <param name="stop">Closes the game.</param>
    public void WaitForExit(LaunchedGame game, CancellationToken stop)
    {
        var interrupted = false;
        while (game.Profile.GamePid == game.Pid)
        {
            interrupted = stop.WaitHandle.WaitOne(PollInterval);
            // A crashed game does not always end by itself.
            if (!interrupted && GameStopper.FindReport(game.Profile) is null)
                continue;
            GameStopper.Stop(game.Profile, game.Pid);
            break;
        }

        // The log has no crash in native code, and a crash report is not always written.
        var log = new LogReader(game.Profile.PlayerLog, new ModIndex([]));
        var crash = log.Read(flush: true).LastOrDefault(entry => entry.Category == "Crash");
        var crashReport = GameStopper.FindReport(game.Profile);
        if (!game.UsesVirtualDisplay && log.Pid != game.Pid)
            return; // Another launch has replaced this game.
        if (crash is not null || crashReport is not null)
            throw new LaunchException(
                $"The game crashed after it had loaded.{(crash is null ? "" : $" The log says:\n{crash.Message}")}",
                game.Profile.PlayerLog, crashReport);
        if (!interrupted && !log.ClosedCleanly)
            throw new LaunchException("The game did not close normally, so it crashed or was killed.", game.Profile.PlayerLog);
    }

    /// <summary>The mods folder of the game.</summary>
    /// <exception cref="SubcoreException">Mods are deployed to another one, which the game does not read.</exception>
    public static string GameModsDir(PathResolver paths)
    {
        // Both can be the same folder through a link. One that does not exist yet has no links.
        var modsDir = Path.Combine(paths.GameDir().Path, "Mods");
        var (configured, source) = paths.ModsDir();
        configured = Path.TrimEndingDirectorySeparator(configured);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var same = string.Equals(configured, modsDir, comparison)
            || (Directory.Exists(modsDir) && string.Equals(ModInstaller.RealPath(configured), ModInstaller.RealPath(modsDir), comparison));
        if (!same)
            throw new SubcoreException(
                $"Mods are deployed to {configured} (from {source}), but the game only reads {modsDir}. Deploy there to launch a mod.");
        return modsDir;
    }

    /// <summary>
    /// Resolves the command line and environment for launching RimWorld, wrapping in <c>xvfb-run</c>
    /// when a virtual display is requested (or <see cref="LaunchOptions.HeadlessCapture"/> is enabled)
    /// and both <c>xvfb-run</c> and <c>Xvfb</c> are available on <c>PATH</c> on Linux.
    /// </summary>
    public static LaunchCommandSpec ResolveLaunchCommand(
        string executablePath,
        LaunchOptions options,
        Func<string, string?>? findTool = null,
        bool? isLinux = null,
        Action<string>? warn = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
        ArgumentNullException.ThrowIfNull(options);

        // A crash dialog would keep a game that nobody looks at open.
        List<string> gameArgs = ["-NoCrashDialog"];
        if (options.Map)
            gameArgs.Add("-quicktest");

        var mode = options.EffectiveWindowMode;
        var wantsVirtual = mode == WindowMode.Virtual || (mode == WindowMode.Hidden && options.HeadlessCapture);
        if (wantsVirtual)
        {
            var linux = isLinux ?? OperatingSystem.IsLinux();
            if (linux)
            {
                var locator = findTool ?? ToolRunner.Find;
                var xvfbRunPath = locator("xvfb-run");
                var xvfbPath = locator("Xvfb");
                if (!string.IsNullOrWhiteSpace(xvfbRunPath) && !string.IsNullOrWhiteSpace(xvfbPath))
                {
                    var screenSpec = string.IsNullOrWhiteSpace(options.VirtualScreenSpec)
                        ? "1280x720x24"
                        : options.VirtualScreenSpec.Trim();
                    List<string> wrappedArgs =
                    [
                        "--auto-servernum",
                        "--server-args",
                        $"-screen 0 {screenSpec}",
                        executablePath,
                        .. gameArgs,
                    ];

                    // Clear WAYLAND_DISPLAY so Waylith/SDL uses the virtual X11 DISPLAY created by xvfb-run.
                    var env = new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["WAYLAND_DISPLAY"] = string.Empty,
                    };

                    return new LaunchCommandSpec(xvfbRunPath, wrappedArgs, env, UsesVirtualDisplay: true);
                }

                var missing = (string.IsNullOrWhiteSpace(xvfbRunPath), string.IsNullOrWhiteSpace(xvfbPath)) switch
                {
                    (true, true) => "'xvfb-run' and 'Xvfb'",
                    (true, false) => "'xvfb-run'",
                    _ => "'Xvfb'",
                };
                var requestLabel = mode == WindowMode.Virtual
                    ? "Virtual display requested (--window virtual)"
                    : "Headless capture requested";
                warn?.Invoke(
                    $"{requestLabel}, but {missing} was not found on PATH; falling back to -NoWindow (offscreen capture fallback).");
            }
            else
            {
                warn?.Invoke("Virtual Xvfb display is only supported on Linux; falling back to -NoWindow.");
            }

            gameArgs.Add("-NoWindow");
            return new LaunchCommandSpec(executablePath, gameArgs, new Dictionary<string, string>(StringComparer.Ordinal), UsesVirtualDisplay: false);
        }

        if (mode == WindowMode.Hidden)
            gameArgs.Add("-NoWindow");

        return new LaunchCommandSpec(executablePath, gameArgs, new Dictionary<string, string>(StringComparer.Ordinal), UsesVirtualDisplay: false);
    }

    private Func<string, string?> ResolveToolLocator()
    {
        if (findTool is not null)
            return findTool;

        var hostPath = host.Variable("PATH");
        if (string.IsNullOrEmpty(hostPath))
            return ToolRunner.Find;

        return tool => hostPath
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Select(dir => Path.Combine(dir, tool))
            .FirstOrDefault(File.Exists);
    }

    private ResolvedOrder Resolve(ModRepo mod, string gameDir, IReadOnlyList<string> extraMods, bool strict)
    {
        LinkMod.Install(GameModsDir(paths));
        var catalog = ModCatalog.Load(gameDir);
        if (catalog.Find(mod.PackageId)?.Source != ModSource.Local)
            throw new SubcoreException(
                $"{mod.PackageId} is not in {catalog.ModsDir}. Run `subcore deploy {mod.Root}` first.");

        var order = LoadOrderResolver.Resolve(catalog, mod.PackageId, [.. extraMods, LinkMarkers.PackageId], strict);
        foreach (var warning in order.Warnings)
            warn(warning);
        return order;
    }

    private (int Pid, string SocketPath, bool UsesVirtualDisplay) Start(
        TestProfile profile, GameInstall game, ResolvedOrder order, TestRun run, ModRepo mod, LaunchOptions options,
        CancellationToken stop, Action<int>? onStarted)
    {
        using var held = profile.TryLock();
        if (held is null)
            throw new SubcoreException(profile.FormatLockConflict());
        // Again, because another launch may have got here first.
        RequireNoGame(except: profile);

        profile.Write([.. order.Mods.Select(mod => mod.ActiveId)], order.KnownExpansions, game.Version);
        run.Save(profile);
        ThrowIfInterrupted(stop);

        var command = ResolveLaunchCommand(
            GameInstall.ExecutablePath(game.Dir, host),
            options,
            ResolveToolLocator(),
            warn: warn);

        var socketPath = LinkSocketPaths.CreateSocketPath(host, profile.Name);
        var env = new Dictionary<string, string>(command.Environment, StringComparer.Ordinal)
        {
            [LinkMarkers.EnvironmentVariable] = LinkMarkers.Enabled,
            [LinkMarkers.SocketEnvironmentVariable] = socketPath,
        };

        try
        {
            var pid = held.Start(command.FileName, command.Arguments, game.Dir, env);
            _session.RecordGameStarted(profile, pid, mod.PackageId, mod.Root, socketPath);
            var deployedModDir = Path.Combine(paths.ModsDir().Path, mod.FolderName);
            CSharpHotReloadCoordinator.TryCaptureSessionBaselines(host, mod, profile.Name, pid, socketPath, deployedModDir);
            SmartSyncService.TrySaveSyncMarker(host, mod, profile.Name, pid, socketPath);
            onStarted?.Invoke(pid);
            return (pid, socketPath, command.UsesVirtualDisplay);
        }
        catch (SubcoreException e)
        {
            LinkClient.TryCleanupSocketFile(socketPath);
            throw new LaunchException(e.Message);
        }
    }

    private LaunchedGame WaitUntilReady(
        TestProfile profile, int pid, string socketPath, bool usesVirtualDisplay, DateTimeOffset before, ResolvedOrder order, TestRun run, LaunchOptions options,
        CancellationToken stop)
    {
        var showDesktopWindow = options.EffectiveWindowMode == WindowMode.Visible;
        var window = showDesktopWindow && GameWindow.CanShow ? new GameWindow(pid) : null;
        if (showDesktopWindow && window is null)
            warn("Keep the game's window visible until it is ready, because the game stands still while it is hidden. Subcore can only do that for you on niri.");

        var log = new LogReader(profile.PlayerLog, new ModIndex(run.Mods));
        var expectedEvent = options.Map ? LinkEvents.MapReady : LinkEvents.MenuReady;
        var expectedMods = order.Mods.Select(mod => mod.ActiveId).ToList();
        var progress = new LoadProgress(
            options.Map ? LinkMarkers.MapReady : LinkMarkers.MenuReady, expectedMods);
        var time = Stopwatch.StartNew();
        var quiet = false;
        LinkClient? linkClient = null;
        Task<LinkClient>? connectTask = null;
        var linkReady = false;

        try
        {
            while (true)
            {
                // Asked before reading, so nothing the game logged before it closed is missed.
                // By process, because another launch can have replaced the game with its own.
                var running = profile.GamePid == pid;

                // The reader holds the last entry back, because more lines may follow. When the log
                // has been quiet for a while there are none.
                var entries = log.Read(flush: quiet || !running).ToList();
                quiet = entries.Count == 0;

                // Until the game has started its own log, this is the one of an earlier run, which can even
                // have the same process id. When that is replaced, the reader still hands out its last entry.
                var logMatchesRun = log.Pid is { } logPid
                    && (logPid == pid || (usesVirtualDisplay && GameProcesses.IsInProcessGroup(logPid, pid)));
                if (logMatchesRun && log.Started >= before)
                    entries.Where(entry => entry.Time >= log.Started).ToList().ForEach(progress.Add);

                if (linkClient is null && connectTask is null && File.Exists(socketPath))
                    connectTask = LinkClient.ConnectAsync(socketPath, TimeSpan.FromSeconds(2), stop);

                if (connectTask is { IsCompleted: true })
                {
                    if (connectTask.IsCompletedSuccessfully)
                    {
                        linkClient = connectTask.Result;
                        linkClient.EventReceived += evt =>
                        {
                            if (string.Equals(evt.Event, expectedEvent, StringComparison.Ordinal))
                                Volatile.Write(ref linkReady, true);
                        };
                    }
                    else
                    {
                        _ = connectTask.Exception;
                    }

                    connectTask = null;
                }

                if (progress.Problem is { } problem)
                    throw new SubcoreException(problem);
                if (!running && profile.InUse)
                    throw new SubcoreException("Another launch replaced the game before it was ready.");
                // A game that crashed in native code logs nothing, and does not always end.
                if (GameStopper.FindReport(profile) is not null)
                    throw new SubcoreException("The game crashed before it was ready.");
                if (!running)
                    throw new SubcoreException("The game closed before it was ready.");
                if (progress.ReadyAt is { } ready)
                    return new LaunchedGame(profile, pid, Math.Round((ready - log.Started!.Value).TotalSeconds, 1), progress.ActiveMods, socketPath, usesVirtualDisplay);

                if (Volatile.Read(ref linkReady) && linkClient is not null)
                {
                    var logActiveModsOk = progress.ActiveMods.Count > 0;
                    var linkActiveMods = linkClient.HandshakeInfo?.ActiveMods;
                    var linkActiveModsOk = linkActiveMods is { Count: > 0 }
                        && !expectedMods.Except(linkActiveMods, StringComparer.OrdinalIgnoreCase).Any();

                    if (logActiveModsOk || linkActiveModsOk)
                    {
                        var loadSeconds = log.Started is { } started
                            ? Math.Round((DateTimeOffset.UtcNow - started).TotalSeconds, 1)
                            : Math.Round(time.Elapsed.TotalSeconds, 1);
                        var activeMods = logActiveModsOk ? progress.ActiveMods : linkActiveMods!;
                        return new LaunchedGame(profile, pid, loadSeconds, activeMods, socketPath, usesVirtualDisplay);
                    }
                }

                if (time.Elapsed > options.Timeout)
                    throw new SubcoreException($"The game was not ready after {options.Timeout.TotalSeconds:0} seconds, so it probably hangs. Pass a longer --timeout if it only needs more time.");
                window?.Show();
                if (stop.WaitHandle.WaitOne(PollInterval))
                    throw new SubcoreException("Interrupted while the game was loading, so the game was closed.");
            }
        }
        finally
        {
            linkClient?.Dispose();
            if (connectTask is not null)
            {
                _ = connectTask.ContinueWith(
                    t =>
                    {
                        if (t.IsCompletedSuccessfully)
                            t.Result.Dispose();
                        else
                            _ = t.Exception;
                    },
                    TaskScheduler.Default);
            }
        }
    }

    private static void ThrowIfInterrupted(CancellationToken stop)
    {
        if (stop.IsCancellationRequested)
            throw new SubcoreException("Interrupted before the game was started.");
    }

    private void RequireNoGame(TestProfile? except = null)
    {
        var pathComparison = host.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (TestProfile.Running(host).FirstOrDefault(profile => !string.Equals(profile.Root, except?.Root, pathComparison)) is { } running)
            throw new SubcoreException(
                $"A test game is already running in {running.Root}{(running.GamePid is { } pid ? $" (pid {pid})" : "")}. Close it with `subcore stop`, or pass --restart.");

        if (_session.ActiveGame() is { } active
            && (except is null || !string.Equals(active.Profile, except.Name, StringComparison.Ordinal)))
        {
            throw new SubcoreException(
                $"A test game is already running in profile '{active.Profile}' (pid {active.Pid}). Close it with `subcore stop`, or pass --restart.");
        }
    }
}
