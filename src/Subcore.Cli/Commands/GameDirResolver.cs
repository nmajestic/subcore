using System.CommandLine;
using Subcore.Core;
using Subcore.Core.Configuration;

namespace Subcore.Cli.Commands;

internal static class GameDirResolver
{
    public static string? TryResolve(ParseResult args, bool fallbackToOverride = true)
    {
        try
        {
            return GlobalOptions.Paths(args).GameDir().Path;
        }
        catch (SubcoreException)
        {
            return fallbackToOverride ? args.GetValue<string?>("--game-dir") : null;
        }
    }

    public static string? TryResolve(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides,
        bool fallbackToOverride = true)
    {
        try
        {
            return new PathResolver(host, config, overrides).GameDir().Path;
        }
        catch (SubcoreException)
        {
            return fallbackToOverride ? overrides.GameDir : null;
        }
    }
}
