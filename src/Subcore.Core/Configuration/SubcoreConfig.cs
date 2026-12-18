using Subcore.Core.Launch;

namespace Subcore.Core.Configuration;

public sealed record SubcoreConfig : IValidatableConfig
{
    public string? ProjectsDir { get; init; }

    public string? GameDir { get; init; }

    public string? ModsDir { get; init; }

    public IReadOnlyList<string> IgnoreProjects { get; init => field = value ?? field; } = [];

    public IReadOnlyDictionary<string, ProfileConfig> Profiles { get; init => field = value ?? field; } = new Dictionary<string, ProfileConfig>();

    public string? McpCommand { get; init; }

    public HostOverridesConfig? Hosts { get; init; }

    public string? DocsSitePath { get; init; }

    public ModelsConfig? Models { get; init; }

    public void Validate(string? path = null) => ModelRoutingValidator.ValidateGlobal(this, path);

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

    public static SubcoreConfig LoadUnvalidated(string path) => ConfigFile.LoadUnvalidated<SubcoreConfig>(path);

    public void Save(string path) => ConfigFile.Save(path, this);
}

public sealed record ProfileConfig
{
    public IReadOnlyList<string> Mods { get; init => field = value ?? field; } = [];
}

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

public sealed record HostOverride
{
    public string? Binary { get; init; }
    public string? PluginDir { get; init; }
    public string? ConfigFile { get; init; }
}
