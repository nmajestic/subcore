using System.Text.Json;
using Subcore.Core.Logs;

namespace Subcore.Core.Launch;

/// <summary>
/// What a test game was started with. It is saved in the game's profile, so a later command knows
/// which mods were active and whose errors matter most.
/// </summary>
/// <param name="Mod">The package id of the mod under test.</param>
/// <param name="Mods">Every active mod in load order, with Core and the expansions.</param>
public sealed record TestRun(string Mod, IReadOnlyList<LogMod> Mods)
{
    private const string FileName = "subcore-run.json";

    /// <summary>Saves this as the profile's last run. Do this before the game starts.</summary>
    public void Save(TestProfile profile)
    {
        Directory.CreateDirectory(profile.Root);
        File.WriteAllText(FilePath(profile), JsonSerializer.Serialize(this));
    }

    /// <summary>The last run in this profile, or null when there was none.</summary>
    public static TestRun? Load(TestProfile profile)
    {
        var file = FilePath(profile);
        return File.Exists(file) ? JsonSerializer.Deserialize<TestRun>(File.ReadAllText(file)) : null;
    }

    /// <summary>Written once per run, so the newest one belongs to the last run.</summary>
    public static string FilePath(TestProfile profile) => Path.Combine(profile.Root, FileName);
}
