using System.Reflection;
using System.Text;
using System.Text.Json.Serialization;
using Subcore.Core.Configuration;
using Subcore.Core.Game;

namespace Subcore.Core.Index;

/// <summary>
/// Paths and build-key helpers for the per-build game symbol cache and the shared mod symbol graph.
/// </summary>
public static class BuildCache
{
    /// <summary>Ordered list of managed game assemblies to index when present in the game directory.</summary>
    public static readonly IReadOnlyList<string> TargetGameAssemblies =
    [
        "Assembly-CSharp.dll",
        "UnityStubs.dll",
        "RimWorld.dll",
        "Waylith.dll",
        "RimWorldWaylith.PrepatcherCompat.dll",
        "Waylith.Injection.dll"
    ];

    /// <summary>Root folder containing per-build symbol caches.</summary>
    public static string BuildsRoot(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return Path.Combine(host.CacheHome, "subcore", "builds");
    }

    /// <summary>Path to the separate SQLite database for indexed mod assemblies.</summary>
    public static string ModsSymbolsDbPath(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return Path.Combine(host.CacheHome, "subcore", "mods-symbols.db");
    }

    /// <summary>Path to the lock file guarding writes to <c>mods-symbols.db</c>.</summary>
    public static string ModsLockPath(HostEnvironment host)
    {
        ArgumentNullException.ThrowIfNull(host);
        return Path.Combine(host.CacheHome, "subcore", "mods-index.lock");
    }

    /// <summary>Computes a deterministic, filesystem-safe cache key for a RimWorld install.</summary>
    public static string BuildKey(GameInstall install)
    {
        ArgumentNullException.ThrowIfNull(install);
        var assemblyVersion = ReadAssemblyVersion(Path.Combine(install.Dir, "Assembly-CSharp.dll"));
        return BuildKey(install.Version, assemblyVersion, install.SteamBuild);
    }

    /// <summary>Computes a deterministic, filesystem-safe cache key from build metadata.</summary>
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

    /// <summary>Replaces characters outside <c>[A-Za-z0-9._-]</c> with <c>_</c>.</summary>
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

    /// <summary>Returns the cache directory layout for <paramref name="buildKey"/>.</summary>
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

/// <summary>Per-build cache directory and file paths.</summary>
public sealed record BuildCachePaths(string BuildKey, string Root)
{
    public string SymbolsDb => Path.Combine(Root, "symbols.db");
    public string SourceDir => Path.Combine(Root, "source");
    public string DefsSnapshotDir => Path.Combine(Root, "defs-snapshot");
    public string ManifestPath => Path.Combine(Root, "build.json");
    public string LockPath => Path.Combine(Root, "index.lock");
}

/// <summary>Metadata manifest persisted as <c>build.json</c> for an indexed game build.</summary>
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
    [property: JsonPropertyName("assemblies")] IReadOnlyList<string> Assemblies);
