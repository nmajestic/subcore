using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;
using Subcore.Core.Link;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Core.HotReload;

/// <summary>Outcome of a full build + deploy + restart fallback executed by <see cref="SmartSyncService"/>.</summary>
public sealed record SmartSyncFallbackOutcome(
    bool Ok,
    int? Pid,
    string? SocketPath,
    string? Error,
    string? BuildFailureDetails = null);

/// <summary>
/// Orchestrates smart delta sync (<c>subcore deploy --hot</c> and <c>subcore_dev(action="sync")</c>):
/// diffs changed XML, texture, and C# files since the last deploy/sync marker stored under the profile's
/// cache directory (never polluting the mod repo), hot-reloads over Subcore Link when live, and falls
/// back cleanly to build + deploy + restart on rude edits, MVID mismatches, or cold games.
/// </summary>
public sealed class SmartSyncService
{
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "artifacts", "node_modules", "TestResults", "docs",
    };

    private static readonly HashSet<string> TextureExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".dds", ".tga", ".bmp",
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private enum TrackedCategory
    {
        None,
        Xml,
        Texture,
        CSharp,
        RestartOnly,
    }

    private sealed class TrackedFileRecord
    {
        public string Category { get; set; } = string.Empty;

        public string Sha256 { get; set; } = string.Empty;
    }

    private sealed class SyncMarkerData
    {
        public string ModRoot { get; set; } = string.Empty;

        public string PackageId { get; set; } = string.Empty;

        public string Profile { get; set; } = TestProfile.DefaultName;

        public int? GamePid { get; set; }

        public string? SocketPath { get; set; }

        public DateTimeOffset SyncedAt { get; set; }

        public Dictionary<string, TrackedFileRecord> Files { get; set; } = new(StringComparer.OrdinalIgnoreCase);

        public List<DefKey> DefSnapshot { get; set; } = [];
    }

    private readonly HostEnvironment _host;
    private readonly CSharpHotReloadCoordinator _coordinator;
    private readonly SubcoreConfig? _configOverride;
    private readonly PathResolver? _pathsOverride;
    private readonly Func<ModRepo, SmartSyncOptions, IReadOnlyList<string>, CancellationToken, Task<SmartSyncFallbackOutcome>>? _fallbackRunner;

    public SmartSyncService(
        HostEnvironment host,
        CSharpHotReloadCoordinator? coordinator = null,
        SubcoreConfig? config = null,
        PathResolver? paths = null,
        Func<ModRepo, SmartSyncOptions, IReadOnlyList<string>, CancellationToken, Task<SmartSyncFallbackOutcome>>? fallbackRunner = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _coordinator = coordinator ?? CSharpHotReloadCoordinator.Shared;
        _configOverride = config;
        _pathsOverride = paths;
        _fallbackRunner = fallbackRunner;
    }

    /// <summary>Returns the sync marker JSON path under the profile's cache folder (outside the mod repo).</summary>
    public static string GetSyncMarkerPath(HostEnvironment host, string? profileName, string modRoot)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        var hash = ComputeShortHash(Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot)));
        return Path.Combine(CSharpHotReloadCoordinator.GetProfileHotReloadDir(host, profileName), "sync", $"{hash}.json");
    }

    /// <summary>Persists a sync marker snapshot for <paramref name="mod"/> under the profile's cache directory.</summary>
    public static void SaveSyncMarker(
        HostEnvironment host,
        ModRepo mod,
        string? profileName,
        int? gamePid = null,
        string? socketPath = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(mod);

        var effectiveProfile = ResolveProfile(profileName);
        var snapshot = CaptureTrackedFiles(mod.Root);
        var defs = XmlHotReloader.SnapshotModDefs(mod.Root).ToList();
        var marker = new SyncMarkerData
        {
            ModRoot = Path.GetFullPath(mod.Root),
            PackageId = mod.PackageId,
            Profile = effectiveProfile,
            GamePid = gamePid,
            SocketPath = socketPath,
            SyncedAt = DateTimeOffset.UtcNow,
            Files = snapshot,
            DefSnapshot = defs,
        };

        WriteSyncMarker(GetSyncMarkerPath(host, effectiveProfile, mod.Root), marker);
    }

    /// <summary>Best-effort marker persistence that never throws.</summary>
    public static void TrySaveSyncMarker(
        HostEnvironment host,
        ModRepo mod,
        string? profileName,
        int? gamePid = null,
        string? socketPath = null)
    {
        try
        {
            SaveSyncMarker(host, mod, profileName, gamePid, socketPath);
        }
        catch
        {
            // Non-fatal: next sync can still diff against deployed files.
        }
    }

    /// <summary>Executes smart delta sync for <paramref name="mod"/>.</summary>
    public async Task<SmartSyncResult> SmartSyncAsync(
        ModRepo mod,
        SmartSyncOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(mod);

        var opts = options ?? new SmartSyncOptions();
        var sw = Stopwatch.StartNew();
        var profileName = ResolveProfile(opts.Profile);
        var config = _configOverride ?? SubcoreConfig.Load(SubcoreConfig.FilePath(_host));
        var paths = _pathsOverride ?? new PathResolver(_host, config, new PathOverrides());
        var deployedModDir = Path.Combine(paths.ModsDir().Path, mod.FolderName);
        var markerPath = GetSyncMarkerPath(_host, profileName, mod.Root);
        var previousMarker = TryReadSyncMarker(markerPath);
        var currentFiles = CaptureTrackedFiles(mod.Root);

        // Step 1: Check whether a test game is running and Link-reachable for the target profile.
        var socketPath = !string.IsNullOrWhiteSpace(opts.SocketPath)
            ? opts.SocketPath.Trim()
            : LinkSocketPaths.ResolveActiveSocketPath(_host, profileName);

        LinkClient? linkClient = null;
        string? unreachableReason = null;
        if (!string.IsNullOrWhiteSpace(socketPath))
        {
            try
            {
                var connectTimeout = TimeSpan.FromSeconds(Math.Clamp(opts.TimeoutSeconds, 1, 10));
                linkClient = await LinkClient.ConnectAsync(socketPath, connectTimeout, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException or TimeoutException)
            {
                unreachableReason = $"Subcore Link is unreachable ({ex.Message}).";
            }
        }
        else
        {
            unreachableReason = $"No running Link-connected test game for profile '{profileName}'.";
        }

        var gamePid = linkClient?.HandshakeInfo?.Pid;

        // Step 2: Diff changed XML, texture, C#, and restart-only files.
        var (changedXml, changedTextures, changedCSharp, restartOnly) = DiffFiles(
            mod,
            profileName,
            gamePid ?? 0,
            socketPath,
            deployedModDir,
            previousMarker,
            currentFiles);

        if (linkClient is null)
        {
            return await HandleRestartNeededAsync(
                mod,
                opts,
                profileName,
                config,
                paths,
                changedXml.Count,
                changedTextures.Count,
                changedCSharp.Count,
                rudeEdits: [],
                restartReasons: [unreachableReason!],
                sw,
                ct).ConfigureAwait(false);
        }

        try
        {
            if (changedXml.Count == 0 && changedTextures.Count == 0 && changedCSharp.Count == 0 && restartOnly.Count == 0)
            {
                SaveSyncMarker(_host, mod, profileName, gamePid, socketPath);
                sw.Stop();
                var elapsed = Math.Round(sw.Elapsed.TotalSeconds, 3);
                return new SmartSyncResult(
                    Ok: true,
                    Mode: "no_changes",
                    HotReloaded: false,
                    RestartRequired: false,
                    Restarted: false,
                    ChangedXmlCount: 0,
                    ChangedTextureCount: 0,
                    ChangedCSharpCount: 0,
                    UpdatedMethodsCount: 0,
                    RudeEdits: [],
                    RestartReasons: [],
                    ElapsedSeconds: elapsed,
                    Summary: $"No changes to sync for {mod.PackageId} ({elapsed:0.00}s).",
                    Pid: gamePid);
            }

            if (restartOnly.Count > 0)
            {
                var listed = string.Join(", ", restartOnly.Take(5));
                var suffix = restartOnly.Count > 5 ? $" (+{restartOnly.Count - 5} more)" : string.Empty;
                var reason = $"Non-hot-reloadable file(s) changed ({listed}{suffix}); restart required.";
                await linkClient.DisposeAsync().ConfigureAwait(false);
                linkClient = null;
                return await HandleRestartNeededAsync(
                    mod,
                    opts,
                    profileName,
                    config,
                    paths,
                    changedXml.Count,
                    changedTextures.Count,
                    changedCSharp.Count,
                    rudeEdits: [],
                    restartReasons: [reason],
                    sw,
                    ct).ConfigureAwait(false);
            }

            var summaryParts = new List<string>();
            var hotReloaded = false;
            var updatedMethodsCount = 0;
            var rpcTimeout = TimeSpan.FromSeconds(Math.Max(opts.TimeoutSeconds, 10));

            // Step 3: Hot-reload changed XML and textures.
            var xmlAndTextures = changedXml.Concat(changedTextures).ToList();
            if (xmlAndTextures.Count > 0)
            {
                var harmonyLoaded = linkClient.HandshakeInfo?.HarmonyLoaded ?? false;
                IReadOnlySet<DefKey>? previousDefs = previousMarker is not null
                    ? previousMarker.DefSnapshot.ToHashSet()
                    : Directory.Exists(deployedModDir)
                        ? XmlHotReloader.SnapshotModDefs(deployedModDir)
                        : null;

                var plan = XmlHotReloader.PlanReload(mod.Root, previousDefs, xmlAndTextures, harmonyLoaded);
                if (plan.ParseErrors.Count > 0)
                {
                    sw.Stop();
                    var error = string.Join("; ", plan.ParseErrors);
                    return new SmartSyncResult(
                        Ok: false,
                        Mode: "failed",
                        HotReloaded: false,
                        RestartRequired: false,
                        Restarted: false,
                        ChangedXmlCount: changedXml.Count,
                        ChangedTextureCount: changedTextures.Count,
                        ChangedCSharpCount: changedCSharp.Count,
                        UpdatedMethodsCount: 0,
                        RudeEdits: [],
                        RestartReasons: [],
                        ElapsedSeconds: Math.Round(sw.Elapsed.TotalSeconds, 3),
                        Summary: $"XML validation failed for {mod.PackageId}; reload aborted: {error}",
                        Error: error,
                        Pid: gamePid);
                }

                if (plan.RestartRequired)
                {
                    await linkClient.DisposeAsync().ConfigureAwait(false);
                    linkClient = null;
                    return await HandleRestartNeededAsync(
                        mod,
                        opts,
                        profileName,
                        config,
                        paths,
                        changedXml.Count,
                        changedTextures.Count,
                        changedCSharp.Count,
                        rudeEdits: [],
                        restartReasons: plan.RestartReasons,
                        sw,
                        ct).ConfigureAwait(false);
                }

                var textureReplacements = CopyChangedAssets(mod.Root, deployedModDir, xmlAndTextures);
                var xmlParams = new
                {
                    mod_package_id = mod.PackageId,
                    changed_xml_files = plan.ChangedXmlFiles,
                    changed_textures = textureReplacements,
                    allow_new_defs = harmonyLoaded,
                };

                var xmlResult = await linkClient
                    .CallAsync<XmlHotReloadResult>(LinkMethods.ReloadXml, xmlParams, rpcTimeout, ct)
                    .ConfigureAwait(false);

                if (xmlResult.RestartRequired)
                {
                    var reasons = xmlResult.RestartReasons.Count > 0
                        ? xmlResult.RestartReasons
                        : [xmlResult.Summary];
                    await linkClient.DisposeAsync().ConfigureAwait(false);
                    linkClient = null;
                    return await HandleRestartNeededAsync(
                        mod,
                        opts,
                        profileName,
                        config,
                        paths,
                        changedXml.Count,
                        changedTextures.Count,
                        changedCSharp.Count,
                        rudeEdits: [],
                        restartReasons: reasons,
                        sw,
                        ct).ConfigureAwait(false);
                }

                if (!xmlResult.Ok)
                {
                    sw.Stop();
                    var error = xmlResult.Errors.Count > 0 ? string.Join("; ", xmlResult.Errors) : xmlResult.Summary;
                    return new SmartSyncResult(
                        Ok: false,
                        Mode: "failed",
                        HotReloaded: false,
                        RestartRequired: false,
                        Restarted: false,
                        ChangedXmlCount: changedXml.Count,
                        ChangedTextureCount: changedTextures.Count,
                        ChangedCSharpCount: changedCSharp.Count,
                        UpdatedMethodsCount: 0,
                        RudeEdits: [],
                        RestartReasons: [],
                        ElapsedSeconds: Math.Round(sw.Elapsed.TotalSeconds, 3),
                        Summary: $"XML hot reload failed for {mod.PackageId}: {error}",
                        Error: error,
                        Pid: gamePid);
                }

                hotReloaded = true;
                var assetDesc = new List<string>();
                if (changedXml.Count > 0)
                    assetDesc.Add($"{changedXml.Count} XML");
                if (changedTextures.Count > 0)
                    assetDesc.Add($"{changedTextures.Count} texture");
                summaryParts.Add($"reloaded {string.Join(" + ", assetDesc)} file(s)");
            }

            // Step 4: Hot-reload changed C# files.
            if (changedCSharp.Count > 0)
            {
                var csResult = await _coordinator
                    .ReloadCSharpAsync(_host, mod, linkClient, profileName, socketPath, rpcTimeout, ct)
                    .ConfigureAwait(false);

                if (csResult.RestartRequired)
                {
                    var reasons = csResult.RudeEdits.Count > 0
                        ? csResult.RudeEdits
                        : [csResult.Error ?? "C# hot reload requires restart."];
                    await linkClient.DisposeAsync().ConfigureAwait(false);
                    linkClient = null;
                    return await HandleRestartNeededAsync(
                        mod,
                        opts,
                        profileName,
                        config,
                        paths,
                        changedXml.Count,
                        changedTextures.Count,
                        changedCSharp.Count,
                        rudeEdits: csResult.RudeEdits,
                        restartReasons: reasons,
                        sw,
                        ct).ConfigureAwait(false);
                }

                if (!csResult.Ok)
                {
                    sw.Stop();
                    var error = csResult.Error ?? "C# compilation failed.";
                    return new SmartSyncResult(
                        Ok: false,
                        Mode: "failed",
                        HotReloaded: hotReloaded,
                        RestartRequired: false,
                        Restarted: false,
                        ChangedXmlCount: changedXml.Count,
                        ChangedTextureCount: changedTextures.Count,
                        ChangedCSharpCount: changedCSharp.Count,
                        UpdatedMethodsCount: updatedMethodsCount,
                        RudeEdits: [],
                        RestartReasons: [],
                        ElapsedSeconds: Math.Round(sw.Elapsed.TotalSeconds, 3),
                        Summary: $"C# hot reload failed for {mod.PackageId}: {error}",
                        Error: error,
                        Pid: gamePid);
                }

                if (csResult.Reloaded)
                {
                    hotReloaded = true;
                    updatedMethodsCount += csResult.UpdatedMethodsCount;
                    var patchInfo = csResult.RegeneratedPatches > 0
                        ? $", {csResult.RegeneratedPatches} Harmony patch(es)"
                        : string.Empty;
                    summaryParts.Add($"hot-reloaded {changedCSharp.Count} C# file(s) ({csResult.UpdatedMethodsCount} method(s){patchInfo})");
                }
            }

            SaveSyncMarker(_host, mod, profileName, gamePid, socketPath);
            sw.Stop();
            var finalElapsed = Math.Round(sw.Elapsed.TotalSeconds, 3);
            var mode = hotReloaded ? "hot_reload" : "no_changes";
            var summary = hotReloaded
                ? $"Hot-synced {mod.PackageId}: {string.Join("; ", summaryParts)} in {finalElapsed:0.00}s."
                : $"No runtime delta required for {mod.PackageId} ({finalElapsed:0.00}s).";

            return new SmartSyncResult(
                Ok: true,
                Mode: mode,
                HotReloaded: hotReloaded,
                RestartRequired: false,
                Restarted: false,
                ChangedXmlCount: changedXml.Count,
                ChangedTextureCount: changedTextures.Count,
                ChangedCSharpCount: changedCSharp.Count,
                UpdatedMethodsCount: updatedMethodsCount,
                RudeEdits: [],
                RestartReasons: [],
                ElapsedSeconds: finalElapsed,
                Summary: summary,
                Pid: gamePid);
        }
        finally
        {
            if (linkClient is not null)
                await linkClient.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<SmartSyncResult> HandleRestartNeededAsync(
        ModRepo mod,
        SmartSyncOptions opts,
        string profileName,
        SubcoreConfig config,
        PathResolver paths,
        int changedXmlCount,
        int changedTextureCount,
        int changedCSharpCount,
        IReadOnlyList<string> rudeEdits,
        IReadOnlyList<string> restartReasons,
        Stopwatch sw,
        CancellationToken ct)
    {
        var compactReason = CompactReason(restartReasons);
        if (opts.NoRestart)
        {
            sw.Stop();
            var elapsed = Math.Round(sw.Elapsed.TotalSeconds, 3);
            return new SmartSyncResult(
                Ok: false,
                Mode: "restart_required",
                HotReloaded: false,
                RestartRequired: true,
                Restarted: false,
                ChangedXmlCount: changedXmlCount,
                ChangedTextureCount: changedTextureCount,
                ChangedCSharpCount: changedCSharpCount,
                UpdatedMethodsCount: 0,
                RudeEdits: rudeEdits,
                RestartReasons: restartReasons,
                ElapsedSeconds: elapsed,
                Summary: $"Restart required for {mod.PackageId}: {compactReason} (skipped restart because no-restart was set).",
                Error: compactReason);
        }

        var fallback = _fallbackRunner is not null
            ? await _fallbackRunner(mod, opts, restartReasons, ct).ConfigureAwait(false)
            : RunDefaultFallback(mod, opts, profileName, config, paths, ct);

        sw.Stop();
        var totalElapsed = Math.Round(sw.Elapsed.TotalSeconds, 3);

        if (!fallback.Ok)
        {
            var err = fallback.Error ?? "Fallback build/deploy/restart failed.";
            var summary = string.IsNullOrWhiteSpace(fallback.BuildFailureDetails)
                ? $"Restart fallback failed for {mod.PackageId} ({compactReason}): {err}"
                : $"Restart fallback failed for {mod.PackageId} ({compactReason}): {err} | {fallback.BuildFailureDetails}";
            return new SmartSyncResult(
                Ok: false,
                Mode: "failed",
                HotReloaded: false,
                RestartRequired: true,
                Restarted: false,
                ChangedXmlCount: changedXmlCount,
                ChangedTextureCount: changedTextureCount,
                ChangedCSharpCount: changedCSharpCount,
                UpdatedMethodsCount: 0,
                RudeEdits: rudeEdits,
                RestartReasons: restartReasons,
                ElapsedSeconds: totalElapsed,
                Summary: summary,
                Error: err,
                Pid: fallback.Pid);
        }

        SaveSyncMarker(_host, mod, profileName, fallback.Pid, fallback.SocketPath);
        var pidSuffix = fallback.Pid is { } pid ? $" (pid {pid}, profile {profileName})" : $" (profile {profileName})";
        return new SmartSyncResult(
            Ok: true,
            Mode: "restart_fallback",
            HotReloaded: false,
            RestartRequired: true,
            Restarted: true,
            ChangedXmlCount: changedXmlCount,
            ChangedTextureCount: changedTextureCount,
            ChangedCSharpCount: changedCSharpCount,
            UpdatedMethodsCount: 0,
            RudeEdits: rudeEdits,
            RestartReasons: restartReasons,
            ElapsedSeconds: totalElapsed,
            Summary: $"Restart fallback succeeded for {mod.PackageId}{pidSuffix} in {totalElapsed:0.0}s ({compactReason}).",
            Pid: fallback.Pid);
    }

    private SmartSyncFallbackOutcome RunDefaultFallback(
        ModRepo mod,
        SmartSyncOptions opts,
        string profileName,
        SubcoreConfig config,
        PathResolver paths,
        CancellationToken ct)
    {
        try
        {
            var refs = opts.GameRefs ? GameReferences.Find(paths) : null;
            var tasks = new ModTasks(mod, new ToolRunner(capture: true), refs, () => TryGameShaders(paths));
            var modsDir = paths.ModsDir().Path;

            foreach (var step in tasks.Deploy(modsDir, build: !opts.NoBuild, test: !opts.NoTest, takeover: opts.Takeover))
            {
                if (step.Failed)
                {
                    var detail = step.Detail ?? step.Output;
                    var message = detail is null ? $"Step '{step.Name}' failed." : $"Step '{step.Name}' failed: {SingleLine(detail)}";
                    return new SmartSyncFallbackOutcome(
                        Ok: false,
                        Pid: null,
                        SocketPath: null,
                        Error: message,
                        BuildFailureDetails: step.Name == ModTasks.BuildStep ? step.Output : null);
                }
            }

            var deployedModDir = Path.Combine(modsDir, mod.FolderName);
            _coordinator.CaptureDeployBaselines(_host, mod, deployedModDir);

            var launcher = new GameLauncher(_host, config, paths, _ => { });
            var launchOptions = new LaunchOptions
            {
                Profile = profileName,
                Map = !opts.NoMap,
                Strict = opts.Strict,
                Restart = true,
                ShowWindow = opts.ShowWindow,
                Timeout = TimeSpan.FromSeconds(Math.Max(opts.TimeoutSeconds, 10)),
            };

            var game = launcher.Launch(mod, launchOptions, ct);
            CSharpHotReloadCoordinator.TryCaptureSessionBaselines(_host, mod, profileName, game.Pid, game.SocketPath, deployedModDir);
            return new SmartSyncFallbackOutcome(Ok: true, Pid: game.Pid, SocketPath: game.SocketPath, Error: null);
        }
        catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return new SmartSyncFallbackOutcome(Ok: false, Pid: null, SocketPath: null, Error: SingleLine(ex.Message));
        }
    }

    private (List<string> Xml, List<string> Textures, List<string> CSharp, List<string> RestartOnly) DiffFiles(
        ModRepo mod,
        string profileName,
        int gamePid,
        string? socketPath,
        string deployedModDir,
        SyncMarkerData? previousMarker,
        Dictionary<string, TrackedFileRecord> currentFiles)
    {
        var xml = new List<string>();
        var textures = new List<string>();
        var csharp = new List<string>();
        var restartOnly = new List<string>();

        if (previousMarker is not null)
        {
            var allPaths = previousMarker.Files.Keys
                .Union(currentFiles.Keys, StringComparer.OrdinalIgnoreCase)
                .Order(StringComparer.OrdinalIgnoreCase);

            foreach (var relPath in allPaths)
            {
                previousMarker.Files.TryGetValue(relPath, out var prev);
                currentFiles.TryGetValue(relPath, out var curr);

                if (prev is not null && curr is not null && string.Equals(prev.Sha256, curr.Sha256, StringComparison.Ordinal))
                    continue;

                var cat = ParseCategory(curr?.Category ?? prev?.Category);
                AddCategorized(relPath, cat, xml, textures, csharp, restartOnly);
            }

            return (xml, textures, csharp, restartOnly);
        }

        // No marker yet: compare assets against deployedModDir and C# files against coordinator baseline.
        var deployedExists = Directory.Exists(deployedModDir);
        var baselineHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var hasCSharpBaseline = false;
        foreach (var project in CSharpHotReloadCoordinator.ResolveModProjects(mod))
        {
            var hashes = _coordinator.TryGetLastAppliedSourceHashes(_host, profileName, gamePid, socketPath, project.ProjectPath);
            if (hashes is null)
                continue;

            hasCSharpBaseline = true;
            foreach (var (fullPath, sha) in hashes)
                baselineHashes[fullPath] = sha;
        }

        foreach (var (relPath, record) in currentFiles.OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var cat = ParseCategory(record.Category);
            if (cat is TrackedCategory.Xml or TrackedCategory.Texture)
            {
                if (!deployedExists)
                {
                    AddCategorized(relPath, cat, xml, textures, csharp, restartOnly);
                    continue;
                }

                var deployedFile = Path.Combine(deployedModDir, relPath);
                if (!File.Exists(deployedFile)
                    || !string.Equals(ComputeFileHash(deployedFile), record.Sha256, StringComparison.Ordinal))
                {
                    AddCategorized(relPath, cat, xml, textures, csharp, restartOnly);
                }
            }
            else if (cat == TrackedCategory.CSharp)
            {
                if (!hasCSharpBaseline)
                {
                    // Without a baseline, check if any C# file exists; let ReloadCSharpAsync verify MVID/baseline.
                    csharp.Add(relPath);
                    continue;
                }

                var full = Path.GetFullPath(Path.Combine(mod.Root, relPath));
                var textHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(File.ReadAllText(full, Encoding.UTF8))));
                if (!baselineHashes.TryGetValue(full, out var prevHash)
                    || !string.Equals(prevHash, textHash, StringComparison.Ordinal))
                {
                    csharp.Add(relPath);
                }
            }
        }

        // Also detect deleted baseline .cs files when no marker exists yet.
        if (hasCSharpBaseline)
        {
            foreach (var fullPath in baselineHashes.Keys)
            {
                if (!File.Exists(fullPath))
                {
                    var rel = Path.GetRelativePath(mod.Root, fullPath).Replace('\\', '/');
                    if (!csharp.Contains(rel, StringComparer.OrdinalIgnoreCase))
                        csharp.Add(rel);
                }
            }
        }

        return (xml, textures, csharp, restartOnly);
    }

    private static void AddCategorized(
        string relPath,
        TrackedCategory category,
        List<string> xml,
        List<string> textures,
        List<string> csharp,
        List<string> restartOnly)
    {
        switch (category)
        {
            case TrackedCategory.Xml:
                xml.Add(relPath);
                break;
            case TrackedCategory.Texture:
                textures.Add(relPath);
                break;
            case TrackedCategory.CSharp:
                csharp.Add(relPath);
                break;
            case TrackedCategory.RestartOnly:
                restartOnly.Add(relPath);
                break;
        }
    }

    private static Dictionary<string, TrackedFileRecord> CaptureTrackedFiles(string modRoot)
    {
        var fullRoot = Path.GetFullPath(modRoot);
        var files = new Dictionary<string, TrackedFileRecord>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(fullRoot))
            return files;

        var stack = new Stack<string>();
        stack.Push(fullRoot);

        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            foreach (var file in Directory.GetFiles(dir))
            {
                var name = Path.GetFileName(file);
                if (name.StartsWith('.'))
                    continue;

                var rel = Path.GetRelativePath(fullRoot, file).Replace('\\', '/');
                var cat = ClassifyRelativePath(rel);
                if (cat == TrackedCategory.None)
                    continue;

                files[rel] = new TrackedFileRecord
                {
                    Category = cat.ToString(),
                    Sha256 = ComputeFileHash(file),
                };
            }

            foreach (var sub in Directory.GetDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('.') || SkippedFolders.Contains(name))
                    continue;

                stack.Push(sub);
            }
        }

        return files;
    }

    private static TrackedCategory ClassifyRelativePath(string relativePath)
    {
        var normalized = relativePath.Replace('\\', '/').TrimStart('/');
        var ext = Path.GetExtension(normalized);

        if (normalized.Equals("About/About.xml", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals(LoadFolders.FileName, StringComparison.OrdinalIgnoreCase)
            || normalized.Equals(ModConfig.FileName, StringComparison.OrdinalIgnoreCase))
        {
            return TrackedCategory.RestartOnly;
        }

        if (ContainsSegment(normalized, "Assemblies/"))
            return TrackedCategory.None;

        if (ext.Equals(".cs", StringComparison.OrdinalIgnoreCase))
            return TrackedCategory.CSharp;

        if (ext.Equals(".csproj", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".sln", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".slnx", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".props", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".targets", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".resx", StringComparison.OrdinalIgnoreCase))
        {
            return TrackedCategory.RestartOnly;
        }

        if (ext.Equals(".xml", StringComparison.OrdinalIgnoreCase)
            && (ContainsSegment(normalized, "Defs/")
                || ContainsSegment(normalized, "Patches/")
                || ContainsSegment(normalized, "Languages/")))
        {
            return TrackedCategory.Xml;
        }

        if (TextureExtensions.Contains(ext)
            && ContainsSegment(normalized, "Textures/"))
        {
            return TrackedCategory.Texture;
        }

        if (ContainsSegment(normalized, "Shaders/") || ContainsSegment(normalized, "Sounds/"))
            return TrackedCategory.RestartOnly;

        return TrackedCategory.None;
    }

    private static bool ContainsSegment(string normalizedPath, string segment) =>
        normalizedPath.StartsWith(segment, StringComparison.OrdinalIgnoreCase)
        || normalizedPath.Contains("/" + segment, StringComparison.OrdinalIgnoreCase);

    private static TrackedCategory ParseCategory(string? value) =>
        Enum.TryParse<TrackedCategory>(value, ignoreCase: true, out var cat) ? cat : TrackedCategory.None;

    private static List<object> CopyChangedAssets(string modRoot, string deployedModDir, IReadOnlyList<string> relativePaths)
    {
        var fullRoot = Path.GetFullPath(modRoot);
        var textureReplacements = new List<object>();

        foreach (var rawPath in relativePaths)
        {
            var src = Path.IsPathRooted(rawPath)
                ? Path.GetFullPath(rawPath)
                : Path.GetFullPath(Path.Combine(fullRoot, rawPath));
            var rel = Path.GetRelativePath(fullRoot, src).Replace('\\', '/');
            if (rel.StartsWith("..", StringComparison.Ordinal))
                continue;

            var dst = Path.Combine(deployedModDir, rel);
            if (!File.Exists(src))
            {
                if (File.Exists(dst))
                    File.Delete(dst);
                continue;
            }

            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(src, dst, overwrite: true);

            var ext = Path.GetExtension(rel);
            if (TextureExtensions.Contains(ext)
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

    private static SyncMarkerData? TryReadSyncMarker(string path)
    {
        if (!File.Exists(path))
            return null;

        try
        {
            return JsonSerializer.Deserialize<SyncMarkerData>(File.ReadAllText(path, Encoding.UTF8), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    private static void WriteSyncMarker(string path, SyncMarkerData data)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, $"{Path.GetFileName(path)}.tmp.{Guid.NewGuid():N}");
        File.WriteAllText(tmp, JsonSerializer.Serialize(data, JsonOptions), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        File.Move(tmp, path, overwrite: true);
    }

    private static string ResolveProfile(string? profile) =>
        string.IsNullOrWhiteSpace(profile) ? TestProfile.DefaultName : profile.Trim();

    private static string ComputeShortHash(string input) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(input)))[..16].ToLowerInvariant();

    private static string ComputeFileHash(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static string CompactReason(IReadOnlyList<string> reasons) =>
        reasons.Count == 0 ? "restart required" : SingleLine(string.Join("; ", reasons));

    private static string SingleLine(string text) =>
        string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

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
