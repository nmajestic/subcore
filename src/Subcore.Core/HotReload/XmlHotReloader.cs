using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Defs;

namespace Subcore.Core.HotReload;

/// <summary>
/// Host-side XML pre-validator and change classifier for RimWorld hot reload.
/// </summary>
public static class XmlHotReloader
{
    private static readonly HashSet<string> ActivePackageIdsPlaceholder = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Parses all <c>.xml</c> files under active <c>Defs/</c> folders and collects
    /// <c>(DefType, defName)</c> pairs for all non-abstract defs.
    /// </summary>
    public static IReadOnlySet<DefKey> SnapshotModDefs(string modRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        if (!Directory.Exists(fullRoot))
            return new HashSet<DefKey>();

        var scanned = DefContentScanner.Scan(fullRoot, ActivePackageIdsPlaceholder);
        var defs = new HashSet<DefKey>();

        foreach (var defFile in scanned.DefFiles)
        {
            XDocument doc;
            try
            {
                doc = XDocument.Load(defFile.FullPath, LoadOptions.SetLineInfo);
            }
            catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
            {
                continue;
            }

            if (doc.Root is null || !doc.Root.Name.LocalName.Equals("Defs", StringComparison.Ordinal))
                continue;

            foreach (var el in doc.Root.Elements())
            {
                var isAbstract = string.Equals(
                    el.Attribute("Abstract")?.Value.Trim(),
                    "true",
                    StringComparison.OrdinalIgnoreCase);
                if (isAbstract)
                    continue;

                var defName = el.Element("defName")?.Value.Trim();
                if (string.IsNullOrWhiteSpace(defName))
                    continue;

                defs.Add(new DefKey(el.Name.LocalName, defName));
            }
        }

        return defs;
    }

    /// <summary>
    /// Validates all mod XML files, diffs current defs against <paramref name="previousDefs"/>,
    /// classifies changed XML and texture files, and determines whether a restart is required.
    /// </summary>
    public static XmlChangePlan PlanReload(
        string modRoot,
        IReadOnlySet<DefKey>? previousDefs,
        IReadOnlyList<string>? changedFiles = null,
        bool harmonyLoaded = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modRoot);

        var fullRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(modRoot));
        var parseErrors = new List<string>();
        var validatedPaths = new HashSet<string>(StringComparer.Ordinal);

        if (Directory.Exists(fullRoot))
        {
            var scanned = DefContentScanner.Scan(fullRoot, ActivePackageIdsPlaceholder);
            foreach (var file in scanned.DefFiles)
                ValidateXmlFile(file.FullPath, validatedPaths, parseErrors);

            foreach (var file in scanned.PatchFiles)
                ValidateXmlFile(file.FullPath, validatedPaths, parseErrors);

            foreach (var file in scanned.LanguageFiles)
                ValidateXmlFile(file.FullPath, validatedPaths, parseErrors);
        }

        var changedXmlFiles = new List<string>();
        var changedTextureFiles = new List<string>();
        var seenXml = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenTex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (changedFiles is not null)
        {
            foreach (var rawPath in changedFiles)
            {
                if (string.IsNullOrWhiteSpace(rawPath))
                    continue;

                var ext = Path.GetExtension(rawPath);
                if (ext.Equals(".xml", StringComparison.OrdinalIgnoreCase))
                {
                    var resolved = Path.IsPathRooted(rawPath)
                        ? Path.GetFullPath(rawPath)
                        : Path.GetFullPath(Path.Combine(fullRoot, rawPath));

                    if (File.Exists(resolved))
                        ValidateXmlFile(resolved, validatedPaths, parseErrors);

                    var normalizedXml = NormalizeXmlPath(fullRoot, rawPath);
                    if (seenXml.Add(normalizedXml))
                        changedXmlFiles.Add(normalizedXml);
                }
                else if (ext.Equals(".png", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".jpg", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".jpeg", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".dds", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".tga", StringComparison.OrdinalIgnoreCase)
                    || ext.Equals(".bmp", StringComparison.OrdinalIgnoreCase))
                {
                    if (TryNormalizeTexturePath(rawPath, out var texPath) && seenTex.Add(texPath))
                        changedTextureFiles.Add(texPath);
                }
            }
        }

        var addedDefs = new List<DefKey>();
        var removedDefs = new List<DefKey>();
        var restartReasons = new List<string>();

        if (parseErrors.Count == 0 && previousDefs is not null)
        {
            var currentDefs = SnapshotModDefs(fullRoot);

            foreach (var def in currentDefs)
            {
                if (!previousDefs.Contains(def))
                    addedDefs.Add(def);
            }

            foreach (var def in previousDefs)
            {
                if (!currentDefs.Contains(def))
                    removedDefs.Add(def);
            }

            addedDefs.Sort((a, b) =>
            {
                var typeCmp = StringComparer.Ordinal.Compare(a.DefType, b.DefType);
                return typeCmp != 0 ? typeCmp : StringComparer.Ordinal.Compare(a.DefName, b.DefName);
            });
            removedDefs.Sort((a, b) =>
            {
                var typeCmp = StringComparer.Ordinal.Compare(a.DefType, b.DefType);
                return typeCmp != 0 ? typeCmp : StringComparer.Ordinal.Compare(a.DefName, b.DefName);
            });

            if (removedDefs.Count > 0)
            {
                var list = string.Join(", ", removedDefs.Select(d => d.DefName));
                restartReasons.Add($"Removed def(s) require restart: {list}.");
            }

            if (addedDefs.Count > 0 && !harmonyLoaded)
            {
                var list = string.Join(", ", addedDefs.Select(d => d.DefName));
                restartReasons.Add($"New def(s) ({list}) require the Harmony mod to register during hot reload; restart required.");
            }
        }

        var restartRequired = restartReasons.Count > 0;
        var canHotReload = parseErrors.Count == 0 && !restartRequired;

        return new XmlChangePlan(
            CanHotReload: canHotReload,
            RestartRequired: restartRequired,
            ParseErrors: parseErrors,
            AddedDefs: addedDefs,
            RemovedDefs: removedDefs,
            ChangedXmlFiles: changedXmlFiles,
            ChangedTextureFiles: changedTextureFiles,
            RestartReasons: restartReasons);
    }

    private static void ValidateXmlFile(
        string fullPath,
        HashSet<string> validatedPaths,
        List<string> parseErrors)
    {
        if (!validatedPaths.Add(fullPath))
            return;

        try
        {
            _ = XDocument.Load(fullPath, LoadOptions.SetLineInfo);
        }
        catch (XmlException ex)
        {
            parseErrors.Add($"{fullPath}:{ex.LineNumber}:{ex.LinePosition}: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            parseErrors.Add($"{fullPath}: {ex.Message}");
        }
    }

    private static string NormalizeXmlPath(string modRoot, string rawPath)
    {
        var full = Path.IsPathRooted(rawPath)
            ? Path.GetFullPath(rawPath)
            : Path.GetFullPath(Path.Combine(modRoot, rawPath));

        var relative = Path.GetRelativePath(modRoot, full);
        if (!relative.StartsWith("..", StringComparison.Ordinal))
            return relative.Replace('\\', '/');

        return rawPath.Replace('\\', '/');
    }

    private static bool TryNormalizeTexturePath(string rawPath, out string normalizedTexPath)
    {
        normalizedTexPath = string.Empty;

        var unified = rawPath.Replace('\\', '/');
        var markerIndex = unified.IndexOf("/Textures/", StringComparison.OrdinalIgnoreCase);
        string afterTextures;
        if (markerIndex >= 0)
        {
            afterTextures = unified[(markerIndex + "/Textures/".Length)..];
        }
        else if (unified.StartsWith("Textures/", StringComparison.OrdinalIgnoreCase))
        {
            afterTextures = unified["Textures/".Length..];
        }
        else
        {
            return false;
        }

        var dotIndex = afterTextures.LastIndexOf('.');
        if (dotIndex <= 0)
            return false;

        normalizedTexPath = afterTextures[..dotIndex].TrimStart('/');
        return normalizedTexPath.Length > 0;
    }
}
