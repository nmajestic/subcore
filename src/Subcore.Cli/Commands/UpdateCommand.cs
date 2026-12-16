using System.CommandLine;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Subcore.Core;
using Subcore.Core.Build;
using Subcore.Core.Configuration;
using Subcore.Core.Release;

namespace Subcore.Cli.Commands;

internal static class UpdateCommand
{
    private static readonly Option<bool> CheckOption = new("--check")
    {
        Description = "Check latest GitHub release without modifying installed binaries.",
    };

    private static readonly Option<string?> FromTarballOption = new("--from-tarball")
    {
        Description = "Apply update from a local .tar.gz or .zip release archive.",
        HelpName = "path",
    };

    private static readonly Option<string?> ChecksumOption = new("--checksum")
    {
        Description = "Expected SHA-256 hex digest for --from-tarball.",
        HelpName = "sha256",
    };

    private static readonly Option<string> RepoOption = new("--repo")
    {
        Description = "GitHub repository slug (owner/name).",
        DefaultValueFactory = _ => ReleaseUpdater.DefaultRepo,
        HelpName = "owner/name",
    };

    private static readonly Option<string?> InstallDirOption = new("--install-dir")
    {
        Description = "Override target install directory.",
        HelpName = "path",
    };

    private static readonly Option<bool> SkipHostRefreshOption = new("--skip-host-refresh")
    {
        Description = "Skip re-running host plugin/MCP refresh after update.",
    };

    public static Command Create()
    {
        var command = new Command("update", "Check for or install a new Subcore release.");
        command.Options.Add(CheckOption);
        command.Options.Add(FromTarballOption);
        command.Options.Add(ChecksumOption);
        command.Options.Add(RepoOption);
        command.Options.Add(InstallDirOption);
        command.Options.Add(SkipHostRefreshOption);
        command.SetAction(Run);
        return command;
    }

    private static int Run(ParseResult args) => RunAsync(args, CancellationToken.None).GetAwaiter().GetResult();

    private static async Task<int> RunAsync(ParseResult args, CancellationToken ct)
    {
        var reporter = Reporter.For(args);
        bool checkOnly = args.GetValue(CheckOption);
        string? fromTarball = args.GetValue(FromTarballOption);
        string? checksum = args.GetValue(ChecksumOption);
        string repo = args.GetValue(RepoOption) ?? ReleaseUpdater.DefaultRepo;
        string? installDirOverride = args.GetValue(InstallDirOption);
        bool skipHostRefresh = args.GetValue(SkipHostRefreshOption);

        if (checkOnly)
        {
            var check = await ReleaseUpdater.CheckForUpdateAsync(SubcoreVersion.Current, repo, ct: ct);
            if (!check.Ok)
                return reporter.Finish(text: null, ToCheckDetails(check), ExitCodes.Failure, check.Error);

            string checkText = check.UpdateAvailable
                ? $"Update available: {check.CurrentVersion} -> {check.LatestVersion} ({check.Release?.TagName})"
                : $"Subcore {check.CurrentVersion} is already up to date (latest: {check.LatestVersion}).";

            return reporter.Finish(checkText, ToCheckDetails(check), ExitCodes.Success);
        }

        var (installDir, binDir) = ResolveTargetDirs(HostEnvironment.Current, installDirOverride);
        BundledAssemblies.LoadAll();

        IReadOnlyList<ManualHostStep> manualSteps = [];
        Func<string, bool>? refreshHosts = skipHostRefresh
            ? null
            : newSubcore =>
            {
                var refresh = RefreshHosts(newSubcore);
                manualSteps = refresh.ManualSteps;
                return refresh.Refreshed;
            };

        if (!string.IsNullOrWhiteSpace(fromTarball))
        {
            string tarballPath = Path.GetFullPath(fromTarball);
            string expectedSha = checksum is not null
                ? checksum
                : File.Exists(tarballPath)
                    ? ComputeSha256Hex(tarballPath)
                    : string.Empty;

            var apply = await ReleaseUpdater.ApplyFromTarballAsync(
                tarballPath,
                expectedSha,
                installDir,
                binDir,
                SubcoreVersion.Current,
                newVersion: "local",
                releaseNotes: null,
                refreshHosts: refreshHosts,
                ct: ct);

            if (!apply.Ok)
                return reporter.Finish(text: null, ToApplyDetails(apply, manualSteps), ExitCodes.Failure, apply.Error);

            return reporter.Finish(FormatApplySummary(apply, manualSteps), ToApplyDetails(apply, manualSteps), ExitCodes.Success);
        }

        var latest = await ReleaseUpdater.CheckForUpdateAsync(SubcoreVersion.Current, repo, ct: ct);
        if (!latest.Ok)
            return reporter.Finish(text: null, ToCheckDetails(latest), ExitCodes.Failure, latest.Error);

        if (!latest.UpdateAvailable || latest.Release is null)
        {
            var noUpdate = new UpdateApplyResult(
                Ok: true,
                CurrentVersion: latest.CurrentVersion,
                NewVersion: latest.LatestVersion,
                Updated: false,
                InstallDir: installDir,
                ReleaseNotes: latest.Release?.ReleaseNotes,
                HostsRefreshed: false,
                RestartMcpReminder: false,
                Warnings: [],
                Error: null);

            return reporter.Finish(
                $"Subcore {latest.CurrentVersion} is already up to date.",
                ToApplyDetails(noUpdate, []),
                ExitCodes.Success);
        }

        string tempDir = Path.Combine(Path.GetTempPath(), $"subcore-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            using HttpClient http = new();
            http.DefaultRequestHeaders.UserAgent.ParseAdd("subcore");

            string assetName = ReleaseUpdater.CurrentAssetName();
            string checksumsText = await http.GetStringAsync(latest.Release.ChecksumsUrl, ct);
            string? expectedSha = ReleaseUpdater.ParseChecksumForAsset(checksumsText, assetName);
            if (string.IsNullOrEmpty(expectedSha))
            {
                return reporter.Error(
                    $"Checksum for '{assetName}' not found in '{ReleaseUpdater.ChecksumsAssetName}'.");
            }

            string archiveTempPath = Path.Combine(tempDir, assetName);
            await DownloadFileAsync(http, latest.Release.TarballUrl, archiveTempPath, ct);

            var apply = await ReleaseUpdater.ApplyFromTarballAsync(
                archiveTempPath,
                expectedSha,
                installDir,
                binDir,
                SubcoreVersion.Current,
                latest.Release.Version,
                latest.Release.ReleaseNotes,
                refreshHosts: refreshHosts,
                ct: ct);

            if (!apply.Ok)
                return reporter.Finish(text: null, ToApplyDetails(apply, manualSteps), ExitCodes.Failure, apply.Error);

            return reporter.Finish(FormatApplySummary(apply, manualSteps), ToApplyDetails(apply, manualSteps), ExitCodes.Success);
        }
        catch (HttpRequestException ex)
        {
            return reporter.Error($"Download failed: {ex.Message}");
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempDir))
                    Directory.Delete(tempDir, recursive: true);
            }
            catch
            {
            }
        }
    }

    private static (string InstallDir, string BinDir) ResolveTargetDirs(HostEnvironment host, string? installDirOverride)
    {
        if (!string.IsNullOrWhiteSpace(installDirOverride))
        {
            string full = Path.GetFullPath(installDirOverride);
            return host.IsWindows ? (full, full) : (full, Path.Combine(full, "bin"));
        }

        string installDir = ResolveInstallDir(host);
        string binDir = host.IsWindows ? installDir : Path.Combine(host.Home, ".local", "bin");
        return (installDir, binDir);
    }

    private static string ResolveInstallDir(HostEnvironment host)
    {
        if (host.Variable("SUBCORE_INSTALL_DIR") is { } envInstallDir && !string.IsNullOrWhiteSpace(envInstallDir))
            return host.FullPath(envInstallDir, Environment.CurrentDirectory);

        string? processPath = Environment.ProcessPath;
        if (!string.IsNullOrEmpty(processPath))
        {
            string resolvedProcessPath = processPath;
            try
            {
                resolvedProcessPath = File.ResolveLinkTarget(processPath, returnFinalTarget: true)?.FullName ?? processPath;
            }
            catch
            {
            }

            string? processDir = Path.GetDirectoryName(resolvedProcessPath);
            if (!string.IsNullOrEmpty(processDir))
            {
                string fullProcessDir = Path.GetFullPath(processDir);
                string normalized = Path.TrimEndingDirectorySeparator(fullProcessDir).Replace('\\', '/');
                bool isDevBuildOutput = normalized.Contains("/bin/Debug/", StringComparison.OrdinalIgnoreCase)
                    || normalized.Contains("/bin/Release/", StringComparison.OrdinalIgnoreCase);
                string mcpBinaryName = PlatformPaths.ExecutableName("subcore-mcp", host.IsWindows);
                bool hasMcpSibling = File.Exists(Path.Combine(fullProcessDir, mcpBinaryName));
                bool isKnownInstallLayout = normalized.EndsWith("/.local/share/subcore", StringComparison.Ordinal)
                    || normalized.EndsWith("/.local/lib/subcore", StringComparison.Ordinal)
                    || (host.IsWindows && normalized.EndsWith("/subcore/bin", StringComparison.OrdinalIgnoreCase))
                    || Directory.Exists(Path.Combine(fullProcessDir, "link"));

                if (!isDevBuildOutput && hasMcpSibling && isKnownInstallLayout)
                    return fullProcessDir;
            }
        }

        if (host.IsWindows)
            return Path.Combine(host.LocalAppData, "subcore", "bin");

        string dataHome = host.Variable("XDG_DATA_HOME") is { } dir && Path.IsPathRooted(dir)
            ? dir
            : Path.Combine(host.Home, ".local", "share");
        return Path.Combine(dataHome, "subcore");
    }

    /// <summary>Runs the new binary, because this process still carries the old version's skills and agents.</summary>
    private static HostRefreshResult RefreshHosts(string newSubcore) =>
        ParseHostRefresh(new ToolRunner(capture: true).Run(newSubcore, ["install", "--json"], Environment.CurrentDirectory));

    internal static HostRefreshResult ParseHostRefresh(ToolResult result)
    {
        JsonElement? root = null;
        JsonElement[]? hosts = null;
        if (!string.IsNullOrWhiteSpace(result.StandardOutput))
        {
            try
            {
                using var json = JsonDocument.Parse(result.StandardOutput);
                if (json.RootElement.ValueKind == JsonValueKind.Object)
                {
                    root = json.RootElement.Clone();
                    if (root.Value.TryGetProperty("hosts", out var list)
                        && list.ValueKind == JsonValueKind.Array)
                    {
                        hosts = [.. list.EnumerateArray()];
                    }
                }
            }
            catch (JsonException)
            {
            }
        }

        if (hosts is null)
        {
            if (result.Failed)
                throw Failure(result, root, failed: null);
            throw new SubcoreException("could not read host refresh result (run 'subcore install' to try again)");
        }

        var manualSteps = hosts
            .Where(h => Text(h, "status") == "manual")
            .Select(h => new ManualHostStep(Text(h, "id") ?? "unknown", Text(h, "detail") ?? string.Empty))
            .ToList();
        var failedHosts = hosts
            .Where(h => Text(h, "status") is not ("installed" or "up_to_date" or "skipped" or "manual"))
            .ToList();

        if (result.Failed && (manualSteps.Count == 0 || failedHosts.Count > 0))
            throw Failure(result, root, failedHosts);

        bool refreshed = hosts.Any(h => Text(h, "status") is "installed" or "up_to_date");
        return new HostRefreshResult(refreshed, manualSteps);

        static string? Text(JsonElement element, string name) =>
            element.ValueKind == JsonValueKind.Object
            && element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;

        static string TrimTrailingPeriod(string text)
        {
            string trimmed = text.Trim();
            string withoutDot = trimmed.TrimEnd('.');
            return string.IsNullOrWhiteSpace(withoutDot) ? trimmed : withoutDot;
        }

        static string FormatFailedHost(JsonElement host)
        {
            string id = Text(host, "id") ?? Text(host, "name") ?? "unknown";
            string? detail = Text(host, "detail");
            if (!string.IsNullOrWhiteSpace(detail))
                return $"{id}: {TrimTrailingPeriod(detail)}";

            string? status = Text(host, "status");
            return !string.IsNullOrWhiteSpace(status)
                ? $"{id}: {status.Trim()}"
                : $"{id}: failed";
        }

        static SubcoreException Failure(ToolResult r, JsonElement? jsonRoot, IReadOnlyList<JsonElement>? failed)
        {
            string detail;
            if (failed is { Count: > 0 })
            {
                detail = string.Join("; ", failed.Select(FormatFailedHost));
            }
            else if (jsonRoot is { } obj && Text(obj, "error") is { } error && !string.IsNullOrWhiteSpace(error))
            {
                detail = TrimTrailingPeriod(error);
            }
            else
            {
                detail = string.IsNullOrWhiteSpace(r.Output) ? $"exit code {r.ExitCode}" : r.Output;
            }

            return new SubcoreException($"{detail} (run 'subcore install' to try again)");
        }
    }

    private static string ComputeSha256Hex(string filePath)
    {
        using FileStream stream = File.OpenRead(filePath);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static async Task DownloadFileAsync(HttpClient http, string url, string destinationPath, CancellationToken ct)
    {
        using HttpResponseMessage response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await using Stream source = await response.Content.ReadAsStreamAsync(ct);
        await using FileStream destination = File.Create(destinationPath);
        await source.CopyToAsync(destination, ct);
    }

    private static string FormatApplySummary(UpdateApplyResult result, IReadOnlyList<ManualHostStep> manualSteps)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Updated Subcore: {result.CurrentVersion} -> {result.NewVersion}");
        sb.AppendLine($"Install dir: {result.InstallDir}");
        if (result.HostsRefreshed)
            sb.AppendLine("Host plugins/MCP configs refreshed.");
        foreach (var step in manualSteps)
            sb.AppendLine(FormatManualStep(step));
        foreach (string warning in result.Warnings)
            sb.AppendLine($"Warning: {warning}");
        if (result.RestartMcpReminder)
            sb.Append("Restart any running AI hosts / MCP servers to pick up the new version.");
        return sb.ToString().TrimEnd();
    }

    private static string FormatManualStep(ManualHostStep step) =>
        string.IsNullOrWhiteSpace(step.Detail)
            ? $"One step left for {step.Id}."
            : $"One step left for {step.Id}: {step.Detail}";

    private static object ToCheckDetails(UpdateCheckResult result) => new
    {
        result.CurrentVersion,
        result.LatestVersion,
        result.UpdateAvailable,
        result.Release,
    };

    private static object ToApplyDetails(UpdateApplyResult result, IReadOnlyList<ManualHostStep> manualSteps) => new
    {
        result.CurrentVersion,
        result.NewVersion,
        result.Updated,
        result.InstallDir,
        result.ReleaseNotes,
        result.HostsRefreshed,
        result.RestartMcpReminder,
        result.Warnings,
        ManualSteps = manualSteps,
    };

    internal sealed record ManualHostStep(string Id, string Detail);

    internal sealed record HostRefreshResult(bool Refreshed, IReadOnlyList<ManualHostStep> ManualSteps);
}
