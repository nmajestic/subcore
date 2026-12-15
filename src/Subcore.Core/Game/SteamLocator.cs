using Subcore.Core.Configuration;

namespace Subcore.Core.Game;

/// <summary>
/// Finds RimWorld through a native Steam install. The rules are in docs/findings/v0.1.0.md,
/// under "Game install".
/// </summary>
public static class SteamLocator
{
    public const string RimWorldAppId = "294100";

    private const string Help = "Pass --game-dir, set SUBCORE_GAME_DIR, or set game_dir in the config file.";

    public static IReadOnlyList<string> SteamRootCandidates(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);

        if (!host.IsWindows)
        {
            return
            [
                Path.Combine(host.Home, ".local", "share", "Steam"),
                Path.Combine(host.Home, ".steam", "steam"),
                Path.Combine(host.Home, ".steam", "root"),
            ];
        }

        var pf86 = host.Variable("ProgramFiles(x86)");
        var pf = host.Variable("ProgramFiles");
        List<string> candidates =
        [
            pf86 is not null ? Path.Combine(pf86, "Steam") : @"C:\Program Files (x86)\Steam",
            pf is not null ? Path.Combine(pf, "Steam") : @"C:\Program Files\Steam",
        ];

        return candidates.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Parses a <c>libraryfolders.vdf</c> payload and returns every library path that lists RimWorld.</summary>
    public static IReadOnlyList<string> ParseLibrariesWithRimWorld(string vdfText) =>
        (KeyValues.Parse(vdfText).Block("libraryfolders")?.Blocks ?? [])
            .Where(library => library.Block("apps")?.Value(RimWorldAppId) is not null)
            .Select(library => library.Value("path"))
            .OfType<string>()
            .ToList();

    public static string FindGame(HostEnvironment host)
    {
        var comparer = host.IsWindows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var roots = SteamRootCandidates(host)
            .Where(Directory.Exists)
            .Select(RealPath)
            .Distinct(comparer)
            .ToList();

        // Steam can leave a stale entry behind when a library moves, so an entry only counts
        // when the app manifest is there too.
        var manifest = roots
            .Select(root => Path.Combine(root, "steamapps", "libraryfolders.vdf"))
            .Where(File.Exists)
            .SelectMany(LibrariesWithRimWorld)
            .Select(ManifestPath)
            .FirstOrDefault(File.Exists);

        if (manifest is null)
        {
            if (!host.IsWindows)
            {
                var flatpak = Path.Combine(host.Home, ".var/app/com.valvesoftware.Steam/.local/share/Steam");
                if (Directory.Exists(flatpak))
                    throw new SubcoreException($"RimWorld not found in a native Steam install. Flatpak Steam is not supported. {Help}");
            }

            throw new SubcoreException(roots.Count == 0
                ? host.IsWindows
                    ? $"RimWorld not found: no Steam install under {string.Join(" or ", SteamRootCandidates(host))}. {Help}"
                    : $"RimWorld not found: no Steam install under {host.Home}. {Help}"
                : $"RimWorld not found in any Steam library (looked in {string.Join(", ", roots)}). {Help}");
        }

        var installDir = Read(manifest).Block("AppState")?.Value("installdir")
            ?? throw new SubcoreException($"{manifest} does not name an install folder. {Help}");
        var game = Path.Combine(Path.GetDirectoryName(manifest)!, "common", installDir);
        GameInstall.Validate(game, "Steam");
        return game;
    }

    /// <summary>Steam's app manifest for a game folder, or null when the game is not in a Steam library.</summary>
    public static KeyValues? ManifestFor(string gameDir)
    {
        var trimmed = Path.TrimEndingDirectorySeparator(gameDir);
        var path = ManifestPath(LibraryOf(trimmed));
        if (!File.Exists(path))
            return null;

        var app = Read(path).Block("AppState");
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return string.Equals(app?.Value("installdir"), Path.GetFileName(trimmed), comparison) ? app : null;
    }

    /// <summary>
    /// The folders of the Workshop mods Steam has installed for a game folder. Folders Steam no
    /// longer lists are left out: they stay behind after unsubscribing, and the game skips them.
    /// </summary>
    public static IReadOnlyList<string> WorkshopMods(string gameDir)
    {
        var workshop = Path.Combine(LibraryOf(gameDir), "steamapps", "workshop");
        var list = Path.Combine(workshop, $"appworkshop_{RimWorldAppId}.acf");
        var content = Path.Combine(workshop, "content", RimWorldAppId);
        if (!File.Exists(list) || !Directory.Exists(content))
            return [];

        var installed = Read(list).Block("AppWorkshop")?.Block("WorkshopItemsInstalled");
        return Directory.GetDirectories(content)
            .Where(folder => installed?.Block(Path.GetFileName(folder)) is not null)
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    private static IEnumerable<string> LibrariesWithRimWorld(string libraryFolders)
    {
        return (Read(libraryFolders).Block("libraryfolders")?.Blocks ?? [])
            .Where(library => library.Block("apps")?.Value(RimWorldAppId) is not null)
            .Select(library => library.Value("path"))
            .OfType<string>();
    }

    // <library>/steamapps/common/<installdir>
    private static string LibraryOf(string gameDir) => Path.GetFullPath(Path.Combine(gameDir, "..", "..", ".."));

    private static string ManifestPath(string library) =>
        Path.Combine(library, "steamapps", $"appmanifest_{RimWorldAppId}.acf");

    private static KeyValues Read(string path)
    {
        try
        {
            return KeyValues.Parse(File.ReadAllText(path));
        }
        catch (FormatException e)
        {
            throw new SubcoreException($"Could not read the Steam file {path}: {e.Message} {Help}");
        }
    }

    private static string RealPath(string folder) =>
        new DirectoryInfo(folder).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? folder;
}
