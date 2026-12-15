using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace Subcore.Core.Release;

public static class ReleaseUpdater
{
    public const string DefaultRepo = "nmajestic/subcore";
    public const string LinuxRid = "linux-x64";
    public const string WindowsRid = "win-x64";
    public const string LinuxTarballAssetName = "subcore-linux-x64.tar.gz";
    public const string WindowsZipAssetName = "subcore-win-x64.zip";
    public const string ChecksumsAssetName = "SHA256SUMS.txt";

    /// <summary>Returns the Subcore release RID (<c>win-x64</c> or <c>linux-x64</c>).</summary>
    public static string CurrentRid(bool? isWindows = null) =>
        (isWindows ?? OperatingSystem.IsWindows()) ? WindowsRid : LinuxRid;

    /// <summary>Returns the release archive filename for the given RID.</summary>
    public static string AssetNameForRid(string rid) => rid switch
    {
        WindowsRid => WindowsZipAssetName,
        LinuxRid => LinuxTarballAssetName,
        _ => throw new SubcoreException($"Unsupported release platform '{rid}'."),
    };

    /// <summary>Returns the release archive filename for the current platform.</summary>
    public static string CurrentAssetName(bool? isWindows = null) =>
        AssetNameForRid(CurrentRid(isWindows));

    /// <summary>
    /// Compares two SemVer strings (stripping leading 'v' and ordering prereleases lower than matching stable releases).
    /// </summary>
    public static int CompareSemVer(string a, string b)
    {
        var left = ParseSemVer(a);
        var right = ParseSemVer(b);

        int cmp = left.Major.CompareTo(right.Major);
        if (cmp != 0)
            return cmp;

        cmp = left.Minor.CompareTo(right.Minor);
        if (cmp != 0)
            return cmp;

        cmp = left.Patch.CompareTo(right.Patch);
        if (cmp != 0)
            return cmp;

        bool leftHasPre = left.Prerelease.Length > 0;
        bool rightHasPre = right.Prerelease.Length > 0;

        if (!leftHasPre && !rightHasPre)
            return 0;
        if (!leftHasPre)
            return 1;
        if (!rightHasPre)
            return -1;

        int minLen = Math.Min(left.Prerelease.Length, right.Prerelease.Length);
        for (int i = 0; i < minLen; i++)
        {
            string lPart = left.Prerelease[i];
            string rPart = right.Prerelease[i];

            bool lIsNum = int.TryParse(lPart, out int lNum);
            bool rIsNum = int.TryParse(rPart, out int rNum);

            if (lIsNum && rIsNum)
            {
                cmp = lNum.CompareTo(rNum);
                if (cmp != 0)
                    return cmp;
            }
            else if (lIsNum != rIsNum)
            {
                // SemVer 2.0.0: numeric identifiers always have lower precedence than non-numeric identifiers.
                return lIsNum ? -1 : 1;
            }
            else
            {
                cmp = StringComparer.Ordinal.Compare(lPart, rPart);
                if (cmp != 0)
                    return cmp;
            }
        }

        return left.Prerelease.Length.CompareTo(right.Prerelease.Length);
    }

    /// <summary>
    /// Parses standard sha256sum output (&lt;64-hex&gt;  &lt;filename&gt;) and returns the hex digest for the requested asset.
    /// </summary>
    public static string? ParseChecksumForAsset(string checksumsText, string assetFileName)
    {
        if (string.IsNullOrWhiteSpace(checksumsText) || string.IsNullOrWhiteSpace(assetFileName))
            return null;

        foreach (string rawLine in checksumsText.Split('\n'))
        {
            string line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            int sep = -1;
            for (int i = 0; i < line.Length; i++)
            {
                if (char.IsWhiteSpace(line[i]))
                {
                    sep = i;
                    break;
                }
            }

            if (sep != 64)
                continue;

            string hex = line[..64];
            if (!IsHexString(hex))
                continue;

            string filePart = line[64..].TrimStart();
            if (filePart.StartsWith('*'))
                filePart = filePart[1..];
            if (filePart.StartsWith("./", StringComparison.Ordinal))
                filePart = filePart[2..];

            if (string.Equals(filePart, assetFileName, StringComparison.Ordinal))
                return hex.ToLowerInvariant();
        }

        return null;
    }

    /// <summary>
    /// Computes SHA-256 of <paramref name="filePath"/> and compares case-insensitively in constant time.
    /// </summary>
    public static bool VerifySha256(string filePath, string expectedHex)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(expectedHex) || !File.Exists(filePath))
            return false;

        string trimmed = expectedHex.Trim();
        if (trimmed.Length != 64 || !IsHexString(trimmed))
            return false;

        byte[] expectedBytes = Convert.FromHexString(trimmed);
        using FileStream stream = File.OpenRead(filePath);
        byte[] actualBytes = SHA256.HashData(stream);

        return CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }

    /// <summary>
    /// Fetches GitHub Releases latest metadata and checks whether a newer version is available.
    /// </summary>
    public static async Task<UpdateCheckResult> CheckForUpdateAsync(
        string currentVersion,
        string repo = DefaultRepo,
        HttpClient? httpClient = null,
        string? rid = null,
        CancellationToken ct = default)
    {
        using HttpClient? ownedClient = httpClient is null ? new HttpClient() : null;
        HttpClient client = httpClient ?? ownedClient!;
        string targetAssetName = AssetNameForRid(rid ?? CurrentRid());

        string url = $"https://api.github.com/repos/{repo}/releases/latest";
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("subcore");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");

        try
        {
            using HttpResponseMessage response = await client.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                return new UpdateCheckResult(
                    Ok: false,
                    CurrentVersion: currentVersion,
                    LatestVersion: null,
                    UpdateAvailable: false,
                    Release: null,
                    Error: $"GitHub API returned {(int)response.StatusCode} ({response.ReasonPhrase}).");
            }

            await using Stream jsonStream = await response.Content.ReadAsStreamAsync(ct);
            using JsonDocument doc = await JsonDocument.ParseAsync(jsonStream, cancellationToken: ct);
            JsonElement root = doc.RootElement;

            if (!root.TryGetProperty("tag_name", out JsonElement tagEl) || tagEl.ValueKind != JsonValueKind.String)
            {
                return new UpdateCheckResult(false, currentVersion, null, false, null, "Release metadata missing tag_name.");
            }

            string tagName = tagEl.GetString()!;
            string version = tagName.TrimStart('v', 'V');
            string? notes = root.TryGetProperty("body", out JsonElement bodyEl) && bodyEl.ValueKind == JsonValueKind.String
                ? bodyEl.GetString()
                : null;

            DateTimeOffset? publishedAt = null;
            if (root.TryGetProperty("published_at", out JsonElement pubEl) &&
                pubEl.ValueKind == JsonValueKind.String &&
                DateTimeOffset.TryParse(pubEl.GetString(), out DateTimeOffset parsedDate))
            {
                publishedAt = parsedDate;
            }

            string? tarballUrl = null;
            string? checksumsUrl = null;

            if (root.TryGetProperty("assets", out JsonElement assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement asset in assetsEl.EnumerateArray())
                {
                    string? name = asset.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String
                        ? nameEl.GetString()
                        : null;
                    string? downloadUrl = asset.TryGetProperty("browser_download_url", out JsonElement urlEl) && urlEl.ValueKind == JsonValueKind.String
                        ? urlEl.GetString()
                        : null;

                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(downloadUrl))
                        continue;

                    if (string.Equals(name, targetAssetName, StringComparison.Ordinal))
                        tarballUrl = downloadUrl;
                    else if (string.Equals(name, ChecksumsAssetName, StringComparison.Ordinal))
                        checksumsUrl = downloadUrl;
                }
            }

            if (tarballUrl is null || checksumsUrl is null)
            {
                return new UpdateCheckResult(
                    Ok: false,
                    CurrentVersion: currentVersion,
                    LatestVersion: version,
                    UpdateAvailable: false,
                    Release: null,
                    Error: $"Release '{tagName}' is missing required assets ({targetAssetName} or {ChecksumsAssetName}).");
            }

            ReleaseAssetInfo releaseInfo = new(tagName, version, tarballUrl, checksumsUrl, notes, publishedAt);
            bool updateAvailable = CompareSemVer(currentVersion, version) < 0;

            return new UpdateCheckResult(
                Ok: true,
                CurrentVersion: currentVersion,
                LatestVersion: version,
                UpdateAvailable: updateAvailable,
                Release: releaseInfo,
                Error: null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, currentVersion, null, false, null, ex.Message);
        }
    }

    /// <summary>
    /// Verifies SHA-256 of <paramref name="tarballPath"/> (either <c>.tar.gz</c> or <c>.zip</c>), extracts safely
    /// to a sibling staging directory, and swaps binaries and <c>link/</c> (POSIX rename + symlinks on Linux;
    /// <c>.exe.old</c> rename-before-replace on Windows).
    /// </summary>
    public static Task<UpdateApplyResult> ApplyFromTarballAsync(
        string tarballPath,
        string expectedSha256,
        string installDir,
        string binDir,
        string currentVersion,
        string newVersion,
        string? releaseNotes = null,
        Func<string, bool>? refreshHosts = null,
        CancellationToken ct = default) =>
        ApplyFromArchiveAsync(
            tarballPath,
            expectedSha256,
            installDir,
            binDir,
            currentVersion,
            newVersion,
            releaseNotes,
            refreshHosts,
            isWindows: null,
            ct);

    /// <summary>
    /// Verifies SHA-256 of <paramref name="archivePath"/> (<c>.tar.gz</c> or <c>.zip</c>), extracts safely
    /// to a sibling staging directory, and updates installed binaries and <c>link/</c>.
    /// </summary>
    public static async Task<UpdateApplyResult> ApplyFromArchiveAsync(
        string archivePath,
        string expectedSha256,
        string installDir,
        string binDir,
        string currentVersion,
        string newVersion,
        string? releaseNotes = null,
        Func<string, bool>? refreshHosts = null,
        bool? isWindows = null,
        CancellationToken ct = default)
    {
        if (!File.Exists(archivePath))
        {
            return new UpdateApplyResult(false, currentVersion, newVersion, false, installDir, releaseNotes, false, false, [], $"Archive not found: {archivePath}");
        }

        if (!VerifySha256(archivePath, expectedSha256))
        {
            return new UpdateApplyResult(false, currentVersion, newVersion, false, installDir, releaseNotes, false, false, [], "SHA-256 checksum verification failed.");
        }

        bool isZip = archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);
        bool windowsMode = isWindows ?? (OperatingSystem.IsWindows() || isZip);
        string subcoreName = windowsMode ? "subcore.exe" : "subcore";
        string mcpName = windowsMode ? "subcore-mcp.exe" : "subcore-mcp";

        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(binDir);

        string stagingDir = Path.Combine(installDir, $".staging-{Guid.NewGuid():N}");
        Directory.CreateDirectory(stagingDir);

        List<string> warnings = [];

        try
        {
            if (isZip)
                ExtractZipSafely(archivePath, stagingDir);
            else
                await ExtractTarGzSafelyAsync(archivePath, stagingDir, ct);

            string stagedSubcore = Path.Combine(stagingDir, subcoreName);
            string stagedMcp = Path.Combine(stagingDir, mcpName);
            if (!File.Exists(stagedSubcore) || !File.Exists(stagedMcp))
            {
                return new UpdateApplyResult(false, currentVersion, newVersion, false, installDir, releaseNotes, false, false, [], $"Archive is missing '{subcoreName}' or '{mcpName}' binary.");
            }

            if (!OperatingSystem.IsWindows() && !windowsMode)
            {
                UnixFileMode execMode =
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

                File.SetUnixFileMode(stagedSubcore, execMode);
                File.SetUnixFileMode(stagedMcp, execMode);
            }

            string targetSubcore = Path.Combine(installDir, subcoreName);
            string targetMcp = Path.Combine(installDir, mcpName);
            if (windowsMode)
            {
                ReplaceBinaryOnWindows(stagedSubcore, targetSubcore);
                ReplaceBinaryOnWindows(stagedMcp, targetMcp);
            }
            else
            {
                // Same-filesystem File.Move performs POSIX rename(2), avoiding ETXTBSY if subcore-mcp is running.
                File.Move(stagedSubcore, targetSubcore, overwrite: true);
                File.Move(stagedMcp, targetMcp, overwrite: true);
            }

            string stagedLink = Path.Combine(stagingDir, "link");
            if (Directory.Exists(stagedLink))
            {
                string targetLink = Path.Combine(installDir, "link");
                if (Directory.Exists(targetLink))
                {
                    string backupLink = Path.Combine(stagingDir, "link.old");
                    Directory.Move(targetLink, backupLink);
                }

                Directory.Move(stagedLink, targetLink);
            }

            string normalizedInstall = Path.TrimEndingDirectorySeparator(Path.GetFullPath(installDir));
            string normalizedBin = Path.TrimEndingDirectorySeparator(Path.GetFullPath(binDir));
            var pathComparison = windowsMode || OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

            if (windowsMode)
            {
                if (!string.Equals(normalizedInstall, normalizedBin, pathComparison))
                {
                    CopyReplaceBinaryOnWindows(targetSubcore, Path.Combine(binDir, subcoreName));
                    CopyReplaceBinaryOnWindows(targetMcp, Path.Combine(binDir, mcpName));
                }
            }
            else
            {
                ReplaceSymlinkAtomically(Path.Combine(binDir, subcoreName), targetSubcore);
                ReplaceSymlinkAtomically(Path.Combine(binDir, mcpName), targetMcp);
            }

            bool hostsRefreshed = false;
            if (refreshHosts is not null)
            {
                try
                {
                    hostsRefreshed = refreshHosts(Path.Combine(binDir, subcoreName));
                }
                catch (Exception ex)
                {
                    warnings.Add($"Host refresh failed: {ex.Message}");
                }
            }

            return new UpdateApplyResult(
                Ok: true,
                CurrentVersion: currentVersion,
                NewVersion: newVersion,
                Updated: true,
                InstallDir: installDir,
                ReleaseNotes: releaseNotes,
                HostsRefreshed: hostsRefreshed,
                RestartMcpReminder: true,
                Warnings: warnings,
                Error: null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new UpdateApplyResult(false, currentVersion, newVersion, false, installDir, releaseNotes, false, false, warnings, ex.Message);
        }
        finally
        {
            try
            {
                if (Directory.Exists(stagingDir))
                    Directory.Delete(stagingDir, recursive: true);
            }
            catch
            {
                // Best-effort cleanup of staging directory.
            }
        }
    }

    private static async Task ExtractTarGzSafelyAsync(string tarballPath, string stagingDir, CancellationToken ct)
    {
        string stagingFull = Path.GetFullPath(stagingDir);
        string stagingWithSep = stagingFull.EndsWith(Path.DirectorySeparatorChar)
            ? stagingFull
            : stagingFull + Path.DirectorySeparatorChar;

        await using FileStream fileStream = File.OpenRead(tarballPath);
        await using GZipStream gzipStream = new(fileStream, CompressionMode.Decompress);
        await using TarReader reader = new(gzipStream);

        TarEntry? entry;
        while ((entry = await reader.GetNextEntryAsync(copyData: false, ct)) is not null)
        {
            string entryName = entry.Name.Replace('\\', '/');
            if (string.IsNullOrEmpty(entryName) || entryName == "." || entryName == "./")
                continue;

            if (entryName.StartsWith('/') || Path.IsPathRooted(entryName))
                throw new InvalidDataException($"Archive entry '{entry.Name}' uses an absolute path.");

            string[] segments = entryName.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Any(static s => s == ".."))
                throw new InvalidDataException($"Archive entry '{entry.Name}' contains path traversal ('..').");

            if (entry.EntryType is TarEntryType.SymbolicLink or TarEntryType.HardLink)
                throw new InvalidDataException($"Archive entry '{entry.Name}' is a link entry, which is not permitted.");

            string relativePath = Path.Combine(segments);
            string destinationPath = Path.GetFullPath(Path.Combine(stagingFull, relativePath));
            if (!destinationPath.StartsWith(stagingWithSep, StringComparison.Ordinal))
                throw new InvalidDataException($"Archive entry '{entry.Name}' escapes staging directory.");

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(destinationPath);
            }
            else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                string? parentDir = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(parentDir))
                    Directory.CreateDirectory(parentDir);

                await entry.ExtractToFileAsync(destinationPath, overwrite: true, ct);
            }
        }
    }

    private static void ExtractZipSafely(string zipPath, string stagingDir)
    {
        string stagingFull = Path.GetFullPath(stagingDir);
        string stagingWithSep = stagingFull.EndsWith(Path.DirectorySeparatorChar)
            ? stagingFull
            : stagingFull + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        using ZipArchive archive = ZipFile.OpenRead(zipPath);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            string entryName = entry.FullName.Replace('\\', '/');
            if (string.IsNullOrEmpty(entryName) || entryName == "." || entryName == "./")
                continue;

            if (entryName.StartsWith('/') || Path.IsPathRooted(entryName))
                throw new InvalidDataException($"Archive entry '{entry.FullName}' uses an absolute path.");

            string[] segments = entryName.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length == 0)
                continue;

            if (segments.Any(static s => s.Contains(':')))
                throw new InvalidDataException($"Archive entry '{entry.FullName}' uses a drive-qualified path.");

            if (segments.Any(static s => s == ".."))
                throw new InvalidDataException($"Archive entry '{entry.FullName}' contains path traversal ('..').");

            string destinationPath = Path.GetFullPath(Path.Combine(stagingFull, Path.Combine(segments)));
            if (!destinationPath.StartsWith(stagingWithSep, comparison))
                throw new InvalidDataException($"Archive entry '{entry.FullName}' escapes staging directory.");

            bool isDirectory = entryName.EndsWith('/') || string.IsNullOrEmpty(entry.Name);
            if (isDirectory)
            {
                Directory.CreateDirectory(destinationPath);
                continue;
            }

            string? parentDir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            entry.ExtractToFile(destinationPath, overwrite: true);
        }
    }

    private static void ReplaceBinaryOnWindows(string stagedPath, string targetPath)
    {
        string oldPath = targetPath + ".old";
        if (File.Exists(oldPath))
        {
            try
            {
                File.Delete(oldPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                oldPath = $"{targetPath}.old.{Guid.NewGuid():N}";
            }
        }

        if (File.Exists(targetPath))
            File.Move(targetPath, oldPath, overwrite: true);

        File.Move(stagedPath, targetPath, overwrite: true);
    }

    private static void CopyReplaceBinaryOnWindows(string sourcePath, string targetPath)
    {
        string tempCopy = $"{targetPath}.tmp.{Guid.NewGuid():N}";
        File.Copy(sourcePath, tempCopy, overwrite: true);
        ReplaceBinaryOnWindows(tempCopy, targetPath);
    }

    private static void ReplaceSymlinkAtomically(string linkPath, string targetPath)
    {
        string dir = Path.GetDirectoryName(linkPath)!;
        string name = Path.GetFileName(linkPath);
        string tempLink = Path.Combine(dir, $".{name}.tmp.{Guid.NewGuid():N}");

        File.CreateSymbolicLink(tempLink, targetPath);
        File.Move(tempLink, linkPath, overwrite: true);
    }

    private static bool IsHexString(string value)
    {
        foreach (char c in value)
        {
            bool isHex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!isHex)
                return false;
        }

        return true;
    }

    private static (int Major, int Minor, int Patch, string[] Prerelease) ParseSemVer(string raw)
    {
        string trimmed = raw.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
            trimmed = trimmed[1..];

        int plusIdx = trimmed.IndexOf('+');
        if (plusIdx >= 0)
            trimmed = trimmed[..plusIdx];

        string[] prerelease = [];
        int dashIdx = trimmed.IndexOf('-');
        if (dashIdx >= 0)
        {
            string prePart = trimmed[(dashIdx + 1)..];
            if (!string.IsNullOrEmpty(prePart))
                prerelease = prePart.Split('.', StringSplitOptions.RemoveEmptyEntries);
            trimmed = trimmed[..dashIdx];
        }

        string[] nums = trimmed.Split('.');
        int major = nums.Length > 0 && int.TryParse(nums[0], out int maj) ? maj : 0;
        int minor = nums.Length > 1 && int.TryParse(nums[1], out int min) ? min : 0;
        int patch = nums.Length > 2 && int.TryParse(nums[2], out int pat) ? pat : 0;

        return (major, minor, patch, prerelease);
    }
}
