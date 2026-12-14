using System.Text.Json;

namespace Subcore.Core.Patching;

public sealed record RuntimePatchEntryDto(
    string Kind,
    string Owner,
    string ModPackageId,
    string AssemblyName,
    string PatchClass,
    string PatchMethod,
    int Priority,
    int Index,
    IReadOnlyList<string> Before,
    IReadOnlyList<string> After,
    bool UncheckedReferenceBinding,
    string? InfixTarget);

public sealed record RuntimePatchedMethodDto(
    string TargetMethod,
    string? TargetAssembly,
    IReadOnlyList<RuntimePatchEntryDto> Patches);

public sealed record RuntimePatchSnapshot(
    bool HarmonyLoaded,
    string? HarmonyVersion,
    int TotalMethods,
    int TotalPatches,
    IReadOnlyList<RuntimePatchedMethodDto> Methods,
    string? Note);

/// <summary>
/// Converts a live runtime patch snapshot from Subcore Link (<c>harmony.patches</c>)
/// into a <see cref="HarmonyConflictReport"/> compatible with <see cref="HarmonyConflictDetector.FormatReport"/>.
/// </summary>
public static class RuntimeHarmonyConflicts
{
    private const string RuntimeBuildKey = "runtime";

    private sealed class RuntimeBucket(string targetKey, string targetDisplay, string? targetAssembly)
    {
        public string TargetKey { get; } = targetKey;
        public string TargetDisplay { get; } = targetDisplay;
        public string? TargetAssembly { get; } = targetAssembly;
        public List<ConflictPatchEntry> ModPatches { get; } = [];
        public List<ConflictPatchEntry> OtherPatches { get; } = [];
    }

    public static RuntimePatchSnapshot ParseSnapshot(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object)
        {
            return new RuntimePatchSnapshot(
                HarmonyLoaded: false,
                HarmonyVersion: null,
                TotalMethods: 0,
                TotalPatches: 0,
                Methods: [],
                Note: "Runtime snapshot payload is not a JSON object.");
        }

        var harmonyLoaded = GetBool(json, "harmony_loaded");
        var harmonyVersion = GetString(json, "harmony_version");
        var totalMethods = GetInt(json, "total_methods");
        var totalPatches = GetInt(json, "total_patches");
        var note = GetString(json, "note");

        var methods = new List<RuntimePatchedMethodDto>();
        if (json.TryGetProperty("methods", out var methodsElem) && methodsElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var methodElem in methodsElem.EnumerateArray())
            {
                if (methodElem.ValueKind != JsonValueKind.Object)
                    continue;

                var targetMethod = GetString(methodElem, "target_method") ?? string.Empty;
                if (string.IsNullOrWhiteSpace(targetMethod))
                    continue;

                var targetAssembly = GetString(methodElem, "target_assembly");
                var patches = new List<RuntimePatchEntryDto>();

                if (methodElem.TryGetProperty("patches", out var patchesElem) && patchesElem.ValueKind == JsonValueKind.Array)
                {
                    foreach (var patchElem in patchesElem.EnumerateArray())
                    {
                        if (patchElem.ValueKind != JsonValueKind.Object)
                            continue;

                        var kind = GetString(patchElem, "kind") ?? "Unknown";
                        var owner = GetString(patchElem, "owner") ?? string.Empty;
                        var modPackageId = GetString(patchElem, "mod_package_id");
                        if (string.IsNullOrWhiteSpace(modPackageId))
                            modPackageId = owner;

                        var assemblyName = GetString(patchElem, "assembly_name") ?? string.Empty;
                        var patchClass = GetString(patchElem, "patch_class") ?? string.Empty;
                        var patchMethod = GetString(patchElem, "patch_method") ?? string.Empty;
                        var priority = GetInt(patchElem, "priority", 400);
                        var index = GetInt(patchElem, "index", 0);
                        var before = GetStringList(patchElem, "before");
                        var after = GetStringList(patchElem, "after");
                        var uncheckedRef = GetBool(patchElem, "unchecked_reference_binding");
                        var infixTarget = GetString(patchElem, "infix_target");

                        patches.Add(new RuntimePatchEntryDto(
                            Kind: kind,
                            Owner: owner,
                            ModPackageId: modPackageId,
                            AssemblyName: assemblyName,
                            PatchClass: patchClass,
                            PatchMethod: patchMethod,
                            Priority: priority,
                            Index: index,
                            Before: before,
                            After: after,
                            UncheckedReferenceBinding: uncheckedRef,
                            InfixTarget: infixTarget));
                    }
                }

                methods.Add(new RuntimePatchedMethodDto(targetMethod, targetAssembly, patches));
            }
        }

        return new RuntimePatchSnapshot(
            HarmonyLoaded: harmonyLoaded,
            HarmonyVersion: harmonyVersion,
            TotalMethods: totalMethods > 0 ? totalMethods : methods.Count,
            TotalPatches: totalPatches > 0 ? totalPatches : methods.Sum(m => m.Patches.Count),
            Methods: methods,
            Note: note);
    }

    public static HarmonyConflictReport Analyze(
        RuntimePatchSnapshot snapshot,
        string? targetModPackageId,
        bool allMode = false,
        int limit = HarmonyConflictDetector.DefaultLimit)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var clampedLimit = Math.Clamp(limit, 1, HarmonyConflictDetector.MaxLimit);
        var warnings = new List<string>();
        if (!string.IsNullOrWhiteSpace(snapshot.Note))
            warnings.Add(snapshot.Note);

        if (!snapshot.HarmonyLoaded)
        {
            return new HarmonyConflictReport(
                Ok: false,
                BuildKey: RuntimeBuildKey,
                AllMode: allMode,
                TargetMod: targetModPackageId,
                InstalledModsScanned: 0,
                InstalledAssembliesScanned: 0,
                TargetModPatchCount: 0,
                ConflictingMethodCount: 0,
                HighRiskCount: 0,
                LeftOut: 0,
                Conflicts: [],
                HotMethods: [],
                Warnings: warnings,
                Hint: null,
                Error: snapshot.Note ?? "Harmony is not loaded in this game session.");
        }

        if (!allMode && string.IsNullOrWhiteSpace(targetModPackageId))
        {
            return new HarmonyConflictReport(
                Ok: false,
                BuildKey: RuntimeBuildKey,
                AllMode: false,
                TargetMod: targetModPackageId,
                InstalledModsScanned: 0,
                InstalledAssembliesScanned: 0,
                TargetModPatchCount: 0,
                ConflictingMethodCount: 0,
                HighRiskCount: 0,
                LeftOut: 0,
                Conflicts: [],
                HotMethods: [],
                Warnings: warnings,
                Hint: null,
                Error: "A target mod package ID is required unless --all mode is enabled.");
        }

        var buckets = new Dictionary<string, RuntimeBucket>(StringComparer.OrdinalIgnoreCase);
        var distinctMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var distinctOtherMods = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var distinctAssemblies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var targetModPatchCount = 0;

        foreach (var method in snapshot.Methods)
        {
            foreach (var patch in method.Patches)
            {
                var modId = ResolveModId(patch);
                if (!string.IsNullOrWhiteSpace(modId))
                    distinctMods.Add(modId);

                if (!string.IsNullOrWhiteSpace(patch.AssemblyName))
                    distinctAssemblies.Add(patch.AssemblyName);

                var kind = ParsePatchKind(patch.Kind);
                var isTargetMod = !allMode && MatchesTargetMod(patch, targetModPackageId!);
                if (isTargetMod)
                    targetModPatchCount++;
                else if (!string.IsNullOrWhiteSpace(modId))
                    distinctOtherMods.Add(modId);

                var outerEntry = CreateConflictEntry(patch, modId, kind, isInfixInnerTarget: false);
                AddToBucket(buckets, method.TargetMethod, method.TargetMethod, method.TargetAssembly, outerEntry, isTargetMod);

                if (kind is HarmonyPatchKind.InnerPrefix or HarmonyPatchKind.InnerPostfix or HarmonyPatchKind.InnerFinalizer
                    && !string.IsNullOrWhiteSpace(patch.InfixTarget))
                {
                    var infixDesc = patch.InfixTarget.Trim();
                    var infixKey = $"infix:{infixDesc}";
                    var infixDisplay = $"{method.TargetMethod} [infix: {infixDesc}]";
                    var infixEntry = CreateConflictEntry(patch, modId, kind, isInfixInnerTarget: true);
                    AddToBucket(buckets, infixKey, infixDisplay, method.TargetAssembly, infixEntry, isTargetMod);
                }
            }
        }

        if (allMode)
        {
            var hotItems = new List<HotPatchedMethodItem>(buckets.Count);
            foreach (var bucket in buckets.Values)
            {
                var patches = bucket.OtherPatches;
                if (patches.Count == 0)
                    continue;

                var modCount = patches
                    .Select(p => p.ModPackageId)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Count();
                var transpilerCount = patches.Count(p => p.Kind == HarmonyPatchKind.Transpiler);
                var risks = EvaluateAllModeRisks(bucket.TargetDisplay, patches, transpilerCount);

                hotItems.Add(new HotPatchedMethodItem(
                    TargetKey: bucket.TargetKey,
                    TargetDisplay: bucket.TargetDisplay,
                    ResolvedMemberId: null,
                    TargetAssembly: bucket.TargetAssembly,
                    ModCount: modCount,
                    PatchCount: patches.Count,
                    SkippingPrefixCount: 0,
                    TranspilerCount: transpilerCount,
                    Patches: patches,
                    Risks: risks));
            }

            hotItems.Sort(CompareHotItems);

            var totalCount = hotItems.Count;
            var highRiskCount = hotItems.Count(item => item.Risks.Any(r => r.Severity == "high"));
            var capped = hotItems.Take(clampedLimit).ToList();
            var leftOut = Math.Max(0, totalCount - capped.Count);
            var hint = leftOut > 0 ? $"Increase limit (max {HarmonyConflictDetector.MaxLimit}) to see more." : null;

            return new HarmonyConflictReport(
                Ok: true,
                BuildKey: RuntimeBuildKey,
                AllMode: true,
                TargetMod: null,
                InstalledModsScanned: distinctMods.Count,
                InstalledAssembliesScanned: distinctAssemblies.Count,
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

        var conflicts = new List<MethodConflictItem>();
        foreach (var bucket in buckets.Values)
        {
            if (bucket.ModPatches.Count == 0 || bucket.OtherPatches.Count == 0)
                continue;

            var risks = EvaluateSingleModRisks(bucket.TargetDisplay, bucket.ModPatches, bucket.OtherPatches);
            conflicts.Add(new MethodConflictItem(
                TargetKey: bucket.TargetKey,
                TargetDisplay: bucket.TargetDisplay,
                ResolvedMemberId: null,
                TargetAssembly: bucket.TargetAssembly,
                ModPatches: bucket.ModPatches,
                OtherPatches: bucket.OtherPatches,
                Risks: risks));
        }

        conflicts.Sort(CompareConflictItems);

        var totalConflicts = conflicts.Count;
        var singleHighRiskCount = conflicts.Count(c => c.Risks.Any(r => r.Severity == "high"));
        var cappedConflicts = conflicts.Take(clampedLimit).ToList();
        var singleLeftOut = Math.Max(0, totalConflicts - cappedConflicts.Count);
        var singleHint = singleLeftOut > 0 ? $"Increase limit (max {HarmonyConflictDetector.MaxLimit}) to see more." : null;

        return new HarmonyConflictReport(
            Ok: true,
            BuildKey: RuntimeBuildKey,
            AllMode: false,
            TargetMod: targetModPackageId,
            InstalledModsScanned: distinctOtherMods.Count,
            InstalledAssembliesScanned: distinctAssemblies.Count,
            TargetModPatchCount: targetModPatchCount,
            ConflictingMethodCount: totalConflicts,
            HighRiskCount: singleHighRiskCount,
            LeftOut: singleLeftOut,
            Conflicts: cappedConflicts,
            HotMethods: [],
            Warnings: warnings,
            Hint: singleHint,
            Error: null);
    }

    private static string ResolveModId(RuntimePatchEntryDto patch)
    {
        if (!string.IsNullOrWhiteSpace(patch.ModPackageId))
            return patch.ModPackageId;

        if (!string.IsNullOrWhiteSpace(patch.Owner))
            return patch.Owner;

        return patch.AssemblyName;
    }

    private static bool MatchesTargetMod(RuntimePatchEntryDto patch, string targetModPackageId) =>
        string.Equals(patch.ModPackageId, targetModPackageId, StringComparison.OrdinalIgnoreCase)
        || string.Equals(patch.Owner, targetModPackageId, StringComparison.OrdinalIgnoreCase);

    private static HarmonyPatchKind ParsePatchKind(string? kind) =>
        kind?.Trim() switch
        {
            "Prefix" => HarmonyPatchKind.Prefix,
            "Postfix" => HarmonyPatchKind.Postfix,
            "Transpiler" => HarmonyPatchKind.Transpiler,
            "Finalizer" => HarmonyPatchKind.Finalizer,
            "ReversePatch" => HarmonyPatchKind.ReversePatch,
            "InnerPrefix" => HarmonyPatchKind.InnerPrefix,
            "InnerPostfix" => HarmonyPatchKind.InnerPostfix,
            "InnerFinalizer" => HarmonyPatchKind.InnerFinalizer,
            _ => HarmonyPatchKind.Unknown,
        };

    private static ConflictPatchEntry CreateConflictEntry(
        RuntimePatchEntryDto patch,
        string modId,
        HarmonyPatchKind kind,
        bool isInfixInnerTarget) =>
        new(
            ModPackageId: modId,
            AssemblyName: patch.AssemblyName,
            PatchClassFullName: patch.PatchClass,
            PatchMethodName: patch.PatchMethod,
            Kind: kind,
            Priority: patch.Priority,
            Before: patch.Before,
            After: patch.After,
            CanPrefixSkipOriginal: null,
            IsUncheckedReferenceBinding: patch.UncheckedReferenceBinding,
            IsInfixInnerTarget: isInfixInnerTarget,
            InfixTargetDescription: patch.InfixTarget);

    private static void AddToBucket(
        Dictionary<string, RuntimeBucket> buckets,
        string targetKey,
        string targetDisplay,
        string? targetAssembly,
        ConflictPatchEntry entry,
        bool isTargetMod)
    {
        if (!buckets.TryGetValue(targetKey, out var bucket))
        {
            bucket = new RuntimeBucket(targetKey, targetDisplay, targetAssembly);
            buckets[targetKey] = bucket;
        }

        if (isTargetMod)
            bucket.ModPatches.Add(entry);
        else
            bucket.OtherPatches.Add(entry);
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

    private static string? GetString(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static bool GetBool(JsonElement obj, string name) =>
        obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.True;

    private static int GetInt(JsonElement obj, string name, int defaultValue = 0) =>
        obj.TryGetProperty(name, out var prop)
        && prop.ValueKind == JsonValueKind.Number
        && prop.TryGetInt32(out var value)
            ? value
            : defaultValue;

    private static IReadOnlyList<string> GetStringList(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<string>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } value)
                list.Add(value);
        }

        return list;
    }
}
