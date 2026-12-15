using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using NUnit.Framework;
using Subcore.Core.Release;

namespace Subcore.Tests;

public class ReleaseUpdaterTests
{
    private string _tempDir = null!;

    [SetUp]
    public void SetUp()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"subcore-release-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    [TearDown]
    public void TearDown()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Test]
    public void CompareSemVer_OrdersPrereleaseAndStableCorrectly()
    {
        using (Assert.EnterMultipleScope())
        {
            Assert.That(ReleaseUpdater.CompareSemVer("0.9.0-dev", "0.9.0"), Is.LessThan(0));
            Assert.That(ReleaseUpdater.CompareSemVer("0.9.0", "1.0.0"), Is.LessThan(0));
            Assert.That(ReleaseUpdater.CompareSemVer("0.9.0-dev", "1.0.0"), Is.LessThan(0));
            Assert.That(ReleaseUpdater.CompareSemVer("v1.0.1", "1.0.0"), Is.GreaterThan(0));
            Assert.That(ReleaseUpdater.CompareSemVer("0.9.0-rc.1", "0.9.0-rc.2"), Is.LessThan(0));
            Assert.That(ReleaseUpdater.CompareSemVer("v0.7.0", "0.7.0"), Is.EqualTo(0));
        }
    }

    [Test]
    public void ParseChecksumForAsset_And_VerifySha256_Work()
    {
        string filePath = Path.Combine(_tempDir, "sample.bin");
        byte[] payload = Encoding.UTF8.GetBytes("subcore-release-payload");
        File.WriteAllBytes(filePath, payload);

        string expectedHex = Convert.ToHexStringLower(SHA256.HashData(payload));
        string checksums = $"{expectedHex}  {ReleaseUpdater.LinuxTarballAssetName}\n{new string('a', 64)}  other.tar.gz\n";

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ReleaseUpdater.ParseChecksumForAsset(checksums, ReleaseUpdater.LinuxTarballAssetName), Is.EqualTo(expectedHex));
            Assert.That(ReleaseUpdater.ParseChecksumForAsset(checksums, "missing.tar.gz"), Is.Null);
            Assert.That(ReleaseUpdater.VerifySha256(filePath, expectedHex.ToUpperInvariant()), Is.True);
            Assert.That(ReleaseUpdater.VerifySha256(filePath, new string('0', 64)), Is.False);
        }
    }

    [Test]
    public async Task CheckForUpdateAsync_DetectsUpdateAvailable_AndUpToDate()
    {
        const string json = """
            {
              "tag_name": "v0.8.0",
              "body": "Release notes for 0.8.0",
              "published_at": "2026-12-14T12:00:00Z",
              "assets": [
                {
                  "name": "subcore-linux-x64.tar.gz",
                  "browser_download_url": "https://example.test/subcore-linux-x64.tar.gz"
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
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        });
        using HttpClient client = new(handler);

        UpdateCheckResult available = await ReleaseUpdater.CheckForUpdateAsync("0.7.0-dev", httpClient: client, rid: ReleaseUpdater.LinuxRid);
        UpdateCheckResult upToDate = await ReleaseUpdater.CheckForUpdateAsync("0.8.0", httpClient: client, rid: ReleaseUpdater.LinuxRid);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(handler.LastUserAgent, Does.Contain("subcore"));
            Assert.That(available.Ok, Is.True);
            Assert.That(available.UpdateAvailable, Is.True);
            Assert.That(available.LatestVersion, Is.EqualTo("0.8.0"));
            Assert.That(available.Release?.TarballUrl, Is.EqualTo("https://example.test/subcore-linux-x64.tar.gz"));
            Assert.That(available.Release?.ChecksumsUrl, Is.EqualTo("https://example.test/SHA256SUMS.txt"));
            Assert.That(available.Release?.ReleaseNotes, Is.EqualTo("Release notes for 0.8.0"));

            Assert.That(upToDate.Ok, Is.True);
            Assert.That(upToDate.UpdateAvailable, Is.False);
        }
    }

    [Test]
    public async Task ApplyFromTarballAsync_RejectsChecksumMismatch_WithoutModifyingInstallDir()
    {
        string installDir = Path.Combine(_tempDir, "install");
        string binDir = Path.Combine(_tempDir, "bin");
        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(binDir);

        string existingSubcore = Path.Combine(installDir, "subcore");
        await File.WriteAllTextAsync(existingSubcore, "old-subcore");

        string tarballPath = Path.Combine(_tempDir, "subcore-linux-x64.tar.gz");
        await CreateTestTarGzAsync(tarballPath,
        [
            ("subcore", "new-subcore"),
            ("subcore-mcp", "new-mcp"),
            ("link/About/About.xml", "<ModMetaData><name>Subcore Link</name></ModMetaData>")
        ]);

        UpdateApplyResult result = await ReleaseUpdater.ApplyFromTarballAsync(
            tarballPath,
            new string('f', 64),
            installDir,
            binDir,
            "0.7.0",
            "0.8.0");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Updated, Is.False);
            Assert.That(result.Error, Does.Contain("SHA-256"));
            Assert.That(await File.ReadAllTextAsync(existingSubcore), Is.EqualTo("old-subcore"));
        }
    }

    [Test]
    public async Task ApplyFromTarballAsync_RejectsPathTraversal()
    {
        string installDir = Path.Combine(_tempDir, "install");
        string binDir = Path.Combine(_tempDir, "bin");
        string tarballPath = Path.Combine(_tempDir, "traversal.tar.gz");

        await CreateTestTarGzAsync(tarballPath,
        [
            ("../evil", "pwned"),
            ("subcore", "new-subcore"),
            ("subcore-mcp", "new-mcp")
        ]);

        string sha256 = ComputeSha256(tarballPath);

        UpdateApplyResult result = await ReleaseUpdater.ApplyFromTarballAsync(
            tarballPath,
            sha256,
            installDir,
            binDir,
            "0.7.0",
            "0.8.0");

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Ok, Is.False);
            Assert.That(result.Updated, Is.False);
            Assert.That(result.Error, Does.Contain(".."));
            Assert.That(File.Exists(Path.Combine(_tempDir, "evil")), Is.False);
        }
    }

    [Test]
    public async Task ApplyFromTarballAsync_AtomicallyReplacesExistingBinariesLinkAndSymlinks()
    {
        if (OperatingSystem.IsWindows())
            Assert.Ignore("POSIX symlink replacement test targets Linux.");

        string installDir = Path.Combine(_tempDir, "install");
        string binDir = Path.Combine(_tempDir, "bin");
        Directory.CreateDirectory(installDir);
        Directory.CreateDirectory(binDir);
        Directory.CreateDirectory(Path.Combine(installDir, "link", "About"));

        await File.WriteAllTextAsync(Path.Combine(installDir, "subcore"), "old-subcore");
        await File.WriteAllTextAsync(Path.Combine(installDir, "subcore-mcp"), "old-mcp");
        await File.WriteAllTextAsync(Path.Combine(installDir, "link", "About", "About.xml"), "old-about");
        File.CreateSymbolicLink(Path.Combine(binDir, "subcore"), Path.Combine(installDir, "subcore"));
        File.CreateSymbolicLink(Path.Combine(binDir, "subcore-mcp"), Path.Combine(installDir, "subcore-mcp"));

        string tarballPath = Path.Combine(_tempDir, "subcore-linux-x64.tar.gz");
        await CreateTestTarGzAsync(tarballPath,
        [
            ("subcore", "#!/bin/sh\necho new-subcore\n"),
            ("subcore-mcp", "#!/bin/sh\necho new-mcp\n"),
            ("link/About/About.xml", "<ModMetaData><name>Subcore Link v0.8</name></ModMetaData>")
        ]);

        string sha256 = ComputeSha256(tarballPath);
        string? refreshedWithPath = null;

        UpdateApplyResult result = await ReleaseUpdater.ApplyFromTarballAsync(
            tarballPath,
            sha256,
            installDir,
            binDir,
            "0.7.0",
            "0.8.0",
            releaseNotes: "Updated!",
            refreshHosts: subcorePath =>
            {
                refreshedWithPath = subcorePath;
                return true;
            });

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Ok, Is.True, result.Error);
            Assert.That(result.Updated, Is.True);
            Assert.That(result.HostsRefreshed, Is.True);
            Assert.That(result.RestartMcpReminder, Is.True);
            Assert.That(result.ReleaseNotes, Is.EqualTo("Updated!"));
            Assert.That(refreshedWithPath, Is.EqualTo(Path.Combine(binDir, "subcore")));

            Assert.That(await File.ReadAllTextAsync(Path.Combine(installDir, "subcore")), Does.Contain("new-subcore"));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(installDir, "subcore-mcp")), Does.Contain("new-mcp"));
            Assert.That(await File.ReadAllTextAsync(Path.Combine(installDir, "link", "About", "About.xml")), Does.Contain("Subcore Link v0.8"));

            Assert.That(File.ResolveLinkTarget(Path.Combine(binDir, "subcore"), returnFinalTarget: false)?.FullName, Is.EqualTo(Path.Combine(installDir, "subcore")));
            Assert.That(File.ResolveLinkTarget(Path.Combine(binDir, "subcore-mcp"), returnFinalTarget: false)?.FullName, Is.EqualTo(Path.Combine(installDir, "subcore-mcp")));
        }
    }

    [Test]
    public async Task InstallScript_PassesSyntaxCheck_AndInstallsFromTarball()
    {
        if (OperatingSystem.IsWindows())
            Assert.Ignore("install.sh targets Linux x86_64.");

        string scriptPath = Path.Combine(Repo.Root, "scripts", "install.sh");
        Assert.That(scriptPath, Does.Exist);

        (int syntaxCode, string _, string syntaxErr) = await RunProcessAsync("bash", ["-n", scriptPath]);
        Assert.That(syntaxCode, Is.EqualTo(0), $"bash -n failed: {syntaxErr}");

        string tarballPath = Path.Combine(_tempDir, "subcore-linux-x64.tar.gz");
        await CreateTestTarGzAsync(tarballPath,
        [
            ("subcore", "#!/usr/bin/env bash\necho subcore-ok\n"),
            ("subcore-mcp", "#!/usr/bin/env bash\necho subcore-mcp-ok\n"),
            ("link/About/About.xml", "<ModMetaData><name>Subcore Link</name></ModMetaData>")
        ]);
        string sha256 = ComputeSha256(tarballPath);

        string installDir = Path.Combine(_tempDir, "sh-install");
        string binDir = Path.Combine(_tempDir, "sh-bin");

        var env = new Dictionary<string, string>
        {
            ["SUBCORE_INSTALL_DIR"] = installDir,
            ["SUBCORE_BIN_DIR"] = binDir
        };

        (int exitCode, string stdout, string stderr) = await RunProcessAsync(
            "bash",
            [scriptPath, "--from-tarball", tarballPath, "--checksum", sha256, "--skip-host-install"],
            env);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), $"install.sh failed:\nSTDOUT:\n{stdout}\nSTDERR:\n{stderr}");
            Assert.That(Path.Combine(installDir, "subcore"), Does.Exist);
            Assert.That(Path.Combine(installDir, "subcore-mcp"), Does.Exist);
            Assert.That(Path.Combine(installDir, "link", "About", "About.xml"), Does.Exist);
            Assert.That(File.ResolveLinkTarget(Path.Combine(binDir, "subcore"), returnFinalTarget: false)?.FullName, Is.EqualTo(Path.Combine(installDir, "subcore")));
            Assert.That(File.ResolveLinkTarget(Path.Combine(binDir, "subcore-mcp"), returnFinalTarget: false)?.FullName, Is.EqualTo(Path.Combine(installDir, "subcore-mcp")));
        }

        // Verify bad checksum is rejected by install.sh.
        (int badCode, string _, string badErr) = await RunProcessAsync(
            "bash",
            [scriptPath, "--from-tarball", tarballPath, "--checksum", new string('0', 64), "--skip-host-install"],
            env);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(badCode, Is.Not.EqualTo(0));
            Assert.That(badErr, Does.Contain("checksum mismatch"));
        }
    }

    private static async Task CreateTestTarGzAsync(string outputPath, IEnumerable<(string EntryName, string Content)> entries)
    {
        await using FileStream fs = File.Create(outputPath);
        await using GZipStream gzip = new(fs, CompressionMode.Compress);
        await using TarWriter writer = new(gzip, TarEntryFormat.Pax);

        foreach ((string entryName, string content) in entries)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(content);
            PaxTarEntry entry = new(TarEntryType.RegularFile, entryName)
            {
                DataStream = new MemoryStream(bytes)
            };
            await writer.WriteEntryAsync(entry);
        }
    }

    private static string ComputeSha256(string filePath)
    {
        using FileStream stream = File.OpenRead(filePath);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    private static async Task<(int ExitCode, string Stdout, string Stderr)> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> args,
        IReadOnlyDictionary<string, string>? env = null)
    {
        ProcessStartInfo psi = new(fileName)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };

        foreach (string arg in args)
            psi.ArgumentList.Add(arg);

        if (env is not null)
        {
            foreach ((string key, string value) in env)
                psi.Environment[key] = value;
        }

        using Process process = Process.Start(psi)!;
        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();

        return (process.ExitCode, await stdoutTask, await stderrTask);
    }

    private sealed class MockHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        public string? LastUserAgent { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastUserAgent = request.Headers.UserAgent.ToString();
            return Task.FromResult(responder(request));
        }
    }
}
