namespace Subcore.Core.Logs;

internal static class ModContent
{
    // The limit keeps a link to a parent folder from going around forever.
    private static readonly EnumerationOptions Everywhere = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        MaxRecursionDepth = 12,
    };

    /// <summary>
    /// Files inside a content folder of that name, in any load folder. Those for other game versions
    /// count too: they belong to the same mod.
    /// </summary>
    public static IEnumerable<string> Files(string root, string pattern, params string[] folders) =>
        Directory.Exists(root)
            ? Directory.EnumerateFiles(root, pattern, Everywhere)
                .Where(file => Path.GetRelativePath(root, file).Split('/', '\\').SkipLast(1).Any(folders.Contains))
            : [];
}
