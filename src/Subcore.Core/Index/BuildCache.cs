using System.Reflection;
using System.Text;
using System.Text.Json.Serialization;
using Subcore.Core.Configuration;
using Subcore.Core.Game;

namespace Subcore.Core.Index;

public static class BuildCache
{
    public static readonly IReadOnlyList<string> TargetGameAssemblies =
    [
        "Assembly-CSharp.dll",
        "UnityStubs.dll",
        "RimWorld.dll",
        "Waylith.dll",
        "RimWorldWaylith.PrepatcherCompat.dll",
        "Waylith.Injection.dll"
    ];

    public static string BuildsRoot(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return Path.Combine(host.SubcoreCacheDir, "builds");
    }

    public static string ModsSymbolsDbPath(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return Path.Combine(host.SubcoreCacheDir, "mods-symbols.db");
    }

    public static string ModsLockPath(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return Path.Combine(host.SubcoreCacheDir, "mods-index.lock");
    }

    public static string BuildKey(GameInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        var assemblyVersion = ReadAssemblyVersion(Path.Combine(install.Dir, "Assembly-CSharp.dll"));
        return BuildKey(install.Version, assemblyVersion, install.SteamBuild);
    }

    public static string BuildKey(string gameVersion, string? assemblyVersion, string? steamBuild)
    {
        var parts = new List<string>(3)
        {
            SanitizeKeyPart(string.IsNullOrWhiteSpace(gameVersion) ? "unknown" : gameVersion),
            SanitizeKeyPart(string.IsNullOrWhiteSpace(assemblyVersion) ? "unknown" : assemblyVersion)
        };

        if (!string.IsNullOrWhiteSpace(steamBuild))
            parts.Add(SanitizeKeyPart(steamBuild));

        return string.Join("__", parts);
    }

    public static string SanitizeKeyPart(string value)
    {
        if (string.IsNullOrEmpty(value))
            return "unknown";

        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            var isSafe = ch is (>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '.' or '_' or '-';
            sb.Append(isSafe ? ch : '_');
        }
        return sb.ToString();
    }

    public static BuildCachePaths ForBuild(HostEnvironment host, string buildKey)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(buildKey);
        return new BuildCachePaths(buildKey, Path.Combine(BuildsRoot(host), buildKey));
    }

    private static string ReadAssemblyVersion(string assemblyPath)
    {
        try
        {
            return AssemblyName.GetAssemblyName(assemblyPath).Version?.ToString() ?? "unknown";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or BadImageFormatException)
        {
            return "unknown";
        }
    }
}

public sealed record BuildCachePaths(string BuildKey, string Root)
{
    public string SymbolsDb => Path.Combine(Root, "symbols.db");
    public string SourceDir => Path.Combine(Root, "source");
    public string DefsSnapshotDir => Path.Combine(Root, "defs-snapshot");
    public string ManifestPath => Path.Combine(Root, "build.json");
    public string LockPath => Path.Combine(Root, "index.lock");
}

public sealed record BuildManifest(
    [property: JsonPropertyName("build_key")] string BuildKey,
    [property: JsonPropertyName("game_version")] string GameVersion,
    [property: JsonPropertyName("assembly_version")] string AssemblyVersion,
    [property: JsonPropertyName("steam_build")] string? SteamBuild,
    [property: JsonPropertyName("game_dir")] string GameDir,
    [property: JsonPropertyName("indexed_at")] DateTimeOffset IndexedAt,
    [property: JsonPropertyName("full_decompile_complete")] bool FullDecompileComplete,
    [property: JsonPropertyName("il_index_seconds")] double IlIndexSeconds,
    [property: JsonPropertyName("decompile_seconds")] double? DecompileSeconds,
    [property: JsonPropertyName("type_count")] int TypeCount,
    [property: JsonPropertyName("member_count")] int MemberCount,
    [property: JsonPropertyName("edge_count")] int EdgeCount,
    [property: JsonPropertyName("assemblies")] IReadOnlyList<string> Assemblies,
    [property: JsonPropertyName("warnings")] IReadOnlyList<string>? Warnings = null);
