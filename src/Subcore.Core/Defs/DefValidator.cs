using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Index;
using Subcore.Core.LoadOrder;

namespace Subcore.Core.Defs;

/// <summary>
/// Statically validates RimWorld XML defs against the C# symbol schema (<see cref="DefFieldMapper"/>)
/// and the active def load-order universe before launch.
/// </summary>
public static class DefValidator
{
    private sealed record ParsedDef(
        RawDefRow Row,
        XElement Root,
        string? EffectiveDefName,
        string? EffectiveXmlName,
        string? EffectiveParentName,
        bool EffectiveIsAbstract,
        string? EffectiveClassAttr,
        DefTypeSchema? Schema,
        string RootDefTypeKey);

    private sealed record GlobalDefEntry(
        string RootDefTypeKey,
        string? ConcreteTypeId,
        string ModPackageId);

    private sealed class ValidationUniverse
    {
        public required HashSet<string> ActivePackageIds { get; init; }
        public required HashSet<string> DlcPackageIds { get; init; }
        public required HashSet<string> DeclaredDependencies { get; init; }
        public required Dictionary<string, RawDefRow> ParentByExactName { get; init; }
        public required Dictionary<string, RawDefRow> ParentByInsensitiveName { get; init; }
        public required Dictionary<(string RootDefTypeKey, string DefName), List<RawDefRow>> DefsByRootTypeAndName { get; init; }
        public required Dictionary<string, HashSet<string>> DefNamesByRootType { get; init; }
        public required Dictionary<string, List<GlobalDefEntry>> DefsByNameGlobal { get; init; }
        public required HashSet<string> AllActiveDefNames { get; init; }
        public required Dictionary<string, int> LoadOrderByPackageId { get; init; }
        public required Dictionary<(string ActualTypeId, string ExpectedTypeId), bool> AssignabilityCache { get; init; }
        public required HashSet<string> KnownDefTypeNames { get; init; }
        public required DefFieldMapper Mapper { get; init; }
    }

    /// <summary>
    /// Validates all defs belonging to <paramref name="targetModPackageId"/> (or all active defs when null)
    /// against the C# schema (<paramref name="mapper"/>) and full active def load order.
    /// </summary>
    public static DefValidationReport Validate(
        IReadOnlyList<RawDefRow> allActiveDefs,
        DefFieldMapper mapper,
        IReadOnlySet<string> activePackageIds,
        string? targetModPackageId = null,
        IReadOnlySet<string>? declaredDependencies = null,
        IReadOnlySet<string>? dlcPackageIds = null,
        IReadOnlyDictionary<string, int>? loadOrderByPackageId = null)
    {
        ArgumentNullException.ThrowIfNull(allActiveDefs);
        ArgumentNullException.ThrowIfNull(mapper);
        ArgumentNullException.ThrowIfNull(activePackageIds);

        var activePkgSet = new HashSet<string>(activePackageIds, StringComparer.OrdinalIgnoreCase);

        var dlcSet = dlcPackageIds is not null
            ? new HashSet<string>(dlcPackageIds, StringComparer.OrdinalIgnoreCase)
            : new HashSet<string>(
                activePkgSet.Where(id => id.StartsWith("ludeon.rimworld.", StringComparison.OrdinalIgnoreCase)),
                StringComparer.OrdinalIgnoreCase);

        var declaredSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (declaredDependencies is not null)
        {
            foreach (var dep in declaredDependencies)
            {
                if (string.IsNullOrWhiteSpace(dep))
                    continue;

                declaredSet.Add(dep.Trim());
                declaredSet.Add(ModRules.NormalizeId(dep));
            }
        }

        var activeDefs = new List<ParsedDef>();
        var parentByExactName = new Dictionary<string, RawDefRow>(StringComparer.Ordinal);
        var parentByInsensitiveName = new Dictionary<string, RawDefRow>(StringComparer.OrdinalIgnoreCase);
        var defsByRootTypeAndName = new Dictionary<(string RootDefTypeKey, string DefName), List<RawDefRow>>();
        var defNamesByRootType = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        var defsByNameGlobal = new Dictionary<string, List<GlobalDefEntry>>(StringComparer.Ordinal);
        var allActiveDefNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var loadOrderMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var hasExplicitLoadOrder = loadOrderByPackageId is not null;
        if (loadOrderByPackageId is not null)
        {
            foreach (var kvp in loadOrderByPackageId)
                loadOrderMap[kvp.Key] = kvp.Value;
        }
        var knownDefTypeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in allActiveDefs)
        {
            if (!hasExplicitLoadOrder && !loadOrderMap.ContainsKey(row.ModPackageId))
                loadOrderMap[row.ModPackageId] = loadOrderMap.Count;

            XElement root;
            try
            {
                root = XElement.Parse(row.RawXml, LoadOptions.SetLineInfo);
            }
            catch (XmlException)
            {
                continue;
            }

            if (!DefInheritanceResolver.PassesMayRequire(root, activePkgSet))
                continue;

            var defName = row.DefName ?? TrimOrNull(root.Element("defName")?.Value);
            var xmlName = row.XmlName ?? GetAttributeValue(root, "Name");
            var parentName = row.ParentName ?? GetAttributeValue(root, "ParentName");
            var isAbstract = row.IsAbstract || string.Equals(GetAttributeValue(root, "Abstract"), "true", StringComparison.OrdinalIgnoreCase);
            var classAttr = row.ClassAttr ?? GetAttributeValue(root, "Class");

            var schema = mapper.ResolveType(classAttr ?? row.DefType);
            if (schema is not null && mapper.ResolveType(row.DefType) is not null)
                knownDefTypeNames.Add(row.DefType);

            var rootDefTypeKey = schema is not null
                ? (mapper.GetRootDefTypeId(schema.TypeId) ?? row.DefType)
                : row.DefType;

            var parsed = new ParsedDef(
                row,
                root,
                defName,
                xmlName,
                parentName,
                isAbstract,
                classAttr,
                schema,
                rootDefTypeKey);

            activeDefs.Add(parsed);

            if (!string.IsNullOrWhiteSpace(xmlName))
            {
                parentByExactName[xmlName] = row;
                parentByInsensitiveName[xmlName] = row;
            }

            if (!isAbstract && !string.IsNullOrWhiteSpace(defName))
            {
                var key = (rootDefTypeKey, defName);
                if (!defsByRootTypeAndName.TryGetValue(key, out var list))
                {
                    list = [];
                    defsByRootTypeAndName[key] = list;
                }
                list.Add(row);

                if (!defNamesByRootType.TryGetValue(rootDefTypeKey, out var typeNames))
                {
                    typeNames = new HashSet<string>(StringComparer.Ordinal);
                    defNamesByRootType[rootDefTypeKey] = typeNames;
                }
                typeNames.Add(defName);

                if (!defsByNameGlobal.TryGetValue(defName, out var globalList))
                {
                    globalList = [];
                    defsByNameGlobal[defName] = globalList;
                }
                globalList.Add(new GlobalDefEntry(rootDefTypeKey, schema?.TypeId, row.ModPackageId));
                allActiveDefNames.Add(defName);
            }
        }

        var universe = new ValidationUniverse
        {
            ActivePackageIds = activePkgSet,
            DlcPackageIds = dlcSet,
            DeclaredDependencies = declaredSet,
            ParentByExactName = parentByExactName,
            ParentByInsensitiveName = parentByInsensitiveName,
            DefsByRootTypeAndName = defsByRootTypeAndName,
            DefNamesByRootType = defNamesByRootType,
            DefsByNameGlobal = defsByNameGlobal,
            AllActiveDefNames = allActiveDefNames,
            LoadOrderByPackageId = loadOrderMap,
            AssignabilityCache = new Dictionary<(string ActualTypeId, string ExpectedTypeId), bool>(),
            KnownDefTypeNames = knownDefTypeNames,
            Mapper = mapper
        };

        var targetDefs = targetModPackageId is null
            ? activeDefs
            : activeDefs.Where(d => string.Equals(d.Row.ModPackageId, targetModPackageId, StringComparison.OrdinalIgnoreCase)).ToList();

        var issues = new List<DefValidationIssue>();
        foreach (var def in targetDefs)
        {
            ValidateDef(def, universe, issues);
        }

        return BuildReport(targetModPackageId ?? "all", targetDefs.Count, issues);
    }

    /// <summary>
    /// High-level convenience entry point loading defs from <paramref name="defHandle"/>, reading <c>About.xml</c>
    /// dependencies when <paramref name="targetModRoot"/> is provided, and validating the target mod.
    /// </summary>
    public static DefValidationReport ValidateFromDatabase(
        DefDatabaseHandle defHandle,
        SourceIndexHandle sourceHandle,
        string? targetModPackageId = null,
        string? targetModRoot = null,
        bool includeMods = true)
    {
        ArgumentNullException.ThrowIfNull(defHandle);
        ArgumentNullException.ThrowIfNull(sourceHandle);

        var relevantSources = includeMods
            ? defHandle.ActiveSources
            : defHandle.ActiveSources.Where(s => s.SourceKind is "core" or "dlc").ToList();

        var activePackageIds = new HashSet<string>(
            relevantSources.Select(s => s.ModPackageId),
            StringComparer.OrdinalIgnoreCase);

        var dlcPackageIds = new HashSet<string>(
            relevantSources
                .Where(s => string.Equals(s.SourceKind, "dlc", StringComparison.OrdinalIgnoreCase) ||
                            s.ModPackageId.StartsWith("ludeon.rimworld.", StringComparison.OrdinalIgnoreCase))
                .Select(s => s.ModPackageId),
            StringComparer.OrdinalIgnoreCase);

        var rawDefs = new List<RawDefRow>();
        if (File.Exists(defHandle.GameDefsDbPath))
            ReadDefsFromDatabase(defHandle.GameDefsDbPath, activePackageIds, rawDefs);

        if (includeMods && !string.IsNullOrWhiteSpace(defHandle.ModsDefsDbPath) && File.Exists(defHandle.ModsDefsDbPath))
            ReadDefsFromDatabase(defHandle.ModsDefsDbPath, activePackageIds, rawDefs);

        var loadOrderByPkg = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < relevantSources.Count; i++)
            loadOrderByPkg[relevantSources[i].ModPackageId] = i;

        HashSet<string>? declaredDependencies = null;
        var effectiveTargetPkg = targetModPackageId;
        string? targetModName = null;

        if (!string.IsNullOrWhiteSpace(targetModRoot))
        {
            var aboutPath = Path.Combine(targetModRoot, "About", "About.xml");
            if (File.Exists(aboutPath))
            {
                var aboutDoc = XDocument.Load(aboutPath);
                if (aboutDoc.Root is { } aboutRoot)
                {
                    if (string.IsNullOrWhiteSpace(effectiveTargetPkg))
                        effectiveTargetPkg = TrimOrNull(aboutRoot.Element("packageId")?.Value);

                    targetModName = TrimOrNull(aboutRoot.Element("name")?.Value);

                    var rules = ModRules.Read(aboutRoot);
                    declaredDependencies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var dep in rules.Dependencies)
                    {
                        declaredDependencies.Add(dep.PackageId);
                        foreach (var alt in dep.Alternatives)
                            declaredDependencies.Add(alt);
                    }
                }
            }

            if (!string.IsNullOrWhiteSpace(effectiveTargetPkg) &&
                Directory.Exists(targetModRoot) &&
                !activePackageIds.Contains(effectiveTargetPkg))
            {
                activePackageIds.Add(effectiveTargetPkg);
                loadOrderByPkg[effectiveTargetPkg] = relevantSources.Count;
                var loadedTarget = DefLoader.LoadMod(
                    effectiveTargetPkg,
                    targetModName ?? effectiveTargetPkg,
                    "project",
                    targetModRoot,
                    relevantSources.Count,
                    activePackageIds);
                rawDefs.AddRange(loadedTarget.Defs);
            }
        }

        rawDefs.Sort((a, b) => CompareByLoadOrder(a, b, loadOrderByPkg));

        using var mapper = new DefFieldMapper(sourceHandle, includeMods);
        return Validate(rawDefs, mapper, activePackageIds, effectiveTargetPkg, declaredDependencies, dlcPackageIds, loadOrderByPkg);
    }

    /// <summary>Formats a <see cref="DefValidationReport"/> into concise 1-line-per-problem output grouped by file.</summary>
    public static string FormatReport(DefValidationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder();
        sb.AppendLine($"Def validation for {report.TargetMod}: {report.DefsChecked} defs checked, {report.ErrorCount} errors, {report.WarningCount} warnings.");

        foreach (var file in report.Files)
        {
            sb.AppendLine($"{file.File}:");
            if (file.Errors.Count > 0)
            {
                sb.AppendLine("  Errors:");
                foreach (var err in file.Errors)
                {
                    var fixSuffix = string.IsNullOrWhiteSpace(err.Fix) ? string.Empty : $" (Fix: {err.Fix})";
                    sb.AppendLine($"    L{err.Line} [{err.Code}] {err.Message}{fixSuffix}");
                }
            }

            if (file.Warnings.Count > 0)
            {
                sb.AppendLine("  Warnings:");
                foreach (var warn in file.Warnings)
                {
                    var fixSuffix = string.IsNullOrWhiteSpace(warn.Fix) ? string.Empty : $" (Fix: {warn.Fix})";
                    sb.AppendLine($"    L{warn.Line} [{warn.Code}] {warn.Message}{fixSuffix}");
                }
            }
        }

        return sb.ToString();
    }

    private static void ValidateDef(ParsedDef def, ValidationUniverse universe, List<DefValidationIssue> issues)
    {
        var row = def.Row;
        var rootLine = GetLine(def.Root, row.StartLine);

        // Check A — Unknown def type
        if (def.Schema is null)
        {
            var typeName = def.EffectiveClassAttr ?? row.DefType;
            var bestType = FindClosestMatch(typeName, universe.KnownDefTypeNames);
            var fix = bestType is not null
                ? $"Did you mean '{bestType}'?"
                : $"Ensure def type '{typeName}' exists in loaded assemblies.";

            issues.Add(new DefValidationIssue(
                DefIssueSeverity.Error,
                "unknown_def_type",
                row.SourceFile,
                rootLine,
                def.EffectiveDefName,
                $"Unknown def type '{typeName}'.",
                fix));
        }

        // Check B — Missing defName
        if (!def.EffectiveIsAbstract && string.IsNullOrWhiteSpace(def.EffectiveDefName))
        {
            var isSongWithClipPath = string.Equals(row.DefType, "SongDef", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(def.Root.Element("clipPath")?.Value);

            if (!isSongWithClipPath)
            {
                issues.Add(new DefValidationIssue(
                    DefIssueSeverity.Error,
                    "missing_def_name",
                    row.SourceFile,
                    rootLine,
                    null,
                    $"Non-abstract {row.DefType} is missing <defName>.",
                    "Add <defName>YourMod_UniqueName</defName> or mark Abstract=\"True\"."));
            }
        }

        // Check C — Duplicate defName (scoped per root Def type and load order)
        if (!def.EffectiveIsAbstract && !string.IsNullOrWhiteSpace(def.EffectiveDefName))
        {
            var key = (def.RootDefTypeKey, def.EffectiveDefName);
            if (universe.DefsByRootTypeAndName.TryGetValue(key, out var matches) && matches.Count > 1)
            {
                var hasMyOrder = universe.LoadOrderByPackageId.TryGetValue(row.ModPackageId, out var myOrder);
                var other = matches.FirstOrDefault(m =>
                {
                    if (string.Equals(m.Key, row.Key, StringComparison.Ordinal))
                        return false;
                    if (string.Equals(m.ModPackageId, row.ModPackageId, StringComparison.OrdinalIgnoreCase))
                        return true;
                    if (!hasMyOrder || !universe.LoadOrderByPackageId.TryGetValue(m.ModPackageId, out var otherOrder))
                        return true;
                    return otherOrder <= myOrder;
                });

                if (other is not null)
                {
                    var defNameEl = def.Root.Element("defName");
                    var line = defNameEl is not null ? GetLine(defNameEl, row.StartLine) : rootLine;

                    issues.Add(new DefValidationIssue(
                        DefIssueSeverity.Error,
                        "duplicate_def_name",
                        row.SourceFile,
                        line,
                        def.EffectiveDefName,
                        $"Duplicate defName '{def.EffectiveDefName}' for {row.DefType} (also defined in {other.SourceFile}:{other.StartLine}).",
                        "Rename <defName> to a unique identifier."));
                }
            }
        }

        // Check D — Missing ParentName + Undeclared DLC Dependency
        var rootHasDlcGuard = HasMayRequireForDlc(def.Root, universe.DlcPackageIds);
        if (!string.IsNullOrWhiteSpace(def.EffectiveParentName))
        {
            if (!TryLookupParent(def.EffectiveParentName, universe, out var parentRow))
            {
                var bestParent = FindClosestMatch(def.EffectiveParentName, universe.ParentByExactName.Keys);
                var fix = bestParent is not null
                    ? $"Did you mean '{bestParent}'?"
                    : $"Ensure parent '{def.EffectiveParentName}' is defined in an active mod or remove ParentName.";

                issues.Add(new DefValidationIssue(
                    DefIssueSeverity.Error,
                    "missing_parent",
                    row.SourceFile,
                    rootLine,
                    def.EffectiveDefName,
                    $"ParentName '{def.EffectiveParentName}' was not found in active defs.",
                    fix));
            }
            else
            {
                CheckDlcDependency(
                    parentRow.ModPackageId,
                    row.ModPackageId,
                    def.EffectiveIsAbstract,
                    rootHasDlcGuard,
                    row.SourceFile,
                    rootLine,
                    def.EffectiveDefName,
                    $"ParentName '{def.EffectiveParentName}'",
                    universe,
                    issues);
            }
        }

        // Check E — Recursive field validation
        if (def.Schema is not null && !def.Schema.HasCustomXmlLoader)
        {
            ValidateElementFields(def.Root, def.Schema, rootHasDlcGuard, def, universe, issues);
        }
    }

    private static void ValidateElementFields(
        XElement element,
        DefTypeSchema schema,
        bool inheritedMayRequire,
        ParsedDef def,
        ValidationUniverse universe,
        List<DefValidationIssue> issues)
    {
        if (schema.HasCustomXmlLoader)
            return;

        var row = def.Row;

        foreach (var child in element.Elements())
        {
            if (!DefInheritanceResolver.PassesMayRequire(child, universe.ActivePackageIds))
                continue;

            var hasDlcGuard = inheritedMayRequire || HasMayRequireForDlc(child, universe.DlcPackageIds);
            var childName = child.Name.LocalName;
            var line = GetLine(child, row.StartLine);

            if (!schema.FieldLookup.TryGetValue(childName, out var field))
            {
                var bestField = FindClosestFieldMatch(childName, schema);
                var fix = bestField is not null
                    ? $"Did you mean '{bestField}'?"
                    : $"Remove unknown field '{childName}' or check C# type '{schema.FullName}'.";

                issues.Add(new DefValidationIssue(
                    DefIssueSeverity.Error,
                    "unknown_field",
                    row.SourceFile,
                    line,
                    def.EffectiveDefName,
                    $"Unknown field '{childName}' on '{schema.FullName}'.",
                    fix));
                continue;
            }

            if (field.IsUnsaved)
            {
                issues.Add(new DefValidationIssue(
                    DefIssueSeverity.Warning,
                    "unsaved_field",
                    row.SourceFile,
                    line,
                    def.EffectiveDefName,
                    $"Field '{childName}' on '{schema.FullName}' is marked [Unsaved].",
                    $"Remove '{childName}' from XML; [Unsaved] fields are not loaded from defs."));
            }

            var childClassAttr = GetAttributeValue(child, "Class");
            var childSchema = !string.IsNullOrWhiteSpace(childClassAttr)
                ? universe.Mapper.ResolveType(childClassAttr)
                : null;

            switch (field.Kind)
            {
                case XmlFieldKind.Primitive:
                    if (!child.HasElements && !string.IsNullOrWhiteSpace(child.Value))
                    {
                        var effectiveTypeId = field.FieldTypeId == "T:System.Nullable`1" && !string.IsNullOrEmpty(field.ElementTypeId)
                            ? field.ElementTypeId
                            : field.FieldTypeId;

                        ValidatePrimitiveValue(
                            child.Value.Trim(),
                            effectiveTypeId,
                            field.FieldTypeName,
                            childName,
                            row.SourceFile,
                            line,
                            def.EffectiveDefName,
                            issues);
                    }
                    break;

                case XmlFieldKind.Enum:
                    if (!child.HasElements && !string.IsNullOrWhiteSpace(child.Value) && field.EnumValues is { Count: > 0 })
                    {
                        ValidateEnumValue(
                            child.Value,
                            field.EnumValues,
                            field.FieldTypeName,
                            childName,
                            row.SourceFile,
                            line,
                            def.EffectiveDefName,
                            issues);
                    }
                    break;

                case XmlFieldKind.DefRef:
                    if (!child.HasElements && !string.IsNullOrWhiteSpace(child.Value))
                    {
                        ValidateDefRef(
                            child.Value.Trim(),
                            field.FieldTypeId,
                            childName,
                            hasDlcGuard,
                            row,
                            line,
                            def.EffectiveDefName,
                            def.EffectiveIsAbstract,
                            universe,
                            issues);
                    }
                    break;

                case XmlFieldKind.List:
                    if (field.ElementHasCustomXml)
                        break;

                    foreach (var li in child.Elements("li"))
                    {
                        if (!DefInheritanceResolver.PassesMayRequire(li, universe.ActivePackageIds))
                            continue;

                        var liHasDlcGuard = hasDlcGuard || HasMayRequireForDlc(li, universe.DlcPackageIds);
                        var liLine = GetLine(li, row.StartLine);
                        var liClassAttr = GetAttributeValue(li, "Class");

                        if (!string.IsNullOrWhiteSpace(liClassAttr))
                        {
                            var liSchema = universe.Mapper.ResolveType(liClassAttr);
                            if (liSchema is not null && !liSchema.HasCustomXmlLoader)
                                ValidateElementFields(li, liSchema, liHasDlcGuard, def, universe, issues);
                        }
                        else if (field.ElementTypeId is not null && universe.Mapper.IsDefType(field.ElementTypeId))
                        {
                            if (!li.HasElements && !string.IsNullOrWhiteSpace(li.Value))
                            {
                                ValidateDefRef(
                                    li.Value.Trim(),
                                    field.ElementTypeId,
                                    childName,
                                    liHasDlcGuard,
                                    row,
                                    liLine,
                                    def.EffectiveDefName,
                                    def.EffectiveIsAbstract,
                                    universe,
                                    issues);
                            }
                        }
                        else if (field.ElementTypeId is not null)
                        {
                            var elemSchema = universe.Mapper.ResolveByTypeId(field.ElementTypeId);
                            if (elemSchema is not null && !elemSchema.HasCustomXmlLoader && li.HasElements)
                            {
                                ValidateElementFields(li, elemSchema, liHasDlcGuard, def, universe, issues);
                            }
                            else if (!li.HasElements && !string.IsNullOrWhiteSpace(li.Value))
                            {
                                ValidatePrimitiveValue(
                                    li.Value.Trim(),
                                    field.ElementTypeId,
                                    field.ElementTypeName ?? field.ElementTypeId,
                                    childName,
                                    row.SourceFile,
                                    liLine,
                                    def.EffectiveDefName,
                                    issues);
                            }
                        }
                    }
                    break;

                case XmlFieldKind.Dictionary:
                    // Dictionary tags are keys; skip tag-name validation.
                    break;

                case XmlFieldKind.Object:
                    var objSchema = childSchema ?? universe.Mapper.ResolveByTypeId(field.FieldTypeId);
                    if (objSchema is not null && !objSchema.HasCustomXmlLoader && child.HasElements)
                        ValidateElementFields(child, objSchema, hasDlcGuard, def, universe, issues);
                    break;

                case XmlFieldKind.CustomXml:
                case XmlFieldKind.TypeRef:
                case XmlFieldKind.Unknown:
                    break;
            }
        }
    }

    private static void ValidatePrimitiveValue(
        string value,
        string typeId,
        string typeName,
        string fieldName,
        string file,
        int line,
        string? defName,
        List<DefValidationIssue> issues)
    {
        var isValid = typeId switch
        {
            "T:System.Boolean" => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(value, "false", StringComparison.OrdinalIgnoreCase),
            "T:System.SByte" or "T:System.Int16" or "T:System.Int32" or "T:System.Int64" =>
                long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
            "T:System.Byte" or "T:System.UInt16" or "T:System.UInt32" or "T:System.UInt64" =>
                ulong.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out _),
            "T:System.Single" or "T:System.Double" or "T:System.Decimal" =>
                double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ||
                string.Equals(value, "Infinity", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "-Infinity", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "NaN", StringComparison.OrdinalIgnoreCase),
            _ => true
        };

        if (!isValid)
        {
            issues.Add(new DefValidationIssue(
                DefIssueSeverity.Error,
                "invalid_value",
                file,
                line,
                defName,
                $"Invalid {typeName} value '{value}' for field '{fieldName}'.",
                $"Provide a valid {typeName} literal."));
        }
    }

    private static void ValidateEnumValue(
        string rawValue,
        IReadOnlyList<string> enumValues,
        string typeName,
        string fieldName,
        string file,
        int line,
        string? defName,
        List<DefValidationIssue> issues)
    {
        var validSet = new HashSet<string>(enumValues, StringComparer.OrdinalIgnoreCase);
        var tokens = rawValue.Split([',', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var token in tokens)
        {
            if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
                continue;

            if (!validSet.Contains(token))
            {
                var best = FindClosestMatch(token, enumValues);
                var sample = string.Join(", ", enumValues.Take(5));
                var fix = best is not null ? $"Did you mean '{best}'?" : $"Valid values: {sample}.";

                issues.Add(new DefValidationIssue(
                    DefIssueSeverity.Error,
                    "invalid_enum",
                    file,
                    line,
                    defName,
                    $"Invalid enum value '{token}' for '{fieldName}' ({typeName}).",
                    fix));
            }
        }
    }

    private static void ValidateDefRef(
        string refName,
        string expectedDefTypeId,
        string fieldName,
        bool hasDlcGuard,
        RawDefRow sourceRow,
        int line,
        string? sourceDefName,
        bool sourceIsAbstract,
        ValidationUniverse universe,
        List<DefValidationIssue> issues)
    {
        var expectedRootKey = string.Equals(expectedDefTypeId, "T:Verse.Def", StringComparison.Ordinal)
            ? null
            : universe.Mapper.GetRootDefTypeId(expectedDefTypeId);

        if (expectedRootKey is not null)
        {
            if (universe.DefNamesByRootType.TryGetValue(expectedRootKey, out var namesInType) &&
                namesInType.Contains(refName))
            {
                if (universe.DefsByRootTypeAndName.TryGetValue((expectedRootKey, refName), out var owners) &&
                    owners.Count > 0 &&
                    owners.All(o => universe.DlcPackageIds.Contains(o.ModPackageId)))
                {
                    CheckDlcDependency(
                        owners[0].ModPackageId,
                        sourceRow.ModPackageId,
                        sourceIsAbstract,
                        hasDlcGuard,
                        sourceRow.SourceFile,
                        line,
                        sourceDefName,
                        $"Def reference '{refName}'",
                        universe,
                        issues);
                }

                return;
            }

            if (universe.DefsByNameGlobal.TryGetValue(refName, out var globalCandidates))
            {
                var assignableMatches = globalCandidates
                    .Where(entry =>
                        string.Equals(entry.RootDefTypeKey, expectedRootKey, StringComparison.Ordinal) ||
                        (entry.ConcreteTypeId is not null &&
                         IsTypeAssignableTo(universe.Mapper, entry.ConcreteTypeId, expectedDefTypeId, universe.AssignabilityCache)))
                    .ToList();

                if (assignableMatches.Count > 0)
                {
                    if (assignableMatches.All(o => universe.DlcPackageIds.Contains(o.ModPackageId)))
                    {
                        CheckDlcDependency(
                            assignableMatches[0].ModPackageId,
                            sourceRow.ModPackageId,
                            sourceIsAbstract,
                            hasDlcGuard,
                            sourceRow.SourceFile,
                            line,
                            sourceDefName,
                            $"Def reference '{refName}'",
                            universe,
                            issues);
                    }

                    return;
                }
            }

            if (IsImpliedRuntimeDef(refName, universe.AllActiveDefNames))
                return;

            var best = namesInType is not null ? FindClosestMatch(refName, namesInType) : null;
            var shortType = SymbolId.ShortTypeName(expectedDefTypeId);
            var fix = best is not null
                ? $"Did you mean '{best}'?"
                : $"Define '{refName}' ({shortType}) or check spelling / required mod.";

            issues.Add(new DefValidationIssue(
                DefIssueSeverity.Error,
                "missing_def_ref",
                sourceRow.SourceFile,
                line,
                sourceDefName,
                $"Def reference '{refName}' for '{fieldName}' ({shortType}) was not found in active defs.",
                fix));
        }
        else
        {
            if (universe.DefsByNameGlobal.TryGetValue(refName, out var owners) && owners.Count > 0)
            {
                if (owners.All(o => universe.DlcPackageIds.Contains(o.ModPackageId)))
                {
                    CheckDlcDependency(
                        owners[0].ModPackageId,
                        sourceRow.ModPackageId,
                        sourceIsAbstract,
                        hasDlcGuard,
                        sourceRow.SourceFile,
                        line,
                        sourceDefName,
                        $"Def reference '{refName}'",
                        universe,
                        issues);
                }

                return;
            }

            if (IsImpliedRuntimeDef(refName, universe.AllActiveDefNames))
                return;

            var best = FindClosestMatch(refName, universe.DefsByNameGlobal.Keys);
            var fix = best is not null
                ? $"Did you mean '{best}'?"
                : $"Define '{refName}' or check spelling / required mod.";

            issues.Add(new DefValidationIssue(
                DefIssueSeverity.Error,
                "missing_def_ref",
                sourceRow.SourceFile,
                line,
                sourceDefName,
                $"Def reference '{refName}' for '{fieldName}' was not found in active defs.",
                fix));
        }
    }

    private static bool IsTypeAssignableTo(
        DefFieldMapper mapper,
        string actualTypeId,
        string expectedTypeId,
        Dictionary<(string ActualTypeId, string ExpectedTypeId), bool> cache)
    {
        if (string.Equals(actualTypeId, expectedTypeId, StringComparison.Ordinal))
            return true;

        if (cache.TryGetValue((actualTypeId, expectedTypeId), out var cached))
            return cached;

        var result = false;
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var currentId = actualTypeId;

        while (!string.IsNullOrEmpty(currentId) && visited.Add(currentId))
        {
            if (string.Equals(currentId, expectedTypeId, StringComparison.Ordinal))
            {
                result = true;
                break;
            }

            var schema = mapper.ResolveByTypeId(currentId);
            if (schema is null)
                break;

            currentId = schema.BaseTypeId;
        }

        cache[(actualTypeId, expectedTypeId)] = result;
        return result;
    }

    private static bool IsImpliedRuntimeDef(string refName, IReadOnlySet<string> allActiveDefNames)
    {
        ReadOnlySpan<string> directPrefixes =
        [
            "Blueprint_Install_",
            "Blueprint_",
            "Frame_",
            "Corpse_",
            "Leather_",
            "Meat_"
        ];

        foreach (var prefix in directPrefixes)
        {
            if (refName.StartsWith(prefix, StringComparison.Ordinal) && refName.Length > prefix.Length)
            {
                var baseName = refName[prefix.Length..];
                if (allActiveDefNames.Contains(baseName))
                    return true;
            }
        }

        ReadOnlySpan<string> stonePrefixes =
        [
            "Flagstone",
            "Blocks",
            "Smoothed",
            "Tile"
        ];

        foreach (var prefix in stonePrefixes)
        {
            if (refName.StartsWith(prefix, StringComparison.Ordinal) && refName.Length > prefix.Length)
            {
                var baseName = refName[prefix.Length..];
                if (allActiveDefNames.Contains(baseName) || allActiveDefNames.Contains("Blocks" + baseName))
                    return true;
            }
        }

        ReadOnlySpan<string> stoneSuffixes =
        [
            "_RoughHewn",
            "_Rough",
            "_Smooth"
        ];

        foreach (var suffix in stoneSuffixes)
        {
            if (refName.EndsWith(suffix, StringComparison.Ordinal) && refName.Length > suffix.Length)
            {
                var baseName = refName[..^suffix.Length];
                if (allActiveDefNames.Contains(baseName))
                    return true;
            }
        }

        return false;
    }

    private static void CheckDlcDependency(
        string ownerPackageId,
        string sourcePackageId,
        bool sourceIsAbstract,
        bool hasDlcGuard,
        string file,
        int line,
        string? defName,
        string subject,
        ValidationUniverse universe,
        List<DefValidationIssue> issues)
    {
        if (!universe.DlcPackageIds.Contains(ownerPackageId))
            return;

        if (string.Equals(sourcePackageId, ownerPackageId, StringComparison.OrdinalIgnoreCase))
            return;

        if (sourceIsAbstract && string.Equals(sourcePackageId, "ludeon.rimworld", StringComparison.OrdinalIgnoreCase))
            return;

        if (hasDlcGuard)
            return;

        if (universe.DeclaredDependencies.Contains(ownerPackageId) ||
            universe.DeclaredDependencies.Contains(ModRules.NormalizeId(ownerPackageId)))
        {
            return;
        }

        issues.Add(new DefValidationIssue(
            DefIssueSeverity.Warning,
            "undeclared_dlc_dep",
            file,
            line,
            defName,
            $"{subject} belongs to DLC '{ownerPackageId}', which is not declared in About.xml <modDependencies> and has no MayRequire guard.",
            $"Add MayRequire=\"{ownerPackageId}\" or declare '{ownerPackageId}' in About.xml <modDependencies>."));
    }

    private static bool TryLookupParent(string parentName, ValidationUniverse universe, out RawDefRow parentRow)
    {
        return universe.ParentByExactName.TryGetValue(parentName, out parentRow!) ||
               universe.ParentByInsensitiveName.TryGetValue(parentName, out parentRow!);
    }

    private static bool HasMayRequireForDlc(XElement element, HashSet<string> dlcPackageIds)
    {
        var mayRequire = GetAttributeValue(element, "MayRequire");
        if (!string.IsNullOrWhiteSpace(mayRequire))
        {
            foreach (var req in mayRequire.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (dlcPackageIds.Contains(req) || req.StartsWith("ludeon.rimworld.", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        var mayRequireAnyOf = GetAttributeValue(element, "MayRequireAnyOf");
        if (!string.IsNullOrWhiteSpace(mayRequireAnyOf))
        {
            foreach (var opt in mayRequireAnyOf.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (dlcPackageIds.Contains(opt) || opt.StartsWith("ludeon.rimworld.", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    private static string? FindClosestFieldMatch(string query, DefTypeSchema schema)
    {
        var threshold = Math.Max(2, query.Length / 3);
        string? best = null;
        var bestDist = int.MaxValue;
        var bestIsUnsaved = true;

        foreach (var kvp in schema.FieldLookup)
        {
            var candidate = kvp.Key;
            var dist = LevenshteinDistance(query, candidate);
            if (dist > threshold)
                continue;

            var isUnsaved = kvp.Value.IsUnsaved;
            if (dist < bestDist ||
                (dist == bestDist && bestIsUnsaved && !isUnsaved) ||
                (dist == bestDist && bestIsUnsaved == isUnsaved && string.Equals(candidate, kvp.Value.Name, StringComparison.Ordinal)))
            {
                bestDist = dist;
                best = candidate;
                bestIsUnsaved = isUnsaved;
            }
        }

        return best;
    }

    private static string? FindClosestMatch(string query, IEnumerable<string> candidates)
    {
        var threshold = Math.Max(2, query.Length / 3);
        string? best = null;
        var bestDist = int.MaxValue;

        foreach (var candidate in candidates)
        {
            if (string.IsNullOrWhiteSpace(candidate))
                continue;

            var dist = LevenshteinDistance(query, candidate);
            if (dist <= threshold && dist < bestDist)
            {
                bestDist = dist;
                best = candidate;
            }
        }

        return best;
    }

    private static int LevenshteinDistance(string a, string b)
    {
        if (a.Length == 0)
            return b.Length;
        if (b.Length == 0)
            return a.Length;

        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];

        for (var j = 0; j <= b.Length; j++)
            prev[j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            var ca = char.ToLowerInvariant(a[i - 1]);

            for (var j = 1; j <= b.Length; j++)
            {
                var cb = char.ToLowerInvariant(b[j - 1]);
                var cost = ca == cb ? 0 : 1;
                curr[j] = Math.Min(
                    Math.Min(curr[j - 1] + 1, prev[j] + 1),
                    prev[j - 1] + cost);
            }

            (prev, curr) = (curr, prev);
        }

        return prev[b.Length];
    }

    private static DefValidationReport BuildReport(string targetMod, int defsChecked, List<DefValidationIssue> rawIssues)
    {
        var seen = new HashSet<(DefIssueSeverity, string, string, int, string)>();
        var deduped = new List<DefValidationIssue>(rawIssues.Count);
        foreach (var issue in rawIssues)
        {
            if (seen.Add((issue.Severity, issue.Code, issue.File, issue.Line, issue.Message)))
                deduped.Add(issue);
        }

        var fileGroups = deduped
            .GroupBy(i => i.File, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g =>
            {
                var errors = g.Where(i => i.Severity == DefIssueSeverity.Error)
                    .OrderBy(i => i.Line)
                    .ThenBy(i => i.Code, StringComparer.Ordinal)
                    .ThenBy(i => i.Message, StringComparer.Ordinal)
                    .ToList();

                var warnings = g.Where(i => i.Severity == DefIssueSeverity.Warning)
                    .OrderBy(i => i.Line)
                    .ThenBy(i => i.Code, StringComparer.Ordinal)
                    .ThenBy(i => i.Message, StringComparer.Ordinal)
                    .ToList();

                return new DefValidationFileGroup(g.Key, errors, warnings);
            })
            .ToList();

        var errorCount = fileGroups.Sum(f => f.Errors.Count);
        var warningCount = fileGroups.Sum(f => f.Warnings.Count);

        return new DefValidationReport(
            errorCount == 0,
            targetMod,
            defsChecked,
            errorCount,
            warningCount,
            fileGroups);
    }

    private static int GetLine(XObject obj, int defStartLine)
    {
        if (obj is IXmlLineInfo info && info.HasLineInfo())
            return Math.Max(1, defStartLine - 1 + info.LineNumber);

        return defStartLine;
    }

    private static string? GetAttributeValue(XElement element, string attributeName)
    {
        var attr = element.Attributes().FirstOrDefault(a =>
            string.Equals(a.Name.LocalName, attributeName, StringComparison.OrdinalIgnoreCase));
        return TrimOrNull(attr?.Value);
    }

    private static string? TrimOrNull(string? value)
    {
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static void ReadDefsFromDatabase(
        string dbPath,
        HashSet<string> activePackageIds,
        List<RawDefRow> rawDefs)
    {
        using var conn = DefDatabaseSchema.Open(dbPath, readOnly: true);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT key, def_type, def_name, xml_name, parent_name, is_abstract, class_attr,
                   may_require, may_require_any_of, label, mod_package_id, mod_name,
                   source_file, full_file_path, start_line, end_line, raw_xml
            FROM defs;
            """;

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var modPkg = reader.GetString(10);
            if (!activePackageIds.Contains(modPkg))
                continue;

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
                modPkg,
                reader.GetString(11),
                reader.GetString(12),
                reader.GetString(13),
                reader.GetInt32(14),
                reader.GetInt32(15),
                reader.GetString(16)));
        }
    }

    private static int CompareByLoadOrder(
        RawDefRow a,
        RawDefRow b,
        Dictionary<string, int> loadOrderByPkg)
    {
        var orderA = loadOrderByPkg.TryGetValue(a.ModPackageId, out var oa) ? oa : int.MaxValue;
        var orderB = loadOrderByPkg.TryGetValue(b.ModPackageId, out var ob) ? ob : int.MaxValue;
        var cmp = orderA.CompareTo(orderB);
        if (cmp != 0)
            return cmp;

        cmp = string.Compare(a.SourceFile, b.SourceFile, StringComparison.OrdinalIgnoreCase);
        if (cmp != 0)
            return cmp;

        return a.StartLine.CompareTo(b.StartLine);
    }
}
