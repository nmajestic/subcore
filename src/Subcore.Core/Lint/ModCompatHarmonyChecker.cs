using Subcore.Core.Index;
using Subcore.Core.Patching;

namespace Subcore.Core.Lint;

internal static class ModCompatHarmonyChecker
{
    internal static (bool HarmonyChecked, int HarmonyPatchCount, int HarmonyErrorCount, int HarmonyConflictCount) EvaluateProfileHarmony(
        string root,
        IReadOnlyList<string> activeFullFolders,
        List<(string ModPackageId, string AssemblyPath)> otherModAssemblies,
        HashSet<string> activePkgSet,
        TargetModInfo targetInfo,
        ModCompatOptions options,
        AssemblyRedirects redirects,
        Dictionary<string, PatchCheckReport> harmonyCheckCache,
        Dictionary<string, HarmonyConflictReport> harmonyConflictCache,
        List<ProfileFinding> profileIssues)
    {
        var harmonyChecked = false;
        var harmonyPatchCount = 0;
        var harmonyErrorCount = 0;
        var harmonyConflictCount = 0;

        var targetAssemblies = ResolveActiveAssemblies(activeFullFolders);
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
                var asmRel = ModCompatWorkspace.ToRelativeOrOriginal(root, item.Patch.AssemblyPath);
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

        return (harmonyChecked, harmonyPatchCount, harmonyErrorCount, harmonyConflictCount);
    }

    private static List<string> ResolveActiveAssemblies(IReadOnlyList<string> activeFullFolders)
    {
        var gameAssemblyNames = new HashSet<string>(BuildCache.TargetGameAssemblies, StringComparer.OrdinalIgnoreCase);
        var seenDlls = new HashSet<string>(StringComparer.Ordinal);
        var results = new List<string>();

        foreach (var folder in activeFullFolders)
        {
            var assembliesDir = ModCompatWorkspace.FindSubdirIgnoreCase(folder, "Assemblies");
            if (assembliesDir is null || !Directory.Exists(assembliesDir))
                continue;

            foreach (var dll in Directory.EnumerateFiles(assembliesDir, "*.dll", SearchOption.TopDirectoryOnly)
                         .OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
            {
                var fileName = Path.GetFileName(dll);
                if (gameAssemblyNames.Contains(fileName) || ModCompatWorkspace.SkippedHarmonyFileNames.Contains(fileName))
                    continue;

                var fullDll = Path.GetFullPath(dll);
                if (seenDlls.Add(fullDll))
                    results.Add(fullDll);
            }
        }

        return results;
    }
}
