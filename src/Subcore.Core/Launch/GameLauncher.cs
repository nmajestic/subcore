using System.Diagnostics;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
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
public sealed class GameLauncher(HostEnvironment host, SubcoreConfig config, PathResolver paths, Action<string> warn)
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);

    /// <summary>
    /// Starts the game with the deployed copy of the mod, and returns once it is ready. Throws
    /// <see cref="LaunchException"/> for a problem with the game itself, and then leaves no game running.
    /// </summary>
    /// <param name="stop">Gives up, and closes the game.</param>
    public LaunchedGame Launch(ModRepo mod, LaunchOptions options, CancellationToken stop)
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
        if (options.Restart)
        {
            foreach (var running in TestProfile.Running(host))
                GameStopper.Stop(running);
        }

        var pid = Start(profile, game, order, run, options, stop);
        try
        {
            return WaitUntilReady(profile, pid, order, run, options, stop);
        }
        catch (Exception e)
        {
            var problem = e.Message;
            try
            {
                GameStopper.Stop(profile);
            }
            catch (SubcoreException stopping)
            {
                problem += $"\n{stopping.Message}";
            }

            if (e is SubcoreException or IOException)
                throw new LaunchException(problem, profile.PlayerLog, GameStopper.FindReport(profile));
            throw;
        }
    }

    /// <summary>
    /// Returns once the game has closed. Throws <see cref="LaunchException"/> when it crashed.
    /// </summary>
    /// <param name="stop">Closes the game.</param>
    public void WaitForExit(LaunchedGame game, CancellationToken stop)
    {
        while (game.Profile.GamePid == game.Pid)
        {
            // A crashed game does not always end by itself.
            if (!stop.WaitHandle.WaitOne(PollInterval) && GameStopper.FindReport(game.Profile) is null)
                continue;
            GameStopper.Stop(game.Profile);
            break;
        }

        // The log has no crash in native code, and a crash report is not always written.
        var log = new LogReader(game.Profile.PlayerLog, new ModIndex([]));
        var crash = log.Read(flush: true).LastOrDefault(entry => entry.Category == "Crash");
        var crashReport = GameStopper.FindReport(game.Profile);
        if (log.Pid == game.Pid && (crash is not null || crashReport is not null))
            throw new LaunchException(
                $"The game crashed after it had loaded.{(crash is null ? "" : $" The log says:\n{crash.Message}")}",
                game.Profile.PlayerLog, crashReport);
    }

    private ResolvedOrder Resolve(ModRepo mod, string gameDir, IReadOnlyList<string> extraMods, bool strict)
    {
        // Not the configured mods folder, because the game only reads its own.
        LinkMod.Install(Path.Combine(gameDir, "Mods"));
        var catalog = ModCatalog.Load(gameDir);
        if (catalog.Find(mod.PackageId)?.Source != ModSource.Local)
            throw new SubcoreException(
                $"{mod.PackageId} is not in {catalog.ModsDir}. Run `subcore deploy {mod.Root}` first.{OtherModsDir(catalog.ModsDir)}");

        var order = LoadOrderResolver.Resolve(catalog, mod.PackageId, [.. extraMods, LinkMarkers.PackageId], strict);
        foreach (var warning in order.Warnings)
            warn(warning);
        return order;
    }

    private string OtherModsDir(string modsDir) =>
        paths.ModsDir() is var configured && configured.Path != modsDir
            ? $" Deploys now go to {configured.Path} (from {configured.Source}), which the game does not read."
            : "";

    private int Start(
        TestProfile profile, GameInstall game, ResolvedOrder order, TestRun run, LaunchOptions options, CancellationToken stop)
    {
        using var held = profile.TryLock();
        // Again, because another launch may have got here first.
        RequireNoGame(except: held is null ? null : profile);
        if (held is null)
            throw new SubcoreException($"{profile.Root} is in use. Try again.");

        profile.Write([.. order.Mods.Select(mod => mod.ActiveId)], order.KnownExpansions, game.Version);
        run.Save(profile);
        if (stop.IsCancellationRequested)
            throw new SubcoreException("Interrupted before the game was started.");

        // A crash dialog would keep a game that nobody looks at open.
        List<string> args = ["-NoCrashDialog"];
        if (options.Map)
            args.Add("-quicktest");
        if (!options.ShowWindow)
            args.Add("-NoWindow");
        try
        {
            return held.Start(Path.Combine(game.Dir, "RimWorld"), args, game.Dir,
                new Dictionary<string, string> { [LinkMarkers.EnvironmentVariable] = LinkMarkers.Enabled });
        }
        catch (SubcoreException e)
        {
            throw new LaunchException(e.Message);
        }
    }

    private LaunchedGame WaitUntilReady(
        TestProfile profile, int pid, ResolvedOrder order, TestRun run, LaunchOptions options, CancellationToken stop)
    {
        var window = options.ShowWindow ? new GameWindow(pid) : null;
        if (window is not null && !GameWindow.CanShow)
            warn("Keep the game's window visible until it is ready, because the game stands still while it is hidden. Subcore can only do that for you on niri.");

        var log = new LogReader(profile.PlayerLog, new ModIndex(run.Mods));
        var progress = new LoadProgress(
            options.Map ? LinkMarkers.MapReady : LinkMarkers.MenuReady, [.. order.Mods.Select(mod => mod.ActiveId)]);
        var time = Stopwatch.StartNew();
        var quiet = false;
        while (true)
        {
            // Asked before reading, so nothing the game logged before it closed is missed.
            var running = profile.InUse;

            // The reader holds the last entry back, because more lines may follow. When the log
            // has been quiet for a while there are none.
            var entries = log.Read(flush: quiet || !running).ToList();
            quiet = entries.Count == 0;

            // Until the game has started its own log, this is the one of an earlier run. When that is
            // replaced, the reader still hands out its last entry.
            if (log.Pid == pid)
                entries.Where(entry => entry.Time >= log.Started).ToList().ForEach(progress.Add);

            if (progress.Problem is { } problem)
                throw new SubcoreException(problem);
            if (!running)
                throw new SubcoreException($"The game {(GameStopper.FindReport(profile) is null ? "closed" : "crashed")} before it was ready.");
            if (progress.ReadyAt is { } ready)
                return new LaunchedGame(profile, pid, Math.Round((ready - log.Started!.Value).TotalSeconds, 1), progress.ActiveMods);
            if (time.Elapsed > options.Timeout)
                throw new SubcoreException($"The game was not ready after {options.Timeout.TotalSeconds:0} seconds, so it probably hangs. Pass a longer --timeout if it only needs more time.");
            window?.Show();
            if (stop.WaitHandle.WaitOne(PollInterval))
                throw new SubcoreException("Interrupted while the game was loading, so the game was closed.");
        }
    }

    private void RequireNoGame(TestProfile? except = null)
    {
        if (TestProfile.Running(host).FirstOrDefault(profile => profile.Root != except?.Root) is { } running)
            throw new SubcoreException(
                $"A test game is already running in {running.Root}{(running.GamePid is { } pid ? $" (pid {pid})" : "")}. Close it with `subcore stop`, or pass --restart.");
    }
}
