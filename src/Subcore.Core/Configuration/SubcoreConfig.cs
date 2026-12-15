using Subcore.Core.Launch;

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
    public IReadOnlyList<string> IgnoreProjects { get; init => field = value ?? field; } = [];

    /// <summary>Test setups by name. Each one runs in a <see cref="TestProfile"/> of its own.</summary>
    public IReadOnlyDictionary<string, ProfileConfig> Profiles { get; init => field = value ?? field; } = new Dictionary<string, ProfileConfig>();

    /// <summary>Explicit executable path for <c>subcore-mcp</c>, overriding auto-resolution.</summary>
    public string? McpCommand { get; init; }

    /// <summary>Per-host path overrides for <c>subcore install</c> and <c>subcore doctor</c>.</summary>
    public HostOverridesConfig? Hosts { get; init; }

    /// <summary>Path to the local documentation site repository or folder.</summary>
    public string? DocsSitePath { get; init; }

    /// <summary>
    /// The setup with this name. An unknown name is an error, so a typo cannot silently run without
    /// the extra mods. Only the default profile works without being in the file.
    /// </summary>
    public ProfileConfig Profile(string name)
    {
        if (Profiles.TryGetValue(name, out var profile))
            return profile ?? new ProfileConfig();
        return name == TestProfile.DefaultName
            ? new ProfileConfig()
            : throw new SubcoreException(
                $"There is no profile '{name}' in the config file. Add it under \"profiles\", or use one of: {string.Join(", ", Profiles.Keys.Append(TestProfile.DefaultName).Distinct())}.");
    }

    public static string FilePath(HostEnvironment host) => Path.Combine(host.SubcoreConfigDir, "config.json");

    public static SubcoreConfig Load(string path) => ConfigFile.Load<SubcoreConfig>(path);

    public void Save(string path) => ConfigFile.Save(path, this);
}

/// <summary>A named test setup.</summary>
public sealed record ProfileConfig
{
    /// <summary>Package ids of mods to load on top of the one under test.</summary>
    public IReadOnlyList<string> Mods { get; init => field = value ?? field; } = [];
}

/// <summary>Per-host path overrides in <c>config.json</c>.</summary>
public sealed record HostOverridesConfig
{
    public HostOverride? ClaudeCode { get; init; }
    public HostOverride? ClaudeDesktop { get; init; }
    public HostOverride? AntigravityApp { get; init; }
    public HostOverride? AntigravityCli { get; init; }
    public HostOverride? CodexCli { get; init; }
    public HostOverride? Cursor { get; init; }
    public HostOverride? OpenCode { get; init; }
    public HostOverride? VsCode { get; init; }
    public HostOverride? T3Code { get; init; }
}

/// <summary>Explicit binary, plugin directory, or config file override for one host.</summary>
public sealed record HostOverride
{
    public string? Binary { get; init; }
    public string? PluginDir { get; init; }
    public string? ConfigFile { get; init; }
}
