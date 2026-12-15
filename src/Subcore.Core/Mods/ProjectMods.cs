namespace Subcore.Core.Mods;

public sealed record ProjectMod(string Folder, ModRepo? Mod, string? Problem);

public sealed record ProjectMods(IReadOnlyList<ProjectMod> Mods, IReadOnlyList<string> Ignored)
{
    public static ProjectMods Find(string projectsDir, IReadOnlyList<string> ignore)
    {
        var repos = Directory.GetDirectories(projectsDir).Where(ModRepo.IsRepo).Order(StringComparer.Ordinal)
            .ToLookup(folder => ignore.Contains(Path.GetFileName(folder)));
        var mods = repos[false].Select(Open).ToList();
        return new ProjectMods(
            mods.Select(mod => Clash(mod, mods) is { } problem ? new ProjectMod(mod.Folder, null, problem) : mod).ToList(),
            repos[true].Select(folder => Path.GetFileName(folder)).ToList());
    }

    private static ProjectMod Open(string folder)
    {
        try
        {
            return new ProjectMod(folder, ModRepo.Open(folder), null);
        }
        catch (Exception e) when (e is SubcoreException or IOException or UnauthorizedAccessException)
        {
            return new ProjectMod(folder, null, e.Message);
        }
    }

    private static string? Clash(ProjectMod mod, List<ProjectMod> all)
    {
        foreach (var other in all)
        {
            if (other.Folder == mod.Folder || mod.Mod is not { } a || other.Mod is not { } b)
                continue;
            var same = a.PackageId.Equals(b.PackageId, StringComparison.OrdinalIgnoreCase) ? $"packageId {a.PackageId}"
                : a.FolderName.Equals(b.FolderName, StringComparison.OrdinalIgnoreCase) ? $"deploy folder {a.FolderName}"
                : null;
            if (same is not null)
                return $"{mod.Folder} and {other.Folder} have the same {same}. Add the one to leave out to ignore_projects in the config file.";
        }

        return null;
    }
}
