using System.Text.RegularExpressions;

namespace Subcore.Core.Mods;

/// <param name="Path">Relative to the mod root, with <c>/</c> separators.</param>
public sealed record PlayerFile(string Path, string FullPath)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// Decides which files of a mod repo reach players. Deploying and packaging both use it, so what
/// you test is what you ship.
/// </summary>
/// <remarks>
/// The repo root only ships names on a list, because a repo root holds anything. Inside the
/// folders that ship, everything goes except source folders and known leftovers.
/// </remarks>
public static partial class PlayerFiles
{
    private static readonly string[] ContentFolders =
        ["Assemblies", "Defs", "Languages", "Patches", "Shaders", "Sounds", "Textures"];

    // Left out of the root and of every load folder. Deeper down these can be real content,
    // such as a texture folder named Source.
    private static readonly string[] SourceFolders = ["Source", "Tests", "obj", "bin", "artifacts", "docs"];

    private static readonly string[] ExcludedSuffixes =
        [".pdb", ".deps.json", ".spv-cache", ".assetpack", ".log", ".tmp", ".bak", ".orig", "~"];

    // The game bakes Assets.zip and its side files. Packs left in a repo go stale.
    private static readonly string[] ExcludedNames =
        ["Assets.zip", "Assets.zip.fingerprint", "Assets.zip.roles", "Assets.zip.stamps", "Thumbs.db"];

    /// <summary>The files to ship, sorted by path.</summary>
    public static IReadOnlyList<PlayerFile> List(ModRepo mod)
    {
        var files = new SortedDictionary<string, PlayerFile>(StringComparer.Ordinal);
        foreach (var file in Directory.GetFiles(mod.Root))
        {
            if (Path.GetFileName(file).Equals(LoadFolders.FileName, StringComparison.OrdinalIgnoreCase))
                Add(file);
        }

        AddFolder("About");
        foreach (var folder in ContentFolders)
            AddFolder(folder);

        // An entry for the root itself adds nothing: the root's content folders are already in.
        var loadFolders = Directory.GetDirectories(mod.Root).Select(dir => Path.GetFileName(dir)!)
            .Where(name => name == "Common" || VersionFolder().IsMatch(name))
            .Concat(LoadFolders.Read(mod.Root).Select(folder => folder.Path).Where(path => path != ""))
            .Distinct();
        foreach (var folder in loadFolders.Where(folder => !IsSourceFolder(folder.Split('/')[0])))
            AddLoadFolder(folder);

        foreach (var extra in mod.Config.ExtraFiles)
            AddExtra(extra);
        return [.. files.Values];

        void AddLoadFolder(string folder)
        {
            var full = Path.Combine(mod.Root, folder);
            if (!Directory.Exists(full))
                return;
            foreach (var file in Directory.GetFiles(full))
                Add(file);
            foreach (var child in Directory.GetDirectories(full).Where(dir => !IsSourceFolder(Path.GetFileName(dir))))
                AddFolder(child);
        }

        void AddExtra(string extra)
        {
            var full = Path.GetFullPath(extra, mod.Root);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (!full.StartsWith(mod.Root + Path.DirectorySeparatorChar, comparison))
                throw new SubcoreException($"{ModConfig.FileName} lists the extra file {extra}, which is outside {mod.Root}.");
            if (Directory.Exists(full))
                AddFolder(full);
            else if (File.Exists(full))
                Add(full);
            else
                throw new SubcoreException($"{ModConfig.FileName} lists the extra file {extra}, which does not exist in {mod.Root}.");
        }

        void AddFolder(string folder)
        {
            var full = Path.Combine(mod.Root, folder);
            if (!Directory.Exists(full))
                return;
            foreach (var file in Directory.GetFiles(full))
                Add(file);
            foreach (var child in Directory.GetDirectories(full).Where(dir => !Path.GetFileName(dir).StartsWith('.')))
                AddFolder(child);
        }

        void Add(string full)
        {
            var path = Path.GetRelativePath(mod.Root, full).Replace(Path.DirectorySeparatorChar, '/');
            if (!IsExcluded(path))
                files[path] = new PlayerFile(path, full);
        }
    }

    private static bool IsSourceFolder(string name) =>
        name.StartsWith('.') || SourceFolders.Contains(name, StringComparer.OrdinalIgnoreCase);

    private static bool IsExcluded(string path)
    {
        var name = Path.GetFileName(path);
        // Dotfiles are tool files, such as .gitkeep and the swap files of editors.
        return name.StartsWith('.')
            || ExcludedNames.Contains(name, StringComparer.OrdinalIgnoreCase)
            || ExcludedSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            // Compiler documentation files. The game does not read XML from Assemblies.
            || (AssembliesFolder().IsMatch(path) && name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"^\d+\.\d+$")]
    private static partial Regex VersionFolder();

    [GeneratedRegex("(^|/)Assemblies/")]
    private static partial Regex AssembliesFolder();
}
