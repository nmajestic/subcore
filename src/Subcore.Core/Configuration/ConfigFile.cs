using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Subcore.Core.Configuration;

internal interface IValidatableConfig
{
    void Validate(string? path = null);
}

internal static class ConfigFile
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly JsonSerializerOptions WriteJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static T LoadUnvalidated<T>(string path) where T : new()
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

    public static T Load<T>(string path) where T : new()
    {
        var loaded = LoadUnvalidated<T>(path);
        if (loaded is IValidatableConfig validatable)
            validatable.Validate(path);

        return loaded;
    }

    public static void Save<T>(string path, T value)
    {
        if (value is IValidatableConfig validatable)
            validatable.Validate(path);

        AtomicFile.WriteText(path, JsonSerializer.Serialize(value, WriteJson) + "\n");
    }
}
