using System.Security.Cryptography;

namespace Subcore.Core.Mods;

/// <summary>
/// The state of every file in a mod repo that affects what gets deployed. Comparing two of them
/// finds edits, deletes and renames alike, without relying on file events to be complete.
/// </summary>
internal sealed class RepoSnapshot
{
    private static readonly string[] SkippedFolders = ["bin", "obj", "artifacts", "node_modules", "TestResults"];

    private readonly Dictionary<string, (ChangeKind Kind, string Stamp)> _files = new(StringComparer.Ordinal);

    private RepoSnapshot()
    {
    }

    public static RepoSnapshot Take(string root)
    {
        var snapshot = new RepoSnapshot();
        foreach (var file in PlayerFilesOf(root))
            snapshot.Add(file.Path, file.FullPath, inProject: false, ships: true);
        snapshot.AddFolder(root, "", inProject: false);
        return snapshot;
    }

    /// <summary>Build output and tool folders, which never hold anything to build from.</summary>
    public static bool IsSkipped(string folder) => folder.StartsWith('.') || SkippedFolders.Contains(folder);

    /// <summary>The paths that differ in <paramref name="later"/>, and the most that any of them asks for.</summary>
    public (ChangeKind Kind, IReadOnlyList<string> Paths) ChangesTo(RepoSnapshot later)
    {
        var paths = _files.Keys.Union(later._files.Keys)
            .Where(path => _files.GetValueOrDefault(path) != later._files.GetValueOrDefault(path))
            .Order(StringComparer.Ordinal)
            .ToList();
        var kind = paths
            .SelectMany(path => new[] { _files.GetValueOrDefault(path).Kind, later._files.GetValueOrDefault(path).Kind })
            .DefaultIfEmpty()
            .Max();
        return (kind, paths);
    }

    /// <summary>This snapshot, but with the <c>Assemblies</c> folders as they are in <paramref name="other"/>.</summary>
    public RepoSnapshot WithAssembliesOf(RepoSnapshot other)
    {
        var merged = new RepoSnapshot();
        foreach (var (path, file) in _files.Where(file => !IsAssembly(file.Key)).Concat(other._files.Where(file => IsAssembly(file.Key))))
            merged._files[path] = file;
        return merged;

        static bool IsAssembly(string path) => $"/{path}".Contains("/Assemblies/", StringComparison.Ordinal);
    }

    private static IReadOnlyList<PlayerFile> PlayerFilesOf(string root)
    {
        try
        {
            // Opened again each time, because the config and the load folders can change too.
            return PlayerFiles.List(ModRepo.Open(root));
        }
        catch (Exception e) when (e is SubcoreException or IOException or UnauthorizedAccessException)
        {
            // The mod cannot be deployed like this. That is a change too, so a deploy runs and reports why.
            return [];
        }
    }

    private void AddFolder(string folder, string prefix, bool inProject)
    {
        FileSystemInfo[] entries;
        try
        {
            entries = new DirectoryInfo(folder).GetFileSystemInfos();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return; // Deleted in the meantime, or not readable for a build either.
        }

        // A project in the root would make the whole mod count as its sources.
        inProject |= prefix != "" && entries.Any(entry => entry.Extension == ".csproj");
        foreach (var entry in entries)
        {
            var path = prefix + entry.Name;
            if (entry is FileInfo)
                Add(path, entry.FullName, inProject, ships: _files.ContainsKey(path));
            else if (!IsSkipped(entry.Name) && path != "docs" && entry.LinkTarget is null)
                AddFolder(entry.FullName, path + "/", inProject || path == "Source");
        }
    }

    private void Add(string path, string fullPath, bool inProject, bool ships)
    {
        var kind = ModChange.KindOf(path, inProject, ships);
        if (kind == ChangeKind.None)
            return;

        try
        {
            _files[path] = (kind, kind == ChangeKind.Rebuild ? Hash(fullPath) : Stamp(fullPath));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _files.Remove(path); // Deleted in the meantime.
        }
    }

    // By content, so a build that writes the same generated file into a project again does not start the next build.
    private static string Hash(string file)
    {
        using var stream = File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    // Textures and sounds are too big to read after every save.
    private static string Stamp(string file)
    {
        var info = new FileInfo(file);
        return $"{info.LastWriteTimeUtc.Ticks} {info.Length}";
    }
}
