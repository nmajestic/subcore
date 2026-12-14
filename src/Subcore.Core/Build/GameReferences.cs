using Subcore.Core.Configuration;
using Subcore.Core.Mods;

namespace Subcore.Core.Build;

/// <summary>
/// Builds a mod against the installed game instead of reference packages. The mod's projects
/// have to support it, through these two MSBuild properties.
/// </summary>
/// <param name="RimWorldDir">The folder that holds <c>Assembly-CSharp.dll</c>.</param>
/// <param name="HarmonyDir">The Harmony mod's folder, or null when it is not installed.</param>
public sealed record GameReferences(string RimWorldDir, string? HarmonyDir)
{
    // The one mod Subcore names. See "Changes to the plan" in docs/findings/v0.1.0.md.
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
