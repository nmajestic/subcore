using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Index;

namespace Subcore.Core.Defs;

public sealed record LoadedModDefs(
    DefSourceRow Source,
    IReadOnlyList<RawDefRow> Defs,
    IReadOnlyList<DefPatchFileRow> Patches,
    IReadOnlyList<DefRefRow> ParentRefs,
    IReadOnlyList<LanguageKeyRow> LanguageKeys,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Parses RimWorld 1.7 Defs, Patches, and Language XML files, extracts XML cross-references,
/// and reads <c>[DefOf]</c> field mappings from <c>symbols.db</c>.
/// </summary>
public static class DefLoader
{
    private static readonly HashSet<string> SkippedRefElements = new(StringComparer.OrdinalIgnoreCase)
    {
        "defName",
        "label",
        "description",
        "texPath",
        "iconPath"
    };

    public static LoadedModDefs LoadMod(
        string modPackageId,
        string modName,
        string sourceKind,
        string modRoot,
        int loadOrder,
        IReadOnlySet<string> activePackageIds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modPackageId);
        ArgumentException.ThrowIfNullOrWhiteSpace(modName);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceKind);
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);
        ArgumentNullException.ThrowIfNull(activePackageIds);

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        var files = DefContentScanner.Scan(fullRoot, activePackageIds);
        var contentHash = DefContentScanner.ComputeContentHash(files);
        var source = new DefSourceRow(
            modPackageId,
            modName,
            sourceKind,
            fullRoot,
            loadOrder,
            contentHash,
            DateTimeOffset.UtcNow);

        var defs = new List<RawDefRow>();
        var patches = new List<DefPatchFileRow>();
        var parentRefs = new List<DefRefRow>();
        var languageKeys = new List<LanguageKeyRow>();
        var warnings = new List<string>();

        foreach (var defFile in files.DefFiles)
        {
            ParseDefFile(modPackageId, modName, defFile, defs, parentRefs, warnings);
        }

        foreach (var patchFile in files.PatchFiles)
        {
            ParsePatchFile(modPackageId, modName, patchFile, patches, warnings);
        }

        foreach (var langFile in files.LanguageFiles)
        {
            ParseLanguageFile(modPackageId, langFile, languageKeys, warnings);
        }

        return new LoadedModDefs(source, defs, patches, parentRefs, languageKeys, warnings);
    }

    public static IReadOnlyList<DefRefRow> ExtractXmlCrossRefs(
        IReadOnlyList<RawDefRow> defs,
        IReadOnlySet<string> knownDefNames)
    {
        ArgumentNullException.ThrowIfNull(defs);
        ArgumentNullException.ThrowIfNull(knownDefNames);

        if (defs.Count == 0 || knownDefNames.Count == 0)
            return [];

        var refs = new List<DefRefRow>();
        foreach (var def in defs)
        {
            XElement root;
            try
            {
                root = XElement.Parse(def.RawXml);
            }
            catch (XmlException)
            {
                continue;
            }

            var seen = new HashSet<(string Target, string Path)>();
            foreach (var child in root.Elements())
            {
                CollectElementRefs(def, child, child.Name.LocalName, knownDefNames, seen, refs);
            }
        }

        return refs;
    }

    public static IReadOnlyList<DefRefRow> ExtractDefOfRefs(string symbolsDbPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbolsDbPath);

        if (!File.Exists(symbolsDbPath))
            return [];

        using var conn = SymbolGraphSchema.Open(symbolsDbPath, readOnly: true);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT m.id, m.assembly, m.name, m.return_type_name, t.full_name
            FROM attributes a
            JOIN types t ON t.id = a.target_id
            JOIN members m ON m.type_id = t.id
            WHERE a.attribute_type_id = 'T:RimWorld.DefOf'
              AND m.kind = 'field'
              AND m.is_static = 1;
            """;

        var refs = new List<DefRefRow>();
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var memberId = reader.GetString(0);
            var assembly = reader.GetString(1);
            var memberName = reader.GetString(2);
            var returnTypeName = reader.IsDBNull(3) ? null : reader.GetString(3);
            var typeFullName = reader.GetString(4);

            var targetDefType = string.IsNullOrWhiteSpace(returnTypeName)
                ? null
                : SymbolId.ShortTypeName(returnTypeName);

            refs.Add(new DefRefRow(
                memberId,
                assembly,
                memberName,
                targetDefType,
                DefRefKinds.DefOf,
                $"{typeFullName}.{memberName}"));
        }

        return refs;
    }

    private static void ParseDefFile(
        string modPackageId,
        string modName,
        ScannedXmlFile file,
        List<RawDefRow> defs,
        List<DefRefRow> parentRefs,
        List<string> warnings)
    {
        XDocument doc;
        string[] fileLines;
        try
        {
            doc = XDocument.Load(file.FullPath, LoadOptions.SetLineInfo);
            fileLines = File.ReadAllLines(file.FullPath);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Skipped invalid def XML '{file.FullPath}': {ex.Message}");
            return;
        }

        if (doc.Root is null || !doc.Root.Name.LocalName.Equals("Defs", StringComparison.Ordinal))
            return;

        var idx = 0;
        foreach (var el in doc.Root.Elements())
        {
            var defType = el.Name.LocalName;
            var defName = TrimOrNull(el.Element("defName")?.Value);
            var xmlName = TrimOrNull(el.Attribute("Name")?.Value);
            var parentName = TrimOrNull(el.Attribute("ParentName")?.Value);
            var isAbstract = string.Equals(el.Attribute("Abstract")?.Value.Trim(), "true", StringComparison.OrdinalIgnoreCase);
            var classAttr = TrimOrNull(el.Attribute("Class")?.Value);
            var mayRequire = TrimOrNull(el.Attribute("MayRequire")?.Value);
            var mayRequireAnyOf = TrimOrNull(el.Attribute("MayRequireAnyOf")?.Value);
            var label = TrimOrNull(el.Element("label")?.Value);

            var startLine = el is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : 1;
            var endLine = ComputeEndLine(el, startLine, fileLines);

            var idSuffix = defName ?? xmlName ?? idx.ToString(CultureInfo.InvariantCulture);
            var key = $"{modPackageId}|{file.RelativePath}|{startLine}|{defType}|{idSuffix}";
            var rawXml = el.ToString();

            defs.Add(new RawDefRow(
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
                modPackageId,
                modName,
                file.RelativePath,
                file.FullPath,
                startLine,
                endLine,
                rawXml));

            if (parentName is not null)
            {
                parentRefs.Add(new DefRefRow(
                    key,
                    modPackageId,
                    parentName,
                    defType,
                    DefRefKinds.Parent,
                    "@ParentName"));
            }

            idx++;
        }
    }

    private static void ParsePatchFile(
        string modPackageId,
        string modName,
        ScannedXmlFile file,
        List<DefPatchFileRow> patches,
        List<string> warnings)
    {
        try
        {
            var rawXml = File.ReadAllText(file.FullPath);
            var doc = XDocument.Parse(rawXml);
            if (doc.Root is null || !doc.Root.Name.LocalName.Equals("Patch", StringComparison.Ordinal))
                return;

            var key = $"{modPackageId}|{file.RelativePath}";
            patches.Add(new DefPatchFileRow(
                key,
                modPackageId,
                modName,
                file.RelativePath,
                file.FullPath,
                rawXml));
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Skipped invalid patch XML '{file.FullPath}': {ex.Message}");
        }
    }

    private static void ParseLanguageFile(
        string modPackageId,
        ScannedLanguageFile file,
        List<LanguageKeyRow> languageKeys,
        List<string> warnings)
    {
        XDocument doc;
        try
        {
            doc = XDocument.Load(file.FullPath, LoadOptions.SetLineInfo);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Skipped invalid language XML '{file.FullPath}': {ex.Message}");
            return;
        }

        if (doc.Root is null || !doc.Root.Name.LocalName.Equals("LanguageData", StringComparison.Ordinal))
            return;

        foreach (var entry in doc.Root.Elements())
        {
            var line = entry is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : 1;
            languageKeys.Add(new LanguageKeyRow(
                modPackageId,
                file.Language,
                file.Kind,
                file.DefType,
                entry.Name.LocalName,
                entry.Value,
                file.RelativePath,
                line));
        }
    }

    private static void CollectElementRefs(
        RawDefRow def,
        XElement element,
        string path,
        IReadOnlySet<string> knownDefNames,
        HashSet<(string Target, string Path)> seen,
        List<DefRefRow> refs)
    {
        var name = element.Name.LocalName;
        if (SkippedRefElements.Contains(name) || name.StartsWith("sound", StringComparison.OrdinalIgnoreCase))
            return;

        if (element.HasElements)
        {
            foreach (var child in element.Elements())
            {
                CollectElementRefs(def, child, $"{path}/{child.Name.LocalName}", knownDefNames, seen, refs);
            }
            return;
        }

        TryEmitRef(def, name, path, knownDefNames, seen, refs);

        var text = element.Value.Trim();
        if (text.Length > 0)
            TryEmitRef(def, text, path, knownDefNames, seen, refs);
    }

    private static void TryEmitRef(
        RawDefRow def,
        string candidate,
        string path,
        IReadOnlySet<string> knownDefNames,
        HashSet<(string Target, string Path)> seen,
        List<DefRefRow> refs)
    {
        if (!IsCandidateDefToken(candidate))
            return;

        if (!knownDefNames.Contains(candidate))
            return;

        if (def.DefName is not null && string.Equals(candidate, def.DefName, StringComparison.OrdinalIgnoreCase))
            return;

        if (seen.Add((candidate, path)))
        {
            refs.Add(new DefRefRow(
                def.Key,
                def.ModPackageId,
                candidate,
                null,
                DefRefKinds.XmlRef,
                path));
        }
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

    private static int ComputeEndLine(XElement el, int startLine, string[] fileLines)
    {
        var maxDescendantLine = startLine;
        foreach (var node in el.DescendantNodes())
        {
            if (node is IXmlLineInfo info && info.HasLineInfo() && info.LineNumber > maxDescendantLine)
                maxDescendantLine = info.LineNumber;
        }

        if (el.IsEmpty && startLine - 1 < fileLines.Length && fileLines[startLine - 1].Contains("/>", StringComparison.Ordinal))
            return startLine;

        var closingTag = $"</{el.Name.LocalName}>";
        var searchStart = Math.Max(0, maxDescendantLine - 1);
        var searchLimit = Math.Min(fileLines.Length - 1, maxDescendantLine + 5);
        for (var i = searchStart; i <= searchLimit; i++)
        {
            if (el.IsEmpty)
            {
                if (fileLines[i].Contains("/>", StringComparison.Ordinal))
                    return i + 1;
            }
            else if (fileLines[i].Contains(closingTag, StringComparison.Ordinal))
            {
                return i + 1;
            }
        }

        var formattedLines = el.ToString().Count(c => c == '\n');
        return Math.Max(maxDescendantLine, startLine + formattedLines);
    }

    private static string? TrimOrNull(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return value.Trim();
    }
}
