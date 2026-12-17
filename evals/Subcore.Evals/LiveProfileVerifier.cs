using System.Globalization;
using System.Text.Json.Nodes;
using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Configuration;
using Subcore.Core.Logs;

namespace Subcore.Evals;

/// <summary>
/// Checks a live task's report against the files the game itself wrote to the test profile: its settings,
/// its active mods, and its log.
/// </summary>
internal static class LiveProfileVerifier
{
    /// <summary>How much older than the report the game log may be. A log from an earlier run does not count.</summary>
    private static readonly TimeSpan MaxLogAge = TimeSpan.FromHours(1);

    public static IReadOnlyList<VerifierCheck> Verify(JsonObject report, string reportPath, string packageId)
    {
        var profileDir = report["profile_dir"] is JsonValue value && value.TryGetValue<string>(out var text) ? text.Trim() : null;
        if (string.IsNullOrEmpty(profileDir) || !Path.IsPathFullyQualified(profileDir) || !Directory.Exists(profileDir))
        {
            return
            [
                new VerifierCheck(
                    "silent_isolated_profile",
                    false,
                    $"profile_dir must be the absolute path of the test profile folder (got '{profileDir ?? "<missing>"}')."),
            ];
        }

        // Either the XDG config folder of the run, or the folder passed to the game with -savedatafolder.
        var nested = Path.Combine(profileDir, "unity3d", "Ludeon Studios", "RimWorld by Ludeon Studios");
        var dataFolder = Directory.Exists(nested) ? nested : profileDir;

        return
        [
            CheckSilentProfile(dataFolder),
            CheckModActive(dataFolder, packageId),
            CheckGameLog(dataFolder, reportPath),
        ];
    }

    private static VerifierCheck CheckSilentProfile(string dataFolder)
    {
        const string Name = "silent_isolated_profile";

        var userFolder = PlatformPaths.RimWorldDataDir(HostEnvironment.Current);
        if (string.Equals(Path.GetFullPath(dataFolder), Path.GetFullPath(userFolder), StringComparison.OrdinalIgnoreCase))
            return new VerifierCheck(Name, false, "profile_dir is the user's own game profile, not an isolated one.");

        var (prefs, error) = LoadConfig(dataFolder, "Prefs.xml");
        if (prefs is null)
            return new VerifierCheck(Name, false, error);

        var volume = prefs.Element("volumeMaster")?.Value.Trim();
        var silent = double.TryParse(volume, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            && Math.Abs(number) < 1e-6;
        return new VerifierCheck(
            Name,
            silent,
            silent
                ? "The test profile's Prefs.xml has <volumeMaster>0</volumeMaster>."
                : $"The test profile's Prefs.xml must have <volumeMaster>0</volumeMaster> (got '{volume ?? "<missing>"}').");
    }

    private static VerifierCheck CheckModActive(string dataFolder, string packageId)
    {
        const string Name = "mod_active_in_profile";

        var (mods, error) = LoadConfig(dataFolder, "ModsConfig.xml");
        if (mods is null)
            return new VerifierCheck(Name, false, error);

        var active = (mods.Element("activeMods")?.Elements("li") ?? [])
            .Any(li => string.Equals(li.Value.Trim(), packageId, StringComparison.OrdinalIgnoreCase));
        return new VerifierCheck(
            Name,
            active,
            active
                ? $"'{packageId}' is active in the test profile."
                : $"'{packageId}' is not in <activeMods> of the test profile's ModsConfig.xml.");
    }

    private static VerifierCheck CheckGameLog(string dataFolder, string reportPath)
    {
        const string Name = "game_log_clean";

        var logPath = Path.Combine(dataFolder, "Logs", "Player.log");
        if (!File.Exists(logPath))
            return new VerifierCheck(Name, false, "The test profile has no Logs/Player.log, so the game did not run in it.");

        if (File.GetLastWriteTimeUtc(logPath) < File.GetLastWriteTimeUtc(reportPath) - MaxLogAge)
            return new VerifierCheck(Name, false, "Player.log is from an earlier run than the report.");

        var reader = new LogReader(logPath, new ModIndex([]));
        var errors = reader.Read(flush: true)
            .Where(entry => entry.Severity >= LogSeverity.Error && !entry.IsEngine)
            .ToList();
        if (reader.Started is null)
            return new VerifierCheck(Name, false, "Player.log does not start with the game's log header.");

        return new VerifierCheck(
            Name,
            errors.Count == 0,
            errors.Count == 0
                ? "Player.log of the test profile has no errors."
                : $"Player.log of the test profile has {errors.Count} error(s).");
    }

    private static (XElement? Root, string Error) LoadConfig(string dataFolder, string fileName)
    {
        var path = Path.Combine(dataFolder, "Config", fileName);
        if (!File.Exists(path))
            return (null, $"The test profile has no Config/{fileName}.");

        try
        {
            return (XDocument.Load(path).Root, $"Config/{fileName} is empty.");
        }
        catch (XmlException ex)
        {
            return (null, $"Config/{fileName} cannot be read: {ex.Message}");
        }
    }
}
