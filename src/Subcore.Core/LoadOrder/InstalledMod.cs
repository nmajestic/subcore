namespace Subcore.Core.LoadOrder;

public enum ModSource
{
    Core,
    Dlc,
    Local,
    Workshop,
}

/// <param name="PackageId">Lowercase. Two copies of one mod share it.</param>
/// <param name="ActiveId">
/// What <c>ModsConfig.xml</c> calls the mod: the packageId, plus <c>_steam</c> for a Workshop
/// mod when a local mod has the same packageId.
/// </param>
public sealed record InstalledMod(string PackageId, string ActiveId, string Name, string Root, ModSource Source, ModRules Rules)
{
    public bool IsOfficial => Source is ModSource.Core or ModSource.Dlc;
}
