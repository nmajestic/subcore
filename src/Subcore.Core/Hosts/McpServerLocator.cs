using Subcore.Core.Configuration;

namespace Subcore.Core.Hosts;

/// <summary>Resolves an absolute command and arguments for launching <c>subcore-mcp</c>.</summary>
public static class McpServerLocator
{
    public static McpServerCommand Resolve(
        HostEnvironment host,
        SubcoreConfig config,
        string? baseDirectory = null,
        SystemPaths? system = null)
    {
        var sys = system ?? SystemPaths.For(host);

        if (!string.IsNullOrWhiteSpace(config.McpCommand))
        {
            var configDir = Path.GetDirectoryName(SubcoreConfig.FilePath(host)) ?? host.ConfigHome;
            var abs = host.FullPath(config.McpCommand, configDir);
            return abs.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                ? new McpServerCommand(ResolveDotnet(host, sys), [abs])
                : new McpServerCommand(abs, []);
        }

        var baseDir = Path.GetFullPath(baseDirectory ?? AppContext.BaseDirectory);
        if (TryFromDirectory(baseDir, host, sys, out var fromBase))
            return fromBase;

        if (TryFromRepoBuild(baseDir, host, sys, out var fromRepo))
            return fromRepo;

        foreach (var dir in sys.PathDirs)
        {
            var candidate = PlatformPaths.FindCommand("subcore-mcp", [dir], host, path => IsExecutableFile(path, host));
            if (candidate is not null)
                return new McpServerCommand(candidate, []);
        }

        throw new SubcoreException(
            $"Could not find the Subcore MCP server (subcore-mcp). Build src/Subcore.Mcp, place {PlatformPaths.ExecutableName("subcore-mcp", host.IsWindows)} next to subcore or on PATH, or set mcp_command in {SubcoreConfig.FilePath(host)}.");
    }

    private static bool TryFromDirectory(string dir, HostEnvironment host, SystemPaths sys, out McpServerCommand command)
    {
        var exeName = PlatformPaths.ExecutableName("subcore-mcp", host.IsWindows);
        var exe = Path.Combine(dir, exeName);
        if (IsExecutableFile(exe, host))
        {
            command = new McpServerCommand(Path.GetFullPath(exe), []);
            return true;
        }

        if (host.IsWindows)
        {
            var bareExe = Path.Combine(dir, "subcore-mcp");
            if (IsExecutableFile(bareExe, host))
            {
                command = new McpServerCommand(Path.GetFullPath(bareExe), []);
                return true;
            }
        }

        var dll = Path.Combine(dir, "subcore-mcp.dll");
        if (File.Exists(dll))
        {
            command = new McpServerCommand(ResolveDotnet(host, sys), [Path.GetFullPath(dll)]);
            return true;
        }

        command = default!;
        return false;
    }

    private static bool TryFromRepoBuild(string baseDir, HostEnvironment host, SystemPaths sys, out McpServerCommand command)
    {
        // When running from src/Subcore.Cli/bin/<Config>/<Tfm>, check sibling src/Subcore.Mcp/bin/<Config>/<Tfm> first.
        var trimmed = Path.TrimEndingDirectorySeparator(baseDir);
        var tfm = Path.GetFileName(trimmed);
        var configDir = Path.GetFileName(Path.GetDirectoryName(trimmed));

        for (var dir = new DirectoryInfo(trimmed); dir is not null; dir = dir.Parent)
        {
            var mcpBin = Path.Combine(dir.FullName, "src", "Subcore.Mcp", "bin");
            if (!Directory.Exists(mcpBin))
            {
                var directBin = Path.Combine(dir.FullName, "Subcore.Mcp", "bin");
                if (Directory.Exists(directBin))
                    mcpBin = directBin;
                else
                    continue;
            }

            if (!string.IsNullOrEmpty(configDir) && !string.IsNullOrEmpty(tfm))
            {
                var matchedDir = Path.Combine(mcpBin, configDir, tfm);
                if (Directory.Exists(matchedDir) && TryFromDirectory(matchedDir, host, sys, out command))
                    return true;
            }

            foreach (var cfg in (string[])["Release", "Debug"])
            {
                var cfgPath = Path.Combine(mcpBin, cfg);
                if (!Directory.Exists(cfgPath))
                    continue;

                foreach (var tfmDir in Directory.EnumerateDirectories(cfgPath).OrderBy(d => d, StringComparer.Ordinal))
                {
                    if (TryFromDirectory(tfmDir, host, sys, out command))
                        return true;
                }
            }
        }

        command = default!;
        return false;
    }

    private static string ResolveDotnet(HostEnvironment host, SystemPaths sys)
    {
        List<string> searchDirs = [.. sys.PathDirs];
        if (host.IsWindows)
        {
            if (host.Variable("ProgramFiles") is { } pf)
                searchDirs.Add(Path.Combine(pf, "dotnet"));
            else
                searchDirs.Add(@"C:\Program Files\dotnet");
        }
        else
        {
            searchDirs.Add(sys.UsrBinDir);
            searchDirs.Add(sys.UsrLocalBinDir);
        }

        searchDirs.Add(Path.Combine(host.Home, ".dotnet"));

        var found = PlatformPaths.FindCommand("dotnet", searchDirs, host, path => IsExecutableFile(path, host));
        if (found is not null)
            return found;

        if (Environment.ProcessPath is { } proc &&
            (string.Equals(Path.GetFileName(proc), "dotnet", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(Path.GetFileName(proc), "dotnet.exe", StringComparison.OrdinalIgnoreCase)) &&
            File.Exists(proc))
        {
            return Path.GetFullPath(proc);
        }

        throw new SubcoreException("Could not find the 'dotnet' executable on PATH to run subcore-mcp.dll.");
    }

    private static bool IsExecutableFile(string path, HostEnvironment host)
    {
        if (!File.Exists(path))
            return false;
        if (host.IsWindows || OperatingSystem.IsWindows())
            return true;

        try
        {
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }
}
