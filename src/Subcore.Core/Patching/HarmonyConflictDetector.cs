using System.Collections.Concurrent;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Data.Sqlite;
using Subcore.Core.Index;

namespace Subcore.Core.Patching;

public static class HarmonyConflictDetector
{
    public const int DefaultLimit = 25;
    public const int MaxLimit = 100;
    public const int MaxScanCacheEntries = 512;

    private static readonly HashSet<string> SkippedAssemblyFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "0Harmony.dll",
        "Lib.Harmony.dll",
        "Subcore.Link.dll"
    };

    private static readonly BoundedScanCache ScanCache = new(MaxScanCacheEntries);

    private sealed record InstalledAssemblyCandidate(
        string AssemblyName,
        string ModPackageId,
        string FullPath,
        string CacheKey);

    private sealed record ResolvedTarget(
        string TargetKey,
        string TargetDisplay,
        string? ResolvedMemberId,
        string? TargetAssembly);

    private sealed record TargetResolutionCacheKey(
        string TypeFullName,
        string? MethodName,
        HarmonyMethodKind MethodKind,
        string? ArgsKey);

    private sealed class ConflictBucket
    {
        public string TargetKey { get; }
        public string TargetDisplay { get; set; }
        public string? ResolvedMemberId { get; set; }
        public string? TargetAssembly { get; set; }
        public List<ConflictPatchEntry> ModPatches { get; } = [];
        public List<ConflictPatchEntry> OtherPatches { get; } = [];

        public ConflictBucket(string targetKey, string targetDisplay, string? resolvedMemberId, string? targetAssembly)
        {
            TargetKey = targetKey;
            TargetDisplay = targetDisplay;
            ResolvedMemberId = resolvedMemberId;
            TargetAssembly = targetAssembly;
        }
    }

    public static HarmonyConflictReport DetectForMod(
        SourceIndexHandle handle,
        string modRoot,
        string? gameDir = null,
        string? modPackageId = null,
        AssemblyRedirects? redirects = null,
        int limit = DefaultLimit,
        string targetVersion = "1.7")
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);

        var effectiveRedirects = redirects ?? (gameDir is not null ? AssemblyRedirects.LoadFromGameDir(gameDir) : AssemblyRedirects.Empty);
        var searchDirs = gameDir is not null && Directory.Exists(gameDir)
            ? new[] { Path.GetFullPath(gameDir) }
            : null;

        var targetAssemblyPaths = ModAssemblyIndexer.ResolveActiveAssemblyPaths(modRoot, targetVersion);
        var targetScans = HarmonyPatchReader.ReadMod(modRoot, modPackageId, effectiveRedirects, searchDirs, targetVersion);
        var effectivePackageId = modPackageId
            ?? targetScans.FirstOrDefault()?.ModPackageId
            ?? Path.GetFileName(Path.GetFullPath(modRoot));

        return DetectCore(
            handle,
            targetScans,
            targetAssemblyPaths,
            effectivePackageId,
            otherAssembliesOverride: null,
            gameDir: gameDir,
            effectiveRedirects: effectiveRedirects,
            limit: limit);
    }

    public static HarmonyConflictReport DetectForAssemblies(
        SourceIndexHandle handle,
        IReadOnlyList<string> targetAssemblyPaths,
        string targetModPackageId,
        IReadOnlyList<(string ModPackageId, string AssemblyPath)>? otherAssembliesOverride = null,
        string? gameDir = null,
        AssemblyRedirects? redirects = null,
        int limit = DefaultLimit)
    {
        ArgumentNullException.ThrowIfNull(handle);
        ArgumentNullException.ThrowIfNull(targetAssemblyPaths);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetModPackageId);

        var effectiveRedirects = redirects ?? (gameDir is not null ? AssemblyRedirects.LoadFromGameDir(gameDir) : AssemblyRedirects.Empty);
        using var symbolsConn = SymbolGraphSchema.Open(handle.SymbolsDbPath, readOnly: true);
        var assemblyPathsByName = LoadAssemblyPaths(symbolsConn);
        var searchDirs = BuildSearchDirs(gameDir, assemblyPathsByName);

        var targetScans = new List<AssemblyPatchScan>(targetAssemblyPaths.Count);
        foreach (var path in targetAssemblyPaths)
        {
            targetScans.Add(HarmonyPatchReader.ReadAssembly(path, targetModPackageId, effectiveRedirects, searchDirs));
        }

        return DetectCore(
            handle,
            targetScans,
            targetAssemblyPaths,
            targetModPackageId,
            otherAssembliesOverride,
            gameDir,
            effectiveRedirects,
            limit);
    }

    public static HarmonyConflictReport AnalyzeAll(
        SourceIndexHandle handle,
        string? gameDir = null,
        AssemblyRedirects? redirects = null,
        int limit = DefaultLimit,
        IReadOnlyList<(string ModPackageId, string AssemblyPath)>? assembliesOverride = null)
    {
        ArgumentNullException.ThrowIfNull(handle);

        var clampedLimit = Math.Clamp(limit, 1, MaxLimit);
        var effectiveRedirects = redirects ?? (gameDir is not null ? AssemblyRedirects.LoadFromGameDir(gameDir) : AssemblyRedirects.Empty);

        using var symbolsConn = SymbolGraphSchema.Open(handle.SymbolsDbPath, readOnly: true);
        var assemblyPathsByName = LoadAssemblyPaths(symbolsConn);
        var searchDirs = BuildSearchDirs(gameDir, assemblyPathsByName);

        var warnings = new List<string>();
        var candidates = DiscoverInstalledAssemblies(handle, assembliesOverride, warnings);
        var scans = ScanAssembliesParallel(candidates, effectiveRedirects, searchDirs, warnings);

        var installedModsScanned = candidates
            .Select(c => c.ModPackageId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        var buckets = new Dictionary<string, ConflictBucket>(StringComparer.OrdinalIgnoreCase);
        using var targetCache = new TargetAssemblyCache(effectiveRedirects, searchDirs);
        var resolutionCache = new Dictionary<TargetResolutionCacheKey, ResolvedTarget>();

        foreach (var scan in scans)
        {
            foreach (var patch in scan.Patches)
            {
                AddPatchToBuckets(
                    patch,
                    isTargetMod: false,
                    symbolsConn,
                    assemblyPathsByName,
                    targetCache,
                    resolutionCache,
                    buckets);
            }
        }

        var allItems = new List<HotPatchedMethodItem>(buckets.Count);
        foreach (var bucket in buckets.Values)
        {
            var patches = bucket.OtherPatches;
            if (patches.Count == 0)
                continue;

            var modCount = patches
                .Select(p => p.ModPackageId)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Count();
            var skippingPrefixCount = patches.Count(p =>
                p.Kind is HarmonyPatchKind.Prefix or HarmonyPatchKind.InnerPrefix
                && p.CanPrefixSkipOriginal == true);
            var transpilerCount = patches.Count(p => p.Kind == HarmonyPatchKind.Transpiler);

            var risks = EvaluateAllModeRisks(bucket.TargetDisplay, patches, modCount, skippingPrefixCount, transpilerCount);

            allItems.Add(new HotPatchedMethodItem(
                TargetKey: bucket.TargetKey,
                TargetDisplay: bucket.TargetDisplay,
                ResolvedMemberId: bucket.ResolvedMemberId,
                TargetAssembly: bucket.TargetAssembly,
                ModCount: modCount,
                PatchCount: patches.Count,
                SkippingPrefixCount: skippingPrefixCount,
                TranspilerCount: transpilerCount,
                Patches: patches,
                Risks: risks));
        }

        allItems.Sort(CompareHotItems);

        var totalCount = allItems.Count;
        var highRiskCount = allItems.Count(item => item.Risks.Any(r => r.Severity == "high"));
        var capped = allItems.Take(clampedLimit).ToList();
        var leftOut = Math.Max(0, totalCount - capped.Count);
        var hint = leftOut > 0 ? $"Increase limit (max {MaxLimit}) to see more." : null;

        return new HarmonyConflictReport(
            Ok: true,
            BuildKey: handle.BuildKey,
            AllMode: true,
            TargetMod: null,
            InstalledModsScanned: installedModsScanned,
            InstalledAssembliesScanned: candidates.Count,
            TargetModPatchCount: 0,
            ConflictingMethodCount: totalCount,
            HighRiskCount: highRiskCount,
            LeftOut: leftOut,
            Conflicts: [],
            HotMethods: capped,
            Warnings: warnings,
            Hint: hint,
            Error: null);
    }

    public static string FormatReport(HarmonyConflictReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(report.Error))
        {
            sb.AppendLine($"Error: {report.Error}");
            return sb.ToString().TrimEnd();
        }

        if (report.AllMode)
        {
            sb.AppendLine($"Most-patched methods across {report.InstalledModsScanned} installed mod(s): {report.ConflictingMethodCount} method(s), {report.HighRiskCount} high-risk.");
            foreach (var item in report.HotMethods)
            {
                var riskTag = FormatRiskTag(item.Risks);
                sb.AppendLine(riskTag is not null
                    ? $"{item.TargetDisplay} ({item.ModCount} mod(s), {item.PatchCount} patch(es)) {riskTag}"
                    : $"{item.TargetDisplay} ({item.ModCount} mod(s), {item.PatchCount} patch(es))");

                foreach (var p in item.Patches)
                {
                    sb.AppendLine($"  [{p.ModPackageId}]: {FormatPatchEntry(p)}");
                }
            }
        }
        else
        {
            sb.AppendLine($"Harmony conflicts for {report.TargetMod}: {report.ConflictingMethodCount} shared method(s), {report.HighRiskCount} high-risk (scanned {report.InstalledModsScanned} installed mod(s)).");
            foreach (var item in report.Conflicts)
            {
                var riskTag = FormatRiskTag(item.Risks);
                sb.AppendLine(riskTag is not null
                    ? $"{item.TargetDisplay} {riskTag}"
                    : item.TargetDisplay);

                foreach (var p in item.ModPatches)
                {
                    sb.AppendLine($"  yours: {FormatPatchEntry(p)}");
                }

                foreach (var p in item.OtherPatches)
                {
                    sb.AppendLine($"  other [{p.ModPackageId}]: {FormatPatchEntry(p)}");
                }
            }
        }

        foreach (var warn in report.Warnings)
        {
            sb.AppendLine($"warning: {warn}");
        }

        if (report.LeftOut > 0)
        {
            sb.AppendLine(report.Hint is not null
                ? $"... {report.LeftOut} more method(s) omitted. {report.Hint}"
                : $"... {report.LeftOut} more method(s) omitted.");
        }

        return sb.ToString().TrimEnd();
    }

    private static HarmonyConflictReport DetectCore(
        SourceIndexHandle handle,
        IReadOnlyList<AssemblyPatchScan> targetScans,
        IReadOnlyList<string> targetAssemblyPaths,
        string targetModPackageId,
        IReadOnlyList<(string ModPackageId, string AssemblyPath)>? otherAssembliesOverride,
        string? gameDir,
        AssemblyRedirects effectiveRedirects,
        int limit)
    {
        var clampedLimit = Math.Clamp(limit, 1, MaxLimit);

        using var symbolsConn = SymbolGraphSchema.Open(handle.SymbolsDbPath, readOnly: true);
        var assemblyPathsByName = LoadAssemblyPaths(symbolsConn);
        var searchDirs = BuildSearchDirs(gameDir, assemblyPathsByName);

        var warnings = new List<string>();
        foreach (var scan in targetScans)
        {
            warnings.AddRange(scan.Warnings);
        }

        var targetPathSet = new HashSet<string>(
            targetAssemblyPaths.Select(Path.GetFullPath),
            StringComparer.OrdinalIgnoreCase);

        var allCandidates = DiscoverInstalledAssemblies(handle, otherAssembliesOverride, warnings);
        var otherCandidates = allCandidates
            .Where(c => !targetPathSet.Contains(c.FullPath)
                        && !string.Equals(c.ModPackageId, targetModPackageId, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var otherScans = ScanAssembliesParallel(otherCandidates, effectiveRedirects, searchDirs, warnings);

        var installedModsScanned = otherCandidates
            .Select(c => c.ModPackageId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count();

        var buckets = new Dictionary<string, ConflictBucket>(StringComparer.OrdinalIgnoreCase);
        using var targetCache = new TargetAssemblyCache(effectiveRedirects, searchDirs);
        var resolutionCache = new Dictionary<TargetResolutionCacheKey, ResolvedTarget>();

        var targetModPatchCount = 0;
        foreach (var scan in targetScans)
        {
            targetModPatchCount += scan.Patches.Count;
            foreach (var patch in scan.Patches)
            {
                AddPatchToBuckets(
                    patch,
                    isTargetMod: true,
                    symbolsConn,
                    assemblyPathsByName,
                    targetCache,
                    resolutionCache,
                    buckets);
            }
        }

        foreach (var scan in otherScans)
        {
            foreach (var patch in scan.Patches)
            {
                AddPatchToBuckets(
                    patch,
                    isTargetMod: false,
                    symbolsConn,
                    assemblyPathsByName,
                    targetCache,
                    resolutionCache,
                    buckets);
            }
        }

        var conflicts = new List<MethodConflictItem>();
        foreach (var bucket in buckets.Values)
        {
            if (bucket.ModPatches.Count == 0 || bucket.OtherPatches.Count == 0)
                continue;

            var risks = EvaluateSingleModRisks(bucket.TargetDisplay, bucket.ModPatches, bucket.OtherPatches);
            conflicts.Add(new MethodConflictItem(
                TargetKey: bucket.TargetKey,
                TargetDisplay: bucket.TargetDisplay,
                ResolvedMemberId: bucket.ResolvedMemberId,
                TargetAssembly: bucket.TargetAssembly,
                ModPatches: bucket.ModPatches,
                OtherPatches: bucket.OtherPatches,
                Risks: risks));
        }

        conflicts.Sort(CompareConflictItems);

        var totalConflicts = conflicts.Count;
        var highRiskCount = conflicts.Count(c => c.Risks.Any(r => r.Severity == "high"));
        var capped = conflicts.Take(clampedLimit).ToList();
        var leftOut = Math.Max(0, totalConflicts - capped.Count);
        var hint = leftOut > 0 ? $"Increase limit (max {MaxLimit}) to see more." : null;

        return new HarmonyConflictReport(
            Ok: true,
            BuildKey: handle.BuildKey,
            AllMode: false,
            TargetMod: targetModPackageId,
            InstalledModsScanned: installedModsScanned,
            InstalledAssembliesScanned: otherCandidates.Count,
            TargetModPatchCount: targetModPatchCount,
            ConflictingMethodCount: totalConflicts,
            HighRiskCount: highRiskCount,
            LeftOut: leftOut,
            Conflicts: capped,
            HotMethods: [],
            Warnings: warnings,
            Hint: hint,
            Error: null);
    }

    private static List<InstalledAssemblyCandidate> DiscoverInstalledAssemblies(
        SourceIndexHandle handle,
        IReadOnlyList<(string ModPackageId, string AssemblyPath)>? overrideAssemblies,
        List<string> warnings)
    {
        var results = new List<InstalledAssemblyCandidate>();

        if (overrideAssemblies is not null)
        {
            foreach (var (packageId, rawPath) in overrideAssemblies)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                    continue;

                var fullPath = Path.GetFullPath(rawPath);
                var fileName = Path.GetFileName(fullPath);
                if (SkippedAssemblyFileNames.Contains(fileName))
                    continue;

                var cacheKey = ComputeFileCacheKey(fullPath);
                results.Add(new InstalledAssemblyCandidate(
                    Path.GetFileNameWithoutExtension(fullPath),
                    string.IsNullOrWhiteSpace(packageId) ? Path.GetFileNameWithoutExtension(fullPath) : packageId,
                    fullPath,
                    cacheKey));
            }

            return results;
        }

        if (string.IsNullOrWhiteSpace(handle.ModsSymbolsDbPath) || !File.Exists(handle.ModsSymbolsDbPath))
        {
            warnings.Add("No indexed mod assemblies found in mods-symbols.db; run 'subcore index --mods' or check Mods directory.");
            return results;
        }

        using var modsConn = SymbolGraphSchema.Open(handle.ModsSymbolsDbPath, readOnly: true);

        var harmonyAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = modsConn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT DISTINCT assembly FROM types WHERE id IN (SELECT target_id FROM attributes WHERE attribute_type_id LIKE '%Harmony%')
                UNION
                SELECT DISTINCT assembly FROM members WHERE id IN (SELECT target_id FROM attributes WHERE attribute_type_id LIKE '%Harmony%')
                UNION
                SELECT DISTINCT m.assembly FROM members m JOIN edges e ON e.source_id = m.id WHERE e.target_id LIKE '%HarmonyLib%';
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                harmonyAssemblies.Add(reader.GetString(0));
            }
        }

        var assembliesWithMetadata = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var cmd = modsConn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT DISTINCT assembly FROM types t WHERE EXISTS (SELECT 1 FROM attributes a WHERE a.target_id = t.id)
                UNION
                SELECT DISTINCT assembly FROM members m WHERE EXISTS (SELECT 1 FROM attributes a WHERE a.target_id = m.id)
                UNION
                SELECT DISTINCT assembly FROM members m WHERE EXISTS (SELECT 1 FROM edges e WHERE e.source_id = m.id);
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                assembliesWithMetadata.Add(reader.GetString(0));
            }
        }

        using var asmCmd = modsConn.CreateCommand();
        asmCmd.CommandText = "SELECT name, sha256, path, mod_package_id FROM assemblies WHERE path IS NOT NULL;";
        using var asmReader = asmCmd.ExecuteReader();
        while (asmReader.Read())
        {
            var name = asmReader.GetString(0);
            var sha256 = asmReader.IsDBNull(1) ? string.Empty : asmReader.GetString(1);
            var path = asmReader.GetString(2);
            var modPkg = asmReader.IsDBNull(3) ? null : asmReader.GetString(3);

            if (string.IsNullOrWhiteSpace(path))
                continue;

            var fullPath = Path.GetFullPath(path);
            var fileName = Path.GetFileName(fullPath);
            if (SkippedAssemblyFileNames.Contains(fileName))
                continue;

            if (assembliesWithMetadata.Contains(name) && !harmonyAssemblies.Contains(name))
                continue;

            var cacheKey = !string.IsNullOrWhiteSpace(sha256) ? sha256 : ComputeFileCacheKey(fullPath);
            results.Add(new InstalledAssemblyCandidate(
                name,
                string.IsNullOrWhiteSpace(modPkg) ? name : modPkg,
                fullPath,
                cacheKey));
        }

        return results;
    }

    private static List<AssemblyPatchScan> ScanAssembliesParallel(
        List<InstalledAssemblyCandidate> candidates,
        AssemblyRedirects redirects,
        List<string> searchDirs,
        List<string> warnings)
    {
        var scans = new ConcurrentBag<AssemblyPatchScan>();
        var scanWarnings = new ConcurrentBag<string>();
        var uncached = new List<InstalledAssemblyCandidate>();

        foreach (var candidate in candidates)
        {
            if (ScanCache.TryGet(candidate.FullPath, candidate.CacheKey, out var cached))
            {
                scans.Add(cached!);
            }
            else
            {
                uncached.Add(candidate);
            }
        }

        if (uncached.Count > 0)
        {
            var options = new ParallelOptions
            {
                MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount, 1, 8)
            };

            Parallel.ForEach(uncached, options, candidate =>
            {
                try
                {
                    var asmDir = Path.GetDirectoryName(candidate.FullPath);
                    IReadOnlyList<string> dirs = !string.IsNullOrWhiteSpace(asmDir)
                        ? [.. searchDirs, asmDir]
                        : searchDirs;

                    var scan = HarmonyPatchReader.ReadAssembly(
                        candidate.FullPath,
                        candidate.ModPackageId,
                        redirects,
                        dirs);

                    ScanCache.Set(candidate.FullPath, candidate.CacheKey, scan);
                    scans.Add(scan);
                    foreach (var w in scan.Warnings)
                    {
                        scanWarnings.Add(w);
                    }
                }
                catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
                {
                    scanWarnings.Add($"Skipped unreadable assembly '{candidate.FullPath}' ({candidate.ModPackageId}): {ex.Message}");
                }
            });
        }

        warnings.AddRange(scanWarnings);
        return scans.ToList();
    }

    private static string ComputeFileCacheKey(string fullPath)
    {
        try
        {
            var info = new FileInfo(fullPath);
            if (info.Exists)
                return $"{info.LastWriteTimeUtc.Ticks}:{info.Length}";
        }
        catch
        {
            // Ignore metadata errors; ReadAssembly will surface IO errors if unreadable.
        }

        return "missing";
    }

    private static void AddPatchToBuckets(
        DiscoveredHarmonyPatch patch,
        bool isTargetMod,
        SqliteConnection symbolsConn,
        Dictionary<string, string> assemblyPathsByName,
        TargetAssemblyCache targetCache,
        Dictionary<TargetResolutionCacheKey, ResolvedTarget> resolutionCache,
        Dictionary<string, ConflictBucket> buckets)
    {
        if (patch.HasDynamicTargetMethod &&
            (patch.TargetTypeFullName is null ||
             (patch.TargetMethodName is null &&
              patch.TargetMethodKind is HarmonyMethodKind.Normal or HarmonyMethodKind.Getter or HarmonyMethodKind.Setter or HarmonyMethodKind.Enumerator or HarmonyMethodKind.Async)))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(patch.TargetTypeFullName))
            return;

        var lookupName = ResolveTargetMemberName(patch);
        if (string.IsNullOrWhiteSpace(lookupName))
            return;

        var resolved = ResolveTarget(
            patch,
            lookupName,
            symbolsConn,
            assemblyPathsByName,
            targetCache,
            resolutionCache);

        var outerEntry = CreatePatchEntry(patch, isInfixInnerTarget: false);
        AddToBucket(buckets, resolved.TargetKey, resolved.TargetDisplay, resolved.ResolvedMemberId, resolved.TargetAssembly, outerEntry, isTargetMod);

        if (patch.Kind is HarmonyPatchKind.InnerPrefix or HarmonyPatchKind.InnerPostfix or HarmonyPatchKind.InnerFinalizer
            && !string.IsNullOrWhiteSpace(patch.InfixTargetDescription))
        {
            var infixDesc = patch.InfixTargetDescription.Trim();
            var infixKey = $"infix:{infixDesc}";
            var infixDisplay = $"{resolved.TargetDisplay} [infix: {infixDesc}]";
            var infixEntry = CreatePatchEntry(patch, isInfixInnerTarget: true);
            AddToBucket(buckets, infixKey, infixDisplay, resolved.ResolvedMemberId, resolved.TargetAssembly, infixEntry, isTargetMod);
        }
    }

    private static void AddToBucket(
        Dictionary<string, ConflictBucket> buckets,
        string targetKey,
        string targetDisplay,
        string? resolvedMemberId,
        string? targetAssembly,
        ConflictPatchEntry entry,
        bool isTargetMod)
    {
        if (!buckets.TryGetValue(targetKey, out var bucket))
        {
            bucket = new ConflictBucket(targetKey, targetDisplay, resolvedMemberId, targetAssembly);
            buckets[targetKey] = bucket;
        }

        if (isTargetMod)
            bucket.ModPatches.Add(entry);
        else
            bucket.OtherPatches.Add(entry);
    }

    private static ConflictPatchEntry CreatePatchEntry(DiscoveredHarmonyPatch patch, bool isInfixInnerTarget) =>
        new(
            ModPackageId: patch.ModPackageId,
            AssemblyName: patch.AssemblyName,
            PatchClassFullName: patch.PatchClassFullName,
            PatchMethodName: patch.PatchMethodName,
            Kind: patch.Kind,
            Priority: patch.Priority,
            Before: patch.Before,
            After: patch.After,
            CanPrefixSkipOriginal: patch.CanPrefixSkipOriginal,
            IsUncheckedReferenceBinding: patch.IsUncheckedReferenceBinding,
            IsInfixInnerTarget: isInfixInnerTarget,
            InfixTargetDescription: patch.InfixTargetDescription);

    private static ResolvedTarget ResolveTarget(
        DiscoveredHarmonyPatch patch,
        string lookupName,
        SqliteConnection symbolsConn,
        Dictionary<string, string> assemblyPathsByName,
        TargetAssemblyCache targetCache,
        Dictionary<TargetResolutionCacheKey, ResolvedTarget> cache)
    {
        var argsKey = patch.TargetArgumentTypes is not null
            ? string.Join(",", patch.TargetArgumentTypes.Select(NormalizeTypeName))
            : null;
        var cacheKey = new TargetResolutionCacheKey(patch.TargetTypeFullName!, lookupName, patch.TargetMethodKind, argsKey);
        if (cache.TryGetValue(cacheKey, out var cached))
            return cached;

        ResolvedTarget result;
        var typeInfo = ResolveType(symbolsConn, patch.TargetTypeFullName!);
        if (typeInfo is not null)
        {
            var candidates = QueryCandidateMembers(symbolsConn, typeInfo.Id, lookupName, patch.TargetMethodKind);
            if (candidates.Count == 1)
            {
                var c = candidates[0];
                var qualifiedSignature = QualifyTargetSignature(typeInfo.FullName, c.Signature);
                result = new ResolvedTarget(c.Id, qualifiedSignature, c.Id, c.Assembly);
                cache[cacheKey] = result;
                return result;
            }

            if (candidates.Count > 1 && patch.TargetArgumentTypes is not null)
            {
                assemblyPathsByName.TryGetValue(typeInfo.Assembly, out var targetAsmPath);
                var loadedAsm = targetCache.GetOrOpen(targetAsmPath);
                if (loadedAsm is not null)
                {
                    var matched = new List<MemberRowInfo>();
                    foreach (var c in candidates)
                    {
                        var m = TryResolveMethod(loadedAsm.Value.Ts, c.MetadataToken);
                        if (m is not null && MatchesArgumentTypes(m, patch.TargetArgumentTypes))
                            matched.Add(c);
                    }

                    if (matched.Count == 1)
                    {
                        var c = matched[0];
                        var qualifiedSignature = QualifyTargetSignature(typeInfo.FullName, c.Signature);
                        result = new ResolvedTarget(c.Id, qualifiedSignature, c.Id, c.Assembly);
                        cache[cacheKey] = result;
                        return result;
                    }
                }
            }
        }

        var normalizedType = patch.TargetTypeFullName!.Trim().Replace('+', '.').Replace('/', '.');
        var fallbackKey = $"{normalizedType}.{lookupName}";
        result = new ResolvedTarget(fallbackKey, fallbackKey, null, typeInfo?.Assembly);
        cache[cacheKey] = result;
        return result;
    }

    private static List<ConflictRisk> EvaluateSingleModRisks(
        string targetDisplay,
        IReadOnlyList<ConflictPatchEntry> modPatches,
        IReadOnlyList<ConflictPatchEntry> otherPatches)
    {
        var risks = new List<ConflictRisk>();

        var modTranspilers = modPatches.Count(p => p.Kind == HarmonyPatchKind.Transpiler);
        var otherTranspilers = otherPatches.Where(p => p.Kind == HarmonyPatchKind.Transpiler).ToList();
        if (modTranspilers >= 1 && otherTranspilers.Count >= 1)
        {
            var otherMods = string.Join(", ", otherTranspilers.Select(p => p.ModPackageId).Distinct(StringComparer.OrdinalIgnoreCase));
            risks.Add(new ConflictRisk(
                ConflictRiskKinds.MultipleTranspilers,
                "high",
                $"Multiple transpilers on same method: your mod and {otherMods} both transpile {targetDisplay}."));
        }
        else if (otherTranspilers.Count >= 2)
        {
            var otherMods = string.Join(", ", otherTranspilers.Select(p => p.ModPackageId).Distinct(StringComparer.OrdinalIgnoreCase));
            risks.Add(new ConflictRisk(
                ConflictRiskKinds.MultipleTranspilers,
                "high",
                $"{otherTranspilers.Count} other mods transpile {targetDisplay} ({otherMods}); verify patch ordering."));
        }

        foreach (var p in otherPatches)
        {
            if (p.Kind is HarmonyPatchKind.Prefix or HarmonyPatchKind.InnerPrefix && p.CanPrefixSkipOriginal == true)
            {
                risks.Add(new ConflictRisk(
                    ConflictRiskKinds.SkippingPrefix,
                    "high",
                    $"Skipping bool prefix from {p.ModPackageId} ({p.PatchClassFullName}.{p.PatchMethodName}) can return false and skip the original (and downstream prefixes/postfixes)."));
            }
        }

        if (modPatches.Any(p => p.Kind is HarmonyPatchKind.Prefix or HarmonyPatchKind.InnerPrefix && p.CanPrefixSkipOriginal == true))
        {
            var otherMods = string.Join(", ", otherPatches.Select(p => p.ModPackageId).Distinct(StringComparer.OrdinalIgnoreCase));
            risks.Add(new ConflictRisk(
                ConflictRiskKinds.SkippingPrefix,
                "high",
                $"Your skipping bool prefix can skip original execution for {otherMods}."));
        }

        foreach (var modId in modPatches.Concat(otherPatches)
                     .Where(p => p.IsUncheckedReferenceBinding)
                     .Select(p => p.ModPackageId)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            risks.Add(new ConflictRisk(
                ConflictRiskKinds.UncheckedReferenceBinding,
                "medium",
                $"Mod {modId} uses [HarmonyUncheckedReferenceBinding] on {targetDisplay}, disabling Harmony 3.0 type checks."));
        }

        return risks;
    }

    private static List<ConflictRisk> EvaluateAllModeRisks(
        string targetDisplay,
        IReadOnlyList<ConflictPatchEntry> patches,
        int distinctModCount,
        int skippingPrefixCount,
        int transpilerCount)
    {
        var risks = new List<ConflictRisk>();

        if (transpilerCount >= 2)
        {
            risks.Add(new ConflictRisk(
                ConflictRiskKinds.MultipleTranspilers,
                "high",
                $"Multiple transpilers ({transpilerCount}) on {targetDisplay}."));
        }

        if (skippingPrefixCount >= 1 && distinctModCount >= 2)
        {
            risks.Add(new ConflictRisk(
                ConflictRiskKinds.SkippingPrefix,
                "high",
                $"{skippingPrefixCount} skipping bool prefix(es) on {targetDisplay} across {distinctModCount} mods can skip original execution."));
        }

        foreach (var modId in patches
                     .Where(p => p.IsUncheckedReferenceBinding)
                     .Select(p => p.ModPackageId)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            risks.Add(new ConflictRisk(
                ConflictRiskKinds.UncheckedReferenceBinding,
                "medium",
                $"Mod {modId} uses [HarmonyUncheckedReferenceBinding] on {targetDisplay}, disabling Harmony 3.0 type checks."));
        }

        return risks;
    }

    private static int CompareConflictItems(MethodConflictItem a, MethodConflictItem b)
    {
        var sevCmp = MaxSeverityRank(a.Risks).CompareTo(MaxSeverityRank(b.Risks));
        if (sevCmp != 0)
            return sevCmp;

        var otherCmp = b.OtherPatches.Count.CompareTo(a.OtherPatches.Count);
        if (otherCmp != 0)
            return otherCmp;

        return StringComparer.OrdinalIgnoreCase.Compare(a.TargetDisplay, b.TargetDisplay);
    }

    private static int CompareHotItems(HotPatchedMethodItem a, HotPatchedMethodItem b)
    {
        var modCmp = b.ModCount.CompareTo(a.ModCount);
        if (modCmp != 0)
            return modCmp;

        var sevCmp = MaxSeverityRank(a.Risks).CompareTo(MaxSeverityRank(b.Risks));
        if (sevCmp != 0)
            return sevCmp;

        var patchCmp = b.PatchCount.CompareTo(a.PatchCount);
        if (patchCmp != 0)
            return patchCmp;

        return StringComparer.OrdinalIgnoreCase.Compare(a.TargetDisplay, b.TargetDisplay);
    }

    private static int MaxSeverityRank(IReadOnlyList<ConflictRisk> risks)
    {
        var rank = 2;
        foreach (var r in risks)
        {
            if (r.Severity == "high")
                return 0;
            if (r.Severity == "medium")
                rank = 1;
        }

        return rank;
    }

    private static string? FormatRiskTag(IReadOnlyList<ConflictRisk> risks)
    {
        if (risks.Count == 0)
            return null;

        var hasHigh = risks.Any(r => r.Severity == "high");
        var kinds = string.Join(", ", risks.Select(r => r.Kind).Distinct(StringComparer.Ordinal));
        return hasHigh ? $"[HIGH RISK: {kinds}]" : $"[RISK: {kinds}]";
    }

    private static string FormatPatchEntry(ConflictPatchEntry p)
    {
        var before = p.Before.Count > 0 ? $", before=[{string.Join(", ", p.Before)}]" : string.Empty;
        var after = p.After.Count > 0 ? $", after=[{string.Join(", ", p.After)}]" : string.Empty;
        var skip = p.CanPrefixSkipOriginal == true ? " [can skip original]" : string.Empty;
        var uncheckedTag = p.IsUncheckedReferenceBinding ? " [unchecked]" : string.Empty;
        return $"{p.Kind} {p.PatchClassFullName}.{p.PatchMethodName} (priority={p.Priority}{before}{after}){skip}{uncheckedTag}";
    }

    private static List<string> BuildSearchDirs(string? gameDir, Dictionary<string, string> assemblyPathsByName)
    {
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
            dirs.Add(Path.GetFullPath(gameDir));

        foreach (var path in assemblyPathsByName.Values)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir) && !dirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                dirs.Add(dir);
        }

        return dirs;
    }

    private static Dictionary<string, string> LoadAssemblyPaths(SqliteConnection conn)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name, path FROM assemblies;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            map[reader.GetString(0)] = reader.GetString(1);
        }

        return map;
    }

    private static string QualifyTargetSignature(string typeFullName, string signature)
    {
        if (string.IsNullOrWhiteSpace(typeFullName) || signature.StartsWith(typeFullName + ".", StringComparison.Ordinal))
            return signature;

        return $"{typeFullName}.{signature}";
    }

    private sealed record TypeRowInfo(string Id, string Assembly, string FullName);

    private sealed record MemberRowInfo(string Id, string Assembly, string Signature, int MetadataToken);

    private static TypeRowInfo? ResolveType(SqliteConnection conn, string rawFullName)
    {
        var normalizedDot = rawFullName.Trim().Replace('+', '.').Replace('/', '.');
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, assembly, full_name
            FROM types
            WHERE full_name = $exact OR full_name = $dot
            ORDER BY CASE WHEN assembly = 'Assembly-CSharp' THEN 0 ELSE 1 END, id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$exact", rawFullName.Trim());
        cmd.Parameters.AddWithValue("$dot", normalizedDot);

        using var reader = cmd.ExecuteReader();
        return reader.Read() ? new TypeRowInfo(reader.GetString(0), reader.GetString(1), reader.GetString(2)) : null;
    }

    private static string? ResolveTargetMemberName(DiscoveredHarmonyPatch patch) =>
        patch.TargetMethodKind switch
        {
            HarmonyMethodKind.Getter => patch.TargetMethodName is not null ? "get_" + patch.TargetMethodName : null,
            HarmonyMethodKind.Setter => patch.TargetMethodName is not null ? "set_" + patch.TargetMethodName : null,
            HarmonyMethodKind.Constructor => ".ctor",
            HarmonyMethodKind.StaticConstructor => ".cctor",
            _ => patch.TargetMethodName
        };

    private static List<MemberRowInfo> QueryCandidateMembers(
        SqliteConnection conn,
        string typeId,
        string memberName,
        HarmonyMethodKind methodKind)
    {
        var results = new List<MemberRowInfo>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, assembly, signature, metadata_token
            FROM members
            WHERE type_id = $typeId
              AND name = $name
              AND ($isCtor = 1 OR kind = 'method');
            """;
        cmd.Parameters.AddWithValue("$typeId", typeId);
        cmd.Parameters.AddWithValue("$name", memberName);
        cmd.Parameters.AddWithValue("$isCtor", methodKind is HarmonyMethodKind.Constructor or HarmonyMethodKind.StaticConstructor ? 1 : 0);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new MemberRowInfo(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3)));
        }

        return results;
    }

    private static IMethod? TryResolveMethod(DecompilerTypeSystem ts, int metadataToken)
    {
        try
        {
            var handle = MetadataTokens.MethodDefinitionHandle(metadataToken);
            return ts.MainModule.ResolveEntity(handle) as IMethod;
        }
        catch
        {
            return null;
        }
    }

    private static bool MatchesArgumentTypes(IMethod method, IReadOnlyList<string> expectedArgs)
    {
        if (method.Parameters.Count != expectedArgs.Count)
            return false;

        for (var i = 0; i < expectedArgs.Count; i++)
        {
            var actual = NormalizeTypeName(HarmonyPatchReader.FormatTypeName(method.Parameters[i].Type));
            var expected = NormalizeTypeName(expectedArgs[i]);
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    private static string NormalizeTypeName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var s = raw.Trim().Replace('+', '.').Replace('/', '.').Replace('@', '&');
        if (s.StartsWith("global::", StringComparison.Ordinal))
            s = s[8..];

        var suffix = string.Empty;
        while (s.EndsWith('&') || s.EndsWith('*') || s.EndsWith("[]", StringComparison.Ordinal))
        {
            if (s.EndsWith("[]", StringComparison.Ordinal))
            {
                suffix = "[]" + suffix;
                s = s[..^2];
            }
            else
            {
                suffix = s[^1] + suffix;
                s = s[..^1];
            }
        }

        if (s.EndsWith('?') && !s.Contains('<'))
        {
            s = $"System.Nullable<{NormalizeTypeName(s[..^1])}>";
        }

        var ltIdx = s.IndexOf('<');
        if (ltIdx > 0 && s.EndsWith('>'))
        {
            var outer = s[..ltIdx];
            var inner = s[(ltIdx + 1)..^1];
            var parts = SplitTopLevelGenericArgs(inner).Select(NormalizeTypeName);
            return $"{MapBuiltinAlias(outer)}<{string.Join(", ", parts)}>{suffix}";
        }

        return MapBuiltinAlias(s) + suffix;
    }

    private static string MapBuiltinAlias(string s) =>
        s switch
        {
            "int" => "System.Int32",
            "uint" => "System.UInt32",
            "long" => "System.Int64",
            "ulong" => "System.UInt64",
            "short" => "System.Int16",
            "ushort" => "System.UInt16",
            "byte" => "System.Byte",
            "sbyte" => "System.SByte",
            "bool" => "System.Boolean",
            "float" => "System.Single",
            "double" => "System.Double",
            "decimal" => "System.Decimal",
            "char" => "System.Char",
            "string" => "System.String",
            "object" => "System.Object",
            "void" => "System.Void",
            _ => s
        };

    private static IEnumerable<string> SplitTopLevelGenericArgs(string inner)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];
            if (c == '<')
                depth++;
            else if (c == '>')
                depth--;
            else if (c == ',' && depth == 0)
            {
                yield return inner[start..i].Trim();
                start = i + 1;
            }
        }

        if (start <= inner.Length)
            yield return inner[start..].Trim();
    }

    private sealed class BoundedScanCache
    {
        private readonly record struct Entry(string FullPath, string CacheKey, AssemblyPatchScan Scan);

        private readonly int _maxEntries;
        private readonly Lock _lock = new();
        private readonly Dictionary<string, LinkedListNode<Entry>> _entries = new(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        private readonly LinkedList<Entry> _lru = new();

        public BoundedScanCache(int maxEntries)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxEntries);
            _maxEntries = maxEntries;
        }

        public int Count
        {
            get
            {
                lock (_lock)
                    return _entries.Count;
            }
        }

        public bool TryGet(string fullPath, string cacheKey, out AssemblyPatchScan? scan)
        {
            lock (_lock)
            {
                if (_entries.TryGetValue(fullPath, out var node))
                {
                    if (string.Equals(node.Value.CacheKey, cacheKey, StringComparison.Ordinal))
                    {
                        if (node != _lru.First)
                        {
                            _lru.Remove(node);
                            _lru.AddFirst(node);
                        }

                        scan = node.Value.Scan;
                        return true;
                    }

                    // Drop stale entry for this FullPath when the assembly's cache key changed.
                    _lru.Remove(node);
                    _entries.Remove(fullPath);
                }

                scan = null;
                return false;
            }
        }

        public void Set(string fullPath, string cacheKey, AssemblyPatchScan scan)
        {
            lock (_lock)
            {
                if (_entries.TryGetValue(fullPath, out var existing))
                {
                    existing.Value = new Entry(fullPath, cacheKey, scan);
                    if (existing != _lru.First)
                    {
                        _lru.Remove(existing);
                        _lru.AddFirst(existing);
                    }

                    return;
                }

                while (_entries.Count >= _maxEntries && _lru.Last is { } oldest)
                {
                    _lru.RemoveLast();
                    _entries.Remove(oldest.Value.FullPath);
                }

                var node = new LinkedListNode<Entry>(new Entry(fullPath, cacheKey, scan));
                _lru.AddFirst(node);
                _entries[fullPath] = node;
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _entries.Clear();
                _lru.Clear();
            }
        }
    }
}
