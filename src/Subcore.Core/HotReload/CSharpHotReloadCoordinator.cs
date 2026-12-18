using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;
using Subcore.Core.Link;
using Subcore.Core.Mods;
using Subcore.Link;

namespace Subcore.Core.HotReload;

public sealed record ModProjectInfo(string ProjectPath, string AssemblyName, string ProjectDir);

public sealed class CSharpHotReloadCoordinator : IDisposable
{
    private static readonly HashSet<string> SkippedFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "obj", "artifacts", "node_modules", "TestResults",
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    private readonly record struct SessionKey(
        string CacheRoot,
        string Profile,
        int GamePid,
        string SocketPath,
        string ProjectPath);

    private sealed class ManagedSession : IDisposable
    {
        public SemaphoreSlim Gate { get; } = new(1, 1);

        public CSharpHotReloadSession? RoslynSession { get; set; }

        public Guid Mvid { get; set; }

        public int AppliedGeneration { get; set; } = -1;

        public void Invalidate()
        {
            RoslynSession?.Dispose();
            RoslynSession = null;
            Mvid = Guid.Empty;
            AppliedGeneration = -1;
        }

        public void Dispose()
        {
            RoslynSession?.Dispose();
            RoslynSession = null;
            Gate.Dispose();
        }
    }

    private sealed class PersistedCompilerInputs
    {
        public List<string> ReferencePaths { get; set; } = [];

        public List<string> PreprocessorSymbols { get; set; } = [];

        public string LanguageVersion { get; set; } = "default";

        public bool AllowUnsafe { get; set; }

        public List<string> GeneratedSourceFiles { get; set; } = [];
    }

    private sealed class PersistedSourceEntry
    {
        public string OriginalPath { get; set; } = string.Empty;

        public string SnapshotFile { get; set; } = string.Empty;

        public string Sha256 { get; set; } = string.Empty;
    }

    private sealed class PersistedGeneration
    {
        public int Generation { get; set; }

        public DateTimeOffset AppliedAt { get; set; }

        public List<PersistedSourceEntry> Sources { get; set; } = [];
    }

    private sealed class PersistedSessionMetadata
    {
        public string Profile { get; set; } = TestProfile.DefaultName;

        public int GamePid { get; set; }

        public string SocketPath { get; set; } = string.Empty;

        public string ModRoot { get; set; } = string.Empty;

        public string ProjectPath { get; set; } = string.Empty;

        public string AssemblyName { get; set; } = string.Empty;

        public Guid Mvid { get; set; }

        public string BaselineDllPath { get; set; } = string.Empty;

        public string BaselinePdbPath { get; set; } = string.Empty;

        public PersistedCompilerInputs? CompilerInputs { get; set; }

        public List<PersistedGeneration> Generations { get; set; } = [];
    }

    private readonly ConcurrentDictionary<SessionKey, ManagedSession> _sessions = new();
    private readonly Func<string, CancellationToken, Task<CSharpCompilerInputs>> _compilerInputsResolver;
    private int _disposed;
    private const int MaxCachedSessions = 8;

    public static CSharpHotReloadCoordinator Shared { get; } = new();

    public CSharpHotReloadCoordinator(Func<string, CSharpCompilerInputs>? compilerInputsResolver = null)
    {
        _compilerInputsResolver = compilerInputsResolver is not null
            ? (projectPath, _) => Task.FromResult(compilerInputsResolver(projectPath))
            : (projectPath, ct) => CSharpHotReloadSession.ExtractCompilerInputsAsync(projectPath, "Release", cancellationToken: ct);
    }

    public static string GetProfileHotReloadDir(HostEnvironment host, string? profileName)
    {
        ArgumentNullException.ThrowIfNull(host);
        var name = string.IsNullOrWhiteSpace(profileName) ? TestProfile.DefaultName : profileName.Trim();
        var profile = name.EndsWith(".headless", StringComparison.Ordinal)
            ? TestProfile.Open(host, name[..^".headless".Length], headless: true)
            : TestProfile.Open(host, name);
        return Path.Combine(profile.Root, "hotreload");
    }

    public static string GetDeployBaselineDir(HostEnvironment host, string projectPath)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        return Path.Combine(host.CacheHome, "subcore", "hotreload", "baselines", ComputeShortHash(Path.GetFullPath(projectPath)));
    }

    public static string GetSessionDir(HostEnvironment host, string profileName, int gamePid, string? socketPath, string projectPath)
    {
        var keyMaterial = $"{profileName}|{gamePid}|{NormalizeSocket(socketPath)}|{Path.GetFullPath(projectPath)}";
        return Path.Combine(GetProfileHotReloadDir(host, profileName), "sessions", ComputeShortHash(keyMaterial));
    }

    public static ModRepo ResolveMod(HostEnvironment host, string? mod, string? profile = null, PathResolver? paths = null)
    {
        ArgumentNullException.ThrowIfNull(host);

        if (!string.IsNullOrWhiteSpace(mod))
        {
            var trimmed = mod.Trim();
            var candidatePath = Path.GetFullPath(host.FullPath(trimmed, Environment.CurrentDirectory));
            if (Directory.Exists(candidatePath) || File.Exists(candidatePath))
            {
                var startDir = File.Exists(candidatePath) ? Path.GetDirectoryName(candidatePath)! : candidatePath;
                return ModRepo.Find(startDir);
            }

            var active = new RuntimeSessionStore(host).ActiveGame();
            if (active?.ModRoot is not null
                && ModRepo.IsRepo(active.ModRoot)
                && string.Equals(active.Mod, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return ModRepo.Open(active.ModRoot);
            }

            var effectivePaths = paths ?? new PathResolver(host, SubcoreConfig.Load(SubcoreConfig.FilePath(host)), new PathOverrides());
            var projectsDir = effectivePaths.ProjectsDir().Path;
            if (Directory.Exists(projectsDir))
            {
                var projects = ProjectMods.Find(projectsDir, SubcoreConfig.Load(SubcoreConfig.FilePath(host)).IgnoreProjects);
                var matched = projects.Mods
                    .Select(p => p.Mod)
                    .FirstOrDefault(m => m is not null
                        && (string.Equals(m.PackageId, trimmed, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(m.FolderName, trimmed, StringComparison.OrdinalIgnoreCase)
                            || string.Equals(Path.GetFileName(m.Root), trimmed, StringComparison.OrdinalIgnoreCase)));
                if (matched is not null)
                    return matched;
            }

            return ModRepo.Find(candidatePath);
        }

        var activeGame = new RuntimeSessionStore(host).ActiveGame();
        if (activeGame?.ModRoot is not null
            && (profile is null || string.Equals(activeGame.Profile, profile, StringComparison.Ordinal))
            && ModRepo.IsRepo(activeGame.ModRoot))
        {
            return ModRepo.Open(activeGame.ModRoot);
        }

        return ModRepo.Find(Environment.CurrentDirectory);
    }

    public static IReadOnlyList<ModProjectInfo> ResolveModProjects(ModRepo mod)
    {
        ArgumentNullException.ThrowIfNull(mod);

        var projects = new List<ModProjectInfo>();
        CollectProjects(mod.Root, projects);
        projects.Sort((a, b) => StringComparer.Ordinal.Compare(a.ProjectPath, b.ProjectPath));
        return projects;
    }

    public static Guid ReadAssemblyMvid(string dllPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dllPath);
        var dllBytes = ImmutableArray.Create(File.ReadAllBytes(dllPath));
        using var peReader = new PEReader(dllBytes);
        var reader = peReader.GetMetadataReader();
        return reader.GetGuid(reader.GetModuleDefinition().Mvid);
    }

    public CSharpBaselineInfo CaptureSessionBaseline(
        HostEnvironment host,
        ModRepo mod,
        string profileName,
        int gamePid,
        string? socketPath,
        string projectPath,
        string builtDllPath,
        string builtPdbPath,
        CSharpCompilerInputs? compilerInputs = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(mod);

        var fullProjectPath = Path.GetFullPath(projectPath);
        var effectiveProfile = string.IsNullOrWhiteSpace(profileName) ? TestProfile.DefaultName : profileName.Trim();
        var sessionDir = GetSessionDir(host, effectiveProfile, gamePid, socketPath, fullProjectPath);
        var persisted = WritePersistedBaseline(
            sessionDir,
            effectiveProfile,
            gamePid,
            NormalizeSocket(socketPath),
            mod.Root,
            fullProjectPath,
            builtDllPath,
            builtPdbPath,
            compilerInputs);

        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        PruneStaleSessions();
        var key = BuildSessionKey(host, effectiveProfile, gamePid, socketPath, fullProjectPath);
        var managed = _sessions.GetOrAdd(key, static _ => new ManagedSession());
        managed.Gate.Wait();
        try
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
            managed.Invalidate();
            if (compilerInputs is not null)
            {
                var roslyn = new CSharpHotReloadSession();
                try
                {
                    var sourceContents = ReadGenerationSourceContents(sessionDir, persisted.Generations[0]);
                    roslyn.CaptureBaselineFromContents(
                        fullProjectPath,
                        persisted.BaselineDllPath,
                        persisted.BaselinePdbPath,
                        Path.Combine(sessionDir, "baseline"),
                        sourceContents,
                        compilerInputs.ReferencePaths,
                        compilerInputs.ParseOptions,
                        compilerInputs.CompilationOptions);
                    managed.RoslynSession = roslyn;
                    managed.Mvid = persisted.Mvid;
                    managed.AppliedGeneration = 0;
                }
                catch
                {
                    roslyn.Dispose();
                    throw;
                }
            }
        }
        finally
        {
            managed.Gate.Release();
        }

        return new CSharpBaselineInfo(
            fullProjectPath,
            persisted.AssemblyName,
            persisted.BaselineDllPath,
            persisted.BaselinePdbPath,
            persisted.Mvid,
            Path.Combine(sessionDir, "baseline"));
    }

    public IReadOnlyList<CSharpBaselineInfo> CaptureDeployBaselines(
        HostEnvironment host,
        ModRepo mod,
        string? deployedModDir = null,
        CSharpCompilerInputs? compilerInputs = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(mod);

        var captured = new List<CSharpBaselineInfo>();
        foreach (var project in ResolveModProjects(mod))
        {
            var (dllPath, pdbPath) = FindBuiltArtifacts(mod, project, deployedModDir);
            if (dllPath is null || pdbPath is null)
                continue;

            var baselineDir = GetDeployBaselineDir(host, project.ProjectPath);
            var persisted = WritePersistedBaseline(
                baselineDir,
                TestProfile.DefaultName,
                gamePid: 0,
                socketPath: string.Empty,
                mod.Root,
                project.ProjectPath,
                dllPath,
                pdbPath,
                compilerInputs);

            captured.Add(new CSharpBaselineInfo(
                project.ProjectPath,
                persisted.AssemblyName,
                persisted.BaselineDllPath,
                persisted.BaselinePdbPath,
                persisted.Mvid,
                Path.Combine(baselineDir, "baseline")));
        }

        return captured;
    }

    public static void TryCaptureDeployBaselines(HostEnvironment host, ModRepo mod, string? deployedModDir = null)
    {
        try
        {
            Shared.CaptureDeployBaselines(host, mod, deployedModDir);
        }
        catch
        {
        }
    }

    public static void TryCaptureSessionBaselines(
        HostEnvironment host,
        ModRepo mod,
        string profileName,
        int gamePid,
        string? socketPath,
        string? deployedModDir = null)
    {
        try
        {
            foreach (var project in ResolveModProjects(mod))
            {
                var (dllPath, pdbPath) = FindBuiltArtifacts(mod, project, deployedModDir);
                if (dllPath is null || pdbPath is null)
                    continue;

                Shared.CaptureSessionBaseline(host, mod, profileName, gamePid, socketPath, project.ProjectPath, dllPath, pdbPath);
            }
        }
        catch
        {
        }
    }

    internal IReadOnlyDictionary<string, string>? TryGetLastAppliedSourceHashes(
        HostEnvironment host,
        string profileName,
        int gamePid,
        string? socketPath,
        string projectPath)
    {
        var fullProjectPath = Path.GetFullPath(projectPath);
        var sessionDir = GetSessionDir(host, profileName, gamePid, socketPath, fullProjectPath);
        var meta = TryLoadMetadata(sessionDir) ?? TryLoadMetadata(GetDeployBaselineDir(host, fullProjectPath));
        if (meta is null || meta.Generations.Count == 0)
            return null;

        var latest = meta.Generations[^1];
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in latest.Sources)
            dict[Path.GetFullPath(entry.OriginalPath)] = entry.Sha256;
        return dict;
    }

    public async Task<CSharpHotReloadResult> ReloadCSharpAsync(
        HostEnvironment host,
        ModRepo mod,
        string? profile = null,
        string? socketPath = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(mod);

        var resolvedSocket = !string.IsNullOrWhiteSpace(socketPath)
            ? socketPath.Trim()
            : LinkSocketPaths.ResolveActiveSocketPath(host, string.IsNullOrWhiteSpace(profile) ? null : profile.Trim());

        if (string.IsNullOrWhiteSpace(resolvedSocket))
        {
            return new CSharpHotReloadResult(
                Ok: false,
                Reloaded: false,
                RestartRequired: true,
                UpdatedMethodsCount: 0,
                RudeEdits: [],
                ElapsedSeconds: 0,
                Error: "No running Subcore test game with Link connected; launch or restart required.",
                Summary: "No running Subcore test game with Link connected; restart required.");
        }

        await using var client = await LinkClient.ConnectAsync(resolvedSocket, timeout, ct).ConfigureAwait(false);
        return await ReloadCSharpAsync(host, mod, client, profile, resolvedSocket, timeout, ct).ConfigureAwait(false);
    }

    public async Task<CSharpHotReloadResult> ReloadCSharpAsync(
        HostEnvironment host,
        ModRepo mod,
        LinkClient linkClient,
        string? profile = null,
        string? socketPath = null,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(mod);
        ArgumentNullException.ThrowIfNull(linkClient);

        var sw = Stopwatch.StartNew();
        var projects = ResolveModProjects(mod);
        if (projects.Count == 0)
        {
            sw.Stop();
            return new CSharpHotReloadResult(
                Ok: true,
                Reloaded: false,
                RestartRequired: false,
                UpdatedMethodsCount: 0,
                RudeEdits: [],
                ElapsedSeconds: Math.Round(sw.Elapsed.TotalSeconds, 3),
                Error: null,
                Summary: $"No C# projects found in {mod.PackageId}.");
        }

        var caps = await linkClient
            .CallAsync<ReloadCapabilitiesResult>(LinkMethods.ReloadCapabilities, parameters: null, timeout, ct)
            .ConfigureAwait(false);

        if (!caps.IsSupported)
        {
            sw.Stop();
            const string reason = "Runtime does not support C# hot reload (MetadataUpdater.IsSupported is false); restart required.";
            return new CSharpHotReloadResult(
                Ok: false,
                Reloaded: false,
                RestartRequired: true,
                UpdatedMethodsCount: 0,
                RudeEdits: [reason],
                ElapsedSeconds: Math.Round(sw.Elapsed.TotalSeconds, 3),
                Error: reason,
                Summary: reason);
        }

        var activeGame = new RuntimeSessionStore(host).ActiveGame();
        var effectiveProfile = !string.IsNullOrWhiteSpace(profile)
            ? profile.Trim()
            : activeGame?.Profile ?? TestProfile.DefaultName;
        var gamePid = linkClient.HandshakeInfo?.Pid ?? activeGame?.Pid ?? 0;
        var effectiveSocket = NormalizeSocket(!string.IsNullOrWhiteSpace(socketPath) ? socketPath : activeGame?.SocketPath);

        var totalUpdatedMethods = 0;
        var totalRegeneratedPatches = 0;
        var reloadedAssemblies = new List<string>();
        var lastAssemblyName = projects[0].AssemblyName;

        foreach (var project in projects)
        {
            lastAssemblyName = project.AssemblyName;
            var loaded = caps.LoadedAssemblies.FirstOrDefault(a =>
                string.Equals(a.Name, project.AssemblyName, StringComparison.OrdinalIgnoreCase));
            if (loaded is null)
            {
                sw.Stop();
                var reason = $"Assembly '{project.AssemblyName}' is not loaded in the running game; restart required.";
                return new CSharpHotReloadResult(
                    Ok: false,
                    Reloaded: reloadedAssemblies.Count > 0,
                    RestartRequired: true,
                    UpdatedMethodsCount: totalUpdatedMethods,
                    RudeEdits: [reason],
                    ElapsedSeconds: Math.Round(sw.Elapsed.TotalSeconds, 3),
                    Error: reason,
                    AssemblyName: project.AssemblyName,
                    RegeneratedPatches: totalRegeneratedPatches,
                    Summary: reason);
            }

            if (!Guid.TryParse(loaded.Mvid, out var runningMvid))
            {
                sw.Stop();
                var reason = $"Running game reported an invalid MVID '{loaded.Mvid}' for '{project.AssemblyName}'; restart required.";
                return new CSharpHotReloadResult(
                    Ok: false,
                    Reloaded: reloadedAssemblies.Count > 0,
                    RestartRequired: true,
                    UpdatedMethodsCount: totalUpdatedMethods,
                    RudeEdits: [reason],
                    ElapsedSeconds: Math.Round(sw.Elapsed.TotalSeconds, 3),
                    Error: reason,
                    AssemblyName: project.AssemblyName,
                    RegeneratedPatches: totalRegeneratedPatches,
                    Summary: reason);
            }

            var projectResult = await ReloadProjectAsync(
                host,
                mod,
                project,
                effectiveProfile,
                gamePid,
                effectiveSocket,
                runningMvid,
                linkClient,
                timeout,
                ct).ConfigureAwait(false);

            if (!projectResult.Ok)
            {
                sw.Stop();
                return projectResult with
                {
                    Reloaded = reloadedAssemblies.Count > 0 || projectResult.Reloaded,
                    UpdatedMethodsCount = totalUpdatedMethods + projectResult.UpdatedMethodsCount,
                    RegeneratedPatches = totalRegeneratedPatches + projectResult.RegeneratedPatches,
                    ElapsedSeconds = Math.Round(sw.Elapsed.TotalSeconds, 3),
                };
            }

            if (projectResult.Reloaded)
            {
                reloadedAssemblies.Add(project.AssemblyName);
                totalUpdatedMethods += projectResult.UpdatedMethodsCount;
                totalRegeneratedPatches += projectResult.RegeneratedPatches;
            }
        }

        sw.Stop();
        var elapsed = Math.Round(sw.Elapsed.TotalSeconds, 3);
        if (reloadedAssemblies.Count == 0)
        {
            return new CSharpHotReloadResult(
                Ok: true,
                Reloaded: false,
                RestartRequired: false,
                UpdatedMethodsCount: 0,
                RudeEdits: [],
                ElapsedSeconds: elapsed,
                Error: null,
                AssemblyName: lastAssemblyName,
                RegeneratedPatches: 0,
                Summary: $"No C# changes since last reload for {mod.PackageId}.");
        }

        var patchSuffix = totalRegeneratedPatches > 0 ? $", {totalRegeneratedPatches} Harmony patch(es) regenerated" : string.Empty;
        var summary = $"Hot-reloaded {string.Join(", ", reloadedAssemblies)} ({totalUpdatedMethods} method(s) updated{patchSuffix}) in {elapsed:0.00}s.";
        return new CSharpHotReloadResult(
            Ok: true,
            Reloaded: true,
            RestartRequired: false,
            UpdatedMethodsCount: totalUpdatedMethods,
            RudeEdits: [],
            ElapsedSeconds: elapsed,
            Error: null,
            AssemblyName: reloadedAssemblies[^1],
            RegeneratedPatches: totalRegeneratedPatches,
            Summary: summary);
    }

    private async Task<CSharpHotReloadResult> ReloadProjectAsync(
        HostEnvironment host,
        ModRepo mod,
        ModProjectInfo project,
        string profileName,
        int gamePid,
        string socketPath,
        Guid runningMvid,
        LinkClient linkClient,
        TimeSpan? timeout,
        CancellationToken ct)
    {
        var fullProjectPath = Path.GetFullPath(project.ProjectPath);
        var sessionDir = GetSessionDir(host, profileName, gamePid, socketPath, fullProjectPath);
        var key = BuildSessionKey(host, profileName, gamePid, socketPath, fullProjectPath);
        var managed = _sessions.GetOrAdd(key, static _ => new ManagedSession());

        await managed.Gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var meta = EnsureSessionMetadata(host, mod, project, profileName, gamePid, socketPath, sessionDir, runningMvid, out var mismatchError);
            if (meta is null)
            {
                managed.Invalidate();
                return new CSharpHotReloadResult(
                    Ok: false,
                    Reloaded: false,
                    RestartRequired: true,
                    UpdatedMethodsCount: 0,
                    RudeEdits: [mismatchError!],
                    ElapsedSeconds: 0,
                    Error: mismatchError,
                    AssemblyName: project.AssemblyName,
                    Summary: mismatchError);
            }

            if (meta.Mvid != runningMvid)
            {
                managed.Invalidate();
                var reason = $"Assembly '{project.AssemblyName}' MVID mismatch (baseline {meta.Mvid:D} != running {runningMvid:D}); restart required.";
                return new CSharpHotReloadResult(
                    Ok: false,
                    Reloaded: false,
                    RestartRequired: true,
                    UpdatedMethodsCount: 0,
                    RudeEdits: [reason],
                    ElapsedSeconds: 0,
                    Error: reason,
                    AssemblyName: project.AssemblyName,
                    Summary: reason);
            }

            var latestGen = meta.Generations[^1];
            var currentDiskSources = CollectCurrentProjectSources(project, latestGen);
            if (!HasSourceChanges(latestGen, currentDiskSources))
            {
                return new CSharpHotReloadResult(
                    Ok: true,
                    Reloaded: false,
                    RestartRequired: false,
                    UpdatedMethodsCount: 0,
                    RudeEdits: [],
                    ElapsedSeconds: 0,
                    Error: null,
                    AssemblyName: project.AssemblyName,
                    Summary: $"No C# changes in '{project.AssemblyName}'.");
            }

            if (meta.CompilerInputs is null)
            {
                try
                {
                    var extracted = await _compilerInputsResolver(fullProjectPath, ct).ConfigureAwait(false);
                    meta.CompilerInputs = ToPersistedCompilerInputs(extracted);
                    SaveMetadata(sessionDir, meta);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var reason = $"Could not extract C# compiler inputs for '{project.AssemblyName}': {ex.Message}";
                    return new CSharpHotReloadResult(
                        Ok: false,
                        Reloaded: false,
                        RestartRequired: true,
                        UpdatedMethodsCount: 0,
                        RudeEdits: [reason],
                        ElapsedSeconds: 0,
                        Error: reason,
                        AssemblyName: project.AssemblyName,
                        Summary: reason);
                }
            }

            var roslynSession = EnsureHydratedSession(managed, sessionDir, meta, ct);

            // Build updatedSourceContents map (including empty string for deleted baseline files so Roslyn flags rude edits).
            var updatedContents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var prev in latestGen.Sources)
            {
                var fullPrev = Path.GetFullPath(prev.OriginalPath);
                if (!currentDiskSources.ContainsKey(fullPrev))
                    updatedContents[fullPrev] = string.Empty;
            }

            foreach (var (fullPath, content) in currentDiskSources)
                updatedContents[fullPath] = content;

            var delta = roslynSession.EmitDelta(updatedContents, ct);
            if (delta.RestartRequired)
            {
                var rudeEdits = delta.RudeEdits.Count > 0
                    ? delta.RudeEdits
                    : [delta.Error ?? "C# edit requires restart."];
                var error = delta.Error ?? string.Join(" ", rudeEdits);
                return new CSharpHotReloadResult(
                    Ok: false,
                    Reloaded: false,
                    RestartRequired: true,
                    UpdatedMethodsCount: 0,
                    RudeEdits: rudeEdits,
                    ElapsedSeconds: delta.CompileSeconds,
                    Error: error,
                    AssemblyName: delta.AssemblyName,
                    Summary: $"Restart required: {error}");
            }

            if (!delta.Ok)
            {
                var error = delta.Error ?? "C# hot reload compilation failed.";
                return new CSharpHotReloadResult(
                    Ok: false,
                    Reloaded: false,
                    RestartRequired: false,
                    UpdatedMethodsCount: 0,
                    RudeEdits: [],
                    ElapsedSeconds: delta.CompileSeconds,
                    Error: error,
                    AssemblyName: delta.AssemblyName,
                    Summary: $"C# compile error: {error}");
            }

            if ((delta.MetadataDelta is null || delta.MetadataDelta.Length == 0)
                && (delta.IlDelta is null || delta.IlDelta.Length == 0))
            {
                return new CSharpHotReloadResult(
                    Ok: true,
                    Reloaded: false,
                    RestartRequired: false,
                    UpdatedMethodsCount: 0,
                    RudeEdits: [],
                    ElapsedSeconds: delta.CompileSeconds,
                    Error: null,
                    AssemblyName: delta.AssemblyName,
                    Summary: $"No semantic C# changes in '{delta.AssemblyName}'.");
            }

            var rpcParams = new CSharpReloadRequest(
                AssemblyName: delta.AssemblyName,
                ExpectedMvid: delta.ExpectedMvid.ToString("D"),
                MetadataDeltaBase64: Convert.ToBase64String(delta.MetadataDelta ?? []),
                IlDeltaBase64: Convert.ToBase64String(delta.IlDelta ?? []),
                PdbDeltaBase64: Convert.ToBase64String(delta.PdbDelta ?? []),
                UpdatedMethodTokens: delta.UpdatedMethodTokens);

            CSharpReloadRpcResponse rpcResult;
            try
            {
                rpcResult = await linkClient
                    .CallAsync<CSharpReloadRpcResponse>(LinkMethods.ReloadCSharp, rpcParams, timeout, ct)
                    .ConfigureAwait(false);
            }
            catch
            {
                // EmitDelta already advanced the in-memory Roslyn baseline; invalidate so it stays in sync with the game.
                managed.Invalidate();
                throw;
            }

            if (rpcResult.RestartRequired || !rpcResult.Ok || !rpcResult.Applied)
            {
                // If the game rejected or requires restart, discard in-memory baseline to prevent drift.
                managed.Invalidate();
                var reason = rpcResult.RestartReason ?? rpcResult.Summary;
                return new CSharpHotReloadResult(
                    Ok: false,
                    Reloaded: rpcResult.Applied,
                    RestartRequired: rpcResult.RestartRequired,
                    UpdatedMethodsCount: rpcResult.Applied ? delta.UpdatedMethodTokens.Count : 0,
                    RudeEdits: rpcResult.RestartRequired ? [reason] : [],
                    ElapsedSeconds: delta.CompileSeconds + (rpcResult.ElapsedMs / 1000.0),
                    Error: reason,
                    AssemblyName: delta.AssemblyName,
                    RegeneratedPatches: rpcResult.RegeneratedPatches,
                    Summary: rpcResult.Summary);
            }

            var nextGenNumber = latestGen.Generation + 1;
            var newGen = WriteGenerationSnapshot(sessionDir, nextGenNumber, currentDiskSources);
            meta.Generations.Add(newGen);
            SaveMetadata(sessionDir, meta);
            managed.AppliedGeneration = nextGenNumber;

            return new CSharpHotReloadResult(
                Ok: true,
                Reloaded: true,
                RestartRequired: false,
                UpdatedMethodsCount: delta.UpdatedMethodTokens.Count,
                RudeEdits: [],
                ElapsedSeconds: delta.CompileSeconds + (rpcResult.ElapsedMs / 1000.0),
                Error: null,
                AssemblyName: delta.AssemblyName,
                RegeneratedPatches: rpcResult.RegeneratedPatches,
                Summary: rpcResult.Summary);
        }
        finally
        {
            managed.Gate.Release();
        }
    }

    private PersistedSessionMetadata? EnsureSessionMetadata(
        HostEnvironment host,
        ModRepo mod,
        ModProjectInfo project,
        string profileName,
        int gamePid,
        string socketPath,
        string sessionDir,
        Guid runningMvid,
        out string? error)
    {
        error = null;
        var existing = TryLoadMetadata(sessionDir);
        if (existing is not null && File.Exists(existing.BaselineDllPath) && File.Exists(existing.BaselinePdbPath))
            return existing;

        var deployBaselineDir = GetDeployBaselineDir(host, project.ProjectPath);
        var deployMeta = TryLoadMetadata(deployBaselineDir);
        if (deployMeta is not null && File.Exists(deployMeta.BaselineDllPath) && File.Exists(deployMeta.BaselinePdbPath))
        {
            if (deployMeta.Mvid != runningMvid)
            {
                error = $"Assembly '{project.AssemblyName}' MVID mismatch (baseline {deployMeta.Mvid:D} != running {runningMvid:D}); restart required.";
                return null;
            }

            return PromoteBaselineToSession(deployBaselineDir, deployMeta, sessionDir, profileName, gamePid, socketPath);
        }

        var (dllPath, _) = FindBuiltArtifacts(mod, project, deployedModDir: null);
        if (dllPath is not null)
        {
            try
            {
                var diskMvid = ReadAssemblyMvid(dllPath);
                if (diskMvid != runningMvid)
                {
                    error = $"Assembly '{project.AssemblyName}' MVID mismatch (built {diskMvid:D} != running {runningMvid:D}); restart required.";
                    return null;
                }
            }
            catch
            {
            }
        }

        error = $"No C# hot-reload baseline recorded for '{project.AssemblyName}' (running MVID {runningMvid:D}); redeploy or restart required.";
        return null;
    }

    private static CSharpHotReloadSession EnsureHydratedSession(
        ManagedSession managed,
        string sessionDir,
        PersistedSessionMetadata meta,
        CancellationToken ct)
    {
        var targetGen = meta.Generations[^1].Generation;
        if (managed.RoslynSession is not null
            && managed.Mvid == meta.Mvid
            && managed.AppliedGeneration == targetGen)
        {
            return managed.RoslynSession;
        }

        var (parseOptions, compilationOptions, references) = FromPersistedCompilerInputs(meta.CompilerInputs!);

        // If in-memory session is simply behind disk (e.g. a CLI command ran a delta while MCP stayed alive),
        // replay only the missing generations.
        if (managed.RoslynSession is not null
            && managed.Mvid == meta.Mvid
            && managed.AppliedGeneration >= 0
            && managed.AppliedGeneration < targetGen)
        {
            for (var i = managed.AppliedGeneration + 1; i < meta.Generations.Count; i++)
            {
                var genContents = BuildReplaySourceContents(sessionDir, meta.Generations[i - 1], meta.Generations[i]);
                var replay = managed.RoslynSession.EmitDelta(genContents, ct);
                if (!replay.Ok)
                {
                    managed.Invalidate();
                    break;
                }

                managed.AppliedGeneration = meta.Generations[i].Generation;
            }

            if (managed.RoslynSession is not null && managed.AppliedGeneration == targetGen)
                return managed.RoslynSession;
        }

        managed.Invalidate();
        var roslyn = new CSharpHotReloadSession();
        var gen0Contents = ReadGenerationSourceContents(sessionDir, meta.Generations[0]);

        foreach (var generatedPath in meta.CompilerInputs!.GeneratedSourceFiles)
        {
            var fullGen = Path.GetFullPath(generatedPath);
            if (!gen0Contents.ContainsKey(fullGen) && File.Exists(fullGen))
                gen0Contents[fullGen] = File.ReadAllText(fullGen, Encoding.UTF8);
        }

        roslyn.CaptureBaselineFromContents(
            meta.ProjectPath,
            meta.BaselineDllPath,
            meta.BaselinePdbPath,
            Path.Combine(sessionDir, "baseline"),
            gen0Contents,
            references,
            parseOptions,
            compilationOptions);

        for (var i = 1; i < meta.Generations.Count; i++)
        {
            var genContents = BuildReplaySourceContents(sessionDir, meta.Generations[i - 1], meta.Generations[i]);
            var replay = roslyn.EmitDelta(genContents, ct);
            if (!replay.Ok)
            {
                roslyn.Dispose();
                throw new SubcoreException($"Failed to replay C# hot-reload generation {meta.Generations[i].Generation}: {replay.Error}");
            }
        }

        managed.RoslynSession = roslyn;
        managed.Mvid = meta.Mvid;
        managed.AppliedGeneration = targetGen;
        return roslyn;
    }

    private static Dictionary<string, string> BuildReplaySourceContents(
        string sessionDir,
        PersistedGeneration previousGen,
        PersistedGeneration nextGen)
    {
        var contents = ReadGenerationSourceContents(sessionDir, nextGen);
        foreach (var prev in previousGen.Sources)
        {
            var fullPrev = Path.GetFullPath(prev.OriginalPath);
            if (!contents.ContainsKey(fullPrev))
                contents[fullPrev] = string.Empty;
        }

        return contents;
    }

    private static PersistedSessionMetadata PromoteBaselineToSession(
        string sourceDir,
        PersistedSessionMetadata sourceMeta,
        string sessionDir,
        string profileName,
        int gamePid,
        string socketPath)
    {
        var baselineSubDir = Path.Combine(sessionDir, "baseline");
        Directory.CreateDirectory(baselineSubDir);

        var copiedDll = Path.Combine(baselineSubDir, Path.GetFileName(sourceMeta.BaselineDllPath));
        var copiedPdb = Path.Combine(baselineSubDir, Path.GetFileName(sourceMeta.BaselinePdbPath));
        File.Copy(sourceMeta.BaselineDllPath, copiedDll, overwrite: true);
        File.Copy(sourceMeta.BaselinePdbPath, copiedPdb, overwrite: true);

        var gen0Sources = ReadGenerationSourceContents(sourceDir, sourceMeta.Generations[0]);
        var gen0 = WriteGenerationSnapshot(sessionDir, 0, gen0Sources);

        var promoted = new PersistedSessionMetadata
        {
            Profile = profileName,
            GamePid = gamePid,
            SocketPath = socketPath,
            ModRoot = sourceMeta.ModRoot,
            ProjectPath = sourceMeta.ProjectPath,
            AssemblyName = sourceMeta.AssemblyName,
            Mvid = sourceMeta.Mvid,
            BaselineDllPath = copiedDll,
            BaselinePdbPath = copiedPdb,
            CompilerInputs = sourceMeta.CompilerInputs,
            Generations = [gen0],
        };

        SaveMetadata(sessionDir, promoted);
        return promoted;
    }

    private static PersistedSessionMetadata WritePersistedBaseline(
        string targetDir,
        string profileName,
        int gamePid,
        string socketPath,
        string modRoot,
        string fullProjectPath,
        string builtDllPath,
        string builtPdbPath,
        CSharpCompilerInputs? compilerInputs)
    {
        if (!File.Exists(builtDllPath))
            throw new FileNotFoundException($"Built assembly not found: '{builtDllPath}'.", builtDllPath);
        if (!File.Exists(builtPdbPath))
            throw new FileNotFoundException($"Built portable PDB not found: '{builtPdbPath}'.", builtPdbPath);

        if (Directory.Exists(targetDir))
        {
            var sourcesDir = Path.Combine(targetDir, "sources");
            if (Directory.Exists(sourcesDir))
                Directory.Delete(sourcesDir, recursive: true);
        }

        var baselineSubDir = Path.Combine(targetDir, "baseline");
        Directory.CreateDirectory(baselineSubDir);

        var copiedDll = Path.Combine(baselineSubDir, Path.GetFileName(builtDllPath));
        var copiedPdb = Path.Combine(baselineSubDir, Path.GetFileName(builtPdbPath));
        if (!string.Equals(Path.GetFullPath(builtDllPath), Path.GetFullPath(copiedDll), StringComparison.OrdinalIgnoreCase))
            File.Copy(builtDllPath, copiedDll, overwrite: true);
        if (!string.Equals(Path.GetFullPath(builtPdbPath), Path.GetFullPath(copiedPdb), StringComparison.OrdinalIgnoreCase))
            File.Copy(builtPdbPath, copiedPdb, overwrite: true);

        var mvid = ReadAssemblyMvid(copiedDll);
        var assemblyName = Path.GetFileNameWithoutExtension(copiedDll);

        var sourceContents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (compilerInputs is { SourceFiles.Count: > 0 })
        {
            foreach (var rawPath in compilerInputs.SourceFiles)
            {
                var full = Path.GetFullPath(rawPath);
                if (File.Exists(full))
                    sourceContents[full] = File.ReadAllText(full, Encoding.UTF8);
            }
        }
        else
        {
            var projectDir = Path.GetDirectoryName(fullProjectPath)!;
            foreach (var csFile in EnumerateProjectSourceFiles(projectDir))
                sourceContents[csFile] = File.ReadAllText(csFile, Encoding.UTF8);
        }

        var gen0 = WriteGenerationSnapshot(targetDir, 0, sourceContents);
        var meta = new PersistedSessionMetadata
        {
            Profile = profileName,
            GamePid = gamePid,
            SocketPath = socketPath,
            ModRoot = Path.GetFullPath(modRoot),
            ProjectPath = fullProjectPath,
            AssemblyName = assemblyName,
            Mvid = mvid,
            BaselineDllPath = copiedDll,
            BaselinePdbPath = copiedPdb,
            CompilerInputs = compilerInputs is null ? null : ToPersistedCompilerInputs(compilerInputs),
            Generations = [gen0],
        };

        SaveMetadata(targetDir, meta);
        return meta;
    }

    private static PersistedGeneration WriteGenerationSnapshot(
        string baseDir,
        int generation,
        IReadOnlyDictionary<string, string> sourceContents)
    {
        var genFolderRel = Path.Combine("sources", $"gen-{generation:D4}");
        var genFolderFull = Path.Combine(baseDir, genFolderRel);
        Directory.CreateDirectory(genFolderFull);

        var entries = new List<PersistedSourceEntry>(sourceContents.Count);
        var index = 0;
        foreach (var (fullPath, content) in sourceContents.OrderBy(static kv => kv.Key, StringComparer.OrdinalIgnoreCase))
        {
            var fileName = $"{index:D4}_{Path.GetFileName(fullPath)}";
            var relPath = Path.Combine(genFolderRel, fileName).Replace('\\', '/');
            var absPath = Path.Combine(baseDir, relPath);
            File.WriteAllText(absPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            entries.Add(new PersistedSourceEntry
            {
                OriginalPath = Path.GetFullPath(fullPath),
                SnapshotFile = relPath,
                Sha256 = ComputeContentHash(content),
            });
            index++;
        }

        return new PersistedGeneration
        {
            Generation = generation,
            AppliedAt = DateTimeOffset.UtcNow,
            Sources = entries,
        };
    }

    private static Dictionary<string, string> ReadGenerationSourceContents(string baseDir, PersistedGeneration generation)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in generation.Sources)
        {
            var snapshotAbs = Path.Combine(baseDir, entry.SnapshotFile);
            if (File.Exists(snapshotAbs))
                result[Path.GetFullPath(entry.OriginalPath)] = File.ReadAllText(snapshotAbs, Encoding.UTF8);
        }

        return result;
    }

    private static Dictionary<string, string> CollectCurrentProjectSources(ModProjectInfo project, PersistedGeneration latestGen)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in latestGen.Sources)
        {
            var full = Path.GetFullPath(entry.OriginalPath);
            if (File.Exists(full))
                result[full] = File.ReadAllText(full, Encoding.UTF8);
        }

        foreach (var csFile in EnumerateProjectSourceFiles(project.ProjectDir))
        {
            if (!result.ContainsKey(csFile))
                result[csFile] = File.ReadAllText(csFile, Encoding.UTF8);
        }

        return result;
    }

    private static bool HasSourceChanges(PersistedGeneration latestGen, IReadOnlyDictionary<string, string> currentSources)
    {
        if (latestGen.Sources.Count != currentSources.Count)
            return true;

        foreach (var prev in latestGen.Sources)
        {
            var full = Path.GetFullPath(prev.OriginalPath);
            if (!currentSources.TryGetValue(full, out var content))
                return true;

            if (!string.Equals(prev.Sha256, ComputeContentHash(content), StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static PersistedSessionMetadata? TryLoadMetadata(string dir)
    {
        var path = Path.Combine(dir, "session.json");
        if (!File.Exists(path))
            return null;

        try
        {
            return JsonSerializer.Deserialize<PersistedSessionMetadata>(File.ReadAllText(path, Encoding.UTF8), JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            return null;
        }
    }

    private static void SaveMetadata(string dir, PersistedSessionMetadata meta)
    {
        var path = Path.Combine(dir, "session.json");
        AtomicFile.WriteText(path, JsonSerializer.Serialize(meta, JsonOptions));
    }

    private static PersistedCompilerInputs ToPersistedCompilerInputs(CSharpCompilerInputs inputs) => new()
    {
        ReferencePaths = [.. inputs.ReferencePaths],
        PreprocessorSymbols = [.. inputs.ParseOptions.PreprocessorSymbolNames],
        LanguageVersion = inputs.ParseOptions.LanguageVersion.ToString(),
        AllowUnsafe = inputs.CompilationOptions.AllowUnsafe,
        GeneratedSourceFiles = [.. inputs.SourceFiles.Where(static path =>
            path.Replace('\\', '/').Contains("/obj/", StringComparison.OrdinalIgnoreCase))],
    };

    private static (CSharpParseOptions ParseOptions, CSharpCompilationOptions CompilationOptions, IReadOnlyList<string> References)
        FromPersistedCompilerInputs(PersistedCompilerInputs persisted)
    {
        var langVersion = LanguageVersion.Default;
        if (!string.IsNullOrWhiteSpace(persisted.LanguageVersion)
            && !Enum.TryParse(persisted.LanguageVersion, ignoreCase: true, out langVersion))
        {
            LanguageVersionFacts.TryParse(persisted.LanguageVersion, out langVersion);
        }

        var parseOptions = CSharpParseOptions.Default
            .WithLanguageVersion(langVersion)
            .WithPreprocessorSymbols(persisted.PreprocessorSymbols);

        var compilationOptions = new CSharpCompilationOptions(
            OutputKind.DynamicallyLinkedLibrary,
            optimizationLevel: OptimizationLevel.Debug,
            allowUnsafe: persisted.AllowUnsafe);

        return (parseOptions, compilationOptions, persisted.ReferencePaths);
    }

    private static void CollectProjects(string folder, List<ModProjectInfo> results)
    {
        if (!Directory.Exists(folder))
            return;

        foreach (var csproj in Directory.GetFiles(folder, "*.csproj"))
        {
            var full = Path.GetFullPath(csproj);
            if (IsTestProject(full))
                continue;

            var assemblyName = ReadAssemblyName(full);
            results.Add(new ModProjectInfo(full, assemblyName, Path.GetDirectoryName(full)!));
        }

        foreach (var dir in Directory.GetDirectories(folder))
        {
            var name = Path.GetFileName(dir);
            if (name.StartsWith('.') || SkippedFolders.Contains(name))
                continue;

            CollectProjects(dir, results);
        }
    }

    private static bool IsTestProject(string csprojPath)
    {
        try
        {
            var doc = XDocument.Load(csprojPath);
            var root = doc.Root;
            if (root is null)
                return false;

            var isTest = root.Descendants("IsTestProject").FirstOrDefault()?.Value.Trim();
            if (string.Equals(isTest, "true", StringComparison.OrdinalIgnoreCase))
                return true;

            foreach (var pkg in root.Descendants("PackageReference"))
            {
                var include = pkg.Attribute("Include")?.Value;
                if (string.Equals(include, "Microsoft.NET.Test.Sdk", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(include, "NUnit", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(include, "xunit", StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    private static string ReadAssemblyName(string csprojPath)
    {
        try
        {
            var doc = XDocument.Load(csprojPath);
            var assemblyName = doc.Root?.Descendants("AssemblyName").FirstOrDefault()?.Value.Trim();
            if (!string.IsNullOrWhiteSpace(assemblyName) && !assemblyName.Contains("$(", StringComparison.Ordinal))
                return assemblyName;
        }
        catch
        {
        }

        return Path.GetFileNameWithoutExtension(csprojPath);
    }

    private static (string? DllPath, string? PdbPath) FindBuiltArtifacts(ModRepo mod, ModProjectInfo project, string? deployedModDir)
    {
        var dllName = $"{project.AssemblyName}.dll";
        var pdbName = $"{project.AssemblyName}.pdb";

        string[] candidateDirs =
        [
            Path.Combine(mod.Root, "1.7", "Assemblies"),
            Path.Combine(mod.Root, "Assemblies"),
            Path.Combine(mod.Root, "Common", "Assemblies"),
        ];

        foreach (var dir in candidateDirs)
        {
            var dll = Path.Combine(dir, dllName);
            var pdb = Path.Combine(dir, pdbName);
            if (File.Exists(dll) && File.Exists(pdb))
                return (dll, pdb);
        }

        if (Directory.Exists(mod.Root))
        {
            foreach (var dll in Directory.EnumerateFiles(mod.Root, dllName, SearchOption.AllDirectories))
            {
                var normalized = dll.Replace('\\', '/');
                if (normalized.Contains("/obj/", StringComparison.OrdinalIgnoreCase))
                    continue;

                var siblingPdb = Path.ChangeExtension(dll, ".pdb");
                if (File.Exists(siblingPdb))
                    return (dll, siblingPdb);
            }
        }

        if (!string.IsNullOrWhiteSpace(deployedModDir) && Directory.Exists(deployedModDir))
        {
            var deployedDll = Directory.EnumerateFiles(deployedModDir, dllName, SearchOption.AllDirectories).FirstOrDefault();
            if (deployedDll is not null)
            {
                var deployedPdb = Path.ChangeExtension(deployedDll, ".pdb");
                if (File.Exists(deployedPdb))
                    return (deployedDll, deployedPdb);

                var repoPdb = Directory.Exists(mod.Root)
                    ? Directory.EnumerateFiles(mod.Root, pdbName, SearchOption.AllDirectories).FirstOrDefault()
                    : null;
                if (repoPdb is not null)
                    return (deployedDll, repoPdb);
            }
        }

        return (null, null);
    }

    private static IEnumerable<string> EnumerateProjectSourceFiles(string projectDir)
    {
        if (!Directory.Exists(projectDir))
            yield break;

        var stack = new Stack<string>();
        stack.Push(Path.GetFullPath(projectDir));

        while (stack.Count > 0)
        {
            var current = stack.Pop();
            foreach (var file in Directory.GetFiles(current, "*.cs"))
                yield return Path.GetFullPath(file);

            foreach (var sub in Directory.GetDirectories(current))
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('.') || SkippedFolders.Contains(name))
                    continue;

                stack.Push(sub);
            }
        }
    }

    private static SessionKey BuildSessionKey(HostEnvironment host, string profileName, int gamePid, string? socketPath, string fullProjectPath) =>
        new(Path.GetFullPath(host.CacheHome), profileName, gamePid, NormalizeSocket(socketPath), fullProjectPath);

    private static string NormalizeSocket(string? socketPath) =>
        string.IsNullOrWhiteSpace(socketPath) ? string.Empty : Path.GetFullPath(socketPath.Trim());

    private static string ComputeShortHash(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes)[..16].ToLowerInvariant();
    }

    private static string ComputeContentHash(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    private void PruneStaleSessions()
    {
        if (_sessions.Count < MaxCachedSessions)
            return;

        foreach (var entry in _sessions)
        {
            if (IsProcessDead(entry.Key.GamePid) && _sessions.TryRemove(entry.Key, out var evicted))
                DisposeSessionQuietly(evicted);
        }

        while (_sessions.Count >= MaxCachedSessions)
        {
            var keys = _sessions.Keys.OrderBy(k => k.GamePid).ToList();
            if (keys.Count == 0 || !_sessions.TryRemove(keys[0], out var evicted))
                break;
            DisposeSessionQuietly(evicted);
        }
    }

    private static bool IsProcessDead(int pid)
    {
        if (pid <= 0)
            return true;

        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.HasExited;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return true;
        }
    }

    private static void DisposeSessionQuietly(ManagedSession session)
    {
        if (session.Gate.Wait(0))
        {
            try
            {
                session.Invalidate();
            }
            finally
            {
                session.Gate.Release();
                session.Dispose();
            }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        foreach (var key in _sessions.Keys.ToList())
        {
            if (_sessions.TryRemove(key, out var session))
                DisposeSessionQuietly(session);
        }
    }
}
