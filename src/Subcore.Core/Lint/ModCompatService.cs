using Subcore.Core.Defs;
using Subcore.Core.Index;
using Subcore.Core.Patching;

namespace Subcore.Core.Lint;

public static class ModCompatService
{
    public const string CorePackageId = "ludeon.rimworld";
    public const string RoyaltyPackageId = "ludeon.rimworld.royalty";
    public const string IdeologyPackageId = "ludeon.rimworld.ideology";
    public const string BiotechPackageId = "ludeon.rimworld.biotech";
    public const string AnomalyPackageId = "ludeon.rimworld.anomaly";
    public const string OdysseyPackageId = "ludeon.rimworld.odyssey";
    public const string HarmonyPackageId = "brrainz.harmony";

    public const string ProfileCoreOnly = "core-only";
    public const string ProfileAllDlc = "all-dlc";
    public const string ProfileHarmony = "harmony";

    private static readonly string[] BuiltInProfileOrder = [ProfileCoreOnly, ProfileAllDlc, ProfileHarmony];

    private static readonly IReadOnlyDictionary<string, IReadOnlyList<string>> BuiltInPresets =
        new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            [ProfileCoreOnly] = [CorePackageId],
            [ProfileAllDlc] =
            [
                CorePackageId,
                RoyaltyPackageId,
                IdeologyPackageId,
                BiotechPackageId,
                AnomalyPackageId,
                OdysseyPackageId,
            ],
            [ProfileHarmony] =
            [
                CorePackageId,
                RoyaltyPackageId,
                IdeologyPackageId,
                BiotechPackageId,
                AnomalyPackageId,
                OdysseyPackageId,
                HarmonyPackageId,
            ],
        };

    private static readonly IReadOnlyDictionary<string, string> KnownModNames =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [CorePackageId] = "Core",
            [RoyaltyPackageId] = "Royalty",
            [IdeologyPackageId] = "Ideology",
            [BiotechPackageId] = "Biotech",
            [AnomalyPackageId] = "Anomaly",
            [OdysseyPackageId] = "Odyssey",
            [HarmonyPackageId] = "Harmony",
        };

    public static IReadOnlyList<CompatProfileSpec> ResolveProfiles(
        string targetPackageId,
        ModCompatOptions? options = null)
    {
        options ??= new ModCompatOptions();

        var available = new Dictionary<string, (string CanonicalName, IReadOnlyList<string> Mods, bool IsBuiltIn)>(StringComparer.OrdinalIgnoreCase);

        foreach (var presetName in BuiltInProfileOrder)
        {
            available[presetName] = (presetName, BuiltInPresets[presetName], true);
        }

        if (options.Config?.Profiles is not null)
        {
            foreach (var (name, cfg) in options.Config.Profiles)
            {
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                var trimmed = name.Trim();
                available[trimmed] = (trimmed, cfg?.Mods ?? [], false);
            }
        }

        if (options.CustomProfiles is not null)
        {
            foreach (var (name, mods) in options.CustomProfiles)
            {
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                var trimmed = name.Trim();
                available[trimmed] = (trimmed, mods ?? [], false);
            }
        }

        List<string> selectedNames;
        if (options.Profiles is { Count: > 0 })
        {
            selectedNames = [];
            var seenRequested = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in options.Profiles)
            {
                var trimmed = raw?.Trim();
                if (string.IsNullOrWhiteSpace(trimmed))
                    continue;

                if (!available.TryGetValue(trimmed, out var match))
                {
                    var choices = string.Join(", ", OrderProfileNames(available.Keys));
                    throw new SubcoreException($"Unknown compatibility profile '{trimmed}'. Available profiles: {choices}.");
                }

                if (seenRequested.Add(match.CanonicalName))
                    selectedNames.Add(match.CanonicalName);
            }

            if (selectedNames.Count == 0)
                selectedNames = OrderProfileNames(available.Keys);
        }
        else
        {
            selectedNames = OrderProfileNames(available.Keys);
        }

        var specs = new List<CompatProfileSpec>(selectedNames.Count);
        foreach (var name in selectedNames)
        {
            var entry = available[name];
            var packageIds = BuildProfilePackageList(entry.Mods, targetPackageId);
            specs.Add(new CompatProfileSpec(entry.CanonicalName, packageIds, entry.IsBuiltIn));
        }

        return specs;
    }

    public static ModCompatReport Analyze(string modRoot, ModCompatOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        if (!Directory.Exists(root))
            throw new SubcoreException($"Mod folder does not exist: {root}");

        options ??= new ModCompatOptions();
        var targetVersion = string.IsNullOrWhiteSpace(options.TargetVersion) ? "1.7" : options.TargetVersion.Trim();
        var targetInfo = ModCompatWorkspace.ReadTargetModInfo(root);
        var profiles = ResolveProfiles(targetInfo.PackageId, options);

        var unionPackageIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var profile in profiles)
        {
            foreach (var pkg in profile.PackageIds)
                unionPackageIds.Add(pkg);
        }

        var modNamesByPkg = new Dictionary<string, string>(KnownModNames, StringComparer.OrdinalIgnoreCase)
        {
            [targetInfo.PackageId] = targetInfo.ModName,
        };

        var baseDefs = new List<RawDefRow>();
        var basePatches = new List<DefPatchFileRow>();
        var otherModAssemblies = new List<(string ModPackageId, string AssemblyPath)>();

        ModCompatWorkspace.LoadSharedUniverse(
            root,
            targetInfo,
            unionPackageIds,
            options,
            modNamesByPkg,
            baseDefs,
            basePatches,
            otherModAssemblies);

        var hasCoreDefs = baseDefs.Any(d => string.Equals(d.ModPackageId, CorePackageId, StringComparison.OrdinalIgnoreCase));

        // Scan all folders of the target mod once (unfiltered by conditions) so offline cross-ref/parent
        // checks know about defs that exist only in gated branches or MayRequire sections.
        var allTargetDefs = ModCompatWorkspace.CollectAllTargetModDefs(root, targetInfo, targetVersion);
        var allKnownDefs = new List<RawDefRow>(baseDefs.Count + allTargetDefs.Count);
        allKnownDefs.AddRange(baseDefs);
        allKnownDefs.AddRange(allTargetDefs);

        using var fieldMapper = options.SourceIndex is not null
            ? new DefFieldMapper(options.SourceIndex, includeMods: true)
            : null;

        var patchEngine = options.PatchApplicator as PatchEngine ?? new PatchEngine();
        var redirects = !string.IsNullOrWhiteSpace(options.GameDir) && Directory.Exists(options.GameDir)
            ? AssemblyRedirects.LoadFromGameDir(options.GameDir)
            : AssemblyRedirects.Empty;

        var harmonyCheckCache = new Dictionary<string, PatchCheckReport>(StringComparer.Ordinal);
        var harmonyConflictCache = new Dictionary<string, HarmonyConflictReport>(StringComparer.Ordinal);

        var profileSummaries = new List<CompatProfileSummary>(profiles.Count);
        var deduplicated = new Dictionary<FindingKey, (ProfileFinding Sample, List<string> Profiles)>();

        foreach (var profile in profiles)
        {
            AnalyzeProfile(
                root,
                targetVersion,
                targetInfo,
                profile,
                options,
                modNamesByPkg,
                baseDefs,
                basePatches,
                otherModAssemblies,
                allKnownDefs,
                hasCoreDefs,
                fieldMapper,
                patchEngine,
                redirects,
                harmonyCheckCache,
                harmonyConflictCache,
                profileSummaries,
                deduplicated);
        }

        return ModCompatReportFormatter.BuildReport(root, targetInfo, profileSummaries, deduplicated);
    }

    private static void AnalyzeProfile(
        string root,
        string targetVersion,
        TargetModInfo targetInfo,
        CompatProfileSpec profile,
        ModCompatOptions options,
        Dictionary<string, string> modNamesByPkg,
        List<RawDefRow> baseDefs,
        List<DefPatchFileRow> basePatches,
        List<(string ModPackageId, string AssemblyPath)> otherModAssemblies,
        List<RawDefRow> allKnownDefs,
        bool hasCoreDefs,
        DefFieldMapper? fieldMapper,
        PatchEngine patchEngine,
        AssemblyRedirects redirects,
        Dictionary<string, PatchCheckReport> harmonyCheckCache,
        Dictionary<string, HarmonyConflictReport> harmonyConflictCache,
        List<CompatProfileSummary> profileSummaries,
        Dictionary<FindingKey, (ProfileFinding Sample, List<string> Profiles)> deduplicated)
    {
        var profileIssues = new List<ProfileFinding>();
        var activePkgSet = new HashSet<string>(profile.PackageIds, StringComparer.OrdinalIgnoreCase);
        var activeModNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var loadOrderByPkg = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var i = 0; i < profile.PackageIds.Count; i++)
        {
            var pkg = profile.PackageIds[i];
            loadOrderByPkg[pkg] = i;
            if (modNamesByPkg.TryGetValue(pkg, out var displayName) && !string.IsNullOrWhiteSpace(displayName))
                activeModNames.Add(displayName);
        }

        var folderResolution = ModCompatWorkspace.ResolveLoadFoldersForProfile(root, activePkgSet, targetVersion);
        profileIssues.AddRange(folderResolution.Issues);
        var layoutErrorCount = folderResolution.Issues.Count(i => i.Severity == LintSeverity.Error);

        var defScan = ModCompatWorkspace.ScanProfileDefsAndPatches(root, folderResolution.ExistingFullFolders, targetInfo, activePkgSet);
        profileIssues.AddRange(defScan.XmlIssues);

        var (profileDefs, defErrorCount) = ModCompatDefChecker.EvaluateProfileDefs(
            root,
            baseDefs,
            defScan,
            allKnownDefs,
            activePkgSet,
            loadOrderByPkg,
            targetInfo,
            fieldMapper,
            hasCoreDefs,
            profileIssues);

        var (executedPatchOps, patchErrorCount) = ModCompatPatchChecker.EvaluateProfilePatches(
            root,
            basePatches,
            defScan,
            profileDefs,
            activePkgSet,
            activeModNames,
            loadOrderByPkg,
            targetInfo,
            patchEngine,
            hasCoreDefs,
            profileIssues);

        var (harmonyChecked, harmonyPatchCount, harmonyErrorCount, harmonyConflictCount) = ModCompatHarmonyChecker.EvaluateProfileHarmony(
            root,
            folderResolution.ExistingFullFolders,
            otherModAssemblies,
            activePkgSet,
            targetInfo,
            options,
            redirects,
            harmonyCheckCache,
            harmonyConflictCache,
            profileIssues);

        var profileErrors = profileIssues.Count(i => i.Severity == LintSeverity.Error);
        var profileWarnings = profileIssues.Count(i => i.Severity == LintSeverity.Warning);

        profileSummaries.Add(new CompatProfileSummary(
            Profile: profile.Name,
            Ok: profileErrors == 0,
            ActivePackageIds: profile.PackageIds,
            ActiveFolders: folderResolution.ActiveRelativeFolders,
            ActiveDefCount: defScan.ActiveDefCount,
            GatedDefCount: defScan.GatedDefCount,
            LayoutErrorCount: layoutErrorCount,
            DefErrorCount: defErrorCount,
            PatchFileCount: defScan.LoadedPatches.Count,
            PatchOperationCount: executedPatchOps,
            PatchErrorCount: patchErrorCount,
            HarmonyChecked: harmonyChecked,
            HarmonyPatchCount: harmonyPatchCount,
            HarmonyErrorCount: harmonyErrorCount,
            HarmonyConflictCount: harmonyConflictCount,
            ErrorCount: profileErrors,
            WarningCount: profileWarnings));

        ModCompatReportFormatter.MergeProfileFindings(profile.Name, profileIssues, deduplicated);
    }

    public static string FormatReport(ModCompatReport report) =>
        ModCompatReportFormatter.FormatReport(report);

    private static List<string> OrderProfileNames(IEnumerable<string> names)
    {
        var all = names.ToList();
        var ordered = new List<string>(all.Count);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var builtIn in BuiltInProfileOrder)
        {
            var match = all.FirstOrDefault(n => n.Equals(builtIn, StringComparison.OrdinalIgnoreCase));
            if (match is not null && seen.Add(match))
                ordered.Add(match);
        }

        foreach (var extra in all.Where(n => !seen.Contains(n)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
        {
            if (seen.Add(extra))
                ordered.Add(extra);
        }

        return ordered;
    }

    private static List<string> BuildProfilePackageList(IReadOnlyList<string> profileMods, string targetPackageId)
    {
        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddIfNew(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return;
            var normalized = raw.Trim().ToLowerInvariant();
            if (seen.Add(normalized))
                result.Add(normalized);
        }

        AddIfNew(CorePackageId);
        foreach (var mod in profileMods)
            AddIfNew(mod);
        AddIfNew(targetPackageId);

        return result;
    }
}
