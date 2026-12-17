using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Defs;

namespace Subcore.Core.Lint;

internal static class ModCompatDefChecker
{
    private static readonly HashSet<string> SkippedCrossRefElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "defName",
        "label",
        "description",
        "texPath",
        "iconPath",
        "uiIconPath",
    };

    internal static (List<RawDefRow> ProfileDefs, int DefErrorCount) EvaluateProfileDefs(
        string root,
        List<RawDefRow> baseDefs,
        ProfileDefScan defScan,
        List<RawDefRow> allKnownDefs,
        HashSet<string> activePkgSet,
        Dictionary<string, int> loadOrderByPkg,
        TargetModInfo targetInfo,
        DefFieldMapper? fieldMapper,
        bool hasCoreDefs,
        List<ProfileFinding> profileIssues)
    {
        var profileDefs = new List<RawDefRow>();
        foreach (var d in baseDefs)
        {
            if (activePkgSet.Contains(d.ModPackageId))
                profileDefs.Add(d);
        }
        profileDefs.AddRange(defScan.LoadedDefs);
        profileDefs.Sort((a, b) => DefLoadOrder.CompareByLoadOrder(a.ModPackageId, a.SourceFile, a.StartLine, b.ModPackageId, b.SourceFile, b.StartLine, loadOrderByPkg, StringComparison.Ordinal));

        var defIssuesBefore = profileIssues.Count;
        if (fieldMapper is not null)
        {
            var dlcIds = new HashSet<string>(
                activePkgSet.Where(id => id.StartsWith(ModCompatService.CorePackageId + ".", StringComparison.OrdinalIgnoreCase)),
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
                        ModCompatWorkspace.ToRelativeOrOriginal(root, err.File),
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
                        ModCompatWorkspace.ToRelativeOrOriginal(root, warn.File),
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

        return (profileDefs, defErrorCount);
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

            var xmlName = row.XmlName ?? TextHelpers.TrimOrNull(ModCompatWorkspace.GetAttributeIgnoreCase(root, "Name"));
            var defName = row.DefName ?? TextHelpers.TrimOrNull(root.Element("defName")?.Value);
            var isAbstract = row.IsAbstract || string.Equals(ModCompatWorkspace.GetAttributeIgnoreCase(root, "Abstract"), "true", StringComparison.OrdinalIgnoreCase);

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
            var relFile = ModCompatWorkspace.ToRelativeOrOriginal(modRoot, row.SourceFile);
            var defName = row.DefName ?? TextHelpers.TrimOrNull(root.Element("defName")?.Value);
            var parentName = row.ParentName ?? TextHelpers.TrimOrNull(ModCompatWorkspace.GetAttributeIgnoreCase(root, "ParentName"));
            var isAbstract = row.IsAbstract || string.Equals(ModCompatWorkspace.GetAttributeIgnoreCase(root, "Abstract"), "true", StringComparison.OrdinalIgnoreCase);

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
                        $"Duplicate defName '{defName}' for {row.DefType} (also defined in {ModCompatWorkspace.ToRelativeOrOriginal(modRoot, other.SourceFile)}:{other.StartLine}).",
                        relFile,
                        row.StartLine,
                        "Rename <defName> to a unique identifier."));
                }
            }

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

        var line = defRow.StartLine + Math.Max(0, (ModCompatWorkspace.LineOf(element) ?? 1) - 1);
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
}
