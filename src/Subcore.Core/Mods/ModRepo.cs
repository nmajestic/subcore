using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Configuration;

namespace Subcore.Core.Mods;

/// <summary>A mod's source folder: the one that holds <c>About/About.xml</c>.</summary>
public sealed class ModRepo
{
    // Never searched for projects: build output and tool folders.
    private static readonly string[] SkippedFolders = ["bin", "obj", "artifacts", "node_modules"];

    private ModRepo(string root, XElement about, ModConfig config)
    {
        Root = root;
        Config = config;
        PackageId = Text(about, "packageId")
            ?? throw new SubcoreException($"{AboutFile(root)} has no packageId.");
        Name = Text(about, "name") ?? PackageId;
        Version = Text(about, "modVersion");
        FolderName = config.Folder ?? PackageId;

        // Both end up in file names.
        foreach (var name in new[] { FolderName, Version }.OfType<string>())
        {
            if (string.IsNullOrWhiteSpace(name) || name.StartsWith('.') || name.AsSpan().ContainsAny('/', '\\'))
                throw new SubcoreException($"'{name}' in {root} cannot be used in a file name.");
        }
    }

    public string Root { get; }

    public string PackageId { get; }

    public string Name { get; }

    /// <summary><c>modVersion</c> from About.xml, or null.</summary>
    public string? Version { get; }

    public ModConfig Config { get; }

    /// <summary>
    /// The folder name the mod is installed under. It comes from the packageId, not from the
    /// repo folder, so every checkout of a mod deploys to the same place.
    /// </summary>
    public string FolderName { get; }

    public static bool IsRepo(string folder) => File.Exists(AboutFile(folder));

    /// <summary>Opens the mod that <paramref name="folder"/> is in, looking up from there.</summary>
    public static ModRepo Find(string folder)
    {
        for (DirectoryInfo? dir = new(folder); dir is not null; dir = dir.Parent)
        {
            if (IsRepo(dir.FullName))
                return Open(dir.FullName);
        }

        throw new SubcoreException($"{folder} is not in a mod: no About/About.xml there or in any folder above it.");
    }

    public static ModRepo Open(string root)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return new ModRepo(root, ReadXml(AboutFile(root)), ConfigFile.Load<ModConfig>(Path.Combine(root, ModConfig.FileName)));
    }

    /// <summary>
    /// What to pass to <c>dotnet</c>: the repo's solution, or every project when it has none.
    /// Empty for a mod with no C#.
    /// </summary>
    public IReadOnlyList<string> BuildTargets()
    {
        if (Config.Solution is { } chosen)
        {
            var path = Path.Combine(Root, chosen);
            return File.Exists(path)
                ? [path]
                : throw new SubcoreException($"{ModConfig.FileName} names the solution {chosen}, which does not exist in {Root}.");
        }

        foreach (var folder in new[] { Root, Path.Combine(Root, "Source") })
        {
            var solutions = Directory.Exists(folder)
                ? Directory.GetFiles(folder).Where(f => Path.GetExtension(f) is ".slnx" or ".sln").Order(StringComparer.Ordinal).ToList()
                : [];
            // A repo in the middle of moving to .slnx has both files for the same solution.
            solutions.RemoveAll(f => f.EndsWith(".sln", StringComparison.Ordinal) && solutions.Contains(f + "x"));
            if (solutions.Count == 1)
                return solutions;
            if (solutions.Count > 1)
                throw new SubcoreException(
                    $"{folder} has more than one solution ({string.Join(", ", solutions.Select(Path.GetFileName))}). " +
                    $"Set \"solution\" in {ModConfig.FileName} to the one to build.");
        }

        return Projects(Root).Order(StringComparer.Ordinal).ToList();
    }

    internal static XElement ReadXml(string path)
    {
        try
        {
            return XDocument.Load(path).Root!;
        }
        catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException)
        {
            throw new SubcoreException($"Could not read {path}: {e.Message}");
        }
    }

    private static IEnumerable<string> Projects(string folder)
    {
        return Directory.GetFiles(folder, "*.csproj").Concat(
            Directory.GetDirectories(folder)
                .Where(dir => !Path.GetFileName(dir).StartsWith('.') && !SkippedFolders.Contains(Path.GetFileName(dir)))
                .SelectMany(Projects));
    }

    private static string AboutFile(string root) => Path.Combine(root, "About", "About.xml");

    private static string? Text(XElement about, string name) =>
        about.Element(name)?.Value.Trim() is { Length: > 0 } value ? value : null;
}
