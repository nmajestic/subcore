namespace Subcore.Core.Configuration;

/// <summary>The user config file. Every setting is optional.</summary>
public sealed record SubcoreConfig
{
    /// <summary>The folder that holds your mod repos.</summary>
    public string? ProjectsDir { get; init; }

    /// <summary>The RimWorld install folder.</summary>
    public string? GameDir { get; init; }

    /// <summary>The folder mods are deployed to.</summary>
    public string? ModsDir { get; init; }

    /// <summary>Names of folders in the projects folder that <c>deploy --all</c> leaves out.</summary>
    public IReadOnlyList<string> IgnoreProjects { get; init; } = [];

    public static string FilePath(HostEnvironment host) => Path.Combine(host.ConfigHome, "subcore", "config.json");

    public static SubcoreConfig Load(string path) => ConfigFile.Load<SubcoreConfig>(path);
}
