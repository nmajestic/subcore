using System.Reflection.Metadata.Ecma335;
using ICSharpCode.Decompiler.TypeSystem;
using Microsoft.Data.Sqlite;

namespace Subcore.Core.Patching;

internal static class HarmonySymbolHelpers
{
    internal sealed record TypeRowInfo(string Id, string Assembly, string FullName);

    internal sealed record MemberRowInfo(string Id, string Assembly, string Kind, string Name, string Signature, int MetadataToken);

    internal static List<string> BuildSearchDirs(string? gameDir, Dictionary<string, string> assemblyPathsByName)
    {
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(gameDir) && Directory.Exists(gameDir))
            dirs.Add(Path.GetFullPath(gameDir));

        foreach (var path in assemblyPathsByName.Values)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(dir) && !dirs.Contains(dir, StringComparer.OrdinalIgnoreCase))
                dirs.Add(dir);
        }

        return dirs;
    }

    internal static Dictionary<string, string> LoadAssemblyPaths(SqliteConnection conn)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name, path FROM assemblies;";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
            map[reader.GetString(0)] = reader.GetString(1);

        return map;
    }

    internal static string QualifyTargetSignature(string typeFullName, string signature) =>
        string.IsNullOrWhiteSpace(typeFullName) || signature.StartsWith(typeFullName + ".", StringComparison.Ordinal)
            ? signature
            : $"{typeFullName}.{signature}";

    internal static TypeRowInfo? ResolveType(SqliteConnection conn, string rawFullName)
    {
        var trimmed = rawFullName.Trim();
        var normalizedDot = trimmed.Replace('+', '.').Replace('/', '.');
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, assembly, full_name
            FROM types
            WHERE full_name = $exact OR full_name = $dot
            ORDER BY CASE WHEN assembly = 'Assembly-CSharp' THEN 0 ELSE 1 END, id
            LIMIT 1;
            """;
        cmd.Parameters.AddWithValue("$exact", trimmed);
        cmd.Parameters.AddWithValue("$dot", normalizedDot);

        using var reader = cmd.ExecuteReader();
        return reader.Read() ? new TypeRowInfo(reader.GetString(0), reader.GetString(1), reader.GetString(2)) : null;
    }

    internal static string? ResolveTargetMemberName(DiscoveredHarmonyPatch patch) =>
        patch.TargetMethodKind switch
        {
            HarmonyMethodKind.Getter => patch.TargetMethodName is not null ? "get_" + patch.TargetMethodName : null,
            HarmonyMethodKind.Setter => patch.TargetMethodName is not null ? "set_" + patch.TargetMethodName : null,
            HarmonyMethodKind.Constructor => ".ctor",
            HarmonyMethodKind.StaticConstructor => ".cctor",
            _ => patch.TargetMethodName
        };

    internal static List<MemberRowInfo> QueryCandidateMembers(
        SqliteConnection conn,
        string typeId,
        string memberName,
        HarmonyMethodKind methodKind)
    {
        var results = new List<MemberRowInfo>();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, assembly, kind, name, signature, metadata_token
            FROM members
            WHERE type_id = $typeId
              AND name = $name
              AND ($isCtor = 1 OR kind = 'method');
            """;
        cmd.Parameters.AddWithValue("$typeId", typeId);
        cmd.Parameters.AddWithValue("$name", memberName);
        cmd.Parameters.AddWithValue("$isCtor", methodKind is HarmonyMethodKind.Constructor or HarmonyMethodKind.StaticConstructor ? 1 : 0);

        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            results.Add(new MemberRowInfo(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetInt32(5)));
        }

        return results;
    }

    internal static IMethod? TryResolveMethod(DecompilerTypeSystem ts, int metadataToken)
    {
        try
        {
            var handle = MetadataTokens.MethodDefinitionHandle(metadataToken);
            return ts.MainModule.ResolveEntity(handle) as IMethod;
        }
        catch (Exception ex) when (ex is ArgumentOutOfRangeException or BadImageFormatException or InvalidOperationException)
        {
            return null;
        }
    }

    internal static bool MatchesArgumentTypes(IMethod method, IReadOnlyList<string> expectedArgs)
    {
        if (method.Parameters.Count != expectedArgs.Count)
            return false;

        for (var i = 0; i < expectedArgs.Count; i++)
        {
            var actual = NormalizeTypeName(HarmonyPatchReader.FormatTypeName(method.Parameters[i].Type));
            var expected = NormalizeTypeName(expectedArgs[i]);
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
                return false;
        }

        return true;
    }

    internal static string NormalizeTypeName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var s = raw.Trim().Replace('+', '.').Replace('/', '.').Replace('@', '&');
        if (s.StartsWith("global::", StringComparison.Ordinal))
            s = s[8..];

        var suffix = string.Empty;
        while (s.EndsWith('&') || s.EndsWith('*') || s.EndsWith("[]", StringComparison.Ordinal))
        {
            if (s.EndsWith("[]", StringComparison.Ordinal))
            {
                suffix = "[]" + suffix;
                s = s[..^2];
            }
            else
            {
                suffix = s[^1] + suffix;
                s = s[..^1];
            }
        }

        if (s.EndsWith('?') && !s.Contains('<'))
            s = $"System.Nullable<{NormalizeTypeName(s[..^1])}>";

        var ltIdx = s.IndexOf('<');
        if (ltIdx > 0 && s.EndsWith('>'))
        {
            var outer = s[..ltIdx];
            var inner = s[(ltIdx + 1)..^1];
            var parts = SplitTopLevelGenericArgs(inner).Select(NormalizeTypeName);
            return $"{MapBuiltinAlias(outer)}<{string.Join(", ", parts)}>{suffix}";
        }

        return MapBuiltinAlias(s) + suffix;
    }

    private static string MapBuiltinAlias(string s) =>
        s switch
        {
            "int" => "System.Int32",
            "uint" => "System.UInt32",
            "long" => "System.Int64",
            "ulong" => "System.UInt64",
            "short" => "System.Int16",
            "ushort" => "System.UInt16",
            "byte" => "System.Byte",
            "sbyte" => "System.SByte",
            "bool" => "System.Boolean",
            "float" => "System.Single",
            "double" => "System.Double",
            "decimal" => "System.Decimal",
            "char" => "System.Char",
            "string" => "System.String",
            "object" => "System.Object",
            "void" => "System.Void",
            _ => s
        };

    private static IEnumerable<string> SplitTopLevelGenericArgs(string inner)
    {
        var depth = 0;
        var start = 0;
        for (var i = 0; i < inner.Length; i++)
        {
            var c = inner[i];
            if (c == '<')
                depth++;
            else if (c == '>')
                depth--;
            else if (c == ',' && depth == 0)
            {
                yield return inner[start..i].Trim();
                start = i + 1;
            }
        }

        if (start <= inner.Length)
            yield return inner[start..].Trim();
    }
}
