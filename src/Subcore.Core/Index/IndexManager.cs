using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using Subcore.Core.Configuration;
using Subcore.Core.Game;

namespace Subcore.Core.Index;

public sealed record IndexProgress(string Phase, string Message, int? Completed = null, int? Total = null);

public sealed record IndexBuildResult(
    BuildManifest Manifest,
    BuildCachePaths Paths,
    bool Rebuilt,
    DefsSnapshotSummary? DefsSnapshot,
    DecompileSummary? Decompile,
    ModIndexSummary? Mods,
    double TotalSeconds,
    IReadOnlyList<string>? Warnings = null);

public sealed record IndexedBuildInfo(
    string BuildKey,
    string GameVersion,
    string AssemblyVersion,
    string? SteamBuild,
    DateTimeOffset IndexedAt,
    bool IsCurrentBuild,
    bool FullDecompileComplete,
    int TypeCount,
    int MemberCount,
    int EdgeCount,
    long DiskBytes,
    string RootPath);

public sealed record PruneResult(
    IReadOnlyList<string> RemovedBuildKeys,
    IReadOnlyList<string> KeptBuildKeys,
    long BytesFreed);

public sealed class IndexManager : ISourceIndexProvider
{
    private static readonly JsonSerializerOptions ManifestJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly HostEnvironment _host;
    private readonly SubcoreConfig? _fixedConfig;
    private readonly PathOverrides? _overrides;

    public IndexManager(HostEnvironment host, SubcoreConfig? config = null, PathOverrides? overrides = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        _host = host;
        _fixedConfig = config;
        _overrides = overrides;
    }

    public (GameInstall Install, string BuildKey, BuildCachePaths Paths) ResolveCurrentBuild()
    {
        var resolver = new PathResolver(_host, GetConfig(), _overrides ?? new PathOverrides());
        var gameDir = resolver.GameDir().Path;
        var install = GameInstall.Read(gameDir);
        var buildKey = BuildCache.BuildKey(install);
        var paths = BuildCache.ForBuild(_host, buildKey);
        return (install, buildKey, paths);
    }

    public bool IsBuildIndexed(string? buildKey = null)
    {
        var key = string.IsNullOrWhiteSpace(buildKey) ? ResolveCurrentBuild().BuildKey : buildKey;
        var paths = BuildCache.ForBuild(_host, key);
        return File.Exists(paths.SymbolsDb)
            && File.Exists(paths.ManifestPath)
            && ReadManifest(paths.ManifestPath) is not null;
    }

    public IndexBuildResult BuildIndex(
        bool fullDecompile = true,
        bool force = false,
        bool includeMods = false,
        Action<IndexProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var effectiveConfig = GetConfig();
        var resolver = new PathResolver(_host, effectiveConfig, _overrides ?? new PathOverrides());
        var gameDir = resolver.GameDir().Path;
        var install = GameInstall.Read(gameDir);
        var buildKey = BuildCache.BuildKey(install);
        var paths = BuildCache.ForBuild(_host, buildKey);

        Directory.CreateDirectory(paths.Root);

        BuildManifest manifest;
        var rebuilt = false;
        DefsSnapshotSummary? defsSnapshot = null;
        DecompileSummary? decompileSummary = null;

        using (var buildLock = FileLock.WaitForFile(paths.LockPath, cancellationToken: cancellationToken))
        {
            var existing = ReadManifest(paths.ManifestPath);
            if (!force && File.Exists(paths.SymbolsDb) && existing is not null)
            {
                if (!fullDecompile || existing.FullDecompileComplete)
                {
                    manifest = existing;
                }
                else
                {
                    var redirects = AssemblyRedirects.LoadFromGameDir(install.Dir);
                    decompileSummary = GameDecompiler.DecompileAll(
                        install.Dir,
                        paths,
                        redirects,
                        progress: p => progress?.Invoke(new IndexProgress(
                            "decompile",
                            $"Decompiling {p.AssemblyName} ({p.CompletedTypes}/{p.TotalTypes})",
                            p.CompletedTypes,
                            p.TotalTypes)),
                        cancellationToken: cancellationToken);

                    manifest = existing with
                    {
                        FullDecompileComplete = true,
                        DecompileSeconds = decompileSummary.Seconds,
                    };
                    ConfigFile.Save(paths.ManifestPath, manifest);
                    rebuilt = true;
                }
            }
            else
            {
                rebuilt = true;

                if (force)
                {
                    DeleteIfExists(paths.SymbolsDb);
                    DeleteIfExists(paths.SymbolsDb + "-wal");
                    DeleteIfExists(paths.SymbolsDb + "-shm");
                }

                var ilSw = Stopwatch.StartNew();
                var redirects = AssemblyRedirects.LoadFromGameDir(install.Dir);
                var targetAssemblies = BuildCache.TargetGameAssemblies
                    .Where(a => File.Exists(Path.Combine(install.Dir, a)))
                    .ToList();
                var indexedAssemblyNames = new List<string>(targetAssemblies.Count);
                var ilWarnings = new List<string>();

                int typeCount;
                int memberCount;
                int edgeCount;

                using (var db = SymbolGraphSchema.Open(paths.SymbolsDb))
                {
                    SymbolGraphSchema.Initialize(db);
                    SymbolGraphSchema.SetMeta(db, "build_key", buildKey);
                    SymbolGraphSchema.SetMeta(db, "game_version", install.Version);
                    SymbolGraphSchema.SetMeta(db, "game_dir", install.Dir);

                    for (var idx = 0; idx < targetAssemblies.Count; idx++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        var asm = targetAssemblies[idx];
                        progress?.Invoke(new IndexProgress("il", $"Indexing {asm}...", idx + 1, targetAssemblies.Count));
                        var asmPath = Path.Combine(install.Dir, asm);
                        var res = IlIndexer.IndexAssembly(asmPath, db, redirects, additionalSearchDirs: [install.Dir]);
                        indexedAssemblyNames.Add(res.AssemblyName);
                        foreach (var skipped in res.SkippedAssemblies)
                            ilWarnings.Add($"{res.AssemblyName}: {skipped.FormatWarning()}");
                    }

                    ilSw.Stop();

                    progress?.Invoke(new IndexProgress("defs", "Snapshotting vanilla and DLC defs..."));
                    defsSnapshot = DefsSnapshotter.Snapshot(install.Dir, paths.DefsSnapshotDir);

                    typeCount = QueryCount(db, "types");
                    memberCount = QueryCount(db, "members");
                    edgeCount = QueryCount(db, "edges");
                }

                if (fullDecompile)
                {
                    decompileSummary = GameDecompiler.DecompileAll(
                        install.Dir,
                        paths,
                        redirects,
                        progress: p => progress?.Invoke(new IndexProgress(
                            "decompile",
                            $"Decompiling {p.AssemblyName} ({p.CompletedTypes}/{p.TotalTypes})",
                            p.CompletedTypes,
                            p.TotalTypes)),
                        cancellationToken: cancellationToken);
                }

                var assemblyVersion = ReadAssemblyVersion(Path.Combine(install.Dir, "Assembly-CSharp.dll"));
                manifest = new BuildManifest(
                    buildKey,
                    install.Version,
                    assemblyVersion,
                    install.SteamBuild,
                    install.Dir,
                    DateTimeOffset.UtcNow,
                    fullDecompile,
                    ilSw.Elapsed.TotalSeconds,
                    decompileSummary?.Seconds,
                    typeCount,
                    memberCount,
                    edgeCount,
                    indexedAssemblyNames,
                    ilWarnings.Count > 0 ? ilWarnings : null);

                ConfigFile.Save(paths.ManifestPath, manifest);
            }
        }

        ModIndexSummary? modsSummary = null;
        if (includeMods)
        {
            progress?.Invoke(new IndexProgress("mods", "Indexing 1.7-active mod assemblies..."));
            modsSummary = ModAssemblyIndexer.IndexMods(
                _host,
                install.Dir,
                TryProjectsDir(resolver),
                effectiveConfig.IgnoreProjects,
                cancellationToken);
        }

        sw.Stop();
        var combinedWarnings = CombineWarnings(manifest.Warnings, modsSummary?.Warnings);
        return new IndexBuildResult(
            manifest,
            paths,
            rebuilt,
            defsSnapshot,
            decompileSummary,
            modsSummary,
            sw.Elapsed.TotalSeconds,
            combinedWarnings);
    }

    public SourceIndexHandle EnsureReady(
        string? buildKey = null,
        bool includeMods = false,
        CancellationToken cancellationToken = default)
    {
        var current = TryResolveCurrentBuild();

        if (!string.IsNullOrWhiteSpace(buildKey)
            && (current is null || !string.Equals(buildKey, current.Value.BuildKey, StringComparison.Ordinal)))
        {
            var paths = BuildCache.ForBuild(_host, buildKey);
            if (!File.Exists(paths.SymbolsDb))
                throw new SubcoreException($"Build '{buildKey}' is not indexed. Run `subcore index --status` to list available builds.");

            var manifest = ReadManifest(paths.ManifestPath);
            Func<string, string?>? ensureOldDecompiled = null;
            if (manifest is not null && Directory.Exists(manifest.GameDir))
            {
                try
                {
                    var oldInstall = GameInstall.Read(manifest.GameDir);
                    if (string.Equals(BuildCache.BuildKey(oldInstall), buildKey, StringComparison.Ordinal))
                        ensureOldDecompiled = CreateOnDemandDecompiler(paths, manifest.GameDir);
                }
                catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
                {
                }
            }

            string? oldModsDb = null;
            IReadOnlyList<string>? oldModWarnings = null;
            if (includeMods)
            {
                if (current is not null)
                    oldModWarnings = IndexModsForInstall(current.Value.Install.Dir, cancellationToken).Warnings;

                var modsPath = BuildCache.ModsSymbolsDbPath(_host);
                if (File.Exists(modsPath))
                    oldModsDb = modsPath;
            }

            return new SourceIndexHandle(
                buildKey,
                paths.SymbolsDb,
                paths.SourceDir,
                oldModsDb,
                ensureOldDecompiled,
                CombineWarnings(manifest?.Warnings, oldModWarnings));
        }

        var resolved = current ?? ResolveCurrentBuild();
        IReadOnlyList<string>? buildWarnings;
        if (!IsBuildIndexed(resolved.BuildKey))
        {
            var built = BuildIndex(fullDecompile: false, force: false, includeMods: false, cancellationToken: cancellationToken);
            buildWarnings = built.Manifest.Warnings;
        }
        else
        {
            buildWarnings = ReadManifest(resolved.Paths.ManifestPath)?.Warnings;
        }

        string? modsDb = null;
        IReadOnlyList<string>? modWarnings = null;
        if (includeMods)
        {
            modWarnings = IndexModsForInstall(resolved.Install.Dir, cancellationToken).Warnings;
            var modsPath = BuildCache.ModsSymbolsDbPath(_host);
            if (File.Exists(modsPath))
                modsDb = modsPath;
        }

        return new SourceIndexHandle(
            resolved.BuildKey,
            resolved.Paths.SymbolsDb,
            resolved.Paths.SourceDir,
            modsDb,
            CreateOnDemandDecompiler(resolved.Paths, resolved.Install.Dir),
            CombineWarnings(buildWarnings, modWarnings));
    }

    public IReadOnlyList<IndexedBuildInfo> ListBuilds()
    {
        var buildsRoot = BuildCache.BuildsRoot(_host);
        if (!Directory.Exists(buildsRoot))
            return [];

        var currentBuildKey = TryResolveCurrentBuild()?.BuildKey;
        var builds = new List<IndexedBuildInfo>();

        foreach (var dir in Directory.GetDirectories(buildsRoot))
        {
            var dirName = Path.GetFileName(dir);
            var paths = BuildCache.ForBuild(_host, dirName);
            var manifest = ReadManifest(paths.ManifestPath);
            if (manifest is null || !File.Exists(paths.SymbolsDb))
                continue;

            var diskBytes = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
                .Sum(file => new FileInfo(file).Length);

            var isCurrent = string.Equals(manifest.BuildKey, currentBuildKey, StringComparison.Ordinal);
            builds.Add(new IndexedBuildInfo(
                manifest.BuildKey,
                manifest.GameVersion,
                manifest.AssemblyVersion,
                manifest.SteamBuild,
                manifest.IndexedAt,
                isCurrent,
                manifest.FullDecompileComplete,
                manifest.TypeCount,
                manifest.MemberCount,
                manifest.EdgeCount,
                diskBytes,
                paths.Root));
        }

        return builds
            .OrderByDescending(b => b.IsCurrentBuild)
            .ThenByDescending(b => b.IndexedAt)
            .ToList();
    }

    public PruneResult PruneBuilds(int keep = 1, string? removeBuildKey = null)
    {
        if (keep < 1 && removeBuildKey is null)
            throw new SubcoreException("--keep must be at least 1.");

        var builds = ListBuilds();

        if (!string.IsNullOrWhiteSpace(removeBuildKey))
        {
            var target = builds.FirstOrDefault(b => string.Equals(b.BuildKey, removeBuildKey, StringComparison.Ordinal));
            if (target is null)
                throw new SubcoreException($"Indexed build '{removeBuildKey}' was not found.");

            DeleteBuildDirectory(BuildCache.ForBuild(_host, target.BuildKey));
            var others = builds
                .Where(b => !string.Equals(b.BuildKey, target.BuildKey, StringComparison.Ordinal))
                .Select(b => b.BuildKey)
                .ToList();

            return new PruneResult([target.BuildKey], others, target.DiskBytes);
        }

        var maxKeep = Math.Max(1, keep);
        var kept = new List<string>();
        var removed = new List<string>();
        var bytesFreed = 0L;

        foreach (var build in builds.Where(b => b.IsCurrentBuild))
            kept.Add(build.BuildKey);

        foreach (var build in builds.Where(b => !b.IsCurrentBuild))
        {
            if (kept.Count < maxKeep)
            {
                kept.Add(build.BuildKey);
            }
            else
            {
                DeleteBuildDirectory(BuildCache.ForBuild(_host, build.BuildKey));
                removed.Add(build.BuildKey);
                bytesFreed += build.DiskBytes;
            }
        }

        return new PruneResult(removed, kept, bytesFreed);
    }

    private static void DeleteBuildDirectory(BuildCachePaths paths)
    {
        if (!Directory.Exists(paths.Root))
            return;

        var lockFullPath = Path.GetFullPath(paths.LockPath);
        using (FileLock.WaitForFile(paths.LockPath))
        {
            if (!Directory.Exists(paths.Root))
                return;

            foreach (var entry in Directory.EnumerateFileSystemEntries(paths.Root))
            {
                if (string.Equals(Path.GetFullPath(entry), lockFullPath, PathHelpers.PathComparison))
                    continue;

                if (Directory.Exists(entry))
                    Directory.Delete(entry, recursive: true);
                else
                    File.Delete(entry);
            }
        }

        if (File.Exists(paths.LockPath))
            File.Delete(paths.LockPath);

        if (Directory.Exists(paths.Root))
            Directory.Delete(paths.Root, recursive: false);
    }

    private SubcoreConfig GetConfig() =>
        _fixedConfig ?? SubcoreConfig.Load(SubcoreConfig.FilePath(_host));

    private (GameInstall Install, string BuildKey, BuildCachePaths Paths)? TryResolveCurrentBuild()
    {
        try
        {
            return ResolveCurrentBuild();
        }
        catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private ModIndexSummary IndexModsForInstall(string gameDir, CancellationToken cancellationToken)
    {
        var effectiveConfig = GetConfig();
        var resolver = new PathResolver(_host, effectiveConfig, _overrides ?? new PathOverrides());
        return ModAssemblyIndexer.IndexMods(
            _host,
            gameDir,
            TryProjectsDir(resolver),
            effectiveConfig.IgnoreProjects,
            cancellationToken);
    }

    private static IReadOnlyList<string>? CombineWarnings(
        IReadOnlyList<string>? primary,
        IReadOnlyList<string>? secondary)
    {
        if (primary is not { Count: > 0 } && secondary is not { Count: > 0 })
            return null;

        var combined = new List<string>((primary?.Count ?? 0) + (secondary?.Count ?? 0));
        if (primary is { Count: > 0 })
            combined.AddRange(primary);
        if (secondary is { Count: > 0 })
            combined.AddRange(secondary);
        return combined;
    }

    private static Func<string, string?> CreateOnDemandDecompiler(BuildCachePaths paths, string gameDir)
    {
        return topLevelTypeId =>
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(topLevelTypeId);

            Directory.CreateDirectory(paths.Root);
            using var _ = FileLock.WaitForFile(paths.LockPath);
            using var db = SymbolGraphSchema.Open(paths.SymbolsDb);

            string? assemblyName;
            string? existingSourceFile;
            string? assemblyPath;

            using (var cmd = db.CreateCommand())
            {
                cmd.CommandText = """
                    SELECT t.assembly, t.source_file, a.path
                    FROM types t
                    LEFT JOIN assemblies a ON a.name = t.assembly
                    WHERE t.id = $id;
                    """;
                cmd.Parameters.AddWithValue("$id", topLevelTypeId);

                using var reader = cmd.ExecuteReader();
                if (!reader.Read())
                    return null;

                assemblyName = reader.IsDBNull(0) ? null : reader.GetString(0);
                existingSourceFile = reader.IsDBNull(1) ? null : reader.GetString(1);
                assemblyPath = reader.IsDBNull(2) ? null : reader.GetString(2);
            }

            if (!string.IsNullOrEmpty(existingSourceFile))
            {
                var fullExisting = Path.Combine(paths.SourceDir, existingSourceFile.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(fullExisting))
                    return existingSourceFile;
            }

            var dllPath = !string.IsNullOrEmpty(assemblyPath)
                ? assemblyPath
                : !string.IsNullOrEmpty(assemblyName)
                    ? Path.Combine(gameDir, assemblyName + ".dll")
                    : null;

            if (string.IsNullOrEmpty(dllPath) || !File.Exists(dllPath))
                return null;

            var redirects = AssemblyRedirects.LoadFromGameDir(gameDir);
            var res = GameDecompiler.DecompileType(dllPath, topLevelTypeId, paths.SourceDir, db, redirects);
            return res?.Error is null ? res?.RelativeSourceFile : null;
        };
    }

    private static string? TryProjectsDir(PathResolver resolver)
    {
        try
        {
            return resolver.ProjectsDir().Path;
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    private static BuildManifest? ReadManifest(string manifestPath)
    {
        if (!File.Exists(manifestPath))
            return null;

        try
        {
            return JsonSerializer.Deserialize<BuildManifest>(File.ReadAllText(manifestPath), ManifestJson);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static int QueryCount(Microsoft.Data.Sqlite.SqliteConnection db, string table)
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table};";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }

    private static string ReadAssemblyVersion(string assemblyPath)
    {
        try
        {
            return AssemblyName.GetAssemblyName(assemblyPath).Version?.ToString() ?? "unknown";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return "unknown";
        }
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
            File.Delete(path);
    }
}
