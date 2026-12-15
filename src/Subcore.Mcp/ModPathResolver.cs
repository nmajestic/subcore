using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Defs;
using Subcore.Core.Mods;

namespace Subcore.Mcp;

#pragma warning disable MCP9005 // MCP roots capability is intentionally supported for clients that advertise it.
public static class ModPathResolver
{
    private static readonly TimeSpan RootsTimeout = TimeSpan.FromSeconds(2);

    public static bool IsDefaultCurrentDirectory(string? mod)
    {
        if (string.IsNullOrWhiteSpace(mod))
            return true;

        var trimmed = mod.Trim();
        return trimmed is "." or "./" or ".\\";
    }

    public static Task<ModRepo> ResolveModAsync(
        HostEnvironment host,
        McpServer? server,
        string? mod,
        CancellationToken cancellationToken = default) =>
        ResolveModAsync(host, server, mod, Environment.CurrentDirectory, cancellationToken);

    internal static async Task<ModRepo> ResolveModAsync(
        HostEnvironment host,
        McpServer? server,
        string? mod,
        string currentDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);

        if (!IsDefaultCurrentDirectory(mod))
        {
            var explicitPath = Path.GetFullPath(host.FullPath(mod!.Trim(), currentDirectory));
            return ModRepo.Find(explicitPath);
        }

        var cwd = Path.TrimEndingDirectorySeparator(Path.GetFullPath(currentDirectory));
        var cwdRepo = TryFindModRepo(cwd);
        if (cwdRepo is not null)
            return cwdRepo;

        if (server?.ClientCapabilities?.Roots is not null)
        {
            var rootsResult = await TryRequestRootsAsync(server, cancellationToken).ConfigureAwait(false);
            if (rootsResult?.Roots is { Count: > 0 } roots)
            {
                var (matchingRepos, fileRoots) = InspectClientRoots(roots);
                if (matchingRepos.Count == 1)
                    return matchingRepos[0];

                if (matchingRepos.Count > 1)
                {
                    var candidates = string.Join(", ", matchingRepos.Select(r => $"'{r.Root}'"));
                    throw new SubcoreException(
                        $"Multiple RimWorld mod repositories found in MCP client roots ({candidates}); cannot disambiguate automatically. Pass the 'mod' parameter with the absolute path to your target mod repository or worktree.");
                }

                if (fileRoots.Count > 0)
                {
                    var inspected = string.Join(", ", fileRoots.Select(p => $"'{p}'"));
                    throw new SubcoreException(
                        $"No RimWorld mod repository found at the current working directory '{cwd}' or in MCP client roots ({inspected}) (common when subcore-mcp runs under a shared workspace or MCP gateway). Pass the 'mod' parameter with the absolute path to your mod repository or worktree.");
                }
            }
        }

        throw new SubcoreException(
            $"No RimWorld mod repository found at the current working directory '{cwd}' (common when subcore-mcp runs under a shared workspace or MCP gateway). Pass the 'mod' parameter with the absolute path to your mod repository or worktree.");
    }

    public static async Task<ModRepo?> TryResolveModAsync(
        HostEnvironment host,
        McpServer? server,
        string? mod,
        CancellationToken cancellationToken = default)
    {
        if (!IsDefaultCurrentDirectory(mod))
            return await ResolveModAsync(host, server, mod, cancellationToken).ConfigureAwait(false);

        var cwd = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Environment.CurrentDirectory));
        var cwdRepo = TryFindModRepo(cwd);
        if (cwdRepo is not null)
            return cwdRepo;

        if (server?.ClientCapabilities?.Roots is null)
            return null;

        var rootsResult = await TryRequestRootsAsync(server, cancellationToken).ConfigureAwait(false);
        if (rootsResult?.Roots is not { Count: > 0 } roots)
            return null;

        var (matchingRepos, _) = InspectClientRoots(roots);
        return matchingRepos.Count == 1 ? matchingRepos[0] : null;
    }

    public static async Task<(string? PackageId, string? ModName, string? ModRoot)> ResolveTargetModAsync(
        HostEnvironment host,
        SubcoreConfig config,
        PathOverrides overrides,
        McpServer? server,
        string? mod,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentNullException.ThrowIfNull(config);
        ArgumentNullException.ThrowIfNull(overrides);

        if (!IsDefaultCurrentDirectory(mod))
            return DefQueryService.ResolveTargetMod(host, config, overrides, mod);

        var repo = await ResolveModAsync(host, server, mod, cancellationToken).ConfigureAwait(false);
        return (repo.PackageId, repo.Name, repo.Root);
    }

    internal static (List<ModRepo> MatchingRepos, List<string> FileRoots) InspectClientRoots(
        IEnumerable<Root> roots)
    {
        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var seenFileRoots = new HashSet<string>(comparer);
        var fileRoots = new List<string>();
        var seenRepoRoots = new HashSet<string>(comparer);
        var matchingRepos = new List<ModRepo>();

        foreach (var root in roots)
        {
            if (!TryConvertFileUriToPath(root.Uri, out var localPath))
                continue;

            if (seenFileRoots.Add(localPath))
                fileRoots.Add(localPath);

            if (!Directory.Exists(localPath))
                continue;

            var repo = TryFindModRepo(localPath);
            if (repo is not null && seenRepoRoots.Add(repo.Root))
                matchingRepos.Add(repo);
        }

        return (matchingRepos, fileRoots);
    }

    public static bool TryConvertFileUriToPath(string? rawUri, out string localPath)
    {
        localPath = string.Empty;
        if (string.IsNullOrWhiteSpace(rawUri))
            return false;

        if (!Uri.TryCreate(rawUri.Trim(), UriKind.Absolute, out var uri) || !uri.IsFile)
            return false;

        try
        {
            var rawLocalPath = ExtractRawFilePath(uri, OperatingSystem.IsWindows());
            if (string.IsNullOrWhiteSpace(rawLocalPath) || !Path.IsPathFullyQualified(rawLocalPath))
                return false;

            localPath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawLocalPath));
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    public static string ExtractRawFilePath(Uri uri, bool isWindows)
    {
        ArgumentNullException.ThrowIfNull(uri);

        var rawLocalPath = string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase)
            ? Uri.UnescapeDataString(uri.AbsolutePath)
            : uri.LocalPath;

        if (isWindows
            && rawLocalPath.Length >= 3
            && rawLocalPath[0] is '/' or '\\'
            && char.IsAsciiLetter(rawLocalPath[1])
            && rawLocalPath[2] == ':')
        {
            rawLocalPath = rawLocalPath[1..];
        }

        return rawLocalPath;
    }

    internal static ModRepo? TryFindModRepo(string folder)
    {
        try
        {
            return ModRepo.Find(folder);
        }
        catch (SubcoreException)
        {
            return null;
        }
    }

    private static async Task<ListRootsResult?> TryRequestRootsAsync(
        McpServer server,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(RootsTimeout);

        try
        {
            return await server.RequestRootsAsync(new ListRootsRequestParams(), timeoutCts.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is McpException or OperationCanceledException or NotSupportedException or InvalidOperationException or IOException)
        {
            return null;
        }
    }
}
#pragma warning restore MCP9005
