using System.Text;
using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Subcore.Core.Defs;
using Subcore.Core.Index;
using Subcore.Core.Mods;
using Subcore.Core.Patching;

namespace Subcore.Core.Diff;

/// <summary>
/// Combines code diff, def diff, Harmony validation, transpiler dry-run, IL edge scanning,
/// and XML patch dry-run to classify what a game update broke, put at risk, or left fine for mods.
/// </summary>
public static class ModImpactAnalyzer
{
    private sealed class DiffContext
    {
        public required CodeDiffResult CodeDiff { get; init; }
        public required IReadOnlyList<string> OldCodeSearchDirs { get; init; }
        public required Dictionary<string, TypeDiffItem> RemovedTypesByOldId { get; init; }
        public required Dictionary<string, TypeDiffItem> RenamedTypesByOldId { get; init; }
        public required Dictionary<string, TypeDiffItem> RemovedTypesByFullName { get; init; }
        public required Dictionary<string, TypeDiffItem> RenamedTypesByFullName { get; init; }
        public required Dictionary<string, MemberDiffItem> RemovedMembersByOldId { get; init; }
        public required Dictionary<string, MemberDiffItem> RenamedMembersByOldId { get; init; }
        public required Dictionary<string, MemberDiffItem> SignatureChangedMembersByOldId { get; init; }
        public required Dictionary<string, MemberDiffItem> BodyChangedMembersByOldId { get; init; }
        public required Dictionary<string, MemberDiffItem> BodyChangedMembersByNewId { get; init; }
        public required Dictionary<(string TypeFullName, string MemberName), List<MemberDiffItem>> MemberChangesByTypeAndName { get; init; }

        public DefDiffResult? DefDiff { get; init; }
        public Dictionary<(string DefType, string DefName), DefDiffItem>? RemovedDefsByKey { get; init; }
        public Dictionary<(string DefType, string DefName), DefDiffItem>? ModifiedDefsByKey { get; init; }
        public Dictionary<string, DefDiffItem>? RemovedDefsByName { get; init; }
        public Dictionary<string, DefDiffItem>? ModifiedDefsByName { get; init; }
        public HashSet<string>? TargetDefNamesForCrossRefs { get; init; }
        public List<DefDiffItem>? XPathImpactItems { get; init; }
        public Dictionary<(string DefType, string DefName), DefDiffItem>? HierarchyRiskDefs { get; init; }
        public XDocument? NewRawDefsDoc { get; init; }
        public List<DefPatchFileRow>? NewOfficialPatches { get; init; }
        public HashSet<string>? OfficialPackageIds { get; init; }
        public HashSet<string>? OfficialModNames { get; init; }
    }

    public static ModImpactReport AnalyzeMod(
        string modRoot,
        SourceIndexHandle oldCode,
        SourceIndexHandle newCode,
        DefDatabaseHandle? oldDefs = null,
        DefDatabaseHandle? newDefs = null,
        AssemblyRedirects? redirects = null,
        string? gameDir = null,
        bool dryRunTranspilers = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        ArgumentNullException.ThrowIfNull(oldCode);
        ArgumentNullException.ThrowIfNull(newCode);

        var (context, error) = BuildContext(oldCode, newCode, oldDefs, newDefs, gameDir);
        if (context is null)
        {
            return new ModImpactReport(
                Ok: false,
                ModRoot: modRoot,
                PackageId: string.Empty,
                OldBuildKey: oldCode.BuildKey,
                NewBuildKey: newCode.BuildKey,
                OverallStatus: ModImpactSeverity.Broken,
                BrokenCount: 0,
                AtRiskCount: 0,
                Items: [],
                Error: error);
        }

        ModRepo repo;
        try
        {
            repo = ModRepo.Open(modRoot);
        }
        catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
        {
            return new ModImpactReport(
                Ok: false,
                ModRoot: modRoot,
                PackageId: string.Empty,
                OldBuildKey: oldCode.BuildKey,
                NewBuildKey: newCode.BuildKey,
                OverallStatus: ModImpactSeverity.Broken,
                BrokenCount: 0,
                AtRiskCount: 0,
                Items: [],
                Error: ex.Message);
        }

        return AnalyzeModWithContext(repo.Root, repo.PackageId, repo.Name, newCode, context, redirects, gameDir, dryRunTranspilers);
    }

    public static AllModsImpactReport AnalyzeProjects(
        string projectsDir,
        SourceIndexHandle oldCode,
        SourceIndexHandle newCode,
        DefDatabaseHandle? oldDefs = null,
        DefDatabaseHandle? newDefs = null,
        IReadOnlyList<string>? ignoreProjects = null,
        AssemblyRedirects? redirects = null,
        string? gameDir = null,
        bool dryRunTranspilers = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectsDir);
        ArgumentNullException.ThrowIfNull(oldCode);
        ArgumentNullException.ThrowIfNull(newCode);

        if (!Directory.Exists(projectsDir))
        {
            return new AllModsImpactReport(
                Ok: false,
                OldBuildKey: oldCode.BuildKey,
                NewBuildKey: newCode.BuildKey,
                ModsAnalyzed: 0,
                BrokenMods: 0,
                AtRiskMods: 0,
                FineMods: 0,
                Mods: []);
        }

        var (context, _) = BuildContext(oldCode, newCode, oldDefs, newDefs, gameDir);
        if (context is null)
        {
            return new AllModsImpactReport(
                Ok: false,
                OldBuildKey: oldCode.BuildKey,
                NewBuildKey: newCode.BuildKey,
                ModsAnalyzed: 0,
                BrokenMods: 0,
                AtRiskMods: 0,
                FineMods: 0,
                Mods: []);
        }

        var projects = ProjectMods.Find(projectsDir, ignoreProjects ?? []);
        var reports = new List<ModImpactReport>(projects.Mods.Count);

        foreach (var pm in projects.Mods)
        {
            if (pm.Mod is null)
            {
                reports.Add(new ModImpactReport(
                    Ok: false,
                    ModRoot: pm.Folder,
                    PackageId: Path.GetFileName(pm.Folder),
                    OldBuildKey: oldCode.BuildKey,
                    NewBuildKey: newCode.BuildKey,
                    OverallStatus: ModImpactSeverity.Broken,
                    BrokenCount: 0,
                    AtRiskCount: 0,
                    Items: [],
                    Error: pm.Problem ?? "Could not open mod repository."));
                continue;
            }

            reports.Add(AnalyzeModWithContext(
                pm.Mod.Root,
                pm.Mod.PackageId,
                pm.Mod.Name,
                newCode,
                context,
                redirects,
                gameDir,
                dryRunTranspilers));
        }

        var brokenMods = reports.Count(r => r.OverallStatus == ModImpactSeverity.Broken);
        var atRiskMods = reports.Count(r => r.OverallStatus == ModImpactSeverity.AtRisk);
        var fineMods = reports.Count(r => r.OverallStatus == ModImpactSeverity.ProbablyFine);

        return new AllModsImpactReport(
            Ok: reports.All(r => r.Ok),
            OldBuildKey: oldCode.BuildKey,
            NewBuildKey: newCode.BuildKey,
            ModsAnalyzed: reports.Count,
            BrokenMods: brokenMods,
            AtRiskMods: atRiskMods,
            FineMods: fineMods,
            Mods: reports);
    }

    public static string FormatReport(ModImpactReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        var statusLabel = FormatSeverityLabel(report.OverallStatus);
        var modLabel = string.IsNullOrWhiteSpace(report.PackageId) ? report.ModRoot : report.PackageId;
        sb.AppendLine($"{modLabel} [{statusLabel}] ({report.BrokenCount} broken, {report.AtRiskCount} at risk)");

        if (!report.Ok && !string.IsNullOrWhiteSpace(report.Error))
        {
            sb.AppendLine($"  ERROR: {report.Error}");
            return sb.ToString().TrimEnd();
        }

        var broken = report.Items.Where(i => i.Severity == ModImpactSeverity.Broken).ToList();
        var atRisk = report.Items.Where(i => i.Severity == ModImpactSeverity.AtRisk).ToList();
        var fine = report.Items.Where(i => i.Severity == ModImpactSeverity.ProbablyFine).ToList();

        if (broken.Count > 0)
        {
            sb.AppendLine("  BROKEN:");
            foreach (var item in broken)
                AppendItemLine(sb, item);
        }

        if (atRisk.Count > 0)
        {
            sb.AppendLine("  AT RISK:");
            foreach (var item in atRisk)
                AppendItemLine(sb, item);
        }

        if (broken.Count == 0 && atRisk.Count == 0)
        {
            sb.AppendLine("  PROBABLY FINE:");
            if (fine.Count > 0)
            {
                foreach (var item in fine)
                    AppendItemLine(sb, item);
            }
            else
            {
                sb.AppendLine("    No breaking or at-risk changes detected.");
            }
        }

        return sb.ToString().TrimEnd();
    }

    public static string FormatAllReport(AllModsImpactReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        sb.AppendLine(
            $"Mod impact ({report.OldBuildKey} -> {report.NewBuildKey}): " +
            $"{report.ModsAnalyzed} mods analyzed | " +
            $"{report.BrokenMods} BROKEN, {report.AtRiskMods} AT RISK, {report.FineMods} PROBABLY FINE");

        foreach (var mod in report.Mods)
        {
            sb.AppendLine();
            sb.AppendLine(FormatReport(mod));
        }

        return sb.ToString().TrimEnd();
    }

    private static void AppendItemLine(StringBuilder sb, ModImpactItem item)
    {
        sb.AppendLine($"    [{item.Category}] {item.ModSymbolOrFile} -> {item.GameTarget}: {item.Reason} | Fix: {item.FixHint}");
    }

    private static string FormatSeverityLabel(ModImpactSeverity severity) => severity switch
    {
        ModImpactSeverity.Broken => "BROKEN",
        ModImpactSeverity.AtRisk => "AT RISK",
        ModImpactSeverity.ProbablyFine => "PROBABLY FINE",
        _ => severity.ToString().ToUpperInvariant()
    };

    private static (DiffContext? Context, string? Error) BuildContext(
        SourceIndexHandle oldCode,
        SourceIndexHandle newCode,
        DefDatabaseHandle? oldDefs,
        DefDatabaseHandle? newDefs,
        string? gameDir)
    {
        var codeDiff = CodeDiffService.Diff(
            oldCode,
            newCode,
            new CodeDiffRequest(IncludeDetails: true, Limit: int.MaxValue));

        if (!codeDiff.Ok)
            return (null, codeDiff.Error ?? "Code diff failed.");

        var removedTypesByOldId = new Dictionary<string, TypeDiffItem>(StringComparer.Ordinal);
        var renamedTypesByOldId = new Dictionary<string, TypeDiffItem>(StringComparer.Ordinal);
        var removedTypesByFullName = new Dictionary<string, TypeDiffItem>(StringComparer.Ordinal);
        var renamedTypesByFullName = new Dictionary<string, TypeDiffItem>(StringComparer.Ordinal);

        foreach (var t in codeDiff.TypeChanges)
        {
            if (t.OldId is null)
                continue;

            if (t.Kind == CodeChangeKind.Removed)
            {
                removedTypesByOldId[t.OldId] = t;
                removedTypesByFullName[t.FullName] = t;
            }
            else if (t.Kind == CodeChangeKind.Renamed)
            {
                renamedTypesByOldId[t.OldId] = t;
                renamedTypesByFullName[t.FullName] = t;
            }
        }

        var removedMembersByOldId = new Dictionary<string, MemberDiffItem>(StringComparer.Ordinal);
        var renamedMembersByOldId = new Dictionary<string, MemberDiffItem>(StringComparer.Ordinal);
        var sigChangedByOldId = new Dictionary<string, MemberDiffItem>(StringComparer.Ordinal);
        var bodyChangedByOldId = new Dictionary<string, MemberDiffItem>(StringComparer.Ordinal);
        var bodyChangedByNewId = new Dictionary<string, MemberDiffItem>(StringComparer.Ordinal);
        var byTypeAndName = new Dictionary<(string TypeFullName, string MemberName), List<MemberDiffItem>>();

        foreach (var m in codeDiff.MemberChanges)
        {
            if (m.OldId is not null)
            {
                switch (m.Kind)
                {
                    case CodeChangeKind.Removed:
                        removedMembersByOldId[m.OldId] = m;
                        break;
                    case CodeChangeKind.Renamed:
                        renamedMembersByOldId[m.OldId] = m;
                        break;
                    case CodeChangeKind.SignatureChanged:
                        sigChangedByOldId[m.OldId] = m;
                        break;
                    case CodeChangeKind.BodyChanged:
                        bodyChangedByOldId[m.OldId] = m;
                        break;
                }

                var memberName = ExtractMemberNameFromDocId(m.OldId, m.TypeFullName);
                if (!string.IsNullOrEmpty(memberName))
                {
                    var key = (m.TypeFullName, memberName);
                    if (!byTypeAndName.TryGetValue(key, out var list))
                    {
                        list = [];
                        byTypeAndName[key] = list;
                    }

                    list.Add(m);
                }
            }

            if (m.Kind == CodeChangeKind.BodyChanged && m.NewId is not null)
                bodyChangedByNewId[m.NewId] = m;
        }

        var oldSearchDirs = CollectAssemblySearchDirs(oldCode.SymbolsDbPath, gameDir);

        DefDiffResult? defDiff = null;
        Dictionary<(string DefType, string DefName), DefDiffItem>? removedDefsByKey = null;
        Dictionary<(string DefType, string DefName), DefDiffItem>? modifiedDefsByKey = null;
        Dictionary<string, DefDiffItem>? removedDefsByName = null;
        Dictionary<string, DefDiffItem>? modifiedDefsByName = null;
        HashSet<string>? targetDefNamesForCrossRefs = null;
        List<DefDiffItem>? xpathImpactItems = null;
        Dictionary<(string DefType, string DefName), DefDiffItem>? hierarchyRiskDefs = null;
        XDocument? newRawDefsDoc = null;
        List<DefPatchFileRow>? newOfficialPatches = null;
        HashSet<string>? officialPackageIds = null;
        HashSet<string>? officialModNames = null;

        if (oldDefs is not null && newDefs is not null)
        {
            defDiff = DefDiffService.Diff(
                oldDefs,
                newDefs,
                new DefDiffRequest(IncludeDetails: true, Limit: int.MaxValue));

            if (!defDiff.Ok)
                return (null, defDiff.Error ?? "Def diff failed.");

            var pairComparer = DefKeyComparer.Instance;
            removedDefsByKey = new Dictionary<(string DefType, string DefName), DefDiffItem>(pairComparer);
            modifiedDefsByKey = new Dictionary<(string DefType, string DefName), DefDiffItem>(pairComparer);
            removedDefsByName = new Dictionary<string, DefDiffItem>(StringComparer.OrdinalIgnoreCase);
            modifiedDefsByName = new Dictionary<string, DefDiffItem>(StringComparer.OrdinalIgnoreCase);
            targetDefNamesForCrossRefs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            xpathImpactItems = [];
            hierarchyRiskDefs = new Dictionary<(string DefType, string DefName), DefDiffItem>(pairComparer);

            foreach (var item in defDiff.Changes)
            {
                var normalizedName = item.DefName.StartsWith("abstract:", StringComparison.OrdinalIgnoreCase)
                    ? item.DefName["abstract:".Length..]
                    : item.DefName;

                if (item.Kind == DefChangeKind.Removed)
                {
                    removedDefsByKey[(item.DefType, item.DefName)] = item;
                    removedDefsByKey[(item.DefType, normalizedName)] = item;
                    removedDefsByName.TryAdd(item.DefName, item);
                    removedDefsByName.TryAdd(normalizedName, item);
                    targetDefNamesForCrossRefs.Add(normalizedName);
                }
                else if (item.Kind == DefChangeKind.Modified)
                {
                    modifiedDefsByKey[(item.DefType, item.DefName)] = item;
                    modifiedDefsByKey[(item.DefType, normalizedName)] = item;
                    modifiedDefsByName.TryAdd(item.DefName, item);
                    modifiedDefsByName.TryAdd(normalizedName, item);
                    targetDefNamesForCrossRefs.Add(normalizedName);

                    if (item.XPathImpactNotes.Count > 0)
                        xpathImpactItems.Add(item);

                    if (item.ParentChanged || item.FieldChanges.Any(fc => fc.MovedBetweenParentAndChild))
                    {
                        hierarchyRiskDefs[(item.DefType, item.DefName)] = item;
                        hierarchyRiskDefs[(item.DefType, normalizedName)] = item;
                    }
                }
            }

            if (File.Exists(newDefs.GameDefsDbPath))
            {
                (newRawDefsDoc, newOfficialPatches, officialPackageIds, officialModNames) =
                    LoadNewGameDefsForDryRun(newDefs);
            }
        }

        return (new DiffContext
        {
            CodeDiff = codeDiff,
            OldCodeSearchDirs = oldSearchDirs,
            RemovedTypesByOldId = removedTypesByOldId,
            RenamedTypesByOldId = renamedTypesByOldId,
            RemovedTypesByFullName = removedTypesByFullName,
            RenamedTypesByFullName = renamedTypesByFullName,
            RemovedMembersByOldId = removedMembersByOldId,
            RenamedMembersByOldId = renamedMembersByOldId,
            SignatureChangedMembersByOldId = sigChangedByOldId,
            BodyChangedMembersByOldId = bodyChangedByOldId,
            BodyChangedMembersByNewId = bodyChangedByNewId,
            MemberChangesByTypeAndName = byTypeAndName,
            DefDiff = defDiff,
            RemovedDefsByKey = removedDefsByKey,
            ModifiedDefsByKey = modifiedDefsByKey,
            RemovedDefsByName = removedDefsByName,
            ModifiedDefsByName = modifiedDefsByName,
            TargetDefNamesForCrossRefs = targetDefNamesForCrossRefs,
            XPathImpactItems = xpathImpactItems,
            HierarchyRiskDefs = hierarchyRiskDefs,
            NewRawDefsDoc = newRawDefsDoc,
            NewOfficialPatches = newOfficialPatches,
            OfficialPackageIds = officialPackageIds,
            OfficialModNames = officialModNames
        }, null);
    }

    private static ModImpactReport AnalyzeModWithContext(
        string modRoot,
        string packageId,
        string modName,
        SourceIndexHandle newCode,
        DiffContext context,
        AssemblyRedirects? redirects,
        string? gameDir,
        bool dryRunTranspilers)
    {
        var items = new List<ModImpactItem>();
        var seen = new HashSet<(ModImpactSeverity, string, string, string)>();

        void AddItem(ModImpactItem item)
        {
            if (seen.Add((item.Severity, item.Category, item.ModSymbolOrFile, item.GameTarget)))
                items.Add(item);
        }

        AnalyzeHarmonyPatches(modRoot, packageId, newCode, context, redirects, gameDir, dryRunTranspilers, AddItem);
        AnalyzeCSharpUsage(modRoot, packageId, context, redirects, AddItem);
        AnalyzeDefsAndPatches(modRoot, packageId, modName, context, AddItem);

        var brokenCount = items.Count(i => i.Severity == ModImpactSeverity.Broken);
        var atRiskCount = items.Count(i => i.Severity == ModImpactSeverity.AtRisk);
        var overall = brokenCount > 0
            ? ModImpactSeverity.Broken
            : atRiskCount > 0
                ? ModImpactSeverity.AtRisk
                : ModImpactSeverity.ProbablyFine;

        return new ModImpactReport(
            Ok: true,
            ModRoot: modRoot,
            PackageId: packageId,
            OldBuildKey: context.CodeDiff.OldBuildKey,
            NewBuildKey: context.CodeDiff.NewBuildKey,
            OverallStatus: overall,
            BrokenCount: brokenCount,
            AtRiskCount: atRiskCount,
            Items: items,
            Error: null);
    }

    private static void AnalyzeHarmonyPatches(
        string modRoot,
        string packageId,
        SourceIndexHandle newCode,
        DiffContext context,
        AssemblyRedirects? redirects,
        string? gameDir,
        bool dryRunTranspilers,
        Action<ModImpactItem> addItem)
    {
        var report = HarmonyPatchChecker.CheckMod(newCode, modRoot, gameDir, packageId, redirects);

        foreach (var item in report.Items)
        {
            var isTranspiler = item.Patch.Kind == HarmonyPatchKind.Transpiler;
            var category = isTranspiler ? "harmony_transpiler" : "harmony_patch";
            var modSymbol = item.Patch.PatchMethodId;
            var gameTarget = item.ResolvedTargetSignature
                ?? (!string.IsNullOrWhiteSpace(item.Patch.TargetTypeFullName)
                    ? $"{item.Patch.TargetTypeFullName}.{item.Patch.TargetMethodName ?? "*"}"
                    : item.Patch.PatchMethodName);

            if (item.Status is PatchCheckStatus.NotFound or PatchCheckStatus.Ambiguous or PatchCheckStatus.SignatureMismatch)
            {
                var reason = item.Errors.Count > 0 ? string.Join("; ", item.Errors) : item.SummaryLine;
                var fixHint = BuildHarmonyFixHint(item.Patch, item.Status, context);
                addItem(new ModImpactItem(ModImpactSeverity.Broken, category, modSymbol, gameTarget, reason, fixHint));
                continue;
            }

            if (item.Status is PatchCheckStatus.Ok or PatchCheckStatus.Warning &&
                item.ResolvedTargetId is not null &&
                context.BodyChangedMembersByNewId.ContainsKey(item.ResolvedTargetId))
            {
                if (isTranspiler && dryRunTranspilers)
                {
                    var dryRun = TranspilerMatchService.DryRunTranspiler(
                        newCode,
                        item.ResolvedTargetId,
                        item.Patch.AssemblyPath,
                        item.Patch.PatchClassFullName,
                        item.Patch.PatchMethodName,
                        gameDir);

                    if (!dryRun.Ok)
                    {
                        var err = dryRun.Error ?? string.Join("; ", dryRun.ValidationErrors);
                        addItem(new ModImpactItem(
                            ModImpactSeverity.Broken,
                            category,
                            modSymbol,
                            gameTarget,
                            $"Target body changed and transpiler dry-run failed: {err}",
                            "Inspect target IL diff and update transpiler CodeMatcher / IL pattern."));
                    }
                    else
                    {
                        addItem(new ModImpactItem(
                            ModImpactSeverity.AtRisk,
                            category,
                            modSymbol,
                            gameTarget,
                            "Target body changed; dry-run succeeded, review diff",
                            "Review target method diff to confirm transpiler still targets the intended logic."));
                    }
                }
                else
                {
                    addItem(new ModImpactItem(
                        ModImpactSeverity.AtRisk,
                        category,
                        modSymbol,
                        gameTarget,
                        "Target method body changed in the new build",
                        "Review target method diff to verify patch assumptions still hold."));
                }
            }
        }
    }

    private static string BuildHarmonyFixHint(
        DiscoveredHarmonyPatch patch,
        PatchCheckStatus status,
        DiffContext context)
    {
        if (!string.IsNullOrWhiteSpace(patch.TargetTypeFullName))
        {
            if (context.RenamedTypesByFullName.TryGetValue(patch.TargetTypeFullName, out var renamedType))
                return $"Update [HarmonyPatch] target type to '{renamedType.NewFullName}'.";

            if (context.RemovedTypesByFullName.ContainsKey(patch.TargetTypeFullName))
                return $"Target type '{patch.TargetTypeFullName}' was removed; remove patch or find a replacement.";

            if (!string.IsNullOrWhiteSpace(patch.TargetMethodName) &&
                context.MemberChangesByTypeAndName.TryGetValue((patch.TargetTypeFullName, patch.TargetMethodName), out var matches))
            {
                var renamed = matches.FirstOrDefault(m => m.Kind == CodeChangeKind.Renamed);
                if (renamed is not null)
                    return $"Update [HarmonyPatch] target method to '{renamed.NewSignature ?? renamed.NewId}'.";

                var sigChanged = matches.FirstOrDefault(m => m.Kind == CodeChangeKind.SignatureChanged);
                if (sigChanged is not null)
                    return $"Update [HarmonyPatch] argument types or patch parameters to match '{sigChanged.NewSignature}'.";

                var removed = matches.FirstOrDefault(m => m.Kind == CodeChangeKind.Removed);
                if (removed is not null)
                    return $"Target method '{patch.TargetMethodName}' was removed; remove patch or find a replacement hook.";
            }
        }

        return status switch
        {
            PatchCheckStatus.Ambiguous => "Specify explicit argument types in [HarmonyPatch] to disambiguate overloads.",
            PatchCheckStatus.SignatureMismatch => "Update patch parameter types/names to match the new target method signature.",
            _ => "Update [HarmonyPatch] target type/method to match the new build."
        };
    }

    private static void AnalyzeCSharpUsage(
        string modRoot,
        string packageId,
        DiffContext context,
        AssemblyRedirects? redirects,
        Action<ModImpactItem> addItem)
    {
        var assemblyPaths = ModAssemblyIndexer.ResolveActiveAssemblyPaths(modRoot);
        if (assemblyPaths.Count == 0)
            return;

        var searchDirs = new List<string>(context.OldCodeSearchDirs);
        foreach (var dll in assemblyPaths)
        {
            var dir = Path.GetDirectoryName(dll);
            if (!string.IsNullOrWhiteSpace(dir) && !searchDirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                searchDirs.Add(dir);
        }

        using var modDb = new SqliteConnection("Data Source=:memory:");
        modDb.Open();
        SymbolGraphSchema.Initialize(modDb);

        foreach (var dll in assemblyPaths)
        {
            IlIndexer.IndexAssembly(dll, modDb, redirects, searchDirs, packageId);
        }

        // 1. Subclass base types and implemented interfaces
        using (var typeCmd = modDb.CreateCommand())
        {
            typeCmd.CommandText = "SELECT full_name, base_type_id FROM types WHERE base_type_id IS NOT NULL;";
            using var reader = typeCmd.ExecuteReader();
            while (reader.Read())
            {
                var fullName = reader.GetString(0);
                var baseTypeId = reader.GetString(1);

                if (context.RemovedTypesByOldId.TryGetValue(baseTypeId, out var removedBase))
                {
                    addItem(new ModImpactItem(
                        ModImpactSeverity.Broken,
                        "csharp_override",
                        fullName,
                        removedBase.FullName,
                        "Base class was removed in the new build",
                        "Replace base class or remove dependent type."));
                }
                else if (context.RenamedTypesByOldId.TryGetValue(baseTypeId, out var renamedBase))
                {
                    addItem(new ModImpactItem(
                        ModImpactSeverity.Broken,
                        "csharp_override",
                        fullName,
                        renamedBase.FullName,
                        $"Base class was renamed to '{renamedBase.NewFullName}'",
                        $"Update base class to '{renamedBase.NewFullName}'."));
                }
            }
        }

        // 2. Method/field/type edges (overrides, calls, field reads/writes, type refs)
        using var edgeCmd = modDb.CreateCommand();
        edgeCmd.CommandText = "SELECT DISTINCT source_id, target_id, kind FROM edges;";
        using var edgeReader = edgeCmd.ExecuteReader();
        while (edgeReader.Read())
        {
            var sourceId = edgeReader.GetString(0);
            var targetId = edgeReader.GetString(1);
            var kind = edgeReader.GetString(2);

            if (kind is EdgeKinds.Override or EdgeKinds.Implements)
            {
                CheckMemberEdge("csharp_override", sourceId, targetId, includeBodyChanged: true, context, addItem);
            }
            else if (kind is EdgeKinds.Call or EdgeKinds.CallVirt or EdgeKinds.Delegate or EdgeKinds.FieldRead or EdgeKinds.FieldWrite)
            {
                CheckMemberEdge("csharp_call", sourceId, targetId, includeBodyChanged: false, context, addItem);
            }
            else if (kind == EdgeKinds.TypeRef)
            {
                if (context.RemovedTypesByOldId.TryGetValue(targetId, out var removedType))
                {
                    addItem(new ModImpactItem(
                        ModImpactSeverity.Broken,
                        "csharp_call",
                        sourceId,
                        removedType.FullName,
                        "Referenced game type was removed in the new build",
                        "Remove or replace references to this type."));
                }
                else if (context.RenamedTypesByOldId.TryGetValue(targetId, out var renamedType))
                {
                    addItem(new ModImpactItem(
                        ModImpactSeverity.Broken,
                        "csharp_call",
                        sourceId,
                        renamedType.FullName,
                        $"Referenced game type was renamed to '{renamedType.NewFullName}'",
                        $"Update type reference to '{renamedType.NewFullName}'."));
                }
            }
        }
    }

    private static void CheckMemberEdge(
        string category,
        string sourceId,
        string targetId,
        bool includeBodyChanged,
        DiffContext context,
        Action<ModImpactItem> addItem)
    {
        if (context.RemovedMembersByOldId.TryGetValue(targetId, out var removed))
        {
            addItem(new ModImpactItem(
                ModImpactSeverity.Broken,
                category,
                sourceId,
                removed.OldSignature ?? targetId,
                category == "csharp_override"
                    ? "Overridden/implemented game member was removed"
                    : "Referenced game method/field was removed",
                category == "csharp_override"
                    ? "Remove override or update to replacement base member."
                    : "Replace call or field access with new API."));
            return;
        }

        if (context.RenamedMembersByOldId.TryGetValue(targetId, out var renamed))
        {
            var newTarget = renamed.NewSignature ?? renamed.NewId ?? "(renamed)";
            addItem(new ModImpactItem(
                ModImpactSeverity.Broken,
                category,
                sourceId,
                renamed.OldSignature ?? targetId,
                $"Target member was renamed to '{newTarget}'",
                $"Update reference to '{newTarget}'."));
            return;
        }

        if (context.SignatureChangedMembersByOldId.TryGetValue(targetId, out var sigChanged))
        {
            addItem(new ModImpactItem(
                ModImpactSeverity.Broken,
                category,
                sourceId,
                sigChanged.OldSignature ?? targetId,
                $"Target member signature changed to '{sigChanged.NewSignature}'",
                $"Update signature/call site to match '{sigChanged.NewSignature}'."));
            return;
        }

        if (includeBodyChanged && context.BodyChangedMembersByOldId.TryGetValue(targetId, out var bodyChanged))
        {
            addItem(new ModImpactItem(
                ModImpactSeverity.AtRisk,
                category,
                sourceId,
                bodyChanged.NewSignature ?? targetId,
                "Overridden base method body changed in the new build",
                "Review base method diff to ensure override behavior remains compatible."));
        }
    }

    private static void AnalyzeDefsAndPatches(
        string modRoot,
        string packageId,
        string modName,
        DiffContext context,
        Action<ModImpactItem> addItem)
    {
        if (context.DefDiff is null ||
            context.RemovedDefsByKey is null ||
            context.ModifiedDefsByKey is null ||
            context.RemovedDefsByName is null ||
            context.ModifiedDefsByName is null)
        {
            return;
        }

        var activePackageIds = new HashSet<string>(
            context.OfficialPackageIds ?? Enumerable.Empty<string>(),
            StringComparer.OrdinalIgnoreCase)
        {
            packageId
        };

        var loaded = DefLoader.LoadMod(
            packageId,
            modName,
            "project",
            modRoot,
            loadOrder: 1000,
            activePackageIds);

        // 1. ParentName references
        foreach (var parentRef in loaded.ParentRefs)
        {
            var removed = LookupDef(
                parentRef.TargetDefType,
                parentRef.TargetDefName,
                context.RemovedDefsByKey,
                context.RemovedDefsByName);

            if (removed is not null)
            {
                addItem(new ModImpactItem(
                    ModImpactSeverity.Broken,
                    "def_parent",
                    parentRef.SourceId,
                    parentRef.TargetDefName,
                    "Parent def was removed in the new build",
                    "Update ParentName to an existing base def or inline inherited fields."));
                continue;
            }

            var modified = LookupDef(
                parentRef.TargetDefType,
                parentRef.TargetDefName,
                context.ModifiedDefsByKey,
                context.ModifiedDefsByName);

            if (modified is not null)
            {
                addItem(new ModImpactItem(
                    ModImpactSeverity.AtRisk,
                    "def_parent",
                    parentRef.SourceId,
                    parentRef.TargetDefName,
                    $"Parent def modified ({SummarizeFieldChanges(modified.FieldChanges)})",
                    "Review changed parent fields to verify inherited values."));
            }
        }

        // 2. XML cross-references
        if (context.TargetDefNamesForCrossRefs is { Count: > 0 } && loaded.Defs.Count > 0)
        {
            var xrefs = DefLoader.ExtractXmlCrossRefs(loaded.Defs, context.TargetDefNamesForCrossRefs);
            foreach (var xref in xrefs)
            {
                var targetLabel = string.IsNullOrWhiteSpace(xref.FieldPath)
                    ? xref.TargetDefName
                    : $"{xref.TargetDefName} ({xref.FieldPath})";

                if (context.RemovedDefsByName.TryGetValue(xref.TargetDefName, out _))
                {
                    addItem(new ModImpactItem(
                        ModImpactSeverity.Broken,
                        "def_ref",
                        xref.SourceId,
                        targetLabel,
                        $"Referenced vanilla def '{xref.TargetDefName}' was removed",
                        $"Update '{xref.FieldPath ?? xref.TargetDefName}' to a valid defName."));
                }
                else if (context.ModifiedDefsByName.TryGetValue(xref.TargetDefName, out var modified))
                {
                    addItem(new ModImpactItem(
                        ModImpactSeverity.AtRisk,
                        "def_ref",
                        xref.SourceId,
                        targetLabel,
                        $"Referenced vanilla def '{xref.TargetDefName}' was modified ({SummarizeFieldChanges(modified.FieldChanges)})",
                        $"Review changes to '{xref.TargetDefName}'."));
                }
            }
        }

        // 3. XPath patches dry-run against newDefs
        if (loaded.Patches.Count > 0 && context.NewRawDefsDoc is not null)
        {
            var activeModNames = new HashSet<string>(
                context.OfficialModNames ?? Enumerable.Empty<string>(),
                StringComparer.OrdinalIgnoreCase)
            {
                modName
            };

            var engine = new PatchEngine();
            var dryRun = engine.DryRun(
                context.NewRawDefsDoc,
                context.NewOfficialPatches ?? [],
                loaded.Patches,
                packageId,
                activePackageIds,
                activeModNames);

            foreach (var fileReport in dryRun.Files)
            {
                InspectPatchOperations(fileReport.SourceFile, fileReport.Operations, context, addItem);
            }
        }
    }

    private static void InspectPatchOperations(
        string sourceFile,
        IReadOnlyList<PatchOperationReport> operations,
        DiffContext context,
        Action<ModImpactItem> addItem)
    {
        foreach (var op in operations)
        {
            var modLocation = $"{sourceFile} (#{op.OperationIndex})";
            var xpathLabel = op.XPath ?? "(no xpath)";

            if (op.Status == PatchOperationStatus.Failed)
            {
                var notes = FindMatchingXPathImpactNotes(op.XPath, context.XPathImpactItems);
                var reason = notes.Count > 0
                    ? $"XPath patch failed (0 matches): {string.Join("; ", notes)}"
                    : "XPath patch failed (0 matches)";

                addItem(new ModImpactItem(
                    ModImpactSeverity.Broken,
                    "xpath_patch",
                    modLocation,
                    xpathLabel,
                    reason,
                    "Update XPath selector to match the new XML structure."));
            }
            else if (op.Status == PatchOperationStatus.Succeeded)
            {
                var hierarchyRisk = FindHierarchyRiskForOperation(op, context);
                if (hierarchyRisk is not null)
                {
                    var detail = hierarchyRisk.XPathImpactNotes.Count > 0
                        ? string.Join("; ", hierarchyRisk.XPathImpactNotes)
                        : $"Parent/child hierarchy changed on '{hierarchyRisk.DefName}'";

                    addItem(new ModImpactItem(
                        ModImpactSeverity.AtRisk,
                        "xpath_patch",
                        modLocation,
                        xpathLabel,
                        $"Target def had hierarchy changes: {detail}",
                        "Verify XPath patch still targets the intended element after parent/child changes."));
                }
            }

            if (op.Children is { Count: > 0 })
                InspectPatchOperations(sourceFile, op.Children, context, addItem);
        }
    }

    private static List<string> FindMatchingXPathImpactNotes(
        string? xpath,
        List<DefDiffItem>? impactItems)
    {
        if (string.IsNullOrWhiteSpace(xpath) || impactItems is null || impactItems.Count == 0)
            return [];

        var notes = new List<string>();
        foreach (var item in impactItems)
        {
            if (xpath.Contains(item.DefName, StringComparison.OrdinalIgnoreCase))
                notes.AddRange(item.XPathImpactNotes);
        }

        return notes;
    }

    private static DefDiffItem? FindHierarchyRiskForOperation(
        PatchOperationReport op,
        DiffContext context)
    {
        if (context.HierarchyRiskDefs is null || context.HierarchyRiskDefs.Count == 0)
            return null;

        foreach (var key in op.AffectedDefKeys)
        {
            var parts = key.Split('|');
            if (parts.Length >= 5 &&
                context.HierarchyRiskDefs.TryGetValue((parts[3], parts[4]), out var item))
            {
                return item;
            }
        }

        if (!string.IsNullOrWhiteSpace(op.XPath))
        {
            foreach (var item in context.HierarchyRiskDefs.Values)
            {
                if (op.XPath.Contains(item.DefName, StringComparison.OrdinalIgnoreCase))
                    return item;
            }
        }

        return null;
    }

    private static DefDiffItem? LookupDef(
        string? defType,
        string defName,
        Dictionary<(string DefType, string DefName), DefDiffItem> byKey,
        Dictionary<string, DefDiffItem> byName)
    {
        if (!string.IsNullOrWhiteSpace(defType) && byKey.TryGetValue((defType, defName), out var exact))
            return exact;

        return byName.TryGetValue(defName, out var fallback) ? fallback : null;
    }

    private static string SummarizeFieldChanges(IReadOnlyList<DefFieldChange> changes)
    {
        if (changes.Count == 0)
            return "structure/parent changed";

        const int maxListed = 4;
        var paths = changes.Take(maxListed).Select(c => c.FieldPath).ToList();
        var suffix = changes.Count > maxListed ? $", +{changes.Count - maxListed} more" : string.Empty;
        return string.Join(", ", paths) + suffix;
    }

    private static string? ExtractMemberNameFromDocId(string docId, string typeFullName)
    {
        if (docId.Length <= 2 || docId[1] != ':')
            return null;

        var body = docId[2..];
        var prefix = typeFullName + ".";
        if (!body.StartsWith(prefix, StringComparison.Ordinal))
            return null;

        var rest = body[prefix.Length..];
        var parenIdx = rest.IndexOf('(');
        if (parenIdx >= 0)
            rest = rest[..parenIdx];

        var genericIdx = rest.IndexOf("``", StringComparison.Ordinal);
        if (genericIdx >= 0)
            rest = rest[..genericIdx];

        return rest;
    }

    private static List<string> CollectAssemblySearchDirs(string symbolsDbPath, string? gameDir)
    {
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
            dirs.Add(Path.GetFullPath(gameDir));

        if (File.Exists(symbolsDbPath))
        {
            using var conn = SymbolGraphSchema.Open(symbolsDbPath, readOnly: true);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT DISTINCT path FROM assemblies;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var asmPath = reader.GetString(0);
                var dir = Path.GetDirectoryName(asmPath);
                if (!string.IsNullOrWhiteSpace(dir) &&
                    Directory.Exists(dir) &&
                    !dirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                {
                    dirs.Add(Path.GetFullPath(dir));
                }
            }
        }

        return dirs;
    }

    private static (
        XDocument RawDoc,
        List<DefPatchFileRow> Patches,
        HashSet<string> PackageIds,
        HashSet<string> ModNames) LoadNewGameDefsForDryRun(DefDatabaseHandle newDefs)
    {
        var rawDefs = new List<RawDefRow>();
        var patches = new List<DefPatchFileRow>();
        var pkgIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var modNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var loadOrderByPkg = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        using var conn = DefDatabaseSchema.Open(newDefs.GameDefsDbPath, readOnly: true);

        using (var srcCmd = conn.CreateCommand())
        {
            srcCmd.CommandText = "SELECT mod_package_id, mod_name, load_order FROM sources ORDER BY load_order;";
            using var reader = srcCmd.ExecuteReader();
            while (reader.Read())
            {
                var pkg = reader.GetString(0);
                var name = reader.GetString(1);
                var order = reader.GetInt32(2);
                pkgIds.Add(pkg);
                modNames.Add(name);
                loadOrderByPkg[pkg] = order;
            }
        }

        using (var defCmd = conn.CreateCommand())
        {
            defCmd.CommandText = """
                SELECT key, def_type, def_name, xml_name, parent_name, is_abstract, class_attr,
                       may_require, may_require_any_of, label, mod_package_id, mod_name,
                       source_file, full_file_path, start_line, end_line, raw_xml
                FROM defs;
                """;
            using var reader = defCmd.ExecuteReader();
            while (reader.Read())
            {
                rawDefs.Add(new RawDefRow(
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
                    reader.GetString(10),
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
                patches.Add(new DefPatchFileRow(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5)));
            }
        }

        rawDefs.Sort((a, b) =>
        {
            var oa = loadOrderByPkg.TryGetValue(a.ModPackageId, out var va) ? va : int.MaxValue;
            var ob = loadOrderByPkg.TryGetValue(b.ModPackageId, out var vb) ? vb : int.MaxValue;
            var cmp = oa.CompareTo(ob);
            if (cmp != 0)
                return cmp;
            cmp = StringComparer.OrdinalIgnoreCase.Compare(a.SourceFile, b.SourceFile);
            return cmp != 0 ? cmp : a.StartLine.CompareTo(b.StartLine);
        });

        patches.Sort((a, b) =>
        {
            var oa = loadOrderByPkg.TryGetValue(a.ModPackageId, out var va) ? va : int.MaxValue;
            var ob = loadOrderByPkg.TryGetValue(b.ModPackageId, out var vb) ? vb : int.MaxValue;
            var cmp = oa.CompareTo(ob);
            return cmp != 0 ? cmp : StringComparer.OrdinalIgnoreCase.Compare(a.SourceFile, b.SourceFile);
        });

        var rawDoc = DefInheritanceResolver.BuildRawDefsDocument(rawDefs, pkgIds, out _);
        return (rawDoc, patches, pkgIds, modNames);
    }

    private sealed class DefKeyComparer : IEqualityComparer<(string DefType, string DefName)>
    {
        public static readonly DefKeyComparer Instance = new();

        public bool Equals((string DefType, string DefName) x, (string DefType, string DefName) y) =>
            string.Equals(x.DefType, y.DefType, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(x.DefName, y.DefName, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string DefType, string DefName) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.DefType),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.DefName));
    }
}
