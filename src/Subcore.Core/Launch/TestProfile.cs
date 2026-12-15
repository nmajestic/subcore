using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Configuration;

namespace Subcore.Core.Launch;

public sealed partial class TestProfile
{
    public const string DefaultName = "default";

    private const string LockExtension = ".lock";

    private TestProfile(HostEnvironment host, string root)
    {
        Host = host;
        Root = root;
    }

    internal HostEnvironment Host { get; }

    public string Root { get; }

    public string Name => Path.GetFileName(Root);

    public string DataFolder => Path.Combine(Root, "unity3d", "Ludeon Studios", "RimWorld by Ludeon Studios");

    public string PlayerLog => Path.Combine(DataFolder, "Logs", "Player.log");

    // Next to the folder, so deleting the folder does not free a profile that is in use.
    internal string LockFile => Root + LockExtension;

    public static bool IsValidName(string? name) => !string.IsNullOrEmpty(name) && ValidName().IsMatch(name);

    /// <param name="headless">
    /// Headless runs get a folder of their own, because they empty the texture cache that runs with
    /// graphics need.
    /// </param>
    public static TestProfile Open(HostEnvironment host, string name = DefaultName, bool headless = false)
    {
        // No dots, so a name cannot leave the folder or clash with the two suffixes.
        if (!IsValidName(name))
            throw new SubcoreException(
                $"'{name}' is not a valid profile name. Use only lowercase letters, digits, '-' and '_', and start with a letter or digit.");
        return new TestProfile(host, Path.Combine(Folder(host), headless ? $"{name}.headless" : name));
    }

    public static IReadOnlyList<TestProfile> All(HostEnvironment host)
    {
        var folder = Folder(host);
        return Directory.Exists(folder)
            ? [.. Directory.GetDirectories(folder).Order(StringComparer.Ordinal).Select(root => new TestProfile(host, root))]
            : [];
    }

    public static IReadOnlyList<TestProfile> Running(HostEnvironment host)
    {
        var folder = Folder(host);
        return !Directory.Exists(folder)
            ? []
            : [.. Directory.GetFiles(folder, "*" + LockExtension)
                .Order(StringComparer.Ordinal)
                .Select(file => new TestProfile(host, file[..^LockExtension.Length]))
                .Where(profile => profile.InUse)];
    }

    /// <summary>
    /// Must run before every launch (while holding the lock), because the game replaces a mod list that fails to load.
    /// </summary>
    /// <param name="knownExpansions">Every installed DLC; the game shows a dialog for any installed DLC not listed.</param>
    public void Write(IReadOnlyList<string> activeMods, IReadOnlyList<string> knownExpansions, string gameVersion)
    {
        var config = Directory.CreateDirectory(Path.Combine(DataFolder, "Config")).FullName;
        Save(Path.Combine(config, "ModsConfig.xml"), new XElement("ModsConfigData",
            new XElement("version", gameVersion),
            new XElement("activeMods", activeMods.Select(id => new XElement("li", id))),
            new XElement("knownExpansions", knownExpansions.Select(id => new XElement("li", id)))));

        var file = Path.Combine(config, "Prefs.xml");
        var prefs = ReadPrefs(file) ?? new XElement("PrefsData");
        prefs.SetElementValue("devMode", "True");
        prefs.SetElementValue("runInBackground", "True");
        prefs.SetElementValue("volumeMaster", "0");
        Save(file, prefs);
    }

    public ProfileLock? TryLock()
    {
        Directory.CreateDirectory(Root);

        // Asking whether a profile is in use takes the lock for a moment. Try again, so that
        // does not look like a running game.
        for (var attempt = 1; ; attempt++)
        {
            var file = FileLock.OpenFile(LockFile, out var locked);
            if (locked)
            {
                if (!OperatingSystem.IsWindows() ||
                    ProfileLock.ReadPid(file) is not { } pid ||
                    !GameProcesses.IsAliveForProfile(pid, LockFile))
                {
                    return new ProfileLock(this, file);
                }
            }

            file.Dispose();
            if (attempt == 3)
                return null;
            Thread.Sleep(20);
        }
    }

    public ProfileLock LockOrThrow(string? context = null) =>
        TryLock() ?? throw new SubcoreException(FormatLockConflict(context: context));

    public string FormatLockConflict(int? holderPid = null, string? holderMod = null, string? context = null)
    {
        var pid = holderPid ?? GamePid;
        var holderParts = new List<string>();
        if (pid is { } p)
            holderParts.Add($"pid {p}");
        if (!string.IsNullOrWhiteSpace(holderMod))
            holderParts.Add($"mod '{holderMod}'");

        var holder = holderParts.Count > 0
            ? $"held by {string.Join(", ", holderParts)}"
            : "held by another concurrent launch or preparation";
        var prefix = string.IsNullOrWhiteSpace(context) ? "" : $"{context}: ";

        return $"{prefix}Profile '{Name}' ({Root}) is currently locked ({holder}). " +
               $"Wait for / serialize the concurrent launch, stop the active game (`subcore stop` or `subcore_dev(action='stop')`), " +
               $"or use a distinct '--profile <name>' only when running isolated CLI profiles in separate game runs.";
    }

    /// <summary>
    /// Whether a game is running in this profile, or about to. Stays true after a crash until the
    /// crash handler is done too.
    /// </summary>
    public bool InUse => Probe().InUse;

    public int? GamePid => Probe().Pid;

    private (bool InUse, int? Pid) Probe()
    {
        if (!File.Exists(LockFile))
            return (false, null);
        using var file = FileLock.OpenFile(LockFile, out var locked);
        if (!locked)
            return (true, ProfileLock.ReadPid(file));

        if (OperatingSystem.IsWindows() &&
            ProfileLock.ReadPid(file) is { } pid &&
            GameProcesses.IsAliveForProfile(pid, LockFile))
        {
            return (true, pid);
        }

        return (false, null);
    }

    private static string Folder(HostEnvironment host) => Path.Combine(host.SubcoreCacheDir, "profiles");

    /// <summary>Null when there are none yet, or a game that was killed left half a file.</summary>
    private static XElement? ReadPrefs(string file)
    {
        try
        {
            return File.Exists(file) ? XElement.Load(file) : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static void Save(string file, XElement root)
    {
        var settings = new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true, NewLineChars = "\n" };
        using var writer = XmlWriter.Create(file, settings);
        root.Save(writer);
    }

    [GeneratedRegex(@"\A[a-z0-9][a-z0-9_-]*\z")]
    private static partial Regex ValidName();
}
