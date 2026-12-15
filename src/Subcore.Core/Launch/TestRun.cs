using System.Text.Json;
using Subcore.Core.Logs;

namespace Subcore.Core.Launch;

public sealed record TestRun(string Mod, IReadOnlyList<LogMod> Mods)
{
    private const string FileName = "subcore-run.json";

    public void Save(TestProfile profile)
    {
        Directory.CreateDirectory(profile.Root);
        File.WriteAllText(FilePath(profile), JsonSerializer.Serialize(this));
    }

    public static TestRun? Load(TestProfile profile)
    {
        var file = FilePath(profile);
        return File.Exists(file) ? JsonSerializer.Deserialize<TestRun>(File.ReadAllText(file)) : null;
    }

    /// <summary>Written once per run, so the newest one belongs to the last run.</summary>
    public static string FilePath(TestProfile profile) => Path.Combine(profile.Root, FileName);
}
