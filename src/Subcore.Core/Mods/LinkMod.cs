namespace Subcore.Core.Mods;

/// <summary>
/// Subcore Link, the mod that reports from inside the games Subcore launches. This only puts its
/// files in place: whoever starts the game adds it to that run's mod list.
/// </summary>
public static class LinkMod
{
    /// <summary>The built mod that ships next to Subcore.</summary>
    public static string ShippedFolder { get; } = Path.Combine(AppContext.BaseDirectory, "link");

    /// <summary>
    /// Makes sure the mods folder has the shipped version. Returns false when it already did, and
    /// then changes nothing.
    /// </summary>
    public static bool Install(string modsDir)
    {
        if (!ModRepo.IsRepo(ShippedFolder))
            throw new SubcoreException(
                $"Subcore Link is missing from {ShippedFolder}. Install Subcore again, or build it again if you run it from source.");

        var mod = ModRepo.Open(ShippedFolder);
        return ModInstaller.Update(mod, PlayerFiles.List(mod), modsDir);
    }
}
