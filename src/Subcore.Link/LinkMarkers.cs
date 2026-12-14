namespace Subcore.Link;

/// <summary>
/// What Subcore and its mod in the game agree on. This file is compiled into both, because
/// neither can reference the other.
/// </summary>
public static class LinkMarkers
{
    public const string PackageId = "subcore.link";

    /// <summary>Set this to <see cref="Enabled"/> when starting the game. Without it, the mod does nothing.</summary>
    public const string EnvironmentVariable = "SUBCORE_LINK";

    public const string Enabled = "1";

    // The log messages, in the order they appear. Each one is logged once per game process.

    /// <summary>All defs are loaded, and startup is nearly done.</summary>
    public const string DefsLoaded = "[Subcore Link] defs-loaded";

    /// <summary>
    /// Followed by the package ids of the active mods in load order, lowercased and separated by
    /// commas. A Workshop copy that has a local twin ends in <c>_steam</c>, as in the game's own mod list.
    /// </summary>
    public const string ActiveMods = "[Subcore Link] active-mods=";

    /// <summary>Startup is done. The main menu is next, or the test map when the game was told to start one.</summary>
    public const string MenuReady = "[Subcore Link] menu-ready";

    /// <summary>The first map is being played. Followed by its size and the game's ticks, as in <c> size=250x250 ticks=1</c>.</summary>
    public const string MapReady = "[Subcore Link] map-ready";

    /// <summary>Path to the Unix domain socket for Subcore Link JSON-RPC communication.</summary>
    public const string SocketEnvironmentVariable = "SUBCORE_LINK_SOCKET";

    /// <summary>Current Subcore Link JSON-RPC protocol version.</summary>
    public const int ProtocolVersion = 1;

    /// <summary>Version string of the Subcore Link mod.</summary>
    public const string LinkVersion = "0.8.0-dev";
}
