using System.Buffers.Binary;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Subcore.Core.Build;
using Subcore.Core.Mods;

namespace Subcore.Core.Lint;

internal static partial class ModAssetLinter
{
    private static readonly string[] CardinalSuffixes = ["_north", "_south", "_east", "_west"];
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg"];

    internal static void CheckTextures(string root, List<string> activeFolders, ModLintOptions options, List<LintIssue> issues)
    {
        var modTextureIndex = new AssetArchiveIndex();
        var textureFiles = new List<(string FullPath, string RelFromRoot, string RelFromTextures)>();

        foreach (var folder in activeFolders)
        {
            var texDir = string.IsNullOrEmpty(folder)
                ? Path.Combine(root, "Textures")
                : Path.Combine(root, folder, "Textures");
            if (!Directory.Exists(texDir))
                continue;

            modTextureIndex.AddTexturesDirectory(texDir);
            foreach (var file in Directory.GetFiles(texDir, "*.*", SearchOption.AllDirectories))
            {
                if (!ImageExtensions.Any(ext => file.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
                    continue;

                var relFromRoot = Path.GetRelativePath(root, file).Replace('\\', '/');
                var relFromTextures = Path.GetRelativePath(texDir, file).Replace('\\', '/');
                textureFiles.Add((file, relFromRoot, relFromTextures));
            }
        }

        foreach (var (fullPath, relFromRoot, _) in textureFiles)
        {
            var info = new FileInfo(fullPath);
            if (info.Length == 0)
            {
                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "textures",
                    "empty_texture",
                    $"Texture '{relFromRoot}' is a 0-byte file.",
                    relFromRoot,
                    FixHint: "Replace or remove the empty texture file."));
                continue;
            }

            if (fullPath.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                && TryReadPngDimensions(fullPath, out var width, out var height)
                && (width > 4096 || height > 4096))
            {
                issues.Add(new LintIssue(
                    LintSeverity.Warning,
                    "textures",
                    "oversized_texture",
                    $"Texture '{relFromRoot}' is {width}x{height}px (exceeds 4096px).",
                    relFromRoot,
                    FixHint: "Resize the texture to 4096px or smaller."));
            }

            var stem = Path.GetFileNameWithoutExtension(fullPath);
            if (stem.EndsWith("_m", StringComparison.OrdinalIgnoreCase))
            {
                var baseStem = stem[..^2];
                var dir = Path.GetDirectoryName(fullPath)!;
                var hasBase = ImageExtensions.Any(ext => File.Exists(Path.Combine(dir, baseStem + ext)));
                if (!hasBase)
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Warning,
                        "textures",
                        "orphan_mask_texture",
                        $"Mask texture '{relFromRoot}' has no matching base texture '{baseStem}'.",
                        relFromRoot,
                        FixHint: $"Add '{baseStem}.png' or remove the orphan '_m' mask."));
                }
            }
        }

        AssetArchiveIndex? gameIndex = null;
        if (!string.IsNullOrWhiteSpace(options.GameDir) && Directory.Exists(options.GameDir))
            gameIndex = AssetArchiveIndex.FromGameDir(options.GameDir);

        var usedTexPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var defFile in ModLinter.FindContentXmlFiles(root, activeFolders, "Defs"))
        {
            XDocument? doc = ModLinter.TryLoadXml(defFile);
            if (doc?.Root is null)
                continue;

            var relDef = Path.GetRelativePath(root, defFile).Replace('\\', '/');
            foreach (var el in doc.Root.Descendants())
            {
                var name = el.Name.LocalName;
                if (name is not ("texPath" or "iconPath" or "uiIconPath"))
                    continue;

                var texPath = el.Value.Trim();
                if (string.IsNullOrWhiteSpace(texPath))
                    continue;

                var normalized = NormalizeTexPath(texPath);
                usedTexPaths.Add(normalized);

                var graphicClass = el.Parent?.Element("graphicClass")?.Value.Trim();
                if (string.Equals(graphicClass, "Graphic_Multi", StringComparison.OrdinalIgnoreCase)
                    && modTextureIndex.HasTexture(normalized))
                {
                    var missingDirs = CardinalSuffixes
                        .Where(suffix => !HasExactModTexture(textureFiles, normalized + suffix))
                        .ToList();
                    if (missingDirs.Count > 0)
                    {
                        issues.Add(new LintIssue(
                            LintSeverity.Warning,
                            "textures",
                            "missing_cardinal_texture",
                            $"Graphic_Multi '{texPath}' is missing cardinal texture(s): {string.Join(", ", missingDirs)}.",
                            relDef,
                            ModLinter.LineOf(el),
                            $"Add {string.Join(", ", missingDirs)} variants for '{texPath}'."));
                    }
                }

                if (gameIndex is not null && !modTextureIndex.HasTexture(normalized) && !gameIndex.HasTexture(normalized))
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Error,
                        "textures",
                        "missing_texture",
                        $"Referenced texture '{texPath}' was not found in mod Textures/ or game assets.",
                        relDef,
                        ModLinter.LineOf(el),
                        $"Add '{texPath}.png' under Textures/ or fix the <{name}> path."));
                }
            }
        }

        foreach (var patchFile in ModLinter.FindContentXmlFiles(root, activeFolders, "Patches"))
        {
            XDocument? doc = ModLinter.TryLoadXml(patchFile);
            if (doc?.Root is null)
                continue;

            foreach (var el in doc.Root.Descendants())
            {
                if (el.Name.LocalName is "texPath" or "iconPath" or "uiIconPath")
                {
                    var val = el.Value.Trim();
                    if (!string.IsNullOrWhiteSpace(val))
                        usedTexPaths.Add(NormalizeTexPath(val));
                }
            }
        }

        var csharpLiterals = CollectCSharpStringLiterals(root);
        foreach (var (_, relFromRoot, relFromTextures) in textureFiles)
        {
            if (relFromTextures.StartsWith("UI/", StringComparison.OrdinalIgnoreCase))
                continue;

            var noExt = StripImageExtension(relFromTextures);
            if (IsTextureReferenced(noExt, usedTexPaths, csharpLiterals))
                continue;

            issues.Add(new LintIssue(
                LintSeverity.Warning,
                "textures",
                "unused_texture",
                $"Texture '{relFromRoot}' is not referenced by any mod Def or C# string literal.",
                relFromRoot,
                FixHint: "Reference the texture in a Def/C# file or remove it if unused."));
        }
    }

    internal static void CheckShaders(
        string root,
        ModRepo? mod,
        List<string> activeFolders,
        ModLintOptions options,
        List<LintIssue> issues)
    {
        if (!options.CheckShaders)
            return;

        if (mod is not null && ToolRunner.Find("glslangValidator") is not null)
        {
            Func<string?>? findGameShaders = !string.IsNullOrWhiteSpace(options.GameDir)
                ? () =>
                {
                    var dir = Path.Combine(options.GameDir, "Data", "Core", "Shaders");
                    return Directory.Exists(dir) ? dir : null;
                }
            : null;

            try
            {
                var result = ShaderCheck.Run(mod, new ToolRunner(capture: true), findGameShaders, required: false);
                foreach (var warn in result.Warnings)
                    issues.Add(new LintIssue(LintSeverity.Warning, "shaders", "shader_warning", warn));

                if (result.Status == StepStatus.Failed && !string.IsNullOrWhiteSpace(result.Output))
                    issues.Add(new LintIssue(LintSeverity.Error, "shaders", "shader_compile_error", result.Output));
            }
            catch (SubcoreException)
            {
            }
        }

        var modShaderFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in activeFolders)
        {
            var shaderDir = string.IsNullOrEmpty(folder)
                ? Path.Combine(root, "Shaders")
                : Path.Combine(root, folder, "Shaders");
            if (!Directory.Exists(shaderDir))
                continue;

            foreach (var file in Directory.GetFiles(shaderDir, "*.*", SearchOption.AllDirectories))
                modShaderFiles.Add(Path.GetRelativePath(shaderDir, file).Replace('\\', '/'));
        }

        var gameShaderDir = !string.IsNullOrWhiteSpace(options.GameDir)
            ? Path.Combine(options.GameDir, "Data", "Core", "Shaders")
            : null;
        HashSet<string>? gameShaderFiles = null;
        HashSet<string>? gameShaderNamesNoExt = null;
        if (gameShaderDir is not null && Directory.Exists(gameShaderDir))
        {
            gameShaderFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            gameShaderNamesNoExt = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.GetFiles(gameShaderDir, "*.*", SearchOption.AllDirectories))
            {
                gameShaderFiles.Add(Path.GetRelativePath(gameShaderDir, file).Replace('\\', '/'));
                gameShaderNamesNoExt.Add(Path.GetFileNameWithoutExtension(file));
            }
        }

        foreach (var defFile in ModLinter.FindContentXmlFiles(root, activeFolders, "Defs"))
        {
            var doc = ModLinter.TryLoadXml(defFile);
            if (doc?.Root is null)
                continue;

            var relDef = Path.GetRelativePath(root, defFile).Replace('\\', '/');
            foreach (var shaderDef in doc.Root.Elements("ShaderTypeDef"))
            {
                var pathEl = shaderDef.Element("shaderPath");
                var shaderPath = pathEl?.Value.Trim();
                if (string.IsNullOrWhiteSpace(shaderPath))
                    continue;

                var normalized = shaderPath.Replace('\\', '/').Trim('/');
                var inMod = modShaderFiles.Any(f => f.Equals(normalized, StringComparison.OrdinalIgnoreCase)
                    || StripShaderExtension(f).Equals(normalized, StringComparison.OrdinalIgnoreCase));
                var inGame = gameShaderFiles is not null
                    && (gameShaderFiles.Contains(normalized)
                        || gameShaderNamesNoExt!.Contains(Path.GetFileName(normalized)));

                if (!inMod && !inGame && !string.IsNullOrWhiteSpace(options.GameDir))
                {
                    issues.Add(new LintIssue(
                        LintSeverity.Error,
                        "shaders",
                        "missing_shader",
                        $"ShaderTypeDef references missing shader '{shaderPath}'.",
                        relDef,
                        ModLinter.LineOf(pathEl),
                        $"Add the shader under Shaders/{normalized}."));
                }
            }
        }
    }

    private static HashSet<string> CollectCSharpStringLiterals(string root)
    {
        var literals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sourceDir = Path.Combine(root, "Source");
        if (!Directory.Exists(sourceDir))
            return literals;

        foreach (var cs in Directory.GetFiles(sourceDir, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, cs).Replace('\\', '/');
            if (ModLinter.IsInsideSourceBuildOutput(rel))
                continue;

            var text = File.ReadAllText(cs);
            foreach (Match m in CSharpStringLiteralRegex().Matches(text))
                literals.Add(NormalizeTexPath(m.Groups["lit"].Value));
        }

        return literals;
    }

    private static bool IsTextureReferenced(
        string noExtTexPath,
        HashSet<string> usedTexPaths,
        HashSet<string> csharpLiterals)
    {
        if (IsDirectOrFolderMatch(noExtTexPath, usedTexPaths) || IsDirectOrFolderMatch(noExtTexPath, csharpLiterals))
            return true;

        if (noExtTexPath.EndsWith("_m", StringComparison.OrdinalIgnoreCase))
        {
            var withoutMask = noExtTexPath[..^2];
            if (IsDirectOrFolderMatch(withoutMask, usedTexPaths) || IsDirectOrFolderMatch(withoutMask, csharpLiterals))
                return true;
        }

        foreach (var suffix in CardinalSuffixes)
        {
            if (noExtTexPath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                var withoutDir = noExtTexPath[..^suffix.Length];
                if (IsDirectOrFolderMatch(withoutDir, usedTexPaths) || IsDirectOrFolderMatch(withoutDir, csharpLiterals))
                    return true;
            }
            else if (noExtTexPath.EndsWith(suffix + "_m", StringComparison.OrdinalIgnoreCase))
            {
                var withoutDirAndMask = noExtTexPath[..^(suffix.Length + 2)];
                if (IsDirectOrFolderMatch(withoutDirAndMask, usedTexPaths) || IsDirectOrFolderMatch(withoutDirAndMask, csharpLiterals))
                    return true;
            }
        }

        return false;
    }

    private static bool IsDirectOrFolderMatch(string path, HashSet<string> refs)
    {
        if (refs.Contains(path))
            return true;

        var idx = path.LastIndexOf('/');
        while (idx > 0)
        {
            var folder = path[..idx];
            if (refs.Contains(folder))
                return true;
            idx = folder.LastIndexOf('/');
        }

        return false;
    }

    private static bool HasExactModTexture(
        List<(string FullPath, string RelFromRoot, string RelFromTextures)> textureFiles,
        string expectedNoExt)
    {
        return textureFiles.Any(t => StripImageExtension(t.RelFromTextures).Equals(expectedNoExt, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryReadPngDimensions(string path, out int width, out int height)
    {
        width = 0;
        height = 0;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (fs.Length < 24)
            return false;

        Span<byte> header = stackalloc byte[24];
        fs.ReadExactly(header);

        if (header[0] != 0x89 || header[1] != 0x50 || header[2] != 0x4E || header[3] != 0x47
            || header[12] != (byte)'I' || header[13] != (byte)'H' || header[14] != (byte)'D' || header[15] != (byte)'R')
        {
            return false;
        }

        width = (int)BinaryPrimitives.ReadUInt32BigEndian(header.Slice(16, 4));
        height = (int)BinaryPrimitives.ReadUInt32BigEndian(header.Slice(20, 4));
        return true;
    }

    private static string NormalizeTexPath(string texPath)
    {
        var normalized = texPath.Replace('\\', '/').Trim('/');
        if (normalized.StartsWith("Textures/", StringComparison.OrdinalIgnoreCase))
            normalized = normalized["Textures/".Length..];

        return StripImageExtension(normalized);
    }

    private static string StripImageExtension(string path)
    {
        foreach (var ext in ImageExtensions)
        {
            if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return path[..^ext.Length];
        }

        return path;
    }

    private static string StripShaderExtension(string path)
    {
        foreach (var ext in new[] { ".vert.glsl", ".frag.glsl", ".comp.glsl", ".glsl", ".vert", ".frag", ".comp" })
        {
            if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return path[..^ext.Length];
        }

        return path;
    }

    [GeneratedRegex(@"""(?<lit>[^""\\]*(?:\\.[^""\\]*)*)""")]
    private static partial Regex CSharpStringLiteralRegex();
}
