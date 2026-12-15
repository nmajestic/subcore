using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Defs;
using Subcore.Core.Index;
using Subcore.Core.LoadOrder;
using Subcore.Core.Mods;
using Subcore.Core.Patching;

namespace Subcore.Core.Lint;

/// <summary>
/// Runs cross-mod compatibility matrix checks across built-in and user-configured modlist profiles,
/// validating <c>LoadFolders.xml</c> branches, <c>MayRequire</c> defs, XML patches (including
/// <c>PatchOperationFindMod</c> and silent XPath no-ops), and static Harmony checks/conflicts.
/// </summary>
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

    private static readonly string[] AreaOrder = ["layout", "defs", "patches", "harmony"];

    private static readonly HashSet<string> SkippedHarmonyFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "0Harmony.dll",
        "Lib.Harmony.dll",
        "Subcore.Link.dll",
    };

    private static readonly HashSet<string> SkippedCrossRefElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "defName",
        "label",
        "description",
        "texPath",
        "iconPath",
        "uiIconPath",
    };

    private static readonly HashSet<string> MutatingPatchOperations = new(StringComparer.Ordinal)
    {
        "PatchOperationAdd",
        "PatchOperationReplace",
        "PatchOperationRemove",
        "PatchOperationInsert",
        "PatchOperationAddModExtension",
        "PatchOperationSetName",
        "PatchOperationAttributeAdd",
        "PatchOperationAttributeSet",
        "PatchOperationAttributeRemove",
    };

    private sealed record ProfileFinding(
        LintSeverity Severity,
        string Area,
        string Code,
        string Message,
        string? File = null,
        int? Line = null,
        string? FixHint = null);

    private readonly record struct FindingKey(
        LintSeverity Severity,
        string Area,
        string Code,
        string File,
        int? Line,
        string Message);

    private sealed record TargetModInfo(
        string PackageId,
        string ModName,
        HashSet<string> DeclaredDependencies);

    private sealed record LoadFolderResolution(
        IReadOnlyList<string> ExistingFullFolders,
        IReadOnlyList<string> ActiveRelativeFolders,
        IReadOnlyList<ProfileFinding> Issues);

    private sealed record ProfileDefScan(
        IReadOnlyList<RawDefRow> LoadedDefs,
        IReadOnlyList<DefPatchFileRow> LoadedPatches,
        int ActiveDefCount,
        int GatedDefCount,
        IReadOnlyList<ProfileFinding> XmlIssues);

    /// <summary>Resolves the ordered list of profiles to evaluate for a target mod.</summary>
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

    /// <summary>Runs the compatibility matrix check across all resolved profiles and deduplicates findings.</summary>
    public static ModCompatReport Analyze(string modRoot, ModCompatOptions? options = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        if (!Directory.Exists(root))
            throw new SubcoreException($"Mod folder does not exist: {root}");

        options ??= new ModCompatOptions();
        var targetVersion = string.IsNullOrWhiteSpace(options.TargetVersion) ? "1.7" : options.TargetVersion.Trim();
        var targetInfo = ReadTargetModInfo(root);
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

        LoadSharedUniverse(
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
        var allTargetDefs = CollectAllTargetModDefs(root, targetInfo, targetVersion);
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

            // 1. LoadFolders.xml resolution for v1.7
            var folderResolution = ResolveLoadFoldersForProfile(root, activePkgSet, targetVersion);
            profileIssues.AddRange(folderResolution.Issues);
            var layoutErrorCount = folderResolution.Issues.Count(i => i.Severity == LintSeverity.Error);

            // 2. Scan Defs/ and Patches/ inside active folders, checking XML well-formedness & MayRequire counts
            var defScan = ScanProfileDefsAndPatches(root, folderResolution.ExistingFullFolders, targetInfo, activePkgSet);
            profileIssues.AddRange(defScan.XmlIssues);

            // 3. Validate active defs under this profile
            var profileDefs = new List<RawDefRow>();
            foreach (var d in baseDefs)
            {
                if (activePkgSet.Contains(d.ModPackageId))
                    profileDefs.Add(d);
            }
            profileDefs.AddRange(defScan.LoadedDefs);
            profileDefs.Sort((a, b) => CompareByLoadOrder(a.ModPackageId, a.SourceFile, a.StartLine, b.ModPackageId, b.SourceFile, b.StartLine, loadOrderByPkg));

            var defIssuesBefore = profileIssues.Count;
            if (fieldMapper is not null)
            {
                var dlcIds = new HashSet<string>(
                    activePkgSet.Where(id => id.StartsWith(CorePackageId + ".", StringComparison.OrdinalIgnoreCase)),
                    StringComparer.OrdinalIgnoreCase);

                var validationReport = DefValidator.Validate(
                    profileDefs,
                    fieldMapper,
                    activePkgSet,
                    targetInfo.PackageId,
                    targetInfo.DeclaredDependencies,
                    dlcIds,
                    loadOrderByPkg);

                foreach (var fileGroup in validationReport.Files)
                {
                    foreach (var err in fileGroup.Errors)
                    {
                        profileIssues.Add(new ProfileFinding(
                            LintSeverity.Error,
                            "defs",
                            err.Code,
                            err.Message,
                            ToRelativeOrOriginal(root, err.File),
                            err.Line > 0 ? err.Line : null,
                            err.Fix));
                    }

                    foreach (var warn in fileGroup.Warnings)
                    {
                        profileIssues.Add(new ProfileFinding(
                            LintSeverity.Warning,
                            "defs",
                            warn.Code,
                            warn.Message,
                            ToRelativeOrOriginal(root, warn.File),
                            warn.Line > 0 ? warn.Line : null,
                            warn.Fix));
                    }
                }
            }
            else
            {
                ValidateDefsOffline(
                    root,
                    profileDefs,
                    allKnownDefs,
                    activePkgSet,
                    targetInfo.PackageId,
                    hasCoreDefs,
                    profileIssues);
            }

            var defErrorCount = defScan.XmlIssues.Count(i => i.Area == "defs" && i.Severity == LintSeverity.Error)
                + profileIssues.Skip(defIssuesBefore).Count(i => i.Severity == LintSeverity.Error);

            // 4. Dry-run XML patches under this profile
            var patchIssuesBefore = profileIssues.Count;
            var executedPatchOps = 0;

            if (defScan.LoadedPatches.Count > 0)
            {
                var rawDoc = DefInheritanceResolver.BuildRawDefsDocument(profileDefs, activePkgSet, out _);

                var targetOrder = loadOrderByPkg.TryGetValue(targetInfo.PackageId, out var ord) ? ord : int.MaxValue;
                var earlierPatches = basePatches
                    .Where(p => activePkgSet.Contains(p.ModPackageId)
                        && (!loadOrderByPkg.TryGetValue(p.ModPackageId, out var pOrd) || pOrd < targetOrder))
                    .OrderBy(p => loadOrderByPkg.TryGetValue(p.ModPackageId, out var pOrd) ? pOrd : int.MaxValue)
                    .ThenBy(p => p.SourceFile, StringComparer.Ordinal)
                    .ToList();

                var dryRun = patchEngine.DryRun(
                    rawDoc,
                    earlierPatches,
                    defScan.LoadedPatches,
                    targetInfo.PackageId,
                    activePkgSet,
                    activeModNames);

                foreach (var fileReport in dryRun.Files)
                {
                    var relFile = ToRelativeOrOriginal(root, fileReport.SourceFile);
                    foreach (var fileWarn in fileReport.Warnings)
                    {
                        var isXmlErr = fileWarn.StartsWith("Invalid patch XML", StringComparison.Ordinal)
                            || fileWarn.Contains("root element is not <Patch>", StringComparison.Ordinal);
                        profileIssues.Add(new ProfileFinding(
                            isXmlErr ? LintSeverity.Error : LintSeverity.Warning,
                            "patches",
                            isXmlErr ? "invalid_patch_xml" : "patch_warning",
                            fileWarn,
                            relFile));
                    }

                    foreach (var op in fileReport.Operations)
                    {
                        InspectPatchOperation(
                            op,
                            relFile,
                            $"#{op.OperationIndex}",
                            hasCoreDefs,
                            profileIssues,
                            ref executedPatchOps);
                    }
                }
            }

            var patchErrorCount = defScan.XmlIssues.Count(i => i.Area == "patches" && i.Severity == LintSeverity.Error)
                + profileIssues.Skip(patchIssuesBefore).Count(i => i.Severity == LintSeverity.Error);

            // 5. Static Harmony checks & conflict analysis against active mod set
            var harmonyChecked = false;
            var harmonyPatchCount = 0;
            var harmonyErrorCount = 0;
            var harmonyConflictCount = 0;

            var targetAssemblies = ResolveActiveAssemblies(folderResolution.ExistingFullFolders);
            if (options.SourceIndex is not null && targetAssemblies.Count > 0)
            {
                harmonyChecked = true;
                var targetAsmKey = string.Join("|", targetAssemblies);
                if (!harmonyCheckCache.TryGetValue(targetAsmKey, out var checkReport))
                {
                    checkReport = HarmonyPatchChecker.CheckAssemblies(
                        options.SourceIndex,
                        targetAssemblies,
                        targetInfo.PackageId,
                        options.GameDir,
                        targetInfo.PackageId,
                        redirects);
                    harmonyCheckCache[targetAsmKey] = checkReport;
                }

                harmonyPatchCount = checkReport.TotalPatches;

                foreach (var scanWarn in checkReport.ScanWarnings)
                {
                    profileIssues.Add(new ProfileFinding(LintSeverity.Warning, "harmony", "harmony_scan_warning", scanWarn));
                }

                foreach (var obsolete in checkReport.ObsoleteApiCalls)
                {
                    profileIssues.Add(new ProfileFinding(
                        LintSeverity.Warning,
                        "harmony",
                        "obsolete_harmony_api",
                        $"{obsolete.CallerMethodId} calls obsolete Harmony API '{obsolete.CalledApi}'.",
                        obsolete.AssemblyName,
                        FixHint: obsolete.Recommendation));
                }

                foreach (var item in checkReport.Items)
                {
                    var asmRel = ToRelativeOrOriginal(root, item.Patch.AssemblyPath);
                    foreach (var err in item.Errors)
                    {
                        harmonyErrorCount++;
                        profileIssues.Add(new ProfileFinding(
                            LintSeverity.Error,
                            "harmony",
                            "harmony_patch_error",
                            $"{item.Patch.PatchClassFullName}.{item.Patch.PatchMethodName}: {err}",
                            asmRel));
                    }

                    foreach (var warn in item.Warnings)
                    {
                        profileIssues.Add(new ProfileFinding(
                            LintSeverity.Warning,
                            "harmony",
                            "harmony_patch_warning",
                            $"{item.Patch.PatchClassFullName}.{item.Patch.PatchMethodName}: {warn}",
                            asmRel));
                    }
                }

                var activeOtherAssemblies = otherModAssemblies
                    .Where(a => activePkgSet.Contains(a.ModPackageId)
                        && !string.Equals(a.ModPackageId, targetInfo.PackageId, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(a => a.ModPackageId, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(a => a.AssemblyPath, StringComparer.Ordinal)
                    .ToList();

                if (activeOtherAssemblies.Count > 0)
                {
                    var conflictKey = targetAsmKey + "||" + string.Join("|", activeOtherAssemblies.Select(a => $"{a.ModPackageId}={a.AssemblyPath}"));
                    if (!harmonyConflictCache.TryGetValue(conflictKey, out var conflictReport))
                    {
                        conflictReport = HarmonyConflictDetector.DetectForAssemblies(
                            options.SourceIndex,
                            targetAssemblies,
                            targetInfo.PackageId,
                            activeOtherAssemblies,
                            options.GameDir,
                            redirects);
                        harmonyConflictCache[conflictKey] = conflictReport;
                    }

                    harmonyConflictCount = conflictReport.ConflictingMethodCount;
                    foreach (var conflict in conflictReport.Conflicts)
                    {
                        var otherMods = string.Join(", ", conflict.OtherPatches
                            .Select(p => p.ModPackageId)
                            .Distinct(StringComparer.OrdinalIgnoreCase)
                            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase));
                        var isHighRisk = conflict.Risks.Any(r => string.Equals(r.Severity, "high", StringComparison.OrdinalIgnoreCase));
                        var riskDetail = conflict.Risks.Count > 0
                            ? $" ({string.Join("; ", conflict.Risks.Select(r => r.Message))})"
                            : string.Empty;

                        profileIssues.Add(new ProfileFinding(
                            LintSeverity.Warning,
                            "harmony",
                            isHighRisk ? "harmony_high_risk_conflict" : "harmony_conflict",
                            $"Harmony conflict on {conflict.TargetDisplay} with [{otherMods}]{riskDetail}.",
                            FixHint: "Review patch ordering ([HarmonyBefore]/[HarmonyAfter]/Priority) or avoid overlapping transpilers/skipping prefixes."));
                    }
                }
            }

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

            // Deduplicate findings across profiles
            foreach (var issue in profileIssues)
            {
                var key = new FindingKey(
                    issue.Severity,
                    issue.Area,
                    issue.Code,
                    issue.File ?? string.Empty,
                    issue.Line,
                    issue.Message);

                if (!deduplicated.TryGetValue(key, out var bucket))
                {
                    bucket = (issue, []);
                    deduplicated[key] = bucket;
                }

                if (!bucket.Profiles.Contains(profile.Name, StringComparer.OrdinalIgnoreCase))
                    bucket.Profiles.Add(profile.Name);
            }
        }

        var uniqueIssues = deduplicated.Values
            .Select(entry => new CompatIssue(
                Severity: entry.Sample.Severity,
                Area: entry.Sample.Area,
                Code: entry.Sample.Code,
                Message: entry.Sample.Message,
                Profiles: entry.Profiles,
                File: entry.Sample.File,
                Line: entry.Sample.Line,
                FixHint: entry.Sample.FixHint))
            .OrderBy(i => i.Severity)
            .ThenBy(i => AreaRank(i.Area))
            .ThenBy(i => i.Area, StringComparer.Ordinal)
            .ThenBy(i => i.File ?? string.Empty, StringComparer.Ordinal)
            .ThenBy(i => i.Line ?? 0)
            .ThenBy(i => i.Code, StringComparer.Ordinal)
            .ThenBy(i => i.Message, StringComparer.Ordinal)
            .ToList();

        var uniqueErrorCount = uniqueIssues.Count(i => i.Severity == LintSeverity.Error);
        var uniqueWarningCount = uniqueIssues.Count(i => i.Severity == LintSeverity.Warning);

        return new ModCompatReport(
            Ok: uniqueErrorCount == 0,
            ModRoot: root,
            PackageId: targetInfo.PackageId,
            ModName: targetInfo.ModName,
            ProfileCount: profileSummaries.Count,
            ErrorCount: uniqueErrorCount,
            WarningCount: uniqueWarningCount,
            Profiles: profileSummaries,
            Issues: uniqueIssues);
    }

    /// <summary>
    /// Formats a compact 1-line-per-profile status matrix followed only by deduplicated findings.
    /// </summary>
    public static string FormatReport(ModCompatReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        var id = string.IsNullOrWhiteSpace(report.PackageId) ? Path.GetFileName(report.ModRoot) : report.PackageId;
        var errWord = report.ErrorCount == 1 ? "error" : "errors";
        var warnWord = report.WarningCount == 1 ? "warning" : "warnings";
        var profWord = report.ProfileCount == 1 ? "profile" : "profiles";
        sb.AppendLine($"Compat {(report.Ok ? "PASSED" : "FAILED")}: {id} ({report.ProfileCount} {profWord}, {report.ErrorCount} unique {errWord}, {report.WarningCount} unique {warnWord})");

        if (report.Profiles.Count > 0)
        {
            var rows = report.Profiles
                .Select(p => new[]
                {
                    p.Profile,
                    FormatDefsCell(p),
                    FormatPatchesCell(p),
                    FormatHarmonyCell(p),
                    p.WarningCount.ToString(CultureInfo.InvariantCulture),
                })
                .ToList();

            string[] headers = ["profile", "defs", "patches", "harmony", "warnings"];
            var widths = new int[headers.Length];
            for (var c = 0; c < headers.Length; c++)
            {
                widths[c] = headers[c].Length;
                foreach (var row in rows)
                {
                    if (row[c].Length > widths[c])
                        widths[c] = row[c].Length;
                }
            }

            sb.AppendLine();
            AppendTableRow(sb, headers, widths);
            AppendTableSeparator(sb, widths);
            foreach (var row in rows)
                AppendTableRow(sb, row, widths);
        }

        if (report.Issues.Count == 0)
            return sb.ToString().TrimEnd();

        sb.AppendLine();
        sb.AppendLine($"Findings ({report.Issues.Count} unique):");
        foreach (var issue in report.Issues)
        {
            var sev = issue.Severity == LintSeverity.Error ? "ERROR" : "WARN";
            var profileList = string.Join(", ", issue.Profiles);
            var loc = issue.File is not null
                ? issue.Line is int line ? $" ({issue.File}:{line})" : $" ({issue.File})"
                : string.Empty;
            var hint = string.IsNullOrWhiteSpace(issue.FixHint) ? string.Empty : $" Fix: {issue.FixHint}";
            sb.AppendLine($"  {sev} [{profileList}] {issue.Area}/{issue.Code}{loc}: {issue.Message}{hint}");
        }

        return sb.ToString().TrimEnd();
    }

    private static string FormatDefsCell(CompatProfileSummary p)
    {
        var totalErrors = p.DefErrorCount + p.LayoutErrorCount;
        return totalErrors > 0 ? $"FAIL ({totalErrors})" : $"ok ({p.ActiveDefCount})";
    }

    private static string FormatPatchesCell(CompatProfileSummary p)
    {
        return p.PatchErrorCount > 0 ? $"FAIL ({p.PatchErrorCount})" : $"ok ({p.PatchOperationCount})";
    }

    private static string FormatHarmonyCell(CompatProfileSummary p)
    {
        if (p.HarmonyErrorCount > 0)
            return $"FAIL ({p.HarmonyErrorCount})";
        if (!p.HarmonyChecked)
            return "-";
        if (p.HarmonyConflictCount > 0)
            return $"warn ({p.HarmonyConflictCount})";
        return $"ok ({p.HarmonyPatchCount})";
    }

    private static void AppendTableRow(StringBuilder sb, string[] cells, int[] widths)
    {
        sb.Append('|');
        for (var i = 0; i < cells.Length; i++)
        {
            sb.Append(' ');
            sb.Append(cells[i].PadRight(widths[i]));
            sb.Append(" |");
        }
        sb.AppendLine();
    }

    private static void AppendTableSeparator(StringBuilder sb, int[] widths)
    {
        sb.Append('|');
        for (var i = 0; i < widths.Length; i++)
        {
            sb.Append(' ');
            sb.Append('-', widths[i]);
            sb.Append(" |");
        }
        sb.AppendLine();
    }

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

    private static TargetModInfo ReadTargetModInfo(string modRoot)
    {
        var fallbackId = Path.GetFileName(modRoot).ToLowerInvariant();
        var aboutDir = Path.Combine(modRoot, "About");
        var aboutFile = Directory.Exists(aboutDir)
            ? Directory.GetFiles(aboutDir).FirstOrDefault(f => Path.GetFileName(f).Equals("About.xml", StringComparison.OrdinalIgnoreCase))
            : null;

        if (aboutFile is null)
            return new TargetModInfo(fallbackId, fallbackId, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        try
        {
            var doc = XDocument.Load(aboutFile);
            var root = doc.Root;
            if (root is null)
                return new TargetModInfo(fallbackId, fallbackId, new HashSet<string>(StringComparer.OrdinalIgnoreCase));

            var pkgId = TrimOrNull(root.Element("packageId")?.Value)?.ToLowerInvariant() ?? fallbackId;
            var name = TrimOrNull(root.Element("name")?.Value) ?? pkgId;
            var rules = ModRules.Read(root);
            var deps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var dep in rules.Dependencies)
            {
                deps.Add(dep.PackageId);
                foreach (var alt in dep.Alternatives)
                    deps.Add(alt);
            }

            return new TargetModInfo(pkgId, name, deps);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return new TargetModInfo(fallbackId, fallbackId, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        }
    }

    private static void LoadSharedUniverse(
        string targetModRoot,
        TargetModInfo targetInfo,
        HashSet<string> unionPackageIds,
        ModCompatOptions options,
        Dictionary<string, string> modNamesByPkg,
        List<RawDefRow> baseDefs,
        List<DefPatchFileRow> basePatches,
        List<(string ModPackageId, string AssemblyPath)> otherModAssemblies)
    {
        var loadedFromDb = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (options.DefDatabase is not null)
        {
            foreach (var source in options.DefDatabase.ActiveSources)
            {
                if (!string.IsNullOrWhiteSpace(source.ModName))
                    modNamesByPkg[source.ModPackageId] = source.ModName;
            }

            var wantedFromDb = new HashSet<string>(
                unionPackageIds.Where(id => !string.Equals(id, targetInfo.PackageId, StringComparison.OrdinalIgnoreCase)),
                StringComparer.OrdinalIgnoreCase);

            if (File.Exists(options.DefDatabase.GameDefsDbPath))
                ReadDefsAndPatchesFromDb(options.DefDatabase.GameDefsDbPath, wantedFromDb, baseDefs, basePatches, loadedFromDb);

            if (!string.IsNullOrWhiteSpace(options.DefDatabase.ModsDefsDbPath) && File.Exists(options.DefDatabase.ModsDefsDbPath))
                ReadDefsAndPatchesFromDb(options.DefDatabase.ModsDefsDbPath, wantedFromDb, baseDefs, basePatches, loadedFromDb);
        }

        ModCatalog? catalog = null;
        if (!string.IsNullOrWhiteSpace(options.GameDir) && Directory.Exists(Path.Combine(options.GameDir, "Data")))
        {
            try
            {
                catalog = ModCatalog.Load(options.GameDir);
                foreach (var mod in catalog.Mods)
                {
                    if (!string.IsNullOrWhiteSpace(mod.Name))
                        modNamesByPkg[mod.PackageId] = mod.Name;
                }
            }
            catch (SubcoreException)
            {
                catalog = null;
            }
        }

        if (catalog is not null)
        {
            var loadOrder = 0;
            foreach (var mod in catalog.Mods)
            {
                loadOrder++;
                if (string.Equals(mod.PackageId, targetInfo.PackageId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!unionPackageIds.Contains(mod.PackageId))
                    continue;

                if (options.DefDatabase is null && !loadedFromDb.Contains(mod.PackageId))
                {
                    var kind = mod.Source switch
                    {
                        ModSource.Core => "core",
                        ModSource.Dlc => "dlc",
                        _ => "mod",
                    };
                    var loaded = DefLoader.LoadMod(mod.PackageId, mod.Name, kind, mod.Root, loadOrder, unionPackageIds);
                    baseDefs.AddRange(loaded.Defs);
                    basePatches.AddRange(loaded.Patches);
                    loadedFromDb.Add(mod.PackageId);
                }
            }
        }

        if (options.ExtraBaseDefs is not null)
        {
            foreach (var def in options.ExtraBaseDefs)
            {
                if (!string.Equals(def.ModPackageId, targetInfo.PackageId, StringComparison.OrdinalIgnoreCase))
                {
                    baseDefs.Add(def);
                    if (!string.IsNullOrWhiteSpace(def.ModName) && !modNamesByPkg.ContainsKey(def.ModPackageId))
                        modNamesByPkg[def.ModPackageId] = def.ModName;
                }
            }
        }

        if (options.ExtraBasePatches is not null)
        {
            foreach (var patch in options.ExtraBasePatches)
            {
                if (!string.Equals(patch.ModPackageId, targetInfo.PackageId, StringComparison.OrdinalIgnoreCase))
                {
                    basePatches.Add(patch);
                    if (!string.IsNullOrWhiteSpace(patch.ModName) && !modNamesByPkg.ContainsKey(patch.ModPackageId))
                        modNamesByPkg[patch.ModPackageId] = patch.ModName;
                }
            }
        }

        if (options.ModNamesByPackageId is not null)
        {
            foreach (var (pkg, name) in options.ModNamesByPackageId)
            {
                if (!string.IsNullOrWhiteSpace(pkg) && !string.IsNullOrWhiteSpace(name))
                    modNamesByPkg[pkg.Trim()] = name.Trim();
            }
        }

        if (options.OtherModAssemblies is not null)
        {
            otherModAssemblies.AddRange(options.OtherModAssemblies);
        }
        else if (options.SourceIndex is not null
            && !string.IsNullOrWhiteSpace(options.SourceIndex.ModsSymbolsDbPath)
            && File.Exists(options.SourceIndex.ModsSymbolsDbPath))
        {
            ReadOtherModAssembliesFromDb(options.SourceIndex.ModsSymbolsDbPath, unionPackageIds, targetInfo.PackageId, otherModAssemblies);
        }
        else if (catalog is not null)
        {
            var fullTargetRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(targetModRoot));
            foreach (var mod in catalog.Mods)
            {
                if (mod.Source is not (ModSource.Local or ModSource.Workshop))
                    continue;
                if (!unionPackageIds.Contains(mod.PackageId))
                    continue;
                if (string.Equals(mod.PackageId, targetInfo.PackageId, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (string.Equals(Path.TrimEndingDirectorySeparator(Path.GetFullPath(mod.Root)), fullTargetRoot, StringComparison.Ordinal))
                    continue;

                foreach (var dll in ModAssemblyIndexer.ResolveActiveAssemblyPaths(mod.Root, options.TargetVersion))
                {
                    if (!SkippedHarmonyFileNames.Contains(Path.GetFileName(dll)))
                        otherModAssemblies.Add((mod.PackageId, dll));
                }
            }
        }
    }

    private static void ReadDefsAndPatchesFromDb(
        string dbPath,
        HashSet<string> wantedPackageIds,
        List<RawDefRow> defs,
        List<DefPatchFileRow> patches,
        HashSet<string> loadedPackages)
    {
        using var conn = DefDatabaseSchema.Open(dbPath, readOnly: true);

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                SELECT key, def_type, def_name, xml_name, parent_name, is_abstract, class_attr,
                       may_require, may_require_any_of, label, mod_package_id, mod_name,
                       source_file, full_file_path, start_line, end_line, raw_xml
                FROM defs;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var pkg = reader.GetString(10);
                if (!wantedPackageIds.Contains(pkg))
                    continue;

                loadedPackages.Add(pkg);
                defs.Add(new RawDefRow(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetInt32(5) != 0,
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.IsDBNull(9) ? null : reader.GetString(9),
                    pkg,
                    reader.GetString(11),
                    reader.GetString(12),
                    reader.GetString(13),
                    reader.GetInt32(14),
                    reader.GetInt32(15),
                    reader.GetString(16)));
            }
        }

        using (var patchCmd = conn.CreateCommand())
        {
            patchCmd.CommandText = """
                SELECT key, mod_package_id, mod_name, source_file, full_file_path, raw_xml
                FROM def_patches;
                """;
            using var reader = patchCmd.ExecuteReader();
            while (reader.Read())
            {
                var pkg = reader.GetString(1);
                if (!wantedPackageIds.Contains(pkg))
                    continue;

                loadedPackages.Add(pkg);
                patches.Add(new DefPatchFileRow(
                    reader.GetString(0),
                    pkg,
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5)));
            }
        }
    }

    private static void ReadOtherModAssembliesFromDb(
        string modsSymbolsDbPath,
        HashSet<string> unionPackageIds,
        string targetPackageId,
        List<(string ModPackageId, string AssemblyPath)> output)
    {
        using var conn = SymbolGraphSchema.Open(modsSymbolsDbPath, readOnly: true);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name, path, mod_package_id FROM assemblies WHERE path IS NOT NULL;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var name = reader.GetString(0);
            var path = reader.GetString(1);
            var modPkg = reader.IsDBNull(2) ? name : reader.GetString(2);

            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
                continue;
            if (string.Equals(modPkg, targetPackageId, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!unionPackageIds.Contains(modPkg))
                continue;
            if (SkippedHarmonyFileNames.Contains(Path.GetFileName(path)))
                continue;

            output.Add((modPkg, Path.GetFullPath(path)));
        }
    }

    private static LoadFolderResolution ResolveLoadFoldersForProfile(
        string modRoot,
        HashSet<string> activePackageIds,
        string targetVersion)
    {
        var issues = new List<ProfileFinding>();
        var existingFull = new List<string>();
        var activeRel = new List<string>();
        var seenFull = new HashSet<string>(StringComparer.Ordinal);
        var seenRel = new HashSet<string>(StringComparer.Ordinal);

        var loadFoldersFile = Directory.GetFiles(modRoot)
            .FirstOrDefault(f => Path.GetFileName(f).Equals(LoadFolders.FileName, StringComparison.OrdinalIgnoreCase));

        if (loadFoldersFile is null)
        {
            AddFallbackFolders(modRoot, targetVersion, existingFull, activeRel, seenFull, seenRel);
            return new LoadFolderResolution(existingFull, activeRel, issues);
        }

        var relFile = Path.GetRelativePath(modRoot, loadFoldersFile).Replace('\\', '/');
        XDocument doc;
        try
        {
            doc = XDocument.Load(loadFoldersFile, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            issues.Add(new ProfileFinding(
                LintSeverity.Error,
                "layout",
                "invalid_load_folders_xml",
                $"LoadFolders.xml is not valid XML: {ex.Message}",
                relFile,
                ex.LineNumber,
                "Fix the XML syntax error in LoadFolders.xml."));
            AddFallbackFolders(modRoot, targetVersion, existingFull, activeRel, seenFull, seenRel);
            return new LoadFolderResolution(existingFull, activeRel, issues);
        }

        var root = doc.Root;
        if (root is null)
        {
            AddFallbackFolders(modRoot, targetVersion, existingFull, activeRel, seenFull, seenRel);
            return new LoadFolderResolution(existingFull, activeRel, issues);
        }

        var versionPrefix = targetVersion + ".";
        var selectedSections = root.Elements()
            .Where(el =>
            {
                var name = el.Name.LocalName.TrimStart('v', 'V');
                return name.Equals(targetVersion, StringComparison.OrdinalIgnoreCase)
                    || name.StartsWith(versionPrefix, StringComparison.OrdinalIgnoreCase);
            })
            .ToList();

        if (selectedSections.Count == 0)
        {
            selectedSections = root.Elements()
                .Where(el => el.Name.LocalName.Equals("default", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        if (selectedSections.Count == 0)
        {
            AddFallbackFolders(modRoot, targetVersion, existingFull, activeRel, seenFull, seenRel);
            return new LoadFolderResolution(existingFull, activeRel, issues);
        }

        foreach (var section in selectedSections)
        {
            foreach (var li in section.Elements("li"))
            {
                if (!LoadFolderConditionsMatch(li, activePackageIds))
                    continue;

                var rawValue = li.Value.Trim();
                var parts = rawValue.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
                if (parts.Contains(".."))
                {
                    issues.Add(new ProfileFinding(
                        LintSeverity.Error,
                        "layout",
                        "load_folder_traversal",
                        $"LoadFolders.xml entry '{rawValue}' escapes the mod root.",
                        relFile,
                        LineOf(li),
                        "Use a relative path inside the mod folder."));
                    continue;
                }

                var cleanParts = parts.Where(p => p != ".").ToList();
                var normalized = string.Join('/', cleanParts);
                var fullPath = normalized.Length == 0
                    ? modRoot
                    : Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(modRoot, normalized.Replace('/', Path.DirectorySeparatorChar))));

                if (normalized.Length > 0 && !Directory.Exists(fullPath))
                {
                    issues.Add(new ProfileFinding(
                        LintSeverity.Error,
                        "layout",
                        "missing_load_folder",
                        $"LoadFolders.xml references folder '{normalized}', which does not exist on disk.",
                        relFile,
                        LineOf(li),
                        $"Create '{normalized}' or remove/guard it in LoadFolders.xml."));
                    continue;
                }

                var displayRel = normalized.Length == 0 ? "/" : normalized;
                if (seenFull.Add(fullPath))
                    existingFull.Add(fullPath);
                if (seenRel.Add(displayRel))
                    activeRel.Add(displayRel);
            }
        }

        return new LoadFolderResolution(existingFull, activeRel, issues);
    }

    private static void AddFallbackFolders(
        string modRoot,
        string targetVersion,
        List<string> existingFull,
        List<string> activeRel,
        HashSet<string> seenFull,
        HashSet<string> seenRel)
    {
        (string Full, string Rel)[] candidates =
        [
            (modRoot, "/"),
            (Path.Combine(modRoot, "Common"), "Common"),
            (Path.Combine(modRoot, targetVersion), targetVersion),
        ];

        foreach (var (full, rel) in candidates)
        {
            if (!Directory.Exists(full))
                continue;

            var normalizedFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(full));
            if (seenFull.Add(normalizedFull))
                existingFull.Add(normalizedFull);
            if (seenRel.Add(rel))
                activeRel.Add(rel);
        }
    }

    private static bool LoadFolderConditionsMatch(XElement li, HashSet<string> activeIds)
    {
        var ifModActive = ParsePackageIdList(GetAttributeIgnoreCase(li, "IfModActive"));
        if (ifModActive.Count > 0 && !ifModActive.Any(activeIds.Contains))
            return false;

        var ifModActiveAll = ParsePackageIdList(GetAttributeIgnoreCase(li, "IfModActiveAll"));
        if (ifModActiveAll.Count > 0 && !ifModActiveAll.All(activeIds.Contains))
            return false;

        var ifModNotActive = ParsePackageIdList(GetAttributeIgnoreCase(li, "IfModNotActive"));
        if (ifModNotActive.Count > 0 && ifModNotActive.Any(activeIds.Contains))
            return false;

        var ifModNotActiveAll = ParsePackageIdList(GetAttributeIgnoreCase(li, "IfModNotActiveAll"));
        if (ifModNotActiveAll.Count > 0 && ifModNotActiveAll.All(activeIds.Contains))
            return false;

        return true;
    }

    private static ProfileDefScan ScanProfileDefsAndPatches(
        string modRoot,
        IReadOnlyList<string> activeFullFolders,
        TargetModInfo targetInfo,
        HashSet<string> activePackageIds)
    {
        var defFiles = CollectXmlFiles(modRoot, activeFullFolders, "Defs");
        var patchFiles = CollectXmlFiles(modRoot, activeFullFolders, "Patches");

        var loadedDefs = new List<RawDefRow>();
        var loadedPatches = new List<DefPatchFileRow>();
        var xmlIssues = new List<ProfileFinding>();
        var activeDefCount = 0;
        var gatedDefCount = 0;

        foreach (var (rel, full) in defFiles)
        {
            XDocument doc;
            try
            {
                doc = XDocument.Load(full, LoadOptions.SetLineInfo);
            }
            catch (XmlException ex)
            {
                xmlIssues.Add(new ProfileFinding(
                    LintSeverity.Error,
                    "defs",
                    "invalid_def_xml",
                    $"Invalid XML in '{rel}': {ex.Message}",
                    rel,
                    ex.LineNumber,
                    $"Fix the XML syntax error in '{rel}'."));
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                xmlIssues.Add(new ProfileFinding(
                    LintSeverity.Error,
                    "defs",
                    "unreadable_def_xml",
                    $"Could not read '{rel}': {ex.Message}",
                    rel));
                continue;
            }

            if (doc.Root is null || !doc.Root.Name.LocalName.Equals("Defs", StringComparison.Ordinal))
                continue;

            var idx = 0;
            foreach (var el in doc.Root.Elements())
            {
                var defType = el.Name.LocalName;
                var defName = TrimOrNull(el.Element("defName")?.Value);
                var xmlName = TrimOrNull(GetAttributeIgnoreCase(el, "Name"));
                var parentName = TrimOrNull(GetAttributeIgnoreCase(el, "ParentName"));
                var isAbstract = string.Equals(GetAttributeIgnoreCase(el, "Abstract"), "true", StringComparison.OrdinalIgnoreCase);
                var classAttr = TrimOrNull(GetAttributeIgnoreCase(el, "Class"));
                var mayRequire = TrimOrNull(GetAttributeIgnoreCase(el, "MayRequire"));
                var mayRequireAnyOf = TrimOrNull(GetAttributeIgnoreCase(el, "MayRequireAnyOf"));
                var label = TrimOrNull(el.Element("label")?.Value);
                var startLine = LineOf(el) ?? 1;
                var idSuffix = defName ?? xmlName ?? idx.ToString(CultureInfo.InvariantCulture);
                var key = $"{targetInfo.PackageId}|{rel}|{startLine}|{defType}|{idSuffix}";

                loadedDefs.Add(new RawDefRow(
                    key,
                    defType,
                    defName,
                    xmlName,
                    parentName,
                    isAbstract,
                    classAttr,
                    mayRequire,
                    mayRequireAnyOf,
                    label,
                    targetInfo.PackageId,
                    targetInfo.ModName,
                    rel,
                    full,
                    startLine,
                    startLine,
                    el.ToString()));

                if (DefInheritanceResolver.PassesMayRequire(el, activePackageIds))
                    activeDefCount++;
                else
                    gatedDefCount++;

                idx++;
            }
        }

        foreach (var (rel, full) in patchFiles)
        {
            string rawXml;
            try
            {
                rawXml = File.ReadAllText(full);
                var doc = XDocument.Parse(rawXml, LoadOptions.SetLineInfo);
                if (doc.Root is null || !doc.Root.Name.LocalName.Equals("Patch", StringComparison.Ordinal))
                    continue;
            }
            catch (XmlException ex)
            {
                xmlIssues.Add(new ProfileFinding(
                    LintSeverity.Error,
                    "patches",
                    "invalid_patch_xml",
                    $"Invalid XML in '{rel}': {ex.Message}",
                    rel,
                    ex.LineNumber,
                    $"Fix the XML syntax error in '{rel}'."));
                continue;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                xmlIssues.Add(new ProfileFinding(
                    LintSeverity.Error,
                    "patches",
                    "unreadable_patch_xml",
                    $"Could not read '{rel}': {ex.Message}",
                    rel));
                continue;
            }

            loadedPatches.Add(new DefPatchFileRow(
                $"{targetInfo.PackageId}|{rel}",
                targetInfo.PackageId,
                targetInfo.ModName,
                rel,
                full,
                rawXml));
        }

        return new ProfileDefScan(loadedDefs, loadedPatches, activeDefCount, gatedDefCount, xmlIssues);
    }

    private static List<RawDefRow> CollectAllTargetModDefs(string modRoot, TargetModInfo targetInfo, string targetVersion)
    {
        var folders = new List<string>();
        var seenFolders = new HashSet<string>(StringComparer.Ordinal);

        void TryAddFolder(string fullPath)
        {
            if (!Directory.Exists(fullPath))
                return;
            var normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(fullPath));
            if (seenFolders.Add(normalized))
                folders.Add(normalized);
        }

        try
        {
            var entries = LoadFolders.Read(modRoot);
            if (entries.Count > 0)
            {
                var versionPrefix = targetVersion + ".";
                var relevant = entries
                    .Where(e => e.Version.Equals(targetVersion, StringComparison.OrdinalIgnoreCase)
                        || e.Version.StartsWith(versionPrefix, StringComparison.OrdinalIgnoreCase)
                        || e.Version.Equals("default", StringComparison.OrdinalIgnoreCase))
                    .ToList();

                foreach (var entry in relevant)
                {
                    var full = string.IsNullOrEmpty(entry.Path)
                        ? modRoot
                        : Path.Combine(modRoot, entry.Path.Replace('/', Path.DirectorySeparatorChar));
                    TryAddFolder(full);
                }
            }
        }
        catch (SubcoreException)
        {
            // Ignore malformed LoadFolders here; per-profile check reports it.
        }

        TryAddFolder(modRoot);
        TryAddFolder(Path.Combine(modRoot, "Common"));
        TryAddFolder(Path.Combine(modRoot, targetVersion));

        var scan = ScanProfileDefsAndPatches(modRoot, folders, targetInfo, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
        return scan.LoadedDefs.ToList();
    }

    private static void ValidateDefsOffline(
        string modRoot,
        IReadOnlyList<RawDefRow> profileDefs,
        IReadOnlyList<RawDefRow> allKnownDefs,
        HashSet<string> activePackageIds,
        string targetPackageId,
        bool hasCoreDefs,
        List<ProfileFinding> issues)
    {
        var activeTargetDefs = new List<(RawDefRow Row, XElement Root)>();
        var activeParents = new Dictionary<string, RawDefRow>(StringComparer.OrdinalIgnoreCase);
        var activeDefNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var defsByTypeAndName = new Dictionary<(string DefType, string DefName), List<RawDefRow>>();

        foreach (var row in profileDefs)
        {
            XElement root;
            try
            {
                root = XElement.Parse(row.RawXml, LoadOptions.SetLineInfo);
            }
            catch (XmlException)
            {
                continue;
            }

            if (!DefInheritanceResolver.PassesMayRequire(root, activePackageIds))
                continue;

            var xmlName = row.XmlName ?? TrimOrNull(GetAttributeIgnoreCase(root, "Name"));
            var defName = row.DefName ?? TrimOrNull(root.Element("defName")?.Value);
            var isAbstract = row.IsAbstract || string.Equals(GetAttributeIgnoreCase(root, "Abstract"), "true", StringComparison.OrdinalIgnoreCase);

            if (!string.IsNullOrWhiteSpace(xmlName))
                activeParents[xmlName] = row;

            if (!isAbstract && !string.IsNullOrWhiteSpace(defName))
            {
                activeDefNames.Add(defName);
                var key = (row.DefType, defName);
                if (!defsByTypeAndName.TryGetValue(key, out var list))
                {
                    list = [];
                    defsByTypeAndName[key] = list;
                }
                list.Add(row);
            }

            if (string.Equals(row.ModPackageId, targetPackageId, StringComparison.OrdinalIgnoreCase))
                activeTargetDefs.Add((row, root));
        }

        // Identify parents and defNames that exist in other profiles/branches but are INACTIVE here.
        var inactiveParents = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var inactiveDefs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in allKnownDefs)
        {
            var ownerLabel = DescribeInactiveOwner(row, activePackageIds);

            if (!string.IsNullOrWhiteSpace(row.XmlName) && !activeParents.ContainsKey(row.XmlName))
                inactiveParents.TryAdd(row.XmlName, ownerLabel);

            if (!row.IsAbstract && !string.IsNullOrWhiteSpace(row.DefName) && !activeDefNames.Contains(row.DefName))
                inactiveDefs.TryAdd(row.DefName, ownerLabel);
        }

        foreach (var (row, root) in activeTargetDefs)
        {
            var relFile = ToRelativeOrOriginal(modRoot, row.SourceFile);
            var defName = row.DefName ?? TrimOrNull(root.Element("defName")?.Value);
            var parentName = row.ParentName ?? TrimOrNull(GetAttributeIgnoreCase(root, "ParentName"));
            var isAbstract = row.IsAbstract || string.Equals(GetAttributeIgnoreCase(root, "Abstract"), "true", StringComparison.OrdinalIgnoreCase);

            // Missing defName
            if (!isAbstract && string.IsNullOrWhiteSpace(defName))
            {
                var isSongWithClip = string.Equals(row.DefType, "SongDef", StringComparison.OrdinalIgnoreCase)
                    && !string.IsNullOrWhiteSpace(root.Element("clipPath")?.Value);
                if (!isSongWithClip)
                {
                    issues.Add(new ProfileFinding(
                        LintSeverity.Error,
                        "defs",
                        "missing_def_name",
                        $"Non-abstract {row.DefType} is missing <defName>.",
                        relFile,
                        row.StartLine,
                        "Add <defName>YourMod_UniqueName</defName> or mark Abstract=\"True\"."));
                }
            }

            // Duplicate defName
            if (!isAbstract && !string.IsNullOrWhiteSpace(defName)
                && defsByTypeAndName.TryGetValue((row.DefType, defName), out var dupMatches)
                && dupMatches.Count > 1)
            {
                var other = dupMatches.FirstOrDefault(m => !string.Equals(m.Key, row.Key, StringComparison.Ordinal));
                if (other is not null)
                {
                    issues.Add(new ProfileFinding(
                        LintSeverity.Error,
                        "defs",
                        "duplicate_def_name",
                        $"Duplicate defName '{defName}' for {row.DefType} (also defined in {ToRelativeOrOriginal(modRoot, other.SourceFile)}:{other.StartLine}).",
                        relFile,
                        row.StartLine,
                        "Rename <defName> to a unique identifier."));
                }
            }

            // Missing or circular ParentName
            if (!string.IsNullOrWhiteSpace(parentName))
            {
                if (activeParents.ContainsKey(parentName))
                {
                    if (HasCircularParentChain(row.XmlName, parentName, activeParents))
                    {
                        issues.Add(new ProfileFinding(
                            LintSeverity.Error,
                            "defs",
                            "circular_parent",
                            $"Circular ParentName inheritance detected involving '{parentName}'.",
                            relFile,
                            row.StartLine,
                            "Break the circular ParentName reference."));
                    }
                }
                else if (inactiveParents.TryGetValue(parentName, out var inactiveOwner))
                {
                    var fix = inactiveOwner.Contains('.', StringComparison.Ordinal)
                        ? $"Add MayRequire=\"{inactiveOwner}\" to this def or ensure '{inactiveOwner}' is active."
                        : $"Ensure parent '{parentName}' is active in this profile or guard this def with MayRequire.";
                    issues.Add(new ProfileFinding(
                        LintSeverity.Error,
                        "defs",
                        "missing_parent",
                        $"ParentName '{parentName}' (from inactive {inactiveOwner}) is not active in this profile.",
                        relFile,
                        row.StartLine,
                        fix));
                }
                else if (hasCoreDefs)
                {
                    issues.Add(new ProfileFinding(
                        LintSeverity.Error,
                        "defs",
                        "missing_parent",
                        $"ParentName '{parentName}' was not found in active defs.",
                        relFile,
                        row.StartLine,
                        $"Ensure parent '{parentName}' is defined in an active mod or add a MayRequire guard."));
                }
            }

            // Missing cross-references to defs that exist in inactive mods/branches
            if (inactiveDefs.Count > 0)
            {
                var seenRefs = new HashSet<(string Target, string Path)>();
                foreach (var child in root.Elements())
                {
                    CheckElementCrossRefs(
                        child,
                        child.Name.LocalName,
                        row,
                        relFile,
                        defName,
                        activePackageIds,
                        inactiveDefs,
                        seenRefs,
                        issues);
                }
            }
        }
    }

    private static bool HasCircularParentChain(
        string? startXmlName,
        string initialParentName,
        Dictionary<string, RawDefRow> activeParents)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!string.IsNullOrWhiteSpace(startXmlName))
            visited.Add(startXmlName);

        var current = initialParentName;
        while (!string.IsNullOrWhiteSpace(current))
        {
            if (!visited.Add(current))
                return true;

            if (!activeParents.TryGetValue(current, out var parentRow))
                return false;

            current = parentRow.ParentName;
        }

        return false;
    }

    private static void CheckElementCrossRefs(
        XElement element,
        string xmlPath,
        RawDefRow defRow,
        string relFile,
        string? selfDefName,
        HashSet<string> activePackageIds,
        Dictionary<string, string> inactiveDefs,
        HashSet<(string Target, string Path)> seenRefs,
        List<ProfileFinding> issues)
    {
        if (!DefInheritanceResolver.PassesMayRequire(element, activePackageIds))
            return;

        var name = element.Name.LocalName;
        if (SkippedCrossRefElements.Contains(name) || name.StartsWith("sound", StringComparison.OrdinalIgnoreCase))
            return;

        if (element.HasElements)
        {
            foreach (var child in element.Elements())
            {
                CheckElementCrossRefs(
                    child,
                    $"{xmlPath}/{child.Name.LocalName}",
                    defRow,
                    relFile,
                    selfDefName,
                    activePackageIds,
                    inactiveDefs,
                    seenRefs,
                    issues);
            }
            return;
        }

        TryFlagInactiveRef(name, xmlPath, element, defRow, relFile, selfDefName, inactiveDefs, seenRefs, issues);

        var text = element.Value.Trim();
        if (text.Length > 0)
            TryFlagInactiveRef(text, xmlPath, element, defRow, relFile, selfDefName, inactiveDefs, seenRefs, issues);
    }

    private static void TryFlagInactiveRef(
        string candidate,
        string xmlPath,
        XElement element,
        RawDefRow defRow,
        string relFile,
        string? selfDefName,
        Dictionary<string, string> inactiveDefs,
        HashSet<(string Target, string Path)> seenRefs,
        List<ProfileFinding> issues)
    {
        if (!IsCandidateDefToken(candidate))
            return;

        if (selfDefName is not null && string.Equals(candidate, selfDefName, StringComparison.OrdinalIgnoreCase))
            return;

        if (!inactiveDefs.TryGetValue(candidate, out var owner))
            return;

        if (!seenRefs.Add((candidate, xmlPath)))
            return;

        var line = defRow.StartLine + Math.Max(0, (LineOf(element) ?? 1) - 1);
        var ownerSubject = selfDefName ?? defRow.XmlName ?? defRow.DefType;
        var fix = owner.Contains('.', StringComparison.Ordinal)
            ? $"Add MayRequire=\"{owner}\" on <{element.Name.LocalName}> or on the enclosing def."
            : $"Guard <{element.Name.LocalName}> with MayRequire or ensure '{candidate}' is active.";

        issues.Add(new ProfileFinding(
            LintSeverity.Error,
            "defs",
            "missing_cross_ref",
            $"Active def '{ownerSubject}' references '{candidate}' (from inactive {owner}) at '{xmlPath}'.",
            relFile,
            line,
            fix));
    }

    private static string DescribeInactiveOwner(RawDefRow row, HashSet<string> activePackageIds)
    {
        if (!activePackageIds.Contains(row.ModPackageId))
            return row.ModPackageId;

        if (!string.IsNullOrWhiteSpace(row.MayRequire))
            return row.MayRequire;

        if (!string.IsNullOrWhiteSpace(row.MayRequireAnyOf))
            return row.MayRequireAnyOf;

        var dir = Path.GetDirectoryName(row.SourceFile)?.Replace('\\', '/');
        return string.IsNullOrWhiteSpace(dir) ? row.SourceFile : dir;
    }

    private static bool IsCandidateDefToken(string token)
    {
        if (token.Length == 0 || token.Length > 256)
            return false;
        if (token.Equals("true", StringComparison.OrdinalIgnoreCase)
            || token.Equals("false", StringComparison.OrdinalIgnoreCase))
            return false;
        if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            return false;
        if (!char.IsLetter(token[0]) && token[0] != '_')
            return false;

        foreach (var ch in token)
        {
            if (!char.IsLetterOrDigit(ch) && ch is not ('_' or '.' or '-'))
                return false;
        }

        return true;
    }

    private static bool InspectPatchOperation(
        PatchOperationReport op,
        string relFile,
        string opPath,
        bool hasCoreDefs,
        List<ProfileFinding> issues,
        ref int executedLeafCount)
    {
        if (op.Status == PatchOperationStatus.Skipped)
            return false;

        var reportedError = false;
        var extraFailureDetails = new List<string>();

        foreach (var warn in op.Warnings)
        {
            if (warn.StartsWith("FindMod target(s) ", StringComparison.Ordinal))
                continue;

            if (warn.StartsWith("XPath matched 0 nodes.", StringComparison.Ordinal))
                continue;

            if (warn.Contains("matches an active packageId, but PatchOperationFindMod matches mod display <name>", StringComparison.Ordinal))
            {
                issues.Add(new ProfileFinding(
                    LintSeverity.Warning,
                    "patches",
                    "findmod_uses_package_id",
                    $"{op.OperationType} (op {opPath}): {warn}",
                    relFile,
                    FixHint: "Use the target mod's <name> from About.xml inside <mods>, or switch to MayRequire=\"packageId\"."));
                continue;
            }

            if (warn.StartsWith("Invalid XPath", StringComparison.Ordinal)
                || warn.Equals("Missing <xpath> element.", StringComparison.Ordinal))
            {
                issues.Add(new ProfileFinding(
                    LintSeverity.Error,
                    "patches",
                    "broken_xpath",
                    $"{op.OperationType} (op {opPath}): {warn}",
                    relFile,
                    FixHint: "Fix the XPath selector syntax."));
                reportedError = true;
                continue;
            }

            if (warn.Contains("broad match", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new ProfileFinding(
                    LintSeverity.Warning,
                    "patches",
                    "patch_broad_match",
                    $"{op.OperationType} (op {opPath}) for xpath '{op.XPath}': {warn}",
                    relFile));
                continue;
            }

            if (op.Status == PatchOperationStatus.Failed)
            {
                extraFailureDetails.Add(warn);
            }
            else if (op.Status != PatchOperationStatus.Unsupported)
            {
                issues.Add(new ProfileFinding(
                    LintSeverity.Warning,
                    "patches",
                    "patch_operation_warning",
                    $"{op.OperationType} (op {opPath}): {warn}",
                    relFile));
            }
        }

        if (op.Children is { Count: > 0 })
        {
            var childReportedError = false;
            for (var i = 0; i < op.Children.Count; i++)
            {
                if (InspectPatchOperation(op.Children[i], relFile, $"{opPath}.{i}", hasCoreDefs, issues, ref executedLeafCount))
                    childReportedError = true;
            }

            if (op.Status == PatchOperationStatus.Failed && !reportedError && !childReportedError)
            {
                var detail = extraFailureDetails.Count > 0 ? $" ({string.Join("; ", extraFailureDetails)})" : string.Empty;
                issues.Add(new ProfileFinding(
                    LintSeverity.Error,
                    "patches",
                    "patch_operation_failed",
                    $"{op.OperationType} (op {opPath}) failed{detail}.",
                    relFile));
                reportedError = true;
            }

            return reportedError || childReportedError;
        }

        // Inactive PatchOperationFindMod without <nomatch> is normal when the optional mod isn't active.
        if (string.Equals(op.OperationType, "PatchOperationFindMod", StringComparison.Ordinal)
            && op.Status != PatchOperationStatus.Failed)
        {
            return reportedError;
        }

        executedLeafCount++;

        if (op.Status == PatchOperationStatus.Unsupported)
        {
            issues.Add(new ProfileFinding(
                LintSeverity.Warning,
                "patches",
                "patch_operation_unsupported",
                $"{op.OperationType} (op {opPath}) is not supported by offline dry-run.",
                relFile));
            return reportedError;
        }

        var isMutatingOrConditional = MutatingPatchOperations.Contains(op.OperationType)
            || string.Equals(op.OperationType, "PatchOperationConditional", StringComparison.Ordinal);

        if (!reportedError && isMutatingOrConditional && op.MatchedCount == 0)
        {
            var xpathHint = hasCoreDefs
                ? "Verify the XPath targets raw un-inherited XML nodes active in this profile, or guard it with MayRequire/PatchOperationFindMod."
                : "Verify the XPath targets raw un-inherited XML nodes active in this profile (note: Core/DLC defs were not loaded).";

            if (op.Status == PatchOperationStatus.Succeeded
                && string.Equals(op.SuccessMode, "Always", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add(new ProfileFinding(
                    LintSeverity.Warning,
                    "patches",
                    "patch_silent_noop",
                    $"Silent no-op: {op.OperationType} (op {opPath}) with success='Always' matched 0 nodes for xpath '{op.XPath}'.",
                    relFile,
                    FixHint: xpathHint));
                return false;
            }

            if (op.Status == PatchOperationStatus.Failed)
            {
                issues.Add(new ProfileFinding(
                    LintSeverity.Error,
                    "patches",
                    "patch_xpath_no_match",
                    $"{op.OperationType} (op {opPath}) matched 0 nodes for xpath '{op.XPath}'.",
                    relFile,
                    FixHint: xpathHint));
                return true;
            }
        }

        if (!reportedError && op.Status == PatchOperationStatus.Failed)
        {
            var detail = extraFailureDetails.Count > 0
                ? $": {string.Join("; ", extraFailureDetails)}"
                : string.IsNullOrWhiteSpace(op.XPath)
                    ? string.Empty
                    : $" for xpath '{op.XPath}'";
            issues.Add(new ProfileFinding(
                LintSeverity.Error,
                "patches",
                "patch_operation_failed",
                $"{op.OperationType} (op {opPath}) failed{detail}.",
                relFile,
                FixHint: "Verify the patch operation elements and XPath."));
            return true;
        }

        return reportedError;
    }

    private static List<string> ResolveActiveAssemblies(IReadOnlyList<string> activeFullFolders)
    {
        var gameAssemblyNames = new HashSet<string>(BuildCache.TargetGameAssemblies, StringComparer.OrdinalIgnoreCase);
        var seenDlls = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<string>();

        foreach (var folder in activeFullFolders)
        {
            var assembliesDir = FindSubdirIgnoreCase(folder, "Assemblies");
            if (assembliesDir is null || !Directory.Exists(assembliesDir))
                continue;

            foreach (var dll in Directory.EnumerateFiles(assembliesDir, "*.dll", SearchOption.TopDirectoryOnly)
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var fileName = Path.GetFileName(dll);
                if (gameAssemblyNames.Contains(fileName) || SkippedHarmonyFileNames.Contains(fileName))
                    continue;

                var fullDll = Path.GetFullPath(dll);
                if (seenDlls.Add(fullDll))
                    results.Add(fullDll);
            }
        }

        return results;
    }

    private static List<(string RelativePath, string FullPath)> CollectXmlFiles(
        string modRoot,
        IReadOnlyList<string> activeFullFolders,
        string subFolderName)
    {
        var files = new List<(string RelativePath, string FullPath)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var folder in activeFullFolders)
        {
            var subDir = FindSubdirIgnoreCase(folder, subFolderName);
            if (subDir is null || !Directory.Exists(subDir))
                continue;

            foreach (var file in Directory.EnumerateFiles(subDir, "*.xml", SearchOption.AllDirectories)
                         .OrderBy(p => p, StringComparer.Ordinal))
            {
                var full = Path.GetFullPath(file);
                if (!seen.Add(full))
                    continue;

                var rel = Path.GetRelativePath(modRoot, full).Replace('\\', '/');
                files.Add((rel, full));
            }
        }

        files.Sort((a, b) => StringComparer.Ordinal.Compare(a.RelativePath, b.RelativePath));
        return files;
    }

    private static string? FindSubdirIgnoreCase(string parentDir, string targetName)
    {
        if (!Directory.Exists(parentDir))
            return null;

        var direct = Path.Combine(parentDir, targetName);
        if (Directory.Exists(direct))
            return direct;

        return Directory.EnumerateDirectories(parentDir)
            .FirstOrDefault(d => Path.GetFileName(d).Equals(targetName, StringComparison.OrdinalIgnoreCase));
    }

    private static List<string> ParsePackageIdList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        return raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => s.Length > 0)
            .ToList();
    }

    private static string? GetAttributeIgnoreCase(XElement element, string attributeName)
    {
        return element.Attributes()
            .FirstOrDefault(a => string.Equals(a.Name.LocalName, attributeName, StringComparison.OrdinalIgnoreCase))
            ?.Value;
    }

    private static int? LineOf(XObject? node) =>
        node is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : null;

    private static int AreaRank(string area)
    {
        var idx = Array.IndexOf(AreaOrder, area);
        return idx < 0 ? AreaOrder.Length : idx;
    }

    private static string ToRelativeOrOriginal(string modRoot, string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return path;

        if (!Path.IsPathRooted(path))
            return path.Replace('\\', '/');

        var full = Path.GetFullPath(path);
        if (full.StartsWith(modRoot + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || string.Equals(full, modRoot, StringComparison.Ordinal))
        {
            return Path.GetRelativePath(modRoot, full).Replace('\\', '/');
        }

        return path.Replace('\\', '/');
    }

    private static int CompareByLoadOrder(
        string modA,
        string fileA,
        int lineA,
        string modB,
        string fileB,
        int lineB,
        Dictionary<string, int> loadOrderByPkg)
    {
        var orderA = loadOrderByPkg.TryGetValue(modA, out var oa) ? oa : int.MaxValue;
        var orderB = loadOrderByPkg.TryGetValue(modB, out var ob) ? ob : int.MaxValue;
        var cmp = orderA.CompareTo(orderB);
        if (cmp != 0)
            return cmp;

        cmp = StringComparer.Ordinal.Compare(fileA, fileB);
        return cmp != 0 ? cmp : lineA.CompareTo(lineB);
    }

    private static string? TrimOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
