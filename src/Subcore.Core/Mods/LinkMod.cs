namespace Subcore.Core.Mods;

public static class LinkMod
{
    public static string ShippedFolder { get; } = Path.Combine(AppContext.BaseDirectory, "link");

    public static bool Install(string modsDir)
    {
        if (!ModRepo.IsRepo(ShippedFolder))
            throw new SubcoreException(
                $"Subcore Link is missing from {ShippedFolder}. Install Subcore again, or build it again if you run it from source.");

        var mod = ModRepo.Open(ShippedFolder);
        return ModInstaller.Update(mod, PlayerFiles.List(mod), modsDir);
    }
}
