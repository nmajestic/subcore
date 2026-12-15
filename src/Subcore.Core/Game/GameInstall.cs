using System.Reflection;
using Subcore.Core.Configuration;

namespace Subcore.Core.Game;

/// <param name="Version">The game version, for example <c>1.7.5028 rev893</c>.</param>
/// <param name="SteamBuild">Steam's build id, or null when the game is not in a Steam library.</param>
/// <param name="Warnings">Problems that do not stop Subcore from using the install.</param>
public sealed record GameInstall(string Dir, string Version, string? SteamBuild, IReadOnlyList<string> Warnings)
{
    public const string LinuxExecutableName = PlatformPaths.LinuxGameExecutable;
    public const string WindowsExecutableName = PlatformPaths.WindowsGameExecutable;

    private static readonly string[] RequiredFiles = ["Version.txt", "Assembly-CSharp.dll", "Data/Core/About/About.xml"];

    /// <summary>Resolves the RimWorld executable path (<c>RimWorldWin64.exe</c> on Windows, <c>RimWorld</c> on Linux).</summary>
    public static string ExecutablePath(string gameDir, HostEnvironment? host = null) =>
        PlatformPaths.FindGameExecutable(gameDir, host);

    /// <summary>Throws unless the folder is a RimWorld 1.7 install.</summary>
    public static void Validate(string dir, string source)
    {
        var missing = RequiredFiles.Where(file => !File.Exists(Path.Combine(dir, file))).ToList();
        if (missing.Count > 0)
            throw new SubcoreException(
                $"{dir} (from {source}) is not a RimWorld 1.7 install: it has no {string.Join(", no ", missing)}.");
    }

    /// <summary>Reads the version and Steam state of a folder that passed <see cref="Validate"/>.</summary>
    public static GameInstall Read(string dir)
    {
        var warnings = new List<string>();
        var version = File.ReadAllText(Path.Combine(dir, "Version.txt")).Trim();
        var built = AssemblyGameVersion(Path.Combine(dir, "Assembly-CSharp.dll"));
        if (built != version)
            warnings.Add($"Version.txt says {version} but Assembly-CSharp.dll is {built}. The install may be half-updated.");

        var manifest = SteamLocator.ManifestFor(dir);
        if (manifest?.Value("StateFlags") is { } state and not "4")
            warnings.Add($"Steam has an update, download or validation pending for RimWorld (state {state}).");

        return new GameInstall(dir, version, manifest?.Value("buildid"), warnings);
    }

    /// <summary>The game builds its version string from its assembly version. See docs/research/eng-924-install-and-mod-layout.md.</summary>
    public static string VersionFromAssembly(Version assembly) =>
        $"{assembly.Major}.{assembly.Minor}.{assembly.Build - 4805} rev{assembly.Revision * 2 / 60}";

    private static string AssemblyGameVersion(string path)
    {
        try
        {
            return VersionFromAssembly(AssemblyName.GetAssemblyName(path).Version!);
        }
        catch (BadImageFormatException)
        {
            return "not readable";
        }
    }
}
