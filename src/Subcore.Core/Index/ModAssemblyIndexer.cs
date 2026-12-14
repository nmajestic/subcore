using System.Diagnostics;
using System.Security.Cryptography;
using Subcore.Core.Configuration;
using Subcore.Core.LoadOrder;
using Subcore.Core.Mods;

namespace Subcore.Core.Index;

/// <summary>Summary of an incremental mod assembly indexing pass.</summary>
public sealed record ModIndexSummary(
    int ModsScanned,
    int AssembliesTotal,
    int AssembliesIndexed,
    int AssembliesSkipped,
    int AssembliesRemoved,
    double Seconds,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Resolves 1.7-active mod assemblies via <c>LoadFolders.xml</c> and incrementally indexes them
/// into the shared <c>mods-symbols.db</c> graph under <c>mods-index.lock</c>.
/// </summary>
public static class ModAssemblyIndexer
{
    public static IReadOnlyList<string> ResolveActiveAssemblyPaths(string modRoot, string targetVersion = "1.7")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetVersion);

        IReadOnlyList<LoadFolder> entries;
        try
        {
            entries = LoadFolders.Read(modRoot);
        }
        catch (SubcoreException)
        {
            entries = [];
        }

        var candidateFolders = new List<string>();
        if (entries.Count > 0)
        {
            var versionPrefix = targetVersion + ".";
            var targetEntries = entries
                .Where(lf => lf.Version.Equals(targetVersion, StringComparison.OrdinalIgnoreCase)
                             || lf.Version.StartsWith(versionPrefix, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (targetEntries.Count > 0)
            {
                AddResolvedFolders(candidateFolders, modRoot, targetEntries);
            }
            else
            {
                var defaultEntries = entries
                    .Where(lf => lf.Version.Equals("default", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                if (defaultEntries.Count > 0)
                {
                    AddResolvedFolders(candidateFolders, modRoot, defaultEntries);
                }
                else
                {
                    var versionDir = Path.Combine(modRoot, targetVersion);
                    if (Directory.Exists(versionDir))
                        candidateFolders.Add(versionDir);
                }
            }
        }
        else
        {
            foreach (var candidate in new[] { Path.Combine(modRoot, "Common"), Path.Combine(modRoot, targetVersion), modRoot })
            {
                if (Directory.Exists(candidate))
                    candidateFolders.Add(candidate);
            }
        }

        var gameAssemblyNames = new HashSet<string>(BuildCache.TargetGameAssemblies, StringComparer.OrdinalIgnoreCase);
        var seenFolders = new HashSet<string>(StringComparer.Ordinal);
        var seenDlls = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<string>();

        foreach (var folder in candidateFolders)
        {
            if (!Directory.Exists(folder))
                continue;

            var fullFolder = Path.GetFullPath(folder);
            if (!seenFolders.Add(fullFolder))
                continue;

            var assembliesDir = Path.Combine(fullFolder, "Assemblies");
            if (!Directory.Exists(assembliesDir))
                continue;

            foreach (var dll in Directory.EnumerateFiles(assembliesDir, "*.dll", SearchOption.TopDirectoryOnly)
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var fileName = Path.GetFileName(dll);
                if (gameAssemblyNames.Contains(fileName))
                    continue;

                var fullDll = Path.GetFullPath(dll);
                if (seenDlls.Add(fullDll))
                    results.Add(fullDll);
            }
        }

        return results;
    }

    public static ModIndexSummary IndexMods(
        HostEnvironment host,
        string gameDir,
        string? projectsDir = null,
        IReadOnlyList<string>? ignoreProjects = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDir);

        var sw = Stopwatch.StartNew();
        var warnings = new List<string>();

        var seenPackageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var candidateMods = new List<(string PackageId, string Root)>();

        if (!string.IsNullOrWhiteSpace(projectsDir) && Directory.Exists(projectsDir))
        {
            var projectMods = ProjectMods.Find(projectsDir, ignoreProjects ?? []);
            foreach (var pm in projectMods.Mods)
            {
                if (pm.Mod is null)
                    continue;

                if (seenPackageIds.Add(pm.Mod.PackageId))
                    candidateMods.Add((pm.Mod.PackageId, pm.Mod.Root));
            }
        }

        var catalog = ModCatalog.Load(gameDir);
        foreach (var mod in catalog.Mods)
        {
            if (mod.Source is not (ModSource.Local or ModSource.Workshop))
                continue;

            if (seenPackageIds.Add(mod.PackageId))
                candidateMods.Add((mod.PackageId, mod.Root));
        }

        var seenAssemblyNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var discovered = new List<(string DllPath, string PackageId, string SimpleName)>();

        foreach (var (packageId, root) in candidateMods)
        {
            foreach (var dllPath in ResolveActiveAssemblyPaths(root, "1.7"))
            {
                var simpleName = Path.GetFileNameWithoutExtension(dllPath);
                if (seenAssemblyNames.TryGetValue(simpleName, out var existingPackageId))
                {
                    warnings.Add($"Duplicate mod assembly '{simpleName}' in '{packageId}' skipped (already provided by '{existingPackageId}').");
                    continue;
                }

                seenAssemblyNames[simpleName] = packageId;
                discovered.Add((dllPath, packageId, simpleName));
            }
        }

        var lockPath = BuildCache.ModsLockPath(host);
        var lockDir = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrEmpty(lockDir))
            Directory.CreateDirectory(lockDir);

        using var _ = FileLock.WaitForFile(lockPath);
        using var db = SymbolGraphSchema.Open(BuildCache.ModsSymbolsDbPath(host));
        SymbolGraphSchema.Initialize(db);

        var existing = new Dictionary<string, (string Sha256, string Path)>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = db.CreateCommand())
        {
            cmd.CommandText = "SELECT name, sha256, path FROM assemblies;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                existing[reader.GetString(0)] = (reader.GetString(1), reader.GetString(2));
            }
        }

        var removed = 0;
        foreach (var oldName in existing.Keys)
        {
            if (!seenAssemblyNames.ContainsKey(oldName))
            {
                SymbolGraphSchema.DeleteAssemblyData(db, oldName);
                removed++;
            }
        }

        var redirects = AssemblyRedirects.LoadFromGameDir(gameDir);
        var indexed = 0;
        var skipped = 0;

        foreach (var (dllPath, packageId, simpleName) in discovered)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var sha256 = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(dllPath)));
                if (existing.TryGetValue(simpleName, out var prev)
                    && string.Equals(prev.Sha256, sha256, StringComparison.OrdinalIgnoreCase)
                    && string.Equals(prev.Path, dllPath, StringComparison.Ordinal))
                {
                    skipped++;
                    continue;
                }

                var dllDir = Path.GetDirectoryName(dllPath)!;
                IlIndexer.IndexAssembly(
                    dllPath,
                    db,
                    redirects,
                    additionalSearchDirs: [gameDir, dllDir],
                    modPackageId: packageId);
                indexed++;
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
            {
                warnings.Add($"Failed to index mod assembly '{dllPath}' ({packageId}): {ex.Message}");
            }
        }

        sw.Stop();
        return new ModIndexSummary(
            ModsScanned: candidateMods.Count,
            AssembliesTotal: discovered.Count,
            AssembliesIndexed: indexed,
            AssembliesSkipped: skipped,
            AssembliesRemoved: removed,
            Seconds: sw.Elapsed.TotalSeconds,
            Warnings: warnings);
    }

    private static void AddResolvedFolders(List<string> target, string modRoot, IEnumerable<LoadFolder> entries)
    {
        foreach (var lf in entries)
        {
            var resolved = string.IsNullOrEmpty(lf.Path)
                ? modRoot
                : Path.Combine(modRoot, lf.Path.Replace('/', Path.DirectorySeparatorChar));
            target.Add(resolved);
        }
    }
}
