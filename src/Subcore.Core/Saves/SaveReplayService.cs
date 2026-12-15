using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.Launch;
using Subcore.Core.Link;
using Subcore.Core.LoadOrder;
using Subcore.Core.Logs;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Core.Saves;

/// <summary>Prepared inputs for launching RimWorld against an isolated save replay profile.</summary>
public sealed record SaveReplayLaunchRequest(
    TestProfile Profile,
    GameInstall Game,
    string SaveName,
    string CopiedSavePath,
    IReadOnlyList<string> ActiveMods,
    IReadOnlyList<LogMod> LogMods,
    IReadOnlyList<string> LaunchArgs,
    SaveReplayOptions Options);

/// <summary>Result returned by an <see cref="ISaveReplayLauncher"/> implementation.</summary>
public sealed record SaveReplayLaunchOutcome(
    int Pid,
    int TicksAdvanced,
    LogSummary? LogSummary,
    IReadOnlyList<string> Warnings,
    string? Error = null);

/// <summary>Injectable abstraction for executing a prepared isolated save replay launch.</summary>
public interface ISaveReplayLauncher
{
    Task<SaveReplayLaunchOutcome> RunAsync(SaveReplayLaunchRequest request, CancellationToken ct);
}

/// <summary>
/// Prepares an isolated <see cref="TestProfile"/> matching a <c>.rws</c> save's modlist, copies the save
/// into the profile's <c>Saves/</c> folder without touching the user's real RimWorld config or saves,
/// launches RimWorld to load the save, optionally advances ticks via Subcore Link, and returns scrubbed log results.
/// </summary>
public sealed class SaveReplayService
{
    private const int MaxLogMessageChars = 220;

    private readonly HostEnvironment _host;
    private readonly PathResolver _paths;
    private readonly ISaveReplayLauncher _launcher;
    private readonly Action<string> _warn;

    public SaveReplayService(
        HostEnvironment host,
        PathResolver paths,
        ISaveReplayLauncher? launcher = null,
        Action<string>? warn = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(paths);

        _host = host;
        _paths = paths;
        _warn = warn ?? (_ => { });
        _launcher = launcher ?? new DefaultSaveReplayLauncher(host, _warn);
    }

    public async Task<SaveReplayReport> ReplayAsync(
        string savePath,
        SaveReplayOptions? options = null,
        CancellationToken ct = default)
    {
        options ??= new SaveReplayOptions();
        if (options.Ticks < 0)
            throw new SubcoreException("Replay ticks must be 0 or greater.");
        if (options.Timeout <= TimeSpan.Zero)
            throw new SubcoreException("Replay timeout must be greater than 0 seconds.");

        var limit = options.Limit > 0 ? options.Limit : SaveInspectOptions.DefaultLimit;
        var metadata = SaveInspector.ReadMetadata(savePath);
        var saveName = SanitizeSaveName(Path.GetFileNameWithoutExtension(metadata.SavePath));

        var gameDir = _paths.GameDir().Path;
        var game = GameInstall.Read(gameDir);
        var replayWarnings = new List<string>(game.Warnings);
        foreach (var warning in game.Warnings)
            _warn(warning);

        if (!options.DryRun)
            TryInstallLinkMod(game.Dir, replayWarnings);

        var catalog = ModCatalog.Load(game.Dir);
        replayWarnings.AddRange(catalog.Warnings);

        var activeModIds = new List<string>();
        var logMods = new List<LogMod>();
        var seenActive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var missingLocalMods = new List<string>();

        foreach (var saveMod in metadata.Mods)
        {
            var installed = catalog.Find(saveMod.PackageId);
            if (installed is null)
            {
                missingLocalMods.Add(saveMod.PackageId);
                continue;
            }

            if (seenActive.Add(installed.PackageId))
            {
                activeModIds.Add(installed.ActiveId);
                logMods.Add(new LogMod(installed.PackageId, installed.Name, installed.Root));
            }
        }

        // Ensure Core is present even if a synthetic save omitted it.
        if (activeModIds.Count == 0 && catalog.Find("ludeon.rimworld") is { } coreMod)
        {
            activeModIds.Add(coreMod.ActiveId);
            logMods.Add(new LogMod(coreMod.PackageId, coreMod.Name, coreMod.Root));
            seenActive.Add(coreMod.PackageId);
        }

        // Include Subcore Link when installed so replay can detect readiness and advance ticks.
        if (catalog.Find(LinkMarkers.PackageId) is { } linkMod && seenActive.Add(linkMod.PackageId))
        {
            activeModIds.Add(linkMod.ActiveId);
            logMods.Add(new LogMod(linkMod.PackageId, linkMod.Name, linkMod.Root));
        }

        var knownExpansions = catalog.Mods
            .Where(m => m.Source == ModSource.Dlc)
            .Select(m => m.PackageId)
            .ToList();

        var profile = TestProfile.Open(_host, options.Profile);
        var launchArgs = BuildLaunchArgs(saveName, options);

        // Report missing locally installed mods upfront without mutating any profile or user files.
        if (missingLocalMods.Count > 0)
        {
            var preview = string.Join(", ", missingLocalMods.Take(5));
            var suffix = missingLocalMods.Count > 5 ? $", +{missingLocalMods.Count - 5} more" : string.Empty;
            return new SaveReplayReport(
                Ok: false,
                SavePath: metadata.SavePath,
                ProfileName: profile.Name,
                ProfileRoot: profile.Root,
                CopiedSavePath: string.Empty,
                SaveName: saveName,
                DryRun: options.DryRun,
                ActiveMods: activeModIds,
                MissingLocalMods: missingLocalMods,
                LaunchArgs: launchArgs,
                TicksRequested: options.Ticks,
                TicksAdvanced: 0,
                RunState: null,
                ErrorCount: 0,
                WarningCount: 0,
                Errors: [],
                Warnings: [],
                LeftOutCount: 0,
                ReplayWarnings: replayWarnings,
                Error: $"Cannot replay save: {missingLocalMods.Count} mod(s) are not installed locally ({preview}{suffix}).");
        }

        ProfileLock? heldLock = profile.TryLock();
        if (heldLock is null)
            throw new SubcoreException($"Replay profile '{profile.Name}' ({profile.Root}) is already in use.");

        try
        {
            // Prepare isolated TestProfile (writes ONLY under SubcoreCacheDir/profiles/<profile>).
            var savesDir = Directory.CreateDirectory(Path.Combine(profile.DataFolder, "Saves")).FullName;
            var copiedSavePath = Path.Combine(savesDir, $"{saveName}.rws");

            profile.Write(activeModIds, knownExpansions, game.Version);
            File.Copy(metadata.SavePath, copiedSavePath, overwrite: true);

            var primaryMod = logMods
                .LastOrDefault(m =>
                    !m.PackageId.StartsWith("ludeon.rimworld", StringComparison.OrdinalIgnoreCase)
                    && !m.PackageId.Equals(LinkMarkers.PackageId, StringComparison.OrdinalIgnoreCase))
                ?.PackageId ?? "ludeon.rimworld";

            new TestRun(primaryMod, logMods).Save(profile);

            if (options.DryRun)
            {
                return new SaveReplayReport(
                    Ok: true,
                    SavePath: metadata.SavePath,
                    ProfileName: profile.Name,
                    ProfileRoot: profile.Root,
                    CopiedSavePath: copiedSavePath,
                    SaveName: saveName,
                    DryRun: true,
                    ActiveMods: activeModIds,
                    MissingLocalMods: [],
                    LaunchArgs: launchArgs,
                    TicksRequested: options.Ticks,
                    TicksAdvanced: 0,
                    RunState: "dry_run",
                    ErrorCount: 0,
                    WarningCount: 0,
                    Errors: [],
                    Warnings: [],
                    LeftOutCount: 0,
                    ReplayWarnings: replayWarnings,
                    Error: null);
            }

            var request = new SaveReplayLaunchRequest(
                profile,
                game,
                saveName,
                copiedSavePath,
                activeModIds,
                logMods,
                launchArgs,
                options);

            SaveReplayLaunchOutcome outcome;
            if (_launcher is DefaultSaveReplayLauncher defaultLauncher)
            {
                var transferLock = heldLock;
                heldLock = null;
                outcome = await defaultLauncher.RunWithLockAsync(request, transferLock, ct).ConfigureAwait(false);
            }
            else
            {
                heldLock.Dispose();
                heldLock = null;
                outcome = await _launcher.RunAsync(request, ct).ConfigureAwait(false);
            }

            replayWarnings.AddRange(outcome.Warnings);

            var (errors, warnings, totalErrors, totalWarnings, leftOut, runState) = ScrubLogSummary(outcome.LogSummary, limit);
            var crashed = outcome.LogSummary?.State == Logs.RunState.Crashed;
            var ok = outcome.Error is null && !crashed && totalErrors == 0;

            return new SaveReplayReport(
                Ok: ok,
                SavePath: metadata.SavePath,
                ProfileName: profile.Name,
                ProfileRoot: profile.Root,
                CopiedSavePath: copiedSavePath,
                SaveName: saveName,
                DryRun: false,
                ActiveMods: activeModIds,
                MissingLocalMods: [],
                LaunchArgs: launchArgs,
                TicksRequested: options.Ticks,
                TicksAdvanced: outcome.TicksAdvanced,
                RunState: runState,
                ErrorCount: totalErrors,
                WarningCount: totalWarnings,
                Errors: errors,
                Warnings: warnings,
                LeftOutCount: leftOut,
                ReplayWarnings: replayWarnings,
                Error: outcome.Error);
        }
        finally
        {
            heldLock?.Dispose();
        }
    }

    /// <summary>Builds RimWorld launch arguments for save replay (explicitly omitting <c>-quicktest</c>).</summary>
    public static IReadOnlyList<string> BuildLaunchArgs(string saveName, SaveReplayOptions options)
    {
        var args = new List<string> { "-NoCrashDialog" };
        if (!options.ShowWindow)
            args.Add("-NoWindow");
        args.Add($"-load={saveName}");
        return args;
    }

    /// <summary>Formats a compact human-readable summary of a <see cref="SaveReplayReport"/>.</summary>
    public static string FormatReport(SaveReplayReport report)
    {
        var sb = new StringBuilder();
        var status = report.Ok ? "PASS" : "FAIL";
        var mode = report.DryRun ? "dry-run" : (report.RunState ?? "completed");
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"Save replay [{status}] ({mode}): {report.SaveName} in profile '{report.ProfileName}' (mods={report.ActiveMods.Count}, errors={report.ErrorCount}, warnings={report.WarningCount})");

        if (report.MissingLocalMods.Count > 0)
        {
            sb.AppendLine($"Missing local mods ({report.MissingLocalMods.Count}): {string.Join(", ", report.MissingLocalMods)}");
        }
        else
        {
            sb.AppendLine($"Isolated save: {report.CopiedSavePath}");
            sb.AppendLine($"Launch args: {string.Join(' ', report.LaunchArgs)}");
        }

        if (report.TicksRequested > 0)
            sb.AppendLine(CultureInfo.InvariantCulture, $"Ticks: {report.TicksAdvanced}/{report.TicksRequested}");

        if (report.Errors.Count > 0)
        {
            sb.AppendLine("Errors:");
            foreach (var err in report.Errors)
                sb.AppendLine(CultureInfo.InvariantCulture, $"  [{err.Number}] {(err.Mod is null ? "" : $"{err.Mod}: ")}{err.Message}");
        }

        if (report.Warnings.Count > 0)
        {
            sb.AppendLine("Warnings:");
            foreach (var warn in report.Warnings)
                sb.AppendLine(CultureInfo.InvariantCulture, $"  [{warn.Number}] {(warn.Mod is null ? "" : $"{warn.Mod}: ")}{warn.Message}");
        }

        if (report.LeftOutCount > 0)
            sb.AppendLine(CultureInfo.InvariantCulture, $"Left out: {report.LeftOutCount} additional log item(s).");

        if (!string.IsNullOrWhiteSpace(report.Error))
            sb.AppendLine($"Error: {report.Error}");

        return sb.ToString().TrimEnd();
    }

    private void TryInstallLinkMod(string gameDir, List<string> replayWarnings)
    {
        var modsDir = Path.Combine(gameDir, "Mods");
        try
        {
            if (ModRepo.IsRepo(LinkMod.ShippedFolder))
                LinkMod.Install(modsDir);
        }
        catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
        {
            replayWarnings.Add($"Could not install Subcore Link into {modsDir}: {ex.Message}");
        }
    }

    private static (
        IReadOnlyList<SaveReplayLogEntry> Errors,
        IReadOnlyList<SaveReplayLogEntry> Warnings,
        int TotalErrors,
        int TotalWarnings,
        int LeftOut,
        string? RunState) ScrubLogSummary(LogSummary? summary, int limit)
    {
        if (summary is null)
            return ([], [], 0, 0, 0, null);

        var problems = summary.Items.Where(i => i.IsProblem).ToList();
        var allErrors = problems.Where(i => i.IsError).ToList();
        var allWarnings = problems.Where(i => !i.IsError).ToList();

        var cappedErrors = allErrors
            .Take(limit)
            .Select(ToEntry)
            .ToList();

        var remaining = Math.Max(0, limit - cappedErrors.Count);
        var cappedWarnings = allWarnings
            .Take(remaining > 0 ? remaining : Math.Min(limit, 5))
            .Select(ToEntry)
            .ToList();

        var leftOut = (allErrors.Count - cappedErrors.Count) + (allWarnings.Count - cappedWarnings.Count);
        var state = JsonNamingPolicy.SnakeCaseLower.ConvertName(summary.State.ToString());

        return (cappedErrors, cappedWarnings, allErrors.Count, allWarnings.Count, leftOut, state);
    }

    private static SaveReplayLogEntry ToEntry(LogItem item)
    {
        var msg = item.Message;
        if (msg.Length > MaxLogMessageChars)
            msg = msg[..(MaxLogMessageChars - 3)] + "...";

        return new SaveReplayLogEntry(
            item.Number,
            item.Count,
            JsonNamingPolicy.SnakeCaseLower.ConvertName(item.Entry.Severity.ToString()),
            item.Entry.IsRootCause,
            item.Mod,
            msg);
    }

    private static string SanitizeSaveName(string rawName)
    {
        var sb = new StringBuilder(rawName.Length);
        foreach (var ch in rawName)
        {
            if (char.IsLetterOrDigit(ch) || ch is '_' or '-')
                sb.Append(ch);
            else if (ch is ' ' or '.')
                sb.Append('_');
        }

        var result = sb.ToString().Trim('_');
        return result.Length > 0 ? result : "replay_save";
    }

    private sealed class DefaultSaveReplayLauncher(HostEnvironment host, Action<string> warn) : ISaveReplayLauncher
    {
        private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(200);
        private readonly RuntimeSessionStore _session = new(host);

        public Task<SaveReplayLaunchOutcome> RunAsync(SaveReplayLaunchRequest request, CancellationToken ct)
        {
            var held = request.Profile.TryLock()
                ?? throw new SubcoreException(
                    $"Replay profile '{request.Profile.Name}' ({request.Profile.Root}) is already in use.");
            return RunWithLockAsync(request, held, ct);
        }

        public async Task<SaveReplayLaunchOutcome> RunWithLockAsync(
            SaveReplayLaunchRequest request,
            ProfileLock held,
            CancellationToken ct)
        {
            var profile = request.Profile;
            var warnings = new List<string>();
            var socketPath = LinkSocketPaths.CreateSocketPath(host, profile.Name);
            int? startedPid = null;
            var before = DateTimeOffset.UtcNow;

            LinkClient? linkClient = null;
            var ticksAdvanced = 0;
            string? error = null;
            LogSummary? logSummary = null;

            try
            {
                using (held)
                {
                    ct.ThrowIfCancellationRequested();

                    startedPid = held.Start(
                        GameInstall.ExecutablePath(request.Game.Dir, host),
                        request.LaunchArgs,
                        request.Game.Dir,
                        new Dictionary<string, string>
                        {
                            [LinkMarkers.EnvironmentVariable] = LinkMarkers.Enabled,
                            [LinkMarkers.SocketEnvironmentVariable] = socketPath,
                        });

                    var primaryMod = request.LogMods.LastOrDefault()?.PackageId ?? "ludeon.rimworld";
                    _session.RecordGameStarted(profile, startedPid.Value, primaryMod, modRoot: null, socketPath);
                }

                try
                {
                    linkClient = await WaitForSaveLoadedAsync(profile, startedPid.Value, socketPath, before, request, ct).ConfigureAwait(false);

                    if (request.Options.Ticks > 0)
                    {
                        if (linkClient is null)
                        {
                            warnings.Add($"Could not advance {request.Options.Ticks} tick(s): Subcore Link socket was not connected.");
                        }
                        else
                        {
                            var result = await linkClient.CallAsync(
                                LinkMethods.ActTime,
                                new { ticks = request.Options.Ticks },
                                request.Options.Timeout,
                                ct).ConfigureAwait(false);

                            if (result.ValueKind == JsonValueKind.Object
                                && result.TryGetProperty("ticks_advanced", out var prop)
                                && prop.TryGetInt32(out var advanced))
                            {
                                ticksAdvanced = advanced;
                            }
                            else
                            {
                                ticksAdvanced = request.Options.Ticks;
                            }
                        }
                    }
                }
                catch (Exception ex) when (ex is SubcoreException or IOException or OperationCanceledException)
                {
                    if (ex is OperationCanceledException && ct.IsCancellationRequested)
                        throw;
                    error = ex.Message;
                }
                finally
                {
                    if (linkClient is not null)
                        await linkClient.DisposeAsync().ConfigureAwait(false);
                }

                try
                {
                    logSummary = RunLog.Open(profile).Read();
                }
                catch (SubcoreException ex)
                {
                    warnings.Add($"Could not read replay log: {ex.Message}");
                }
            }
            finally
            {
                if (!request.Options.KeepOpen)
                {
                    if (startedPid is { } pid)
                    {
                        try
                        {
                            GameStopper.Stop(profile, pid);
                        }
                        catch (SubcoreException ex)
                        {
                            warnings.Add($"Failed to stop replayed game cleanly: {ex.Message}");
                        }
                    }

                    LinkClient.TryCleanupSocketFile(socketPath);
                }
            }

            return new SaveReplayLaunchOutcome(startedPid!.Value, ticksAdvanced, logSummary, warnings, error);
        }

        private async Task<LinkClient?> WaitForSaveLoadedAsync(
            TestProfile profile,
            int pid,
            string socketPath,
            DateTimeOffset before,
            SaveReplayLaunchRequest request,
            CancellationToken ct)
        {
            var log = new LogReader(profile.PlayerLog, new ModIndex(request.LogMods));
            var progress = new LoadProgress(LinkMarkers.MapReady, request.ActiveMods);
            var stopwatch = Stopwatch.StartNew();
            var quiet = false;
            var mapReadyViaLink = false;
            LinkClient? linkClient = null;

            try
            {
                while (true)
                {
                    ct.ThrowIfCancellationRequested();

                    var running = profile.GamePid == pid;
                    var entries = log.Read(flush: quiet || !running).ToList();
                    quiet = entries.Count == 0;

                    if (log.Pid == pid && log.Started >= before)
                    {
                        foreach (var entry in entries)
                        {
                            if (entry.Time >= log.Started)
                                progress.Add(entry);
                        }
                    }

                    if (linkClient is null && File.Exists(socketPath))
                    {
                        try
                        {
                            linkClient = await LinkClient.ConnectAsync(socketPath, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
                            linkClient.EventReceived += evt =>
                            {
                                if (string.Equals(evt.Event, LinkEvents.MapReady, StringComparison.Ordinal))
                                    Volatile.Write(ref mapReadyViaLink, true);
                            };
                        }
                        catch (Exception) when (!ct.IsCancellationRequested)
                        {
                            // Socket may not be ready yet; retry on next poll.
                        }
                    }

                    if (progress.Problem is { } problem)
                        throw new SubcoreException(problem);
                    if (GameStopper.FindReport(profile) is not null)
                        throw new SubcoreException("The game crashed while loading the save.");
                    if (!running)
                        throw new SubcoreException("The game exited before the save finished loading.");

                    if (progress.ReadyAt is not null || Volatile.Read(ref mapReadyViaLink))
                        return linkClient;

                    if (stopwatch.Elapsed > request.Options.Timeout)
                    {
                        var msg = $"Save replay timed out after {request.Options.Timeout.TotalSeconds:0}s waiting for '{request.SaveName}' to load.";
                        warn(msg);
                        throw new SubcoreException(msg);
                    }

                    await Task.Delay(PollInterval, ct).ConfigureAwait(false);
                }
            }
            catch
            {
                if (linkClient is not null)
                    await linkClient.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
    }
}
