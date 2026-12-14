using System.ComponentModel;
using ModelContextProtocol.Server;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.Launch;

namespace Subcore.Mcp.Tools;

[McpServerToolType]
public sealed class ConfigTool(HostEnvironment host)
{
    [McpServerTool(Name = "subcore_config", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false)]
    [Description("Read or update Subcore paths and test profiles in config.json.")]
    public string Config(
        [Description("Action: get or set (default: get).")] string action = "get",
        [Description("For set: RimWorld folder path, or empty string to clear.")] string? game_dir = null,
        [Description("For set: Mods folder path, or empty string to clear.")] string? mods_dir = null,
        [Description("For set: Projects folder path, or empty string to clear.")] string? projects_dir = null,
        [Description("For set: profile name to add, update, or remove.")] string? profile_name = null,
        [Description("For set: mod package ids for profile_name.")] string[]? profile_mods = null,
        [Description("For set: remove profile_name from config.")] bool remove_profile = false)
    {
        var act = action.Trim().ToLowerInvariant();
        try
        {
            return act switch
            {
                "get" => BuildResponse("get"),
                "set" => Set(game_dir, mods_dir, projects_dir, profile_name, profile_mods, remove_profile),
                _ => McpErrors.Fail(act, $"Unknown action '{action}'. Use get or set."),
            };
        }
        catch (Exception e) when (McpErrors.IsExpected(e))
        {
            return McpErrors.Fail(act, e.Message);
        }
    }

    private string Set(
        string? gameDir,
        string? modsDir,
        string? projectsDir,
        string? profileName,
        string[]? profileMods,
        bool removeProfile)
    {
        var configFile = SubcoreConfig.FilePath(host);
        var current = SubcoreConfig.Load(configFile);
        var profiles = new Dictionary<string, ProfileConfig>(current.Profiles, StringComparer.Ordinal);

        if (profileName is not null)
        {
            _ = TestProfile.Open(host, profileName);
            if (removeProfile)
                profiles.Remove(profileName);
            else
                profiles[profileName] = new ProfileConfig { Mods = profileMods ?? [] };
        }

        var updated = current with
        {
            GameDir = Override(gameDir, current.GameDir),
            ModsDir = Override(modsDir, current.ModsDir),
            ProjectsDir = Override(projectsDir, current.ProjectsDir),
            Profiles = profiles,
        };
        updated.Save(configFile);
        return BuildResponse("set");
    }

    private string BuildResponse(string actionName)
    {
        var problems = new List<string>();
        var configFile = SubcoreConfig.FilePath(host);
        var configExists = File.Exists(configFile);
        var config = Try(() => SubcoreConfig.Load(configFile)) ?? new SubcoreConfig();

        var paths = new PathResolver(host, config, new PathOverrides());
        var game = Try(paths.GameDir);
        var install = game is null ? null : Try(() => GameInstall.Read(game.Path));
        var mods = Try(paths.ModsDir);
        var projects = Try(paths.ProjectsDir);

        return McpJson.Serialize(new
        {
            Ok = problems.Count == 0,
            Action = actionName,
            Config = new { Path = configFile, Exists = configExists },
            Game = game is null ? null : new { game.Path, game.Source },
            install?.Version,
            install?.SteamBuild,
            Mods = mods is null ? null : new { mods.Path, mods.Source },
            Projects = projects is null ? null : new { projects.Path, projects.Source },
            config.Profiles,
            config.IgnoreProjects,
            Warnings = install?.Warnings ?? [],
            Problems = problems.Distinct().ToArray(),
        });

        T? Try<T>(Func<T> read)
            where T : class
        {
            try
            {
                return read();
            }
            catch (Exception e) when (McpErrors.IsExpected(e))
            {
                problems.Add(e.Message);
                return null;
            }
        }
    }

    private static string? Override(string? value, string? existing) =>
        value is null ? existing
        : string.IsNullOrWhiteSpace(value) ? null
        : value.Trim();
}
