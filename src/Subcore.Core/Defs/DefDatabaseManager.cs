using System.Diagnostics;
using Microsoft.Data.Sqlite;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.Index;
using Subcore.Core.LoadOrder;
using Subcore.Core.Mods;

namespace Subcore.Core.Defs;

/// <summary>
/// Manages the per-build game def database (<c>defs.db</c>) and incrementally updated mod def
/// database (<c>mods-defs.db</c>), serialized via <c>flock</c>.
/// </summary>
public sealed class DefDatabaseManager(
    HostEnvironment host,
    SubcoreConfig? config = null,
    PathOverrides? overrides = null) : IDefDatabaseProvider
{
    private readonly HostEnvironment _host = host ?? throw new ArgumentNullException(nameof(host));
    private readonly SubcoreConfig? _fixedConfig = config;
    private readonly PathOverrides? _overrides = overrides;

    private sealed record DiscoveredMod(
        string PackageId,
        string Name,
        string SourceKind,
        string RootPath,
        int LoadOrder);

    public DefDatabaseHandle EnsureReady(
        string? buildKey = null,
        bool includeMods = true,
        IReadOnlyList<string>? extraModPaths = null,
        CancellationToken cancellationToken = default)
    {
        return BuildOrUpdate(buildKey, includeMods, extraModPaths, force: false, cancellationToken).Handle;
    }

    public (DefDatabaseHandle Handle, DefLoadSummary Summary) BuildOrUpdate(
        string? buildKey = null,
        bool includeMods = true,
        IReadOnlyList<string>? extraModPaths = null,
        bool force = false,
        CancellationToken cancellationToken = default)
    {
        var sw = Stopwatch.StartNew();
        var effectiveConfig = GetConfig();
        var resolver = new PathResolver(_host, effectiveConfig, _overrides ?? new PathOverrides());
        var gameDir = resolver.GameDir().Path;
        var install = GameInstall.Read(gameDir);
        var resolvedBuildKey = string.IsNullOrWhiteSpace(buildKey) ? BuildCache.BuildKey(install) : buildKey;

        var gameDefsDbPath = DefCachePaths.GameDefsDbPath(_host, resolvedBuildKey);
        var gameLockPath = DefCachePaths.GameDefsLockPath(_host, resolvedBuildKey);
        Directory.CreateDirectory(Path.GetDirectoryName(gameLockPath)!);

        var catalog = ModCatalog.Load(install.Dir);
        var officialMods = catalog.Mods
            .Where(m => m.Source is ModSource.Core or ModSource.Dlc)
            .Select((m, idx) => new DiscoveredMod(
                m.PackageId,
                m.Name,
                m.Source == ModSource.Core ? "core" : "dlc",
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(m.Root)),
                idx))
            .ToList();

        var officialActiveIds = new HashSet<string>(
            officialMods.Select(m => m.PackageId),
            StringComparer.OrdinalIgnoreCase);

        var activeSources = new List<DefSourceRow>();
        var knownDefNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        int gameSourcesCount;
        int gameDefsCount;
        int gamePatchesCount;
        int gameLangCount;
        int totalDefRefs;

        using (var gameLock = FileLock.WaitForFile(gameLockPath))
        {
            cancellationToken.ThrowIfCancellationRequested();
            UpdateGameDatabase(
                resolvedBuildKey,
                gameDefsDbPath,
                officialMods,
                officialActiveIds,
                force,
                cancellationToken);

            using var gameConn = DefDatabaseSchema.Open(gameDefsDbPath, readOnly: true);
            activeSources.AddRange(DefDatabaseSchema.ReadSources(gameConn));
            CollectKnownDefNames(gameConn, knownDefNames);

            gameSourcesCount = activeSources.Count;
            gameDefsCount = QueryCount(gameConn, "defs");
            gamePatchesCount = QueryCount(gameConn, "def_patches");
            gameLangCount = QueryCount(gameConn, "language_keys");
            totalDefRefs = QueryCount(gameConn, "def_refs");
        }

        string? modsDefsDbPath = null;
        var modSourcesIndexed = 0;
        var modSourcesSkipped = 0;
        var modSourcesRemoved = 0;
        var modDefsCount = 0;
        var modPatchesCount = 0;

        if (includeMods)
        {
            modsDefsDbPath = DefCachePaths.ModsDefsDbPath(_host);
            var modsLockPath = DefCachePaths.ModsDefsLockPath(_host);
            Directory.CreateDirectory(Path.GetDirectoryName(modsLockPath)!);

            using var modsLock = FileLock.WaitForFile(modsLockPath);
            cancellationToken.ThrowIfCancellationRequested();

            var discoveredMods = DiscoverMods(effectiveConfig, resolver, catalog, extraModPaths);
            (modSourcesIndexed, modSourcesSkipped, modSourcesRemoved) = UpdateModsDatabase(
                modsDefsDbPath,
                discoveredMods,
                officialActiveIds,
                knownDefNames,
                force,
                cancellationToken);

            using var modsConn = DefDatabaseSchema.Open(modsDefsDbPath, readOnly: true);
            activeSources.AddRange(DefDatabaseSchema.ReadSources(modsConn));
            modDefsCount = QueryCount(modsConn, "defs");
            modPatchesCount = QueryCount(modsConn, "def_patches");
            totalDefRefs += QueryCount(modsConn, "def_refs");
        }

        sw.Stop();

        var handle = new DefDatabaseHandle(
            resolvedBuildKey,
            gameDefsDbPath,
            modsDefsDbPath,
            activeSources);

        var summary = new DefLoadSummary(
            resolvedBuildKey,
            gameSourcesCount,
            gameDefsCount,
            gamePatchesCount,
            gameLangCount,
            modSourcesIndexed,
            modSourcesSkipped,
            modSourcesRemoved,
            modDefsCount,
            modPatchesCount,
            totalDefRefs,
            sw.Elapsed.TotalSeconds);

        return (handle, summary);
    }

    private void UpdateGameDatabase(
        string buildKey,
        string gameDefsDbPath,
        IReadOnlyList<DiscoveredMod> officialMods,
        HashSet<string> officialActiveIds,
        bool force,
        CancellationToken cancellationToken)
    {
        if (!force && File.Exists(gameDefsDbPath))
        {
            using var readConn = DefDatabaseSchema.Open(gameDefsDbPath, readOnly: true);
            if (IsGameDbUpToDate(readConn, buildKey, officialMods, officialActiveIds))
                return;
        }

        using var conn = DefDatabaseSchema.Open(gameDefsDbPath);
        DefDatabaseSchema.Initialize(conn);

        var existingSources = DefDatabaseSchema.ReadSources(conn);
        var officialIds = new HashSet<string>(officialMods.Select(m => m.PackageId), StringComparer.OrdinalIgnoreCase);
        foreach (var existing in existingSources)
        {
            if (!officialIds.Contains(existing.ModPackageId))
                DefDatabaseSchema.DeleteSourceData(conn, existing.ModPackageId);
        }

        var loadedMods = new List<LoadedModDefs>(officialMods.Count);
        var allOfficialDefs = new List<RawDefRow>();
        var knownDefNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in officialMods)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var loaded = DefLoader.LoadMod(
                mod.PackageId,
                mod.Name,
                mod.SourceKind,
                mod.RootPath,
                mod.LoadOrder,
                officialActiveIds);

            loadedMods.Add(loaded);
            allOfficialDefs.AddRange(loaded.Defs);
            foreach (var def in loaded.Defs)
            {
                if (!string.IsNullOrWhiteSpace(def.DefName))
                    knownDefNames.Add(def.DefName);
            }
        }

        var xmlCrossRefs = DefLoader.ExtractXmlCrossRefs(allOfficialDefs, knownDefNames)
            .GroupBy(r => r.SourceMod, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        foreach (var loaded in loadedMods)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var refs = new List<DefRefRow>(loaded.ParentRefs);
            if (xmlCrossRefs.TryGetValue(loaded.Source.ModPackageId, out var modXmlRefs))
                refs.AddRange(modXmlRefs);

            DefDatabaseSchema.DeleteSourceData(conn, loaded.Source.ModPackageId);
            DefDatabaseSchema.InsertSourceBatch(
                conn,
                loaded.Source,
                loaded.Defs,
                loaded.Patches,
                refs,
                loaded.LanguageKeys);
        }

        var symbolsDbPath = BuildCache.ForBuild(_host, buildKey).SymbolsDb;
        var defOfRefs = DefLoader.ExtractDefOfRefs(symbolsDbPath);
        DefDatabaseSchema.ReplaceDefOfRefs(conn, defOfRefs);
        DefDatabaseSchema.SetMeta(conn, "build_key", buildKey);
    }

    private static bool IsGameDbUpToDate(
        SqliteConnection conn,
        string buildKey,
        IReadOnlyList<DiscoveredMod> officialMods,
        HashSet<string> officialActiveIds)
    {
        var storedKey = DefDatabaseSchema.GetMeta(conn, "build_key");
        if (!string.Equals(storedKey, buildKey, StringComparison.Ordinal))
            return false;

        var existingSources = DefDatabaseSchema.ReadSources(conn)
            .ToDictionary(s => s.ModPackageId, StringComparer.OrdinalIgnoreCase);

        if (existingSources.Count != officialMods.Count)
            return false;

        foreach (var mod in officialMods)
        {
            if (!existingSources.TryGetValue(mod.PackageId, out var existing))
                return false;

            if (!string.Equals(existing.RootPath, mod.RootPath, StringComparison.Ordinal))
                return false;

            var files = DefContentScanner.Scan(mod.RootPath, officialActiveIds);
            var hash = DefContentScanner.ComputeContentHash(files);
            if (!string.Equals(existing.ContentHash, hash, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private (int Indexed, int Skipped, int Removed) UpdateModsDatabase(
        string modsDefsDbPath,
        IReadOnlyList<DiscoveredMod> discoveredMods,
        HashSet<string> officialActiveIds,
        HashSet<string> knownDefNames,
        bool force,
        CancellationToken cancellationToken)
    {
        using var conn = DefDatabaseSchema.Open(modsDefsDbPath);
        DefDatabaseSchema.Initialize(conn);

        var existingSources = DefDatabaseSchema.ReadSources(conn)
            .ToDictionary(s => s.ModPackageId, StringComparer.OrdinalIgnoreCase);

        var discoveredIds = new HashSet<string>(
            discoveredMods.Select(m => m.PackageId),
            StringComparer.OrdinalIgnoreCase);

        var removed = 0;
        foreach (var existingId in existingSources.Keys)
        {
            if (!discoveredIds.Contains(existingId))
            {
                DefDatabaseSchema.DeleteSourceData(conn, existingId);
                removed++;
            }
        }

        // Seed known def names from remaining unchanged mods as well as official defs.
        CollectKnownDefNames(conn, knownDefNames);

        var allActiveIds = new HashSet<string>(officialActiveIds, StringComparer.OrdinalIgnoreCase);
        foreach (var mod in discoveredMods)
            allActiveIds.Add(mod.PackageId);

        var skipped = 0;
        var toIndex = new List<LoadedModDefs>();

        foreach (var mod in discoveredMods)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var files = DefContentScanner.Scan(mod.RootPath, allActiveIds);
            var hash = DefContentScanner.ComputeContentHash(files);

            if (!force
                && existingSources.TryGetValue(mod.PackageId, out var existing)
                && string.Equals(existing.ContentHash, hash, StringComparison.Ordinal)
                && string.Equals(existing.RootPath, mod.RootPath, StringComparison.Ordinal))
            {
                skipped++;
                continue;
            }

            var loaded = DefLoader.LoadMod(
                mod.PackageId,
                mod.Name,
                mod.SourceKind,
                mod.RootPath,
                mod.LoadOrder,
                allActiveIds);

            toIndex.Add(loaded);
            foreach (var def in loaded.Defs)
            {
                if (!string.IsNullOrWhiteSpace(def.DefName))
                    knownDefNames.Add(def.DefName);
            }
        }

        foreach (var loaded in toIndex)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var xmlRefs = DefLoader.ExtractXmlCrossRefs(loaded.Defs, knownDefNames);
            var allRefs = new List<DefRefRow>(loaded.ParentRefs.Count + xmlRefs.Count);
            allRefs.AddRange(loaded.ParentRefs);
            allRefs.AddRange(xmlRefs);

            DefDatabaseSchema.DeleteSourceData(conn, loaded.Source.ModPackageId);
            DefDatabaseSchema.InsertSourceBatch(
                conn,
                loaded.Source,
                loaded.Defs,
                loaded.Patches,
                allRefs,
                loaded.LanguageKeys);
        }

        return (toIndex.Count, skipped, removed);
    }

    private List<DiscoveredMod> DiscoverMods(
        SubcoreConfig effectiveConfig,
        PathResolver resolver,
        ModCatalog catalog,
        IReadOnlyList<string>? extraModPaths)
    {
        var seenPackageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var mods = new List<DiscoveredMod>();
        var loadOrder = 0;

        if (extraModPaths is not null)
        {
            foreach (var rawPath in extraModPaths)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                    continue;

                var fullPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawPath));
                if (!ModRepo.IsRepo(fullPath))
                    continue;

                var repo = ModRepo.Open(fullPath);
                if (seenPackageIds.Add(repo.PackageId))
                    mods.Add(new DiscoveredMod(repo.PackageId, repo.Name, "project", repo.Root, loadOrder++));
            }
        }

        var projectsDir = TryResolveProjectsDir(effectiveConfig, resolver);
        if (projectsDir is not null && Directory.Exists(projectsDir))
        {
            var projectMods = ProjectMods.Find(projectsDir, effectiveConfig.IgnoreProjects);
            foreach (var pm in projectMods.Mods)
            {
                if (pm.Mod is null)
                    continue;

                if (seenPackageIds.Add(pm.Mod.PackageId))
                    mods.Add(new DiscoveredMod(pm.Mod.PackageId, pm.Mod.Name, "project", pm.Mod.Root, loadOrder++));
            }
        }

        foreach (var mod in catalog.Mods)
        {
            if (mod.Source is not (ModSource.Local or ModSource.Workshop))
                continue;

            var sourceKind = mod.Source == ModSource.Local ? "local" : "workshop";
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod.Root));
            if (seenPackageIds.Add(mod.PackageId))
                mods.Add(new DiscoveredMod(mod.PackageId, mod.Name, sourceKind, root, loadOrder++));
        }

        return mods;
    }

    private string? TryResolveProjectsDir(SubcoreConfig effectiveConfig, PathResolver resolver)
    {
        var hasExplicit = _overrides?.ProjectsDir is not null
            || _host.Variable("SUBCORE_PROJECTS_DIR") is not null
            || effectiveConfig.ProjectsDir is not null;

        if (hasExplicit)
            return resolver.ProjectsDir().Path;

        var defaultDir = Path.Combine(_host.Home, "Projects");
        return Directory.Exists(defaultDir) ? defaultDir : null;
    }

    private SubcoreConfig GetConfig()
    {
        if (_fixedConfig is not null)
            return _fixedConfig;

        var path = SubcoreConfig.FilePath(_host);
        return SubcoreConfig.Load(path);
    }

    private static void CollectKnownDefNames(SqliteConnection conn, HashSet<string> knownDefNames)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT DISTINCT def_name FROM defs WHERE def_name IS NOT NULL;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var defName = reader.GetString(0);
            if (!string.IsNullOrWhiteSpace(defName))
                knownDefNames.Add(defName);
        }
    }

    private static int QueryCount(SqliteConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT COUNT(*) FROM {table};";
        return Convert.ToInt32(cmd.ExecuteScalar());
    }
}
