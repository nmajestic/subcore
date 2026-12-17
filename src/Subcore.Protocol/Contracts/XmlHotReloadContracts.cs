using System.Globalization;
using System.Text.Json;
using Subcore.Link;

namespace Subcore.Core.HotReload;

public sealed record XmlHotReloadResult(
    bool Ok,
    bool Reloaded,
    bool RestartRequired,
    double ElapsedSeconds,
    int TexturesReplaced,
    int NewDefsRegistered,
    IReadOnlyList<string> RestartReasons,
    IReadOnlyList<string> Errors,
    string Summary);

public sealed record XmlTextureReplacement(
    string TexPath,
    string FilePath);

public sealed record XmlHotReloadRequest(
    string? ModPackageId,
    IReadOnlyList<string> ChangedXmlFiles,
    IReadOnlyList<XmlTextureReplacement> ChangedTextures,
    bool AllowNewDefs = true);

public static class XmlHotReloadContracts
{
    public static XmlHotReloadRequest ParseRequest(JsonElement? parameters)
    {
        var modPackageId = LinkJsonParams.GetString(parameters, "mod_package_id")
            ?? LinkJsonParams.GetString(parameters, "mod_id");
        var changedXmlFiles = LinkJsonParams.ReadStringArray(parameters, "changed_xml_files", "changed_files");
        var changedTextures = ReadTextureReplacements(parameters, "changed_textures");
        var allowNewDefs = LinkJsonParams.GetBool(parameters, "allow_new_defs", defaultValue: true);

        return new XmlHotReloadRequest(modPackageId, changedXmlFiles, changedTextures, allowNewDefs);
    }

    public static XmlHotReloadResult BuildRemovedDefsRestartResponse(
        IReadOnlyList<string> removedDefNames,
        double elapsedSeconds)
    {
        var names = string.Join(", ", removedDefNames);
        var reason = $"Removed def(s): {names}";
        return new XmlHotReloadResult(
            Ok: true,
            Reloaded: false,
            RestartRequired: true,
            ElapsedSeconds: elapsedSeconds,
            TexturesReplaced: 0,
            NewDefsRegistered: 0,
            RestartReasons: [reason],
            Errors: [],
            Summary: $"Restart required: removed def(s) {names}");
    }

    public static XmlHotReloadResult BuildNewDefsRestartResponse(
        IReadOnlyList<string> newDefNames,
        bool allowNewDefs,
        double elapsedSeconds)
    {
        var names = string.Join(", ", newDefNames);
        var reason = allowNewDefs
            ? $"New def(s) require Harmony runtime mod for hot registration: {names}"
            : $"New def(s) are disallowed by allow_new_defs=false: {names}";
        return new XmlHotReloadResult(
            Ok: true,
            Reloaded: false,
            RestartRequired: true,
            ElapsedSeconds: elapsedSeconds,
            TexturesReplaced: 0,
            NewDefsRegistered: 0,
            RestartReasons: [reason],
            Errors: [],
            Summary: $"Restart required: {reason}");
    }

    public static XmlHotReloadResult BuildSuccessResponse(
        double elapsedSeconds,
        int texturesReplaced,
        int newDefsRegistered) =>
        new(
            Ok: true,
            Reloaded: true,
            RestartRequired: false,
            ElapsedSeconds: elapsedSeconds,
            TexturesReplaced: texturesReplaced,
            NewDefsRegistered: newDefsRegistered,
            RestartReasons: [],
            Errors: [],
            Summary: string.Format(
                CultureInfo.InvariantCulture,
                "XML hot reload completed in {0:F2}s ({1} texture(s) replaced, {2} new def(s) registered).",
                elapsedSeconds,
                texturesReplaced,
                newDefsRegistered));

    private static IReadOnlyList<XmlTextureReplacement> ReadTextureReplacements(JsonElement? parameters, string propertyName)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } obj
            || !obj.TryGetProperty(propertyName, out var prop)
            || prop.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var items = new List<XmlTextureReplacement>();
        foreach (var item in prop.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
                continue;

            var texPath = item.TryGetProperty("tex_path", out var tp) && tp.ValueKind == JsonValueKind.String
                ? tp.GetString()
                : null;
            var filePath = item.TryGetProperty("file_path", out var fp) && fp.ValueKind == JsonValueKind.String
                ? fp.GetString()
                : null;

            if (!string.IsNullOrWhiteSpace(texPath) && !string.IsNullOrWhiteSpace(filePath))
                items.Add(new XmlTextureReplacement(texPath.Replace('\\', '/').TrimStart('/'), filePath));
        }

        return items;
    }
}
