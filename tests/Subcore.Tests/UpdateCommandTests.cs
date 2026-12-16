using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NUnit.Framework;

namespace Subcore.Tests;

public class UpdateCommandTests
{
    private string _tempDir = null!;
    private string _homeDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Directory.CreateTempSubdirectory("subcore-update-cmd-").FullName;
        _homeDir = Path.Combine(_tempDir, "home");
        Directory.CreateDirectory(_homeDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void Update_Help_PrintsOptions()
    {
        var (exitCode, output) = Cli.Run(_homeDir, "update", "--help");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(output, Does.Contain("--check"));
            Assert.That(output, Does.Contain("--from-tarball"));
            Assert.That(output, Does.Contain("--checksum"));
            Assert.That(output, Does.Contain("--repo"));
            Assert.That(output, Does.Contain("--install-dir"));
            Assert.That(output, Does.Contain("--skip-host-refresh"));
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_FromTarball_WithValidChecksum_ReplacesBinariesAtomically_AndReturnsJson()
    {
        string installDir = Path.Combine(_tempDir, "install");
        Directory.CreateDirectory(installDir);
        string existingSubcore = Path.Combine(installDir, "subcore");
        string existingMcp = Path.Combine(installDir, "subcore-mcp");
        await File.WriteAllTextAsync(existingSubcore, "old-subcore-binary");
        await File.WriteAllTextAsync(existingMcp, "old-mcp-binary");

        string tarballPath = Path.Combine(_tempDir, "subcore-linux-x64.tar.gz");
        await CreateSyntheticTarballAsync(tarballPath,
        [
            ("subcore", "new-subcore-binary"),
            ("subcore-mcp", "new-mcp-binary"),
            ("link/About/About.xml", "<ModMetaData><name>Subcore Link</name></ModMetaData>"),
            ("link/LoadFolders.xml", "<loadFolders><v1.7><li>1.7</li></v1.7></loadFolders>"),
            ("link/1.7/Assemblies/Subcore.Link.dll", "fake-dll-bytes"),
        ]);

        string sha256 = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(tarballPath)));

        var (exitCode, output) = Cli.Run(
            _homeDir,
            "update",
            "--from-tarball", tarballPath,
            "--checksum", sha256,
            "--install-dir", installDir,
            "--skip-host-refresh",
            "--json");

        JsonElement json = JsonDocument.Parse(output).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("command").GetString(), Is.EqualTo("update"));
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("updated").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("install_dir").GetString(), Is.EqualTo(installDir));
            Assert.That(json.GetProperty("restart_mcp_reminder").GetBoolean(), Is.True);
            Assert.That(await File.ReadAllTextAsync(existingSubcore), Is.EqualTo("new-subcore-binary"));
            Assert.That(await File.ReadAllTextAsync(existingMcp), Is.EqualTo("new-mcp-binary"));
            Assert.That(File.Exists(Path.Combine(installDir, "link/About/About.xml")), Is.True);
            Assert.That(File.Exists(Path.Combine(installDir, "link/LoadFolders.xml")), Is.True);
            Assert.That(File.Exists(Path.Combine(installDir, "link/1.7/Assemblies/Subcore.Link.dll")), Is.True);
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_RefreshesHostsWithTheNewBinary()
    {
        var (exitCode, output) = await UpdateToScriptAsync("""
            echo "$@" > "$(dirname "$0")/args.txt"
            echo '{"ok":true,"hosts":[{"id":"cursor","status":"skipped"},{"id":"claude-code","status":"installed"}]}'
            """);

        JsonElement json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("hosts_refreshed").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("warnings").GetArrayLength(), Is.Zero);
            Assert.That(
                File.ReadAllText(Directory.GetFiles(_tempDir, "args.txt", SearchOption.AllDirectories).Single()).Trim(),
                Is.EqualTo("install --json"));
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_WhenAHostNeedsAManualStep_StillSucceedsAndSaysWhich()
    {
        var (exitCode, output) = await UpdateToScriptAsync("""
            echo '{"ok":false,"hosts":[{"id":"cursor","status":"manual","detail":"edit mcp.json"}]}'
            exit 1
            """);

        JsonElement json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("updated").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("hosts_refreshed").GetBoolean(), Is.False);
            Assert.That(json.GetProperty("warnings")[0].GetString(), Does.Contain("cursor: edit mcp.json").And.Contain("subcore install"));
        }
    }

    private async Task<(int ExitCode, string Output)> UpdateToScriptAsync(string newSubcore)
    {
        string tarballPath = Path.Combine(_tempDir, "subcore-linux-x64.tar.gz");
        await CreateSyntheticTarballAsync(tarballPath,
        [
            ("subcore", "#!/bin/sh\n" + newSubcore),
            ("subcore-mcp", "new-mcp-binary"),
        ]);
        return Cli.Run(
            _homeDir, "update", "--from-tarball", tarballPath, "--install-dir", Path.Combine(_tempDir, "install"), "--json");
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_FromTarball_WithWrongChecksum_FailsWithoutCorruptingExistingBinaries()
    {
        string installDir = Path.Combine(_tempDir, "install");
        Directory.CreateDirectory(installDir);
        string existingSubcore = Path.Combine(installDir, "subcore");
        string existingMcp = Path.Combine(installDir, "subcore-mcp");
        await File.WriteAllTextAsync(existingSubcore, "preserved-subcore-binary");
        await File.WriteAllTextAsync(existingMcp, "preserved-mcp-binary");

        string tarballPath = Path.Combine(_tempDir, "subcore-linux-x64.tar.gz");
        await CreateSyntheticTarballAsync(tarballPath,
        [
            ("subcore", "corrupted-new-subcore"),
            ("subcore-mcp", "corrupted-new-mcp"),
            ("link/About/About.xml", "<ModMetaData><name>Subcore Link</name></ModMetaData>"),
            ("link/LoadFolders.xml", "<loadFolders><v1.7><li>1.7</li></v1.7></loadFolders>"),
            ("link/1.7/Assemblies/Subcore.Link.dll", "fake-dll-bytes"),
        ]);

        string wrongSha256 = new string('0', 64);

        var (exitCode, output) = Cli.Run(
            _homeDir,
            "update",
            "--from-tarball", tarballPath,
            "--checksum", wrongSha256,
            "--install-dir", installDir,
            "--skip-host-refresh",
            "--json");

        JsonElement json = JsonDocument.Parse(output).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.Not.EqualTo(0), output);
            Assert.That(json.GetProperty("command").GetString(), Is.EqualTo("update"));
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.False);
            Assert.That(json.GetProperty("updated").GetBoolean(), Is.False);
            Assert.That(json.GetProperty("error").GetString(), Does.Contain("SHA-256"));
            Assert.That(await File.ReadAllTextAsync(existingSubcore), Is.EqualTo("preserved-subcore-binary"));
            Assert.That(await File.ReadAllTextAsync(existingMcp), Is.EqualTo("preserved-mcp-binary"));
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_FromTarball_WithoutChecksum_SucceedsInTextMode()
    {
        string installDir = Path.Combine(_tempDir, "install");
        string tarballPath = Path.Combine(_tempDir, "subcore-linux-x64.tar.gz");
        await CreateSyntheticTarballAsync(tarballPath,
        [
            ("subcore", "text-mode-subcore"),
            ("subcore-mcp", "text-mode-mcp"),
            ("link/About/About.xml", "<ModMetaData><name>Subcore Link</name></ModMetaData>"),
            ("link/LoadFolders.xml", "<loadFolders><v1.7><li>1.7</li></v1.7></loadFolders>"),
            ("link/1.7/Assemblies/Subcore.Link.dll", "fake-dll-bytes"),
        ]);

        var (exitCode, output) = Cli.Run(
            _homeDir,
            "update",
            "--from-tarball", tarballPath,
            "--install-dir", installDir,
            "--skip-host-refresh");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(output, Does.Contain("Updated Subcore:"));
            Assert.That(output, Does.Contain(installDir));
            Assert.That(output, Does.Contain("Restart"));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(installDir, "subcore")), Is.EqualTo("text-mode-subcore"));
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_FromTarball_WithoutInstallDir_DefaultsToDataHomeSubcore()
    {
        string tarballPath = Path.Combine(_tempDir, "subcore-linux-x64.tar.gz");
        await CreateSyntheticTarballAsync(tarballPath,
        [
            ("subcore", "default-subcore-binary"),
            ("subcore-mcp", "default-mcp-binary"),
            ("link/About/About.xml", "<ModMetaData><name>Subcore Link</name></ModMetaData>"),
            ("link/LoadFolders.xml", "<loadFolders><v1.7><li>1.7</li></v1.7></loadFolders>"),
            ("link/1.7/Assemblies/Subcore.Link.dll", "fake-dll-bytes"),
        ]);

        string expectedDefaultDir = Path.Combine(_homeDir, ".local", "share", "subcore");
        var (exitCode, output) = RunCliWithEnv(
            new Dictionary<string, string?>
            {
                ["HOME"] = _homeDir,
                ["XDG_CONFIG_HOME"] = _homeDir,
                ["XDG_CACHE_HOME"] = _homeDir,
                ["XDG_RUNTIME_DIR"] = _homeDir,
                ["XDG_DATA_HOME"] = null,
                ["SUBCORE_INSTALL_DIR"] = null,
            },
            "update",
            "--from-tarball", tarballPath,
            "--skip-host-refresh",
            "--json");

        JsonElement json = JsonDocument.Parse(output).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("install_dir").GetString(), Is.EqualTo(expectedDefaultDir));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(expectedDefaultDir, "subcore")), Is.EqualTo("default-subcore-binary"));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(expectedDefaultDir, "subcore-mcp")), Is.EqualTo("default-mcp-binary"));
            Assert.That(Directory.Exists(Path.Combine(_homeDir, ".local", "lib", "subcore")), Is.False);
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_FromTarball_RespectsXdgDataHome_AndSubcoreInstallDirEnv()
    {
        string tarballPath = Path.Combine(_tempDir, "subcore-linux-x64.tar.gz");
        await CreateSyntheticTarballAsync(tarballPath,
        [
            ("subcore", "env-subcore-binary"),
            ("subcore-mcp", "env-mcp-binary"),
            ("link/About/About.xml", "<ModMetaData><name>Subcore Link</name></ModMetaData>"),
            ("link/LoadFolders.xml", "<loadFolders><v1.7><li>1.7</li></v1.7></loadFolders>"),
            ("link/1.7/Assemblies/Subcore.Link.dll", "fake-dll-bytes"),
        ]);

        string xdgDataHome = Path.Combine(_tempDir, "xdg-data");
        string expectedXdgDir = Path.Combine(xdgDataHome, "subcore");
        var (xdgCode, xdgOutput) = RunCliWithEnv(
            new Dictionary<string, string?>
            {
                ["HOME"] = _homeDir,
                ["XDG_CONFIG_HOME"] = _homeDir,
                ["XDG_CACHE_HOME"] = _homeDir,
                ["XDG_RUNTIME_DIR"] = _homeDir,
                ["XDG_DATA_HOME"] = xdgDataHome,
                ["SUBCORE_INSTALL_DIR"] = null,
            },
            "update",
            "--from-tarball", tarballPath,
            "--skip-host-refresh",
            "--json");

        JsonElement xdgJson = JsonDocument.Parse(xdgOutput).RootElement;

        string envInstallDir = Path.Combine(_tempDir, "custom-env-install");
        var (envCode, envOutput) = RunCliWithEnv(
            new Dictionary<string, string?>
            {
                ["HOME"] = _homeDir,
                ["XDG_CONFIG_HOME"] = _homeDir,
                ["XDG_CACHE_HOME"] = _homeDir,
                ["XDG_RUNTIME_DIR"] = _homeDir,
                ["XDG_DATA_HOME"] = xdgDataHome,
                ["SUBCORE_INSTALL_DIR"] = envInstallDir,
            },
            "update",
            "--from-tarball", tarballPath,
            "--skip-host-refresh",
            "--json");

        JsonElement envJson = JsonDocument.Parse(envOutput).RootElement;

        using (Assert.EnterMultipleScope())
        {
            Assert.That(xdgCode, Is.EqualTo(0), xdgOutput);
            Assert.That(xdgJson.GetProperty("install_dir").GetString(), Is.EqualTo(expectedXdgDir));
            Assert.That(File.Exists(Path.Combine(expectedXdgDir, "subcore")), Is.True);

            Assert.That(envCode, Is.EqualTo(0), envOutput);
            Assert.That(envJson.GetProperty("install_dir").GetString(), Is.EqualTo(envInstallDir));
            Assert.That(File.Exists(Path.Combine(envInstallDir, "subcore")), Is.True);
        }
    }

    private static (int ExitCode, string Output) RunCliWithEnv(IReadOnlyDictionary<string, string?> envOverrides, params string[] args)
    {
        var start = new ProcessStartInfo("dotnet", [Path.Combine(AppContext.BaseDirectory, "subcore.dll"), .. args])
        {
            RedirectStandardOutput = true,
        };
        foreach ((string key, string? value) in envOverrides)
        {
            if (value is null)
                start.Environment.Remove(key);
            else
                start.Environment[key] = value;
        }

        using var process = Process.Start(start)!;
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }

    private static async Task CreateSyntheticTarballAsync(string destinationPath, IEnumerable<(string Path, string Content)> entries)
    {
        await using FileStream fileStream = File.Create(destinationPath);
        await using GZipStream gzipStream = new(fileStream, CompressionLevel.Fastest);
        await using TarWriter writer = new(gzipStream, TarEntryFormat.Pax);

        foreach ((string entryPath, string content) in entries)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(content);
            PaxTarEntry entry = new(TarEntryType.RegularFile, entryPath)
            {
                DataStream = new MemoryStream(bytes),
            };
            await writer.WriteEntryAsync(entry);
        }
    }
}
