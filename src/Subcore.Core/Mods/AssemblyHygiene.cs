using System.IO.Enumeration;

namespace Subcore.Core.Mods;

/// <summary>Finds DLLs that must not ship with a mod, or that load when they should not.</summary>
public static class AssemblyHygiene
{
    // The game, its engine, .NET itself, and Harmony, which players get from the Harmony mod.
    private static readonly string[] Forbidden =
        ["0Harmony.dll", "Assembly-CSharp.dll", "UnityStubs.dll", "Waylith*.dll", "Brutal.*.dll", "System.*.dll"];

    public static IReadOnlyList<string> Errors(IEnumerable<PlayerFile> files)
    {
        return Dlls(files)
            .Where(file => Forbidden.Any(pattern => FileSystemName.MatchesSimpleExpression(pattern, file.Name)))
            .Select(file => $"{file.Path} must not ship with a mod. Reference it without copying it to the output folder.")
            .ToList();
    }

    public static IReadOnlyList<string> Warnings(ModRepo mod, IReadOnlyList<PlayerFile> files)
    {
        var dlls = Dlls(files).ToList();
        var warnings = dlls
            .Where(file => file.Path.StartsWith("Assemblies/", StringComparison.Ordinal)
                || file.Path.StartsWith("Common/Assemblies/", StringComparison.Ordinal))
            .Select(file => $"{file.Path} loads for every game version. Build to 1.7/Assemblies instead.")
            .ToList();

        warnings.AddRange(dlls
            .Where(file => LoadedBy17(mod).Any(folder => file.Path.StartsWith(Prefix(folder) + "Assemblies/", StringComparison.Ordinal)))
            .GroupBy(file => file.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1)
            .Select(group => $"{group.Key} is in more than one load folder: {string.Join(", ", group.Select(file => file.Path))}."));

        if (dlls.Count == 0 && mod.BuildTargets().Count > 0)
            warnings.Add("The mod has C# projects but no DLL in an Assemblies folder. Check that it is built and where its output goes.");
        return warnings;
    }

    private static IEnumerable<PlayerFile> Dlls(IEnumerable<PlayerFile> files) =>
        files.Where(file => file.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));

    /// <summary>The folders RimWorld 1.7 always loads. Folders that depend on other mods are left out.</summary>
    private static List<string> LoadedBy17(ModRepo mod)
    {
        var listed = LoadFolders.Read(mod.Root).Where(folder => folder.Version == "1.7").ToList();
        return listed.Count == 0
            ? ["", "Common", "1.7"]
            : listed.Where(folder => !folder.Conditional).Select(folder => folder.Path).Distinct().ToList();
    }

    private static string Prefix(string folder) => folder == "" ? "" : folder + "/";
}
