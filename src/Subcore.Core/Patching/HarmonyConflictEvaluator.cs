namespace Subcore.Core.Patching;

internal static class HarmonyConflictEvaluator
{
    internal static List<ConflictRisk> EvaluateSingleModRisks(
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

        AddUncheckedBindingRisks(risks, targetDisplay, modPatches.Concat(otherPatches));
        return risks;
    }

    internal static List<ConflictRisk> EvaluateAllModeRisks(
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

        AddUncheckedBindingRisks(risks, targetDisplay, patches);
        return risks;
    }

    internal static int CompareConflictItems(MethodConflictItem a, MethodConflictItem b)
    {
        var sevCmp = MaxSeverityRank(a.Risks).CompareTo(MaxSeverityRank(b.Risks));
        if (sevCmp != 0)
            return sevCmp;

        var otherCmp = b.OtherPatches.Count.CompareTo(a.OtherPatches.Count);
        if (otherCmp != 0)
            return otherCmp;

        return StringComparer.OrdinalIgnoreCase.Compare(a.TargetDisplay, b.TargetDisplay);
    }

    internal static int CompareHotItems(HotPatchedMethodItem a, HotPatchedMethodItem b)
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

    internal static int MaxSeverityRank(IReadOnlyList<ConflictRisk> risks)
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

    private static void AddUncheckedBindingRisks(
        List<ConflictRisk> risks,
        string targetDisplay,
        IEnumerable<ConflictPatchEntry> patches)
    {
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
    }
}
