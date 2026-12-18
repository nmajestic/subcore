using Subcore.Core;
using Subcore.Core.Configuration;

namespace Subcore.Mcp;

internal static class McpPathValidation
{
    public static string ExpandHome(string trimmed, HostEnvironment host) =>
        trimmed == "~"
            ? host.Home
            : trimmed.StartsWith("~/", StringComparison.Ordinal)
                || (host.IsWindows && trimmed.StartsWith("~\\", StringComparison.Ordinal))
                ? Path.Combine(host.Home, trimmed[2..])
                : trimmed;

    public static void RequireAllowedPath(
        string canonicalPath,
        HostEnvironment host,
        PathResolver paths,
        string operation,
        IReadOnlyList<string> extraAllowedRoots,
        Func<IReadOnlyList<string>, string> buildErrorMessage)
    {
        var allowOutside = string.Equals(
            host.Variable("SUBCORE_ALLOW_OUTSIDE_PROJECTS")
                ?? Environment.GetEnvironmentVariable("SUBCORE_ALLOW_OUTSIDE_PROJECTS"),
            "1",
            StringComparison.Ordinal);
        if (allowOutside)
            return;

        if (extraAllowedRoots.Any(root => ProjectsBoundary.IsInsideRoot(canonicalPath, root)))
            return;

        var allowedRoots = new List<string>(extraAllowedRoots.Count + 1);
        var hasProjectsDir = false;
        try
        {
            allowedRoots.Add(paths.ProjectsDir().Path);
            hasProjectsDir = true;
        }
        catch (SubcoreException)
        {
        }

        allowedRoots.AddRange(extraAllowedRoots);

        if (hasProjectsDir)
        {
            try
            {
                ProjectsBoundary.RequireInsideProjectsRoot(
                    canonicalPath,
                    paths,
                    operation,
                    ignoreProjects: null,
                    host: host);
                return;
            }
            catch (SubcoreException)
            {
            }
        }

        throw new SubcoreException(buildErrorMessage(allowedRoots));
    }
}
