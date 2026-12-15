using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Subcore.Core.Scaffold;

/// <summary>Result of applying a <c>t3.json</c> preset to a repository root.</summary>
public sealed record T3PresetResult(
    string Path,
    bool Created,
    bool Updated,
    bool Changed);

/// <summary>
/// Generates and non-destructively merges an opt-in <c>t3.json</c> preset for T3 Code (v0.1.16+ schema).
/// </summary>
public static class T3PresetGenerator
{
    public const string FileName = "t3.json";
    public const string SchemaUrl = "https://t3.codes/schema/t3.json";
    public const string DefaultThreadEnvMode = "worktree";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private static readonly (string Name, string Command, string Icon)[] PresetScripts =
    [
        ("Build & Check", "subcore check", "build"),
        ("Deploy & Launch", "subcore deploy --launch", "play"),
        ("Run Scenarios", "subcore scenario run", "test"),
        ("Hot Reload", "subcore deploy --watch --hot-reload", "debug"),
    ];

    /// <summary>
    /// Validates any existing <c>t3.json</c> and computes what <see cref="Apply"/> would create or update
    /// without writing to disk.
    /// </summary>
    public static T3PresetResult ValidateOrPlan(string repoRoot, bool overwrite = false) =>
        ComputePlan(repoRoot, overwrite).Result;

    /// <summary>
    /// Creates or non-destructively merges <c>t3.json</c> in <paramref name="repoRoot"/>.
    /// When <paramref name="overwrite"/> is <c>false</c> and <c>t3.json</c> already exists,
    /// preserves all user-customized top-level properties and existing scripts by <c>name</c>,
    /// appending only missing preset scripts.
    /// </summary>
    public static T3PresetResult Apply(string repoRoot, bool overwrite = false)
    {
        var (result, content) = ComputePlan(repoRoot, overwrite);
        if (result.Changed && content is not null)
        {
            var dir = Path.GetDirectoryName(result.Path)!;
            Directory.CreateDirectory(dir);
            var tmp = Path.Combine(dir, $".{Path.GetFileName(result.Path)}.{Guid.NewGuid():N}.tmp");
            try
            {
                File.WriteAllText(tmp, content, Utf8NoBom);
                File.Move(tmp, result.Path, overwrite: true);
            }
            catch
            {
                try
                {
                    if (File.Exists(tmp))
                        File.Delete(tmp);
                }
                catch
                {
                    // Best-effort cleanup of temp file.
                }

                throw;
            }
        }

        return result;
    }

    private static (T3PresetResult Result, string? Content) ComputePlan(string repoRoot, bool overwrite)
    {
        if (string.IsNullOrWhiteSpace(repoRoot))
            throw new SubcoreException("Repository root path is required.");

        var fullRoot = Path.GetFullPath(repoRoot);
        var targetPath = Path.Combine(fullRoot, FileName);
        var exists = File.Exists(targetPath);

        if (!exists || overwrite)
        {
            var fresh = BuildPresetObject();
            var json = Serialize(fresh);
            var existingJson = exists ? NormalizeLf(File.ReadAllText(targetPath)) : null;
            var changed = !exists || !string.Equals(existingJson, json, StringComparison.Ordinal);

            return (
                new T3PresetResult(
                    Path: targetPath,
                    Created: !exists,
                    Updated: exists && changed,
                    Changed: changed),
                changed ? json : null);
        }

        var raw = File.ReadAllText(targetPath);
        JsonObject rootObj;
        try
        {
            var parsed = JsonNode.Parse(raw);
            if (parsed is not JsonObject obj)
                throw new SubcoreException($"Existing '{targetPath}' must be a JSON object.");
            rootObj = obj;
        }
        catch (JsonException ex)
        {
            throw new SubcoreException($"Existing '{targetPath}' is malformed JSON: {ex.Message}");
        }

        var modified = false;

        if (!rootObj.ContainsKey("$schema"))
        {
            rootObj["$schema"] = SchemaUrl;
            modified = true;
        }

        if (!rootObj.ContainsKey("defaultThreadEnvMode"))
        {
            rootObj["defaultThreadEnvMode"] = DefaultThreadEnvMode;
            modified = true;
        }

        JsonArray scriptsArray;
        if (rootObj.TryGetPropertyValue("scripts", out var scriptsNode))
        {
            if (scriptsNode is not JsonArray existingArray)
                throw new SubcoreException($"Existing '{targetPath}' has a non-array 'scripts' property.");
            scriptsArray = existingArray;
        }
        else
        {
            scriptsArray = [];
            rootObj["scripts"] = scriptsArray;
            modified = true;
        }

        var existingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in scriptsArray)
        {
            if (item is JsonObject scriptObj
                && scriptObj.TryGetPropertyValue("name", out var nameNode)
                && nameNode is JsonValue nameVal
                && nameVal.TryGetValue<string>(out var nameStr)
                && !string.IsNullOrWhiteSpace(nameStr))
            {
                existingNames.Add(nameStr.Trim());
            }
        }

        foreach (var (name, command, icon) in PresetScripts)
        {
            if (!existingNames.Contains(name))
            {
                scriptsArray.Add(CreateScriptObject(name, command, icon));
                existingNames.Add(name);
                modified = true;
            }
        }

        if (!modified)
        {
            return (
                new T3PresetResult(
                    Path: targetPath,
                    Created: false,
                    Updated: false,
                    Changed: false),
                null);
        }

        var mergedJson = Serialize(rootObj);

        return (
            new T3PresetResult(
                Path: targetPath,
                Created: false,
                Updated: true,
                Changed: true),
            mergedJson);
    }

    public static JsonObject BuildPresetObject()
    {
        var scripts = new JsonArray();
        foreach (var (name, command, icon) in PresetScripts)
            scripts.Add(CreateScriptObject(name, command, icon));

        return new JsonObject
        {
            ["$schema"] = SchemaUrl,
            ["defaultThreadEnvMode"] = DefaultThreadEnvMode,
            ["scripts"] = scripts,
        };
    }

    private static JsonObject CreateScriptObject(string name, string command, string icon) => new()
    {
        ["name"] = name,
        ["command"] = command,
        ["icon"] = icon,
    };

    private static string Serialize(JsonObject obj) =>
        NormalizeLf(obj.ToJsonString(WriteOptions)) + "\n";

    private static string NormalizeLf(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal);
}
