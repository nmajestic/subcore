using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Subcore.Core.Configuration;
using Subcore.Core.Game;
using Subcore.Core.Hosts;
using Subcore.Core.Launch;
using Subcore.Core.Link;
using Subcore.Core.Release;

namespace Subcore.Tests;

/// <summary>
/// Cross-platform unit tests exercising Windows path, Steam, host-detection, socket, and updater logic
/// via injectable <see cref="HostEnvironment"/> and archive parameters so everything runs on Linux and Windows CI.
/// </summary>
public class WindowsPlatformTests
{
    private string _root = null!;
    private string _home = null!;
    private string _appData = null!;
    private string _localAppData = null!;

    [SetUp]
    public void SetUp()
    {
        _root = Directory.CreateTempSubdirectory("subcore-win-test-").FullName;
        _home = Path.Combine(_root, "Users", "RimModder");
        _appData = Path.Combine(_home, "AppData", "Roaming");
        _localAppData = Path.Combine(_home, "AppData", "Local");
        Directory.CreateDirectory(_appData);
        Directory.CreateDirectory(_localAppData);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_root))
            Directory.Delete(_root, recursive: true);
    }

    [Test]
    public void HostEnvironment_resolves_windows_appdata_localappdata_and_locallow_paths()
    {
        var host = WindowsHost(new Dictionary<string, string>
        {
            ["APPDATA"] = _appData,
            ["LOCALAPPDATA"] = _localAppData,
        });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(host.IsWindows, Is.True);
            Assert.That(host.ConfigHome, Is.EqualTo(_appData));
            Assert.That(host.SubcoreConfigDir, Is.EqualTo(Path.Combine(_appData, "subcore")));
            Assert.That(SubcoreConfig.FilePath(host), Is.EqualTo(Path.Combine(_appData, "subcore", "config.json")));
            Assert.That(host.CacheHome, Is.EqualTo(Path.Combine(_localAppData, "subcore", "cache")));
            Assert.That(host.SubcoreCacheDir, Is.EqualTo(Path.Combine(_localAppData, "subcore", "cache")));
            Assert.That(host.RuntimeDir, Is.EqualTo(Path.Combine(_localAppData, "subcore", "run")));
            Assert.That(host.SubcoreRuntimeDir, Is.EqualTo(Path.Combine(_localAppData, "subcore", "run")));

            var expectedRimWorldData = Path.Combine(_home, "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios");
            Assert.That(PlatformPaths.RimWorldDataDir(host), Is.EqualTo(expectedRimWorldData));
            Assert.That(PlatformPaths.RimWorldModsConfigPath(host), Is.EqualTo(Path.Combine(expectedRimWorldData, "Config", "ModsConfig.xml")));
            Assert.That(PlatformPaths.RimWorldPrefsPath(host), Is.EqualTo(Path.Combine(expectedRimWorldData, "Config", "Prefs.xml")));
            Assert.That(PlatformPaths.RimWorldPlayerLogPath(host), Is.EqualTo(Path.Combine(expectedRimWorldData, "Player.log")));
            Assert.That(PlatformPaths.RimWorldSavesDir(host), Is.EqualTo(Path.Combine(expectedRimWorldData, "Saves")));
        }
    }

    [Test]
    public void HostEnvironment_falls_back_under_home_when_windows_env_vars_are_unset()
    {
        var host = new HostEnvironment(_home, _ => null) { IsWindows = true };

        using (Assert.EnterMultipleScope())
        {
            Assert.That(host.AppData, Is.EqualTo(Path.Combine(_home, "AppData", "Roaming")));
            Assert.That(host.LocalAppData, Is.EqualTo(Path.Combine(_home, "AppData", "Local")));
            Assert.That(host.SubcoreConfigDir, Is.EqualTo(Path.Combine(_home, "AppData", "Roaming", "subcore")));
            Assert.That(host.SubcoreCacheDir, Is.EqualTo(Path.Combine(_home, "AppData", "Local", "subcore", "cache")));
            Assert.That(host.SubcoreRuntimeDir, Is.EqualTo(Path.Combine(_home, "AppData", "Local", "subcore", "run")));
            Assert.That(host.FullPath(@"~\Mods", _root), Is.EqualTo(Path.Combine(_home, "Mods")));
        }
    }

    [Test]
    public void SteamLocator_defaults_to_windows_program_files_and_parses_windows_drive_vdf()
    {
        var defaultHost = new HostEnvironment(_home, _ => null) { IsWindows = true };
        var candidates = SteamLocator.SteamRootCandidates(defaultHost);

        const string windowsVdf = """
            "libraryfolders"
            {
                "0"
                {
                    "path"      "C:\\Program Files (x86)\\Steam"
                    "apps"
                    {
                        "228980"    "1"
                    }
                }
                "1"
                {
                    "path"      "D:\\SteamLibrary"
                    "apps"
                    {
                        "294100"    "450000000"
                    }
                }
            }
            """;

        var libraries = SteamLocator.ParseLibrariesWithRimWorld(windowsVdf);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(candidates, Is.EqualTo(new[]
            {
                @"C:\Program Files (x86)\Steam",
                @"C:\Program Files\Steam",
            }));
            Assert.That(libraries, Is.EqualTo(new[] { @"D:\SteamLibrary" }));
        }
    }

    [Test]
    public void SteamLocator_discovers_windows_steam_library_and_rimworld_win64_exe()
    {
        var programFilesX86 = Path.Combine(_root, "Program Files (x86)");
        var steamRoot = Path.Combine(programFilesX86, "Steam");
        var secondaryLibrary = Path.Combine(_root, "D_Drive", "SteamLibrary");
        var gameDir = Path.Combine(secondaryLibrary, "steamapps", "common", "RimWorld");

        CreateFakeGameInstall(gameDir, includeWinExe: true);
        TouchFile(Path.Combine(secondaryLibrary, "steamapps", "appmanifest_294100.acf"), """
            "AppState"
            {
                "appid"         "294100"
                "installdir"    "RimWorld"
                "StateFlags"    "4"
                "buildid"       "19000001"
            }
            """);

        var escapedLibrary = secondaryLibrary.Replace("\\", "\\\\");
        TouchFile(Path.Combine(steamRoot, "steamapps", "libraryfolders.vdf"), $$"""
            "libraryfolders"
            {
                "0"
                {
                    "path"      "{{escapedLibrary}}"
                    "apps"
                    {
                        "294100"    "1"
                    }
                }
            }
            """);

        var host = WindowsHost(new Dictionary<string, string>
        {
            ["ProgramFiles(x86)"] = programFilesX86,
        });

        var foundGameDir = SteamLocator.FindGame(host);
        var winExe = GameInstall.ExecutablePath(foundGameDir, host);
        var linuxHost = new HostEnvironment(_home, _ => null) { IsWindows = false };
        var linuxExe = GameInstall.ExecutablePath(foundGameDir, linuxHost);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(foundGameDir, Is.EqualTo(gameDir));
            Assert.That(winExe, Is.EqualTo(Path.Combine(gameDir, "RimWorldWin64.exe")));
            Assert.That(File.Exists(winExe), Is.True);
            Assert.That(linuxExe, Is.EqualTo(Path.Combine(gameDir, "RimWorld")));
        }
    }

    [Test]
    public void HostDetector_resolves_all_8_windows_config_paths_and_pathext_binaries()
    {
        var binDir1 = Path.Combine(_root, "bin1");
        var binDir2 = Path.Combine(_root, "bin2");
        var claudeDesktopDir = Path.Combine(_localAppData, "AnthropicClaude");
        var antigravityDir = Path.Combine(_localAppData, "Programs", "Antigravity");

        TouchFile(Path.Combine(binDir1, "claude.exe"));
        TouchFile(Path.Combine(claudeDesktopDir, "claude.exe"));
        TouchFile(Path.Combine(antigravityDir, "antigravity.exe"));
        TouchFile(Path.Combine(binDir1, "agy.cmd"));
        TouchFile(Path.Combine(binDir2, "codex.cmd"));
        TouchFile(Path.Combine(binDir2, "cursor.exe"));
        TouchFile(Path.Combine(binDir2, "opencode.exe"));
        TouchFile(Path.Combine(binDir2, "code.cmd"));
        TouchFile(Path.Combine(binDir2, "t3.cmd"));

        var host = WindowsHost(new Dictionary<string, string>
        {
            ["APPDATA"] = _appData,
            ["LOCALAPPDATA"] = _localAppData,
            ["PATH"] = $"{binDir1};{binDir2}",
            ["PATHEXT"] = ".COM;.EXE;.BAT;.CMD",
        });

        var detected = HostDetector.DetectAll(host, new SubcoreConfig());

        using (Assert.EnterMultipleScope())
        {
            Assert.That(detected, Has.Count.EqualTo(9));
            foreach (var item in detected)
            {
                Assert.That(item.Found, Is.True, $"{item.Id} should be detected");
                Assert.That(item.InstallMethod, Is.EqualTo(InstallMethod.Official), $"{item.Id} install method");
                Assert.That(item.BinaryPath, Is.Not.Null.And.Not.Empty, $"{item.Id} binary path");
            }

            Assert.That(
                detected.Single(h => h.Kind == HostKind.ClaudeCode).TargetPath,
                Is.EqualTo(Path.Combine(_home, ".claude", "skills", "subcore")));

            var claudeDesktop = detected.Single(h => h.Kind == HostKind.ClaudeDesktop);
            Assert.That(
                claudeDesktop.TargetPath,
                Is.EqualTo(Path.Combine(_appData, "Claude", "claude_desktop_config.json")));
            Assert.That(
                claudeDesktop.SecondaryTargetPath,
                Is.EqualTo(Path.Combine(_home, ".claude", "skills", "subcore")));

            Assert.That(
                detected.Single(h => h.Kind == HostKind.AntigravityApp).TargetPath,
                Is.EqualTo(Path.Combine(_home, ".gemini", "config", "plugins", "subcore")));

            Assert.That(
                detected.Single(h => h.Kind == HostKind.AntigravityCli).TargetPath,
                Is.EqualTo(Path.Combine(_home, ".gemini", "config", "plugins", "subcore")));

            Assert.That(
                detected.Single(h => h.Kind == HostKind.CodexCli).TargetPath,
                Is.EqualTo(Path.Combine(_home, ".codex", "config.toml")));

            Assert.That(
                detected.Single(h => h.Kind == HostKind.Cursor).TargetPath,
                Is.EqualTo(Path.Combine(_home, ".cursor", "mcp.json")));

            Assert.That(
                detected.Single(h => h.Kind == HostKind.OpenCode).TargetPath,
                Is.EqualTo(Path.Combine(_appData, "opencode", "opencode.json")));

            Assert.That(
                detected.Single(h => h.Kind == HostKind.VsCode).TargetPath,
                Is.EqualTo(Path.Combine(_appData, "Code", "User", "mcp.json")));

            Assert.That(
                detected.Single(h => h.Kind == HostKind.T3Code).TargetPath,
                Is.EqualTo(Path.Combine(_home, ".t3", "userdata", "settings.json")));
        }
    }

    [Test]
    public void McpServerLocator_and_Doctor_find_windows_exe_and_locallow_player_log()
    {
        var binDir = Path.Combine(_localAppData, "subcore", "bin");
        var mcpExe = TouchFile(Path.Combine(binDir, "subcore-mcp.exe"));
        var playerLog = TouchFile(Path.Combine(
            _home, "AppData", "LocalLow", "Ludeon Studios", "RimWorld by Ludeon Studios", "Player.log"), "Started");

        var host = WindowsHost(new Dictionary<string, string>
        {
            ["APPDATA"] = _appData,
            ["LOCALAPPDATA"] = _localAppData,
            ["PATH"] = binDir,
            ["PATHEXT"] = ".EXE;.CMD",
        });

        var resolvedMcp = McpServerLocator.Resolve(host, new SubcoreConfig(), baseDirectory: _root);
        var foundLog = PlatformPaths.FindRimWorldPlayerLog(host);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(resolvedMcp.Command, Is.EqualTo(mcpExe));
            Assert.That(resolvedMcp.Args, Is.Empty);
            Assert.That(foundLog, Is.EqualTo(playerLog));
        }
    }

    [Test]
    public void LinkSocketPaths_stays_under_108_bytes_for_short_and_long_windows_localappdata()
    {
        // Standard short Windows LOCALAPPDATA path
        var shortWinHost = new HostEnvironment(@"C:\Users\Alice", name => name == "LOCALAPPDATA" ? @"C:\Users\Alice\AppData\Local" : null)
        {
            IsWindows = true,
        };
        var shortSocket = LinkSocketPaths.ComputeSocketPath(shortWinHost, "default", fallbackTempDir: @"C:\Temp");

        // Excessively long Windows LOCALAPPDATA path (> 100 bytes) triggers short fallback
        var longLocalAppData = Path.Combine(_root, new string('a', 60), new string('b', 60), "Local");
        var longWinHost = WindowsHost(new Dictionary<string, string>
        {
            ["LOCALAPPDATA"] = longLocalAppData,
        });
        var fallbackSocket = LinkSocketPaths.CreateSocketPath(longWinHost, "default");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(shortSocket, Does.Contain("subcore"));
            Assert.That(shortSocket, Does.Contain("run"));
            Assert.That(Encoding.UTF8.GetByteCount(shortSocket), Is.LessThan(108));
            Assert.That(Encoding.UTF8.GetByteCount(shortSocket), Is.LessThanOrEqualTo(LinkSocketPaths.MaxUnixSocketPathBytes));

            Assert.That(Encoding.UTF8.GetByteCount(fallbackSocket), Is.LessThan(108));
            Assert.That(Encoding.UTF8.GetByteCount(fallbackSocket), Is.LessThanOrEqualTo(LinkSocketPaths.MaxUnixSocketPathBytes));
            Assert.That(Directory.Exists(Path.GetDirectoryName(fallbackSocket)!), Is.True);
        }
    }

    [Test]
    public async Task ReleaseUpdater_selects_win_zip_extracts_verifies_sha256_and_renames_old_exe()
    {
        const string releaseJson = """
            {
              "tag_name": "v1.1.0",
              "body": "Windows x64 support",
              "published_at": "2026-12-14T12:00:00Z",
              "assets": [
                {
                  "name": "subcore-linux-x64.tar.gz",
                  "browser_download_url": "https://example.test/subcore-linux-x64.tar.gz"
                },
                {
                  "name": "subcore-win-x64.zip",
                  "browser_download_url": "https://example.test/subcore-win-x64.zip"
                },
                {
                  "name": "SHA256SUMS.txt",
                  "browser_download_url": "https://example.test/SHA256SUMS.txt"
                }
              ]
            }
            """;

        using MockHttpHandler handler = new(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(releaseJson, Encoding.UTF8, "application/json"),
        });
        using HttpClient client = new(handler);

        var winCheck = await ReleaseUpdater.CheckForUpdateAsync("1.0.0", httpClient: client, rid: ReleaseUpdater.WindowsRid);
        var linuxCheck = await ReleaseUpdater.CheckForUpdateAsync("1.0.0", httpClient: client, rid: ReleaseUpdater.LinuxRid);

        string installDir = Path.Combine(_localAppData, "subcore", "bin");
        Directory.CreateDirectory(installDir);
        TouchFile(Path.Combine(installDir, "subcore.exe"), "v1.0-subcore-exe");
        TouchFile(Path.Combine(installDir, "subcore-mcp.exe"), "v1.0-mcp-exe");
        TouchFile(Path.Combine(installDir, "link", "About", "About.xml"), "old-link");

        string zipPath = Path.Combine(_root, ReleaseUpdater.WindowsZipAssetName);
        CreateTestZip(zipPath,
        [
            ("subcore.exe", "v1.1-subcore-exe"),
            ("subcore-mcp.exe", "v1.1-mcp-exe"),
            ("link/About/About.xml", "<ModMetaData><name>Subcore Link v1.1</name></ModMetaData>"),
            ("link/1.7/Assemblies/Subcore.Link.dll", "dll-bytes"),
        ]);

        string zipSha = ComputeSha256(zipPath);
        string combinedChecksums = $"{new string('a', 64)}  {ReleaseUpdater.LinuxTarballAssetName}\n{zipSha}  {ReleaseUpdater.WindowsZipAssetName}\n";

        // Wrong checksum fails without overwriting existing .exe files
        var badResult = await ReleaseUpdater.ApplyFromArchiveAsync(
            zipPath,
            new string('0', 64),
            installDir,
            installDir,
            "1.0.0",
            "1.1.0",
            isWindows: true);

        // Path traversal zip is rejected
        string traversalZip = Path.Combine(_root, "evil.zip");
        CreateTestZip(traversalZip,
        [
            ("../evil.exe", "pwned"),
            ("subcore.exe", "x"),
            ("subcore-mcp.exe", "y"),
        ]);
        var traversalResult = await ReleaseUpdater.ApplyFromArchiveAsync(
            traversalZip,
            ComputeSha256(traversalZip),
            installDir,
            installDir,
            "1.0.0",
            "1.1.0",
            isWindows: true);

        // Valid Windows zip update performs rename-before-replace (.exe.old)
        string? refreshedBinary = null;
        var applyResult = await ReleaseUpdater.ApplyFromArchiveAsync(
            zipPath,
            ReleaseUpdater.ParseChecksumForAsset(combinedChecksums, ReleaseUpdater.WindowsZipAssetName)!,
            installDir,
            installDir,
            "1.0.0",
            "1.1.0",
            releaseNotes: "Windows x64 support",
            refreshHosts: bin =>
            {
                refreshedBinary = bin;
                return true;
            },
            isWindows: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ReleaseUpdater.CurrentRid(isWindows: true), Is.EqualTo("win-x64"));
            Assert.That(ReleaseUpdater.CurrentRid(isWindows: false), Is.EqualTo("linux-x64"));
            Assert.That(ReleaseUpdater.CurrentAssetName(isWindows: true), Is.EqualTo("subcore-win-x64.zip"));
            Assert.That(ReleaseUpdater.CurrentAssetName(isWindows: false), Is.EqualTo("subcore-linux-x64.tar.gz"));

            Assert.That(winCheck.Ok, Is.True);
            Assert.That(winCheck.Release?.TarballUrl, Is.EqualTo("https://example.test/subcore-win-x64.zip"));
            Assert.That(linuxCheck.Ok, Is.True);
            Assert.That(linuxCheck.Release?.TarballUrl, Is.EqualTo("https://example.test/subcore-linux-x64.tar.gz"));

            Assert.That(badResult.Ok, Is.False);
            Assert.That(badResult.Error, Does.Contain("SHA-256"));
            Assert.That(traversalResult.Ok, Is.False);
            Assert.That(traversalResult.Error, Does.Contain(".."));
            Assert.That(File.Exists(Path.Combine(_localAppData, "subcore", "evil.exe")), Is.False);

            Assert.That(applyResult.Ok, Is.True, applyResult.Error);
            Assert.That(applyResult.Updated, Is.True);
            Assert.That(applyResult.HostsRefreshed, Is.True);
            Assert.That(refreshedBinary, Is.EqualTo(Path.Combine(installDir, "subcore.exe")));

            Assert.That(File.ReadAllText(Path.Combine(installDir, "subcore.exe")), Is.EqualTo("v1.1-subcore-exe"));
            Assert.That(File.ReadAllText(Path.Combine(installDir, "subcore-mcp.exe")), Is.EqualTo("v1.1-mcp-exe"));
            Assert.That(File.ReadAllText(Path.Combine(installDir, "subcore.exe.old")), Is.EqualTo("v1.0-subcore-exe"));
            Assert.That(File.ReadAllText(Path.Combine(installDir, "subcore-mcp.exe.old")), Is.EqualTo("v1.0-mcp-exe"));
            Assert.That(File.ReadAllText(Path.Combine(installDir, "link", "About", "About.xml")), Does.Contain("Subcore Link v1.1"));
        }
    }

    [Test]
    public void ProfileLock_appends_windows_isolation_args_and_respects_caller_overrides()
    {
        var winHost = WindowsHost(new Dictionary<string, string>
        {
            ["APPDATA"] = _appData,
            ["LOCALAPPDATA"] = _localAppData,
        });
        var linuxHost = new HostEnvironment(_home, _ => null) { IsWindows = false };

        var winProfile = TestProfile.Open(winHost, "win-iso");
        var linuxProfile = TestProfile.Open(linuxHost, "linux-iso");

        var winArgs = ProfileLock.BuildEffectiveArgs(winProfile, ["-NoCrashDialog", "-quicktest"]);
        var overriddenWinArgs = ProfileLock.BuildEffectiveArgs(
            winProfile,
            ["-SaveDataFolder=C:\\CustomData", "-logfile", "C:\\custom\\Player.log"]);
        var linuxArgs = ProfileLock.BuildEffectiveArgs(linuxProfile, ["-NoCrashDialog", "-quicktest"]);

        var logFileIdx = -1;
        for (var i = 0; i < winArgs.Count; i++)
        {
            if (winArgs[i] == "-logFile")
            {
                logFileIdx = i;
                break;
            }
        }

        using (Assert.EnterMultipleScope())
        {
            Assert.That(winArgs, Does.Contain("-NoCrashDialog"));
            Assert.That(winArgs, Does.Contain("-quicktest"));
            Assert.That(winArgs, Does.Contain($"-savedatafolder={winProfile.DataFolder}"));
            Assert.That(logFileIdx, Is.GreaterThanOrEqualTo(0));
            Assert.That(winArgs[logFileIdx + 1], Is.EqualTo(winProfile.PlayerLog));

            Assert.That(overriddenWinArgs, Is.EqualTo(new[]
            {
                "-SaveDataFolder=C:\\CustomData",
                "-logfile",
                "C:\\custom\\Player.log",
            }));

            Assert.That(linuxArgs, Is.EqualTo(new[] { "-NoCrashDialog", "-quicktest" }));
        }
    }

    [Test]
    public async Task ReleaseUpdater_rejects_drive_relative_and_backslash_traversal_zip_entries()
    {
        string installDir = Path.Combine(_localAppData, "subcore", "bin");
        Directory.CreateDirectory(installDir);
        TouchFile(Path.Combine(installDir, "subcore.exe"), "original-subcore");
        TouchFile(Path.Combine(installDir, "subcore-mcp.exe"), "original-mcp");

        string driveRelativeZip = Path.Combine(_root, "drive-relative.zip");
        CreateTestZip(driveRelativeZip,
        [
            ("C:evil.exe", "pwned"),
            ("subcore.exe", "x"),
            ("subcore-mcp.exe", "y"),
        ]);

        string driveAbsoluteZip = Path.Combine(_root, "drive-absolute.zip");
        CreateTestZip(driveAbsoluteZip,
        [
            (@"C:\Windows\evil.exe", "pwned"),
            ("subcore.exe", "x"),
            ("subcore-mcp.exe", "y"),
        ]);

        string backslashTraversalZip = Path.Combine(_root, "backslash-traversal.zip");
        CreateTestZip(backslashTraversalZip,
        [
            (@"..\evil.exe", "pwned"),
            ("subcore.exe", "x"),
            ("subcore-mcp.exe", "y"),
        ]);

        var driveRelativeResult = await ReleaseUpdater.ApplyFromArchiveAsync(
            driveRelativeZip,
            ComputeSha256(driveRelativeZip),
            installDir,
            installDir,
            "1.0.0",
            "1.2.0",
            isWindows: true);

        var driveAbsoluteResult = await ReleaseUpdater.ApplyFromArchiveAsync(
            driveAbsoluteZip,
            ComputeSha256(driveAbsoluteZip),
            installDir,
            installDir,
            "1.0.0",
            "1.2.0",
            isWindows: true);

        var backslashTraversalResult = await ReleaseUpdater.ApplyFromArchiveAsync(
            backslashTraversalZip,
            ComputeSha256(backslashTraversalZip),
            installDir,
            installDir,
            "1.0.0",
            "1.2.0",
            isWindows: true);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(driveRelativeResult.Ok, Is.False);
            Assert.That(driveRelativeResult.Error, Does.Contain("drive"));

            Assert.That(driveAbsoluteResult.Ok, Is.False);
            Assert.That(driveAbsoluteResult.Error, Does.Contain("drive").Or.Contain("absolute"));

            Assert.That(backslashTraversalResult.Ok, Is.False);
            Assert.That(backslashTraversalResult.Error, Does.Contain(".."));

            Assert.That(File.ReadAllText(Path.Combine(installDir, "subcore.exe")), Is.EqualTo("original-subcore"));
            Assert.That(File.ReadAllText(Path.Combine(installDir, "subcore-mcp.exe")), Is.EqualTo("original-mcp"));
        }
    }

    [Test]
    public void InstallPs1_script_exists_and_handles_zip_sha256_path_and_host_install()
    {
        var scriptPath = Path.Combine(Repo.Root, "scripts", "install.ps1");
        Assert.That(scriptPath, Does.Exist);

        var content = File.ReadAllText(scriptPath);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(content, Does.Contain("subcore-win-x64.zip"));
            Assert.That(content, Does.Contain("SHA256SUMS.txt"));
            Assert.That(content, Does.Contain("Get-FileHash"));
            Assert.That(content, Does.Contain("Expand-Archive"));
            Assert.That(content, Does.Contain("subcore.exe"));
            Assert.That(content, Does.Contain("subcore-mcp.exe"));
            Assert.That(content, Does.Contain("SetEnvironmentVariable"));
            Assert.That(content, Does.Contain("Tls12"));
            Assert.That(content, Does.Contain("LASTEXITCODE"));
        }
    }

    private HostEnvironment WindowsHost(Dictionary<string, string>? vars = null) =>
        new(_home, name => vars?.GetValueOrDefault(name)) { IsWindows = true };

    private static void CreateFakeGameInstall(string gameDir, bool includeWinExe)
    {
        TouchFile(Path.Combine(gameDir, "Version.txt"), "1.7.5028 rev893");
        TouchFile(Path.Combine(gameDir, "Assembly-CSharp.dll"), "");
        TouchFile(Path.Combine(gameDir, "Data", "Core", "About", "About.xml"), "<ModMetaData><packageId>Ludeon.RimWorld</packageId></ModMetaData>");
        if (includeWinExe)
            TouchFile(Path.Combine(gameDir, "RimWorldWin64.exe"), "MZ");
    }

    private static string TouchFile(string path, string content = "")
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, content);
        return path;
    }

    private static void CreateTestZip(string outputPath, IEnumerable<(string EntryName, string Content)> entries)
    {
        using FileStream fs = File.Create(outputPath);
        using ZipArchive archive = new(fs, ZipArchiveMode.Create);
        foreach ((string entryName, string content) in entries)
        {
            ZipArchiveEntry entry = archive.CreateEntry(entryName);
            using StreamWriter writer = new(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            writer.Write(content);
        }
    }

    private static string ComputeSha256(string filePath)
    {
        using FileStream stream = File.OpenRead(filePath);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private sealed class MockHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }
}
