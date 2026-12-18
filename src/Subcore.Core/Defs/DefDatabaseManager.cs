using System.Diagnostics;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.Index;
using Subcore.Core.LoadOrder;
using Subcore.Core.Mods;

namespace Subcore.Core.Defs;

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
        var currentBuildKey = BuildCache.BuildKey(install);
        var resolvedBuildKey = string.IsNullOrWhiteSpace(buildKey) ? currentBuildKey : buildKey;
        var isHistoricalBuild = !string.Equals(resolvedBuildKey, currentBuildKey, StringComparison.Ordinal);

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

        using (var gameLock = FileLock.WaitForFile(gameLockPath, cancellationToken: cancellationToken))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (isHistoricalBuild)
            {
                EnsureHistoricalGameDatabase(resolvedBuildKey, gameDefsDbPath, force, cancellationToken);
            }
            else
            {
                UpdateGameDatabase(
                    resolvedBuildKey,
                    gameDefsDbPath,
                    officialMods,
                    officialActiveIds,
                    force,
                    cancellationToken);
            }

            using var gameConn = DefDatabaseSchema.Open(gameDefsDbPath, readOnly: true);
            activeSources.AddRange(DefDatabaseSchema.ReadSources(gameConn));
            CollectKnownDefNames(gameConn, knownDefNames);

            gameSourcesCount = activeSources.Count;
            gameDefsCount = SqliteSchemaHelper.QueryCount(gameConn, "defs");
            gamePatchesCount = SqliteSchemaHelper.QueryCount(gameConn, "def_patches");
            gameLangCount = SqliteSchemaHelper.QueryCount(gameConn, "language_keys");
            totalDefRefs = SqliteSchemaHelper.QueryCount(gameConn, "def_refs");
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

            using var modsLock = FileLock.WaitForFile(modsLockPath, cancellationToken: cancellationToken);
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
            modDefsCount = SqliteSchemaHelper.QueryCount(modsConn, "defs");
            modPatchesCount = SqliteSchemaHelper.QueryCount(modsConn, "def_patches");
            totalDefRefs += SqliteSchemaHelper.QueryCount(modsConn, "def_refs");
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

    private void EnsureHistoricalGameDatabase(
        string buildKey,
        string gameDefsDbPath,
        bool force,
        CancellationToken cancellationToken)
    {
        if (!force && File.Exists(gameDefsDbPath))
        {
            using var readConn = DefDatabaseSchema.Open(gameDefsDbPath, readOnly: true);
            if (string.Equals(DefDatabaseSchema.GetMeta(readConn, "build_key"), buildKey, StringComparison.Ordinal))
                return;
        }

        var snapshotDir = BuildCache.ForBuild(_host, buildKey).DefsSnapshotDir;
        if (Directory.Exists(snapshotDir))
        {
            var snapshotMods = DiscoverSnapshotMods(snapshotDir);
            if (snapshotMods.Count > 0)
            {
                var snapshotIds = new HashSet<string>(snapshotMods.Select(m => m.PackageId), StringComparer.OrdinalIgnoreCase);
                UpdateGameDatabase(buildKey, gameDefsDbPath, snapshotMods, snapshotIds, force: true, cancellationToken);
                return;
            }
        }

        throw new SubcoreException(
            $"Historical build '{buildKey}' does not have an indexed def database or snapshot at '{gameDefsDbPath}'. " +
            "Cannot rebuild it from the currently installed game version.");
    }

    private static List<DiscoveredMod> DiscoverSnapshotMods(string snapshotDir)
    {
        var list = new List<DiscoveredMod>();
        var order = 0;
        foreach (var dir in Directory.EnumerateDirectories(snapshotDir).Order(StringComparer.OrdinalIgnoreCase))
        {
            var aboutPath = Path.Combine(dir, "About", "About.xml");
            if (!File.Exists(aboutPath))
                continue;

            var doc = XmlHelpers.LoadSafe(aboutPath, LoadOptions.None);
            var pkgId = XmlHelpers.ElementText(doc.Root, "packageId", ignoreCase: true);
            if (string.IsNullOrWhiteSpace(pkgId))
                continue;

            var name = XmlHelpers.ElementText(doc.Root, "name", ignoreCase: true) ?? pkgId;
            var sourceKind = pkgId.Equals("ludeon.rimworld", StringComparison.OrdinalIgnoreCase) ? "core" : "dlc";
            list.Add(new DiscoveredMod(
                pkgId,
                name,
                sourceKind,
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)),
                order++));
        }

        return list;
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
        var hasSymbolsDb = File.Exists(symbolsDbPath);
        var defOfRefs = hasSymbolsDb ? DefLoader.ExtractDefOfRefs(symbolsDbPath) : [];
        DefDatabaseSchema.ReplaceDefOfRefs(conn, defOfRefs);
        DefDatabaseSchema.SetMeta(conn, "def_of_symbols_indexed", hasSymbolsDb ? "1" : "0");
        DefDatabaseSchema.SetMeta(conn, "build_key", buildKey);
    }

    private bool IsGameDbUpToDate(
        SqliteConnection conn,
        string buildKey,
        IReadOnlyList<DiscoveredMod> officialMods,
        HashSet<string> officialActiveIds)
    {
        var storedKey = DefDatabaseSchema.GetMeta(conn, "build_key");
        if (!string.Equals(storedKey, buildKey, StringComparison.Ordinal))
            return false;

        var symbolsDbPath = BuildCache.ForBuild(_host, buildKey).SymbolsDb;
        if (File.Exists(symbolsDbPath) && DefDatabaseSchema.GetMeta(conn, "def_of_symbols_indexed") != "1")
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
}
