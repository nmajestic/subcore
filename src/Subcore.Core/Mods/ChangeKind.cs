namespace Subcore.Core.Mods;

/// <summary>What a changed file asks for. The order matters: a batch does the most that any of its files needs.</summary>
public enum ChangeKind
{
    None,
    Redeploy,
    Rebuild,
}

/// <summary>Decides what a change to one file of a mod repo asks for.</summary>
public static class ModChange
{
    private static readonly string[] BuildNames =
        [".editorconfig", ".globalconfig", "global.json", "nuget.config", "packages.lock.json", ModConfig.FileName];

    private static readonly string[] BuildSuffixes = [".cs", ".csproj", ".props", ".targets", ".sln", ".slnx", ".resx"];

    // Files in a project folder that a build or an editor writes. Counting them would let a build start the next one.
    private static readonly string[] IgnoredSuffixes =
        [".dll", ".exe", ".pdb", ".log", ".binlog", ".trx", ".user", ".md", ".tmp", ".bak", ".orig", "~"];

    /// <param name="path">Relative to the mod root, with <c>/</c> separators.</param>
    /// <param name="inProject">Whether the file is in a C# project's folder, where a build can embed any file.</param>
    /// <param name="ships">Whether <see cref="PlayerFiles"/> lists the file.</param>
    /// <remarks>
    /// Test projects count like any other. The solution builds them too, so a mistake in one stops
    /// deploys, and the change that fixes it has to start one.
    /// </remarks>
    public static ChangeKind KindOf(string path, bool inProject, bool ships)
    {
        var name = Path.GetFileName(path);
        if (BuildNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            return ChangeKind.Rebuild;

        // Editors keep swap and lock files under names that start with a dot.
        if (!name.StartsWith('.') && (HasSuffix(name, BuildSuffixes) || (inProject && !HasSuffix(name, IgnoredSuffixes))))
            return ChangeKind.Rebuild;

        // These two decide what ships, so they count even while they are too broken to list anything.
        var decidesWhatShips = path == "About/About.xml" || path.Equals(LoadFolders.FileName, StringComparison.OrdinalIgnoreCase);
        return ships || decidesWhatShips ? ChangeKind.Redeploy : ChangeKind.None;
    }

    private static bool HasSuffix(string name, string[] suffixes) =>
        suffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
}
