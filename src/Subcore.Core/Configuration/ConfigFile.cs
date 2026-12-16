using System.Text;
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

    private static readonly JsonDocumentOptions ReadDoc = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    public static T Load<T>(string path) where T : new()
    {
        if (!File.Exists(path))
            return new T();

        T loaded;
        try
        {
            loaded = JsonSerializer.Deserialize<T>(File.ReadAllText(path), Json) ?? new T();
        }
        catch (JsonException e)
        {
            throw new SubcoreException($"The config file {path} is not valid: {e.Message}");
        }

        if (loaded is IValidatableConfig validatable)
            validatable.Validate(path);

        return loaded;
    }

    public static ParallelConfig? LoadParallel(string path)
    {
        if (!File.Exists(path))
            return null;

        ParallelConfig? parallel;
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path), ReadDoc);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("models", out var models)
                || models.ValueKind != JsonValueKind.Object
                || !models.TryGetProperty("parallel", out var parallelElement)
                || parallelElement.ValueKind == JsonValueKind.Null)
            {
                return null;
            }

            parallel = parallelElement.Deserialize<ParallelConfig>(Json);
        }
        catch (JsonException e)
        {
            throw new SubcoreException($"The config file {path} is not valid: {e.Message}");
        }

        ParallelWork.Validate(parallel, path);
        return parallel;
    }

    public static void Save<T>(string path, T value)
    {
        if (value is IValidatableConfig validatable)
            validatable.Validate(path);

        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var tmp = $"{path}.tmp.{Guid.NewGuid():N}";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, WriteJson) + "\n", Utf8NoBom);
            File.Move(tmp, path, overwrite: true);
        }
        catch
        {
            if (File.Exists(tmp))
                File.Delete(tmp);
            throw;
        }
    }
}
