using System.Xml;
using System.Xml.Linq;
using Subcore.Core.Game;

namespace Subcore.Core.Configuration;

public enum PathSourceKind
{
    AutoDetected,
    Environment,
    ConfigFile,
    NotSet,
}

public sealed record PathFieldDiagnostic(
    string Key,
    string Label,
    string? ConfiguredValue,
    string? ResolvedPath,
    PathSourceKind SourceKind,
    string SourceLabel,
    bool IsValid,
    string Badge,
    string? Detail,
    string? RimWorldVersion = null,
    string? SteamBuild = null,
    IReadOnlyList<string>? Warnings = null);

public sealed record InstalledModSummary(string PackageId, string Name, string FolderPath);

public static class ConfigPathDiagnostics
{
    public static IReadOnlyList<PathFieldDiagnostic> InspectPaths(HostEnvironment host, SubcoreConfig config)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(config);

        var configDir = Path.GetDirectoryName(SubcoreConfig.FilePath(host))!;
        var gameDir = InspectGameDir(host, config, configDir);
        var modsDir = InspectModsDir(host, config, configDir, gameDir);
        var projectsDir = InspectProjectsDir(host, config, configDir);
        var docsSitePath = InspectDocsSitePath(host, config, configDir);

        return [gameDir, modsDir, projectsDir, docsSitePath];
    }

    public static IReadOnlyList<InstalledModSummary> ScanInstalledMods(string? modsDir)
    {
        if (string.IsNullOrWhiteSpace(modsDir) || !Directory.Exists(modsDir))
            return [];

        string[] directories;
        try
        {
            directories = Directory.GetDirectories(modsDir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var results = new List<InstalledModSummary>();

        foreach (var root in directories)
        {
            var summary = TryReadModSummary(root);
            if (summary is not null && seen.Add(summary.PackageId))
                results.Add(summary);
        }

        results.Sort((a, b) => StringComparer.OrdinalIgnoreCase.Compare(a.PackageId, b.PackageId));
        return results;
    }

    private static PathFieldDiagnostic InspectGameDir(HostEnvironment host, SubcoreConfig config, string configDir)
    {
        string? resolvedPath;
        PathSourceKind sourceKind;
        string sourceLabel;

        if (host.Variable("SUBCORE_GAME_DIR") is { } envValue)
        {
            resolvedPath = host.FullPath(envValue, Environment.CurrentDirectory);
            sourceKind = PathSourceKind.Environment;
            sourceLabel = "env (SUBCORE_GAME_DIR)";
        }
        else if (!string.IsNullOrWhiteSpace(config.GameDir))
        {
            resolvedPath = host.FullPath(config.GameDir, configDir);
            sourceKind = PathSourceKind.ConfigFile;
            sourceLabel = "config.json";
        }
        else
        {
            try
            {
                resolvedPath = SteamLocator.FindGame(host);
                sourceKind = PathSourceKind.AutoDetected;
                sourceLabel = "auto-detected (Steam)";
            }
            catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
            {
                return new PathFieldDiagnostic(
                    Key: "game_dir",
                    Label: "Game Dir",
                    ConfiguredValue: config.GameDir,
                    ResolvedPath: null,
                    SourceKind: PathSourceKind.NotSet,
                    SourceLabel: "not set",
                    IsValid: false,
                    Badge: "missing",
                    Detail: ex.Message);
            }
        }

        if (!Directory.Exists(resolvedPath))
        {
            return new PathFieldDiagnostic(
                Key: "game_dir",
                Label: "Game Dir",
                ConfiguredValue: config.GameDir,
                ResolvedPath: resolvedPath,
                SourceKind: sourceKind,
                SourceLabel: sourceLabel,
                IsValid: false,
                Badge: "invalid",
                Detail: $"Directory does not exist: {resolvedPath}");
        }

        try
        {
            GameInstall.Validate(resolvedPath, sourceLabel);
            var install = GameInstall.Read(resolvedPath);
            var badge = install.Warnings.Count > 0
                ? $"ok ({install.Version}, {install.Warnings.Count} warn)"
                : $"ok ({install.Version})";
            var detail = install.SteamBuild is not null
                ? $"RimWorld {install.Version} (Steam build {install.SteamBuild})"
                : $"RimWorld {install.Version}";

            return new PathFieldDiagnostic(
                Key: "game_dir",
                Label: "Game Dir",
                ConfiguredValue: config.GameDir,
                ResolvedPath: resolvedPath,
                SourceKind: sourceKind,
                SourceLabel: sourceLabel,
                IsValid: true,
                Badge: badge,
                Detail: detail,
                RimWorldVersion: install.Version,
                SteamBuild: install.SteamBuild,
                Warnings: install.Warnings);
        }
        catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
        {
            return new PathFieldDiagnostic(
                Key: "game_dir",
                Label: "Game Dir",
                ConfiguredValue: config.GameDir,
                ResolvedPath: resolvedPath,
                SourceKind: sourceKind,
                SourceLabel: sourceLabel,
                IsValid: false,
                Badge: "invalid",
                Detail: ex.Message);
        }
    }

    private static PathFieldDiagnostic InspectModsDir(
        HostEnvironment host,
        SubcoreConfig config,
        string configDir,
        PathFieldDiagnostic gameDir)
    {
        if (host.Variable("SUBCORE_MODS_DIR") is { } envValue)
        {
            var resolved = host.FullPath(envValue, Environment.CurrentDirectory);
            return ExistingOrMissing(
                key: "mods_dir",
                label: "Mods Dir",
                configuredValue: config.ModsDir,
                resolvedPath: resolved,
                sourceKind: PathSourceKind.Environment,
                sourceLabel: "env (SUBCORE_MODS_DIR)");
        }

        if (!string.IsNullOrWhiteSpace(config.ModsDir))
        {
            var resolved = host.FullPath(config.ModsDir, configDir);
            return ExistingOrMissing(
                key: "mods_dir",
                label: "Mods Dir",
                configuredValue: config.ModsDir,
                resolvedPath: resolved,
                sourceKind: PathSourceKind.ConfigFile,
                sourceLabel: "config.json");
        }

        if (gameDir.IsValid && gameDir.ResolvedPath is not null)
        {
            var resolved = Path.Combine(gameDir.ResolvedPath, "Mods");
            var exists = Directory.Exists(resolved);
            return new PathFieldDiagnostic(
                Key: "mods_dir",
                Label: "Mods Dir",
                ConfiguredValue: config.ModsDir,
                ResolvedPath: resolved,
                SourceKind: PathSourceKind.AutoDetected,
                SourceLabel: "auto-detected (game folder)",
                IsValid: true,
                Badge: exists ? "ok" : "ok (created on launch)",
                Detail: exists ? null : "Will be created by RimWorld on launch");
        }

        return new PathFieldDiagnostic(
            Key: "mods_dir",
            Label: "Mods Dir",
            ConfiguredValue: config.ModsDir,
            ResolvedPath: null,
            SourceKind: PathSourceKind.NotSet,
            SourceLabel: "not set",
            IsValid: false,
            Badge: "missing",
            Detail: "Requires a valid Game Dir to auto-detect.");
    }

    private static PathFieldDiagnostic InspectProjectsDir(HostEnvironment host, SubcoreConfig config, string configDir)
    {
        string resolved;
        PathSourceKind sourceKind;
        string sourceLabel;

        if (host.Variable("SUBCORE_PROJECTS_DIR") is { } envValue)
        {
            resolved = host.FullPath(envValue, Environment.CurrentDirectory);
            sourceKind = PathSourceKind.Environment;
            sourceLabel = "env (SUBCORE_PROJECTS_DIR)";
        }
        else if (!string.IsNullOrWhiteSpace(config.ProjectsDir))
        {
            resolved = host.FullPath(config.ProjectsDir, configDir);
            sourceKind = PathSourceKind.ConfigFile;
            sourceLabel = "config.json";
        }
        else
        {
            resolved = Path.Combine(host.Home, "Projects");
            sourceKind = PathSourceKind.AutoDetected;
            sourceLabel = "auto-detected (default)";
        }

        return ExistingOrMissing(
            key: "projects_dir",
            label: "Projects Dir",
            configuredValue: config.ProjectsDir,
            resolvedPath: resolved,
            sourceKind: sourceKind,
            sourceLabel: sourceLabel);
    }

    private static PathFieldDiagnostic InspectDocsSitePath(HostEnvironment host, SubcoreConfig config, string configDir)
    {
        if (string.IsNullOrWhiteSpace(config.DocsSitePath))
        {
            return new PathFieldDiagnostic(
                Key: "docs_site_path",
                Label: "Docs Site Path",
                ConfiguredValue: config.DocsSitePath,
                ResolvedPath: null,
                SourceKind: PathSourceKind.NotSet,
                SourceLabel: "not set (optional)",
                IsValid: true,
                Badge: "optional",
                Detail: null);
        }

        var resolved = host.FullPath(config.DocsSitePath, configDir);
        return ExistingOrMissing(
            key: "docs_site_path",
            label: "Docs Site Path",
            configuredValue: config.DocsSitePath,
            resolvedPath: resolved,
            sourceKind: PathSourceKind.ConfigFile,
            sourceLabel: "config.json");
    }

    private static PathFieldDiagnostic ExistingOrMissing(
        string key,
        string label,
        string? configuredValue,
        string resolvedPath,
        PathSourceKind sourceKind,
        string sourceLabel)
    {
        var exists = Directory.Exists(resolvedPath);
        return new PathFieldDiagnostic(
            Key: key,
            Label: label,
            ConfiguredValue: configuredValue,
            ResolvedPath: resolvedPath,
            SourceKind: sourceKind,
            SourceLabel: sourceLabel,
            IsValid: exists,
            Badge: exists ? "ok" : "missing",
            Detail: exists ? null : $"Directory does not exist: {resolvedPath}");
    }

    private static InstalledModSummary? TryReadModSummary(string root)
    {
        var aboutFile = FindAboutFile(root);
        if (aboutFile is null)
            return null;

        try
        {
            var about = XDocument.Load(aboutFile).Root;
            if (about is null)
                return null;

            var packageId = about.Element("packageId")?.Value.Trim().ToLowerInvariant();
            if (string.IsNullOrWhiteSpace(packageId))
                return null;

            var name = about.Element("name")?.Value.Trim();
            if (string.IsNullOrWhiteSpace(name))
                name = Path.GetFileName(root);

            return new InstalledModSummary(packageId, name, root);
        }
        catch (Exception ex) when (ex is XmlException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static string? FindAboutFile(string root)
    {
        var aboutDir = Path.Combine(root, "About");
        if (!Directory.Exists(aboutDir))
            return null;

        try
        {
            return Directory.GetFiles(aboutDir)
                .FirstOrDefault(f => Path.GetFileName(f).Equals("About.xml", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
