using System.Text.Json;
using System.Text.Json.Serialization;

namespace Subcore.Core.Configuration;

/// <summary>Reads Subcore's JSON config files. Unknown keys are errors, so a typo cannot silently do nothing.</summary>
internal static class ConfigFile
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>A missing file is the same as an empty one.</summary>
    public static T Load<T>(string path) where T : new()
    {
        if (!File.Exists(path))
            return new T();

        try
        {
            return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? new T();
        }
        catch (JsonException e)
        {
            throw new SubcoreException($"The config file {path} is not valid: {e.Message}");
        }
    }
}
