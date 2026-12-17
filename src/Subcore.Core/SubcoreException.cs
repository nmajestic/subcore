namespace Subcore.Core;

/// <summary>A problem the user can act on. Front ends show the message without a stack trace.</summary>
public class SubcoreException(string message) : Exception(message);

/// <summary>Thrown when a mod must be deployed into the game's Mods directory before launching.</summary>
public sealed class ModNotDeployedException(string packageId, string modsDir, string modRoot)
    : SubcoreException($"{packageId} is not in {modsDir}. Run `subcore deploy {modRoot}` first.")
{
    public string PackageId { get; } = packageId;

    public string ModsDir { get; } = modsDir;

    public string ModRoot { get; } = modRoot;
}
