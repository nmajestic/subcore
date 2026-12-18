using System.Globalization;
using Subcore.Core.Index;

namespace Subcore.Core.Patching;

public static class HarmonyWorkflowHelpers
{
    public static int? ParseOffset(string? raw, string optionName)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        if (TryParseOptionalOffset(raw, out var value))
            return value;

        throw new SubcoreException($"Invalid {optionName} value '{raw}'. Expected a non-negative integer, 0x... hex offset, or IL_... label.");
    }

    public static bool TryParseOptionalOffset(string? raw, out int? value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = null;
            return true;
        }

        var trimmed = raw.Trim();
        if (trimmed.StartsWith("IL_", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(trimmed[3..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var ilOffset) && ilOffset >= 0)
            {
                value = ilOffset;
                return true;
            }

            value = null;
            return false;
        }

        if (trimmed.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(trimmed[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hexOffset) && hexOffset >= 0)
            {
                value = hexOffset;
                return true;
            }

            value = null;
            return false;
        }

        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var decOffset) && decOffset >= 0)
        {
            value = decOffset;
            return true;
        }

        value = null;
        return false;
    }

    public static bool TryParseIlRange(
        string? range,
        out int? startOffset,
        out int? endOffset,
        out int? startIndex,
        out int? endIndex,
        out int? csharpLine,
        out string? error)
    {
        startOffset = null;
        endOffset = null;
        startIndex = null;
        endIndex = null;
        csharpLine = null;
        error = null;

        if (string.IsNullOrWhiteSpace(range))
            return true;

        var trimmed = range.Trim();
        if (trimmed.StartsWith("line:", StringComparison.OrdinalIgnoreCase))
        {
            if (int.TryParse(trimmed[5..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var line) && line > 0)
            {
                csharpLine = line;
                return true;
            }

            error = $"Invalid line range '{range}'. Expected 'line:N'.";
            return false;
        }

        if (trimmed.StartsWith("idx:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = trimmed[4..].Split(':');
            if (parts.Length == 2
                && TryParseOptionalInt(parts[0], out startIndex)
                && TryParseOptionalInt(parts[1], out endIndex))
            {
                return true;
            }

            error = $"Invalid index range '{range}'. Expected 'idx:start:end'.";
            return false;
        }

        if (trimmed.Contains(':', StringComparison.Ordinal))
        {
            var parts = trimmed.Split(':');
            if (parts.Length == 2
                && TryParseOptionalOffset(parts[0], out startOffset)
                && TryParseOptionalOffset(parts[1], out endOffset))
            {
                return true;
            }

            error = $"Invalid offset range '{range}'. Expected 'start:end'.";
            return false;
        }

        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var plainLine) && plainLine > 0)
        {
            csharpLine = plainLine;
            return true;
        }

        error = $"Invalid range '{range}'. Expected 'line:N', 'N', 'start:end', or 'idx:start:end'.";
        return false;
    }

    public static (string TypeFullName, string MethodName) SplitTranspilerSpec(string spec)
    {
        var trimmed = spec.Trim();
        var lastDot = trimmed.LastIndexOf('.');
        return lastDot > 0 && lastDot < trimmed.Length - 1
            ? (trimmed[..lastDot], trimmed[(lastDot + 1)..])
            : (trimmed, "Transpiler");
    }

    public static bool MatchesTypeAndMethod(DiscoveredHarmonyPatch patch, string typeFullName, string methodName)
    {
        var typeMatches = patch.PatchClassFullName.Equals(typeFullName, StringComparison.Ordinal)
            || patch.PatchClassFullName.EndsWith("." + typeFullName, StringComparison.Ordinal);
        return typeMatches && patch.PatchMethodName.Equals(methodName, StringComparison.Ordinal);
    }

    public static bool IsDirectDll(string? mod, out string fullPath)
    {
        if (!string.IsNullOrWhiteSpace(mod))
        {
            var trimmed = mod.Trim();
            if (trimmed.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && File.Exists(trimmed))
            {
                fullPath = Path.GetFullPath(trimmed);
                return true;
            }
        }

        fullPath = string.Empty;
        return false;
    }

    public static string? FindAssemblyContainingType(
        IReadOnlyList<string> assemblyPaths,
        string typeFullName,
        AssemblyRedirects redirects,
        string[]? searchDirs = null,
        string? modLabel = null)
    {
        foreach (var path in assemblyPaths)
        {
            var scan = HarmonyPatchReader.ReadAssembly(path, modLabel, redirects, searchDirs);
            if (scan.Patches.Any(p =>
                    p.PatchClassFullName.Equals(typeFullName, StringComparison.Ordinal) ||
                    p.PatchClassFullName.EndsWith("." + typeFullName, StringComparison.Ordinal)))
            {
                return path;
            }
        }

        return null;
    }

    private static bool TryParseOptionalInt(string raw, out int? value)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            value = null;
            return true;
        }

        if (int.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) && parsed >= 0)
        {
            value = parsed;
            return true;
        }

        value = null;
        return false;
    }
}
