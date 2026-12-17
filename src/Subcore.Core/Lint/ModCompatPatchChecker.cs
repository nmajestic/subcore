using Subcore.Core.Defs;

namespace Subcore.Core.Lint;

internal static class ModCompatPatchChecker
{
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

    internal static (int ExecutedPatchOps, int PatchErrorCount) EvaluateProfilePatches(
        string root,
        List<DefPatchFileRow> basePatches,
        ProfileDefScan defScan,
        List<RawDefRow> profileDefs,
        HashSet<string> activePkgSet,
        HashSet<string> activeModNames,
        Dictionary<string, int> loadOrderByPkg,
        TargetModInfo targetInfo,
        PatchEngine patchEngine,
        bool hasCoreDefs,
        List<ProfileFinding> profileIssues)
    {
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
                var relFile = ModCompatWorkspace.ToRelativeOrOriginal(root, fileReport.SourceFile);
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

        return (executedPatchOps, patchErrorCount);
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
}
