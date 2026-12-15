using Subcore.Core.Configuration;
using Subcore.Core.Mods;

namespace Subcore.Core.Build;

/// <summary>
/// Builds a mod against the installed game instead of reference packages. The mod's projects
/// have to support it, through these two MSBuild properties.
/// </summary>
public sealed record GameReferences(string RimWorldDir, string? HarmonyDir)
{
    private const string HarmonyPackageId = "brrainz.harmony";

    public IEnumerable<string> Properties =>
        HarmonyDir is null ? [$"-p:RimWorldDir={RimWorldDir}"] : [$"-p:RimWorldDir={RimWorldDir}", $"-p:HarmonyDir={HarmonyDir}"];

    public static GameReferences Find(PathResolver paths)
    {
        var game = paths.GameDir().Path;
        var mods = Path.Combine(game, "Mods");
        var harmony = (Directory.Exists(mods) ? Directory.GetDirectories(mods) : [])
            .Concat(Game.SteamLocator.WorkshopMods(game))
            .FirstOrDefault(mod => File.Exists(Path.Combine(mod, "1.7/Assemblies/0Harmony.dll")) && IsHarmony(mod));
        return new GameReferences(game, harmony);
    }

    private static bool IsHarmony(string folder) =>
        ModRepo.IsRepo(folder) && ModRepo.Open(folder).PackageId.Equals(HarmonyPackageId, StringComparison.OrdinalIgnoreCase);
}
