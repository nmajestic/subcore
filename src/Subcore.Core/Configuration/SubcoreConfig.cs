using System.Text.Json;
using System.Text.Json.Serialization;

namespace Subcore.Core.Configuration;

/// <summary>
/// The user config file. Every setting is optional. Unknown keys are errors, so a typo cannot
/// silently do nothing.
/// </summary>
public sealed record SubcoreConfig
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>The folder that holds your mod repos.</summary>
    public string? ProjectsDir { get; init; }

    /// <summary>The RimWorld install folder.</summary>
    public string? GameDir { get; init; }

    /// <summary>The folder mods are deployed to.</summary>
    public string? ModsDir { get; init; }

    public static string FilePath(HostEnvironment host) => Path.Combine(host.ConfigHome, "subcore", "config.json");

    /// <summary>Reads the config file. A missing file is the same as an empty one.</summary>
    public static SubcoreConfig Load(string path)
    {
        if (!File.Exists(path))
            return new SubcoreConfig();

        try
        {
            return JsonSerializer.Deserialize<SubcoreConfig>(File.ReadAllText(path), Json) ?? new SubcoreConfig();
        }
        catch (JsonException e)
        {
            throw new SubcoreException($"The config file {path} is not valid: {e.Message}");
        }
    }
}
