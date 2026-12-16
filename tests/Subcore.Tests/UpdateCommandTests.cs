using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using Subcore.Cli.Commands;
using Subcore.Core;
using Subcore.Core.Build;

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
    public async Task Update_WhenRefreshWritesStderrNoise_StillParsesStdoutJson()
    {
        var (exitCode, output) = await UpdateToScriptAsync("""
            echo 'warning: noisy stderr line' >&2
            echo '{"ok":true,"hosts":[{"id":"claude-code","status":"up_to_date"}]}'
            """);

        JsonElement json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("hosts_refreshed").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("warnings").GetArrayLength(), Is.Zero);
            Assert.That(json.GetProperty("manual_steps").GetArrayLength(), Is.Zero);
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_WhenOneManualHostAmongRefreshedHosts_ReportsRefreshedAndManualStep()
    {
        const string script = """
            echo '{"ok":false,"hosts":[{"id":"claude-code","status":"installed"},{"id":"opencode","status":"manual","detail":"add subcore to opencode.json"}]}'
            exit 1
            """;

        var (jsonCode, jsonOutput) = await UpdateToScriptAsync(script, json: true);
        JsonElement json = JsonDocument.Parse(jsonOutput).RootElement;

        var (textCode, textOutput) = await UpdateToScriptAsync(script, json: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(jsonCode, Is.EqualTo(0), jsonOutput);
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("updated").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("hosts_refreshed").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("warnings").GetArrayLength(), Is.Zero);
            JsonElement manualSteps = json.GetProperty("manual_steps");
            Assert.That(manualSteps.GetArrayLength(), Is.EqualTo(1));
            Assert.That(manualSteps[0].GetProperty("id").GetString(), Is.EqualTo("opencode"));
            Assert.That(manualSteps[0].GetProperty("detail").GetString(), Is.EqualTo("add subcore to opencode.json"));

            Assert.That(textCode, Is.EqualTo(0), textOutput);
            Assert.That(textOutput, Does.Contain("Host plugins/MCP configs refreshed."));
            Assert.That(textOutput, Does.Contain("One step left for opencode: add subcore to opencode.json"));
            Assert.That(textOutput, Does.Not.Contain("Warning:"));
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_WhenOnlyManualHosts_SucceedsAndReportsManualStepsWithoutWarning()
    {
        const string script = """
            echo '{"ok":false,"hosts":[{"id":"cursor","status":"manual","detail":"edit mcp.json"}]}'
            exit 1
            """;

        var (jsonCode, jsonOutput) = await UpdateToScriptAsync(script, json: true);
        JsonElement json = JsonDocument.Parse(jsonOutput).RootElement;

        var (textCode, textOutput) = await UpdateToScriptAsync(script, json: false);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(jsonCode, Is.EqualTo(0), jsonOutput);
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("updated").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("hosts_refreshed").GetBoolean(), Is.False);
            Assert.That(json.GetProperty("warnings").GetArrayLength(), Is.Zero);
            JsonElement manualSteps = json.GetProperty("manual_steps");
            Assert.That(manualSteps.GetArrayLength(), Is.EqualTo(1));
            Assert.That(manualSteps[0].GetProperty("id").GetString(), Is.EqualTo("cursor"));
            Assert.That(manualSteps[0].GetProperty("detail").GetString(), Is.EqualTo("edit mcp.json"));

            Assert.That(textCode, Is.EqualTo(0), textOutput);
            Assert.That(textOutput, Does.Not.Contain("Host plugins/MCP configs refreshed."));
            Assert.That(textOutput, Does.Contain("One step left for cursor: edit mcp.json"));
            Assert.That(textOutput, Does.Not.Contain("Warning:"));
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_WhenRefreshFailsWithoutJson_WarnsWithOutputIncludingStderr()
    {
        var (exitCode, output) = await UpdateToScriptAsync("""
            echo 'fatal: host refresh crashed' >&2
            exit 1
            """);

        JsonElement json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("updated").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("hosts_refreshed").GetBoolean(), Is.False);
            Assert.That(json.GetProperty("manual_steps").GetArrayLength(), Is.Zero);
            Assert.That(json.GetProperty("warnings").GetArrayLength(), Is.EqualTo(1));
            Assert.That(
                json.GetProperty("warnings")[0].GetString(),
                Does.Contain("fatal: host refresh crashed").And.Contain("run 'subcore install' to try again"));
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_WhenRefreshFailsWithJsonAndNoManualHosts_WarnsWithOutputIncludingStderr()
    {
        var (exitCode, output) = await UpdateToScriptAsync("""
            echo 'stderr detail' >&2
            echo '{"ok":false,"hosts":[{"id":"claude-code","status":"skipped"}]}'
            exit 1
            """);

        JsonElement json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("updated").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("hosts_refreshed").GetBoolean(), Is.False);
            Assert.That(json.GetProperty("manual_steps").GetArrayLength(), Is.Zero);
            Assert.That(json.GetProperty("warnings").GetArrayLength(), Is.EqualTo(1));
            Assert.That(
                json.GetProperty("warnings")[0].GetString(),
                Does.Contain("stderr detail").And.Contain("run 'subcore install' to try again"));
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_WhenRefreshFailsWithJsonErrorObject_WarnsWithErrorTextNotRawJson()
    {
        var (exitCode, output) = await UpdateToScriptAsync("""
            echo '{"ok":false,"error":"Role bad"}'
            exit 1
            """);

        JsonElement json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("updated").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("hosts_refreshed").GetBoolean(), Is.False);
            Assert.That(json.GetProperty("manual_steps").GetArrayLength(), Is.Zero);
            Assert.That(json.GetProperty("warnings").GetArrayLength(), Is.EqualTo(1));
            string warning = json.GetProperty("warnings")[0].GetString()!;
            Assert.That(warning, Is.EqualTo("Host refresh failed: Role bad (run 'subcore install' to try again)"));
            Assert.That(warning, Does.Not.Contain("{\"ok\""));
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_WhenRefreshFailsWithFailedHostInHostsArray_WarnsWithHostNameAndDetail()
    {
        var (exitCode, output) = await UpdateToScriptAsync("""
            echo '{"ok":false,"error":"One or more hosts failed.","hosts":[{"id":"claude-code","status":"installed"},{"id":"cursor","status":"failed","detail":"Permission denied."},{"id":"opencode","status":"error","detail":"config unreadable"}]}'
            exit 1
            """);

        JsonElement json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("updated").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("hosts_refreshed").GetBoolean(), Is.False);
            Assert.That(json.GetProperty("manual_steps").GetArrayLength(), Is.Zero);
            Assert.That(json.GetProperty("warnings").GetArrayLength(), Is.EqualTo(1));
            string warning = json.GetProperty("warnings")[0].GetString()!;
            Assert.That(
                warning,
                Is.EqualTo("Host refresh failed: cursor: Permission denied; opencode: config unreadable (run 'subcore install' to try again)"));
            Assert.That(warning, Does.Not.Contain("{"));
            Assert.That(warning, Does.Not.Contain(".."));
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_WhenRefreshExitsZeroWithEmptyOutput_WarnsUnreadableResult()
    {
        var (exitCode, output) = await UpdateToScriptAsync("exit 0");

        JsonElement json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("updated").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("hosts_refreshed").GetBoolean(), Is.False);
            Assert.That(json.GetProperty("manual_steps").GetArrayLength(), Is.Zero);
            Assert.That(json.GetProperty("warnings").GetArrayLength(), Is.EqualTo(1));
            string warning = json.GetProperty("warnings")[0].GetString()!;
            Assert.That(warning, Does.Contain("could not read").And.Contain("subcore install"));
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_WhenRefreshExitsZeroWithNonJsonOutput_WarnsUnreadableResult()
    {
        var (exitCode, output) = await UpdateToScriptAsync("""
            echo 'installed everything probably'
            exit 0
            """);

        JsonElement json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("updated").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("hosts_refreshed").GetBoolean(), Is.False);
            Assert.That(json.GetProperty("manual_steps").GetArrayLength(), Is.Zero);
            Assert.That(json.GetProperty("warnings").GetArrayLength(), Is.EqualTo(1));
            string warning = json.GetProperty("warnings")[0].GetString()!;
            Assert.That(warning, Does.Contain("could not read").And.Contain("subcore install"));
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_WhenRefreshFailsWithPlainTextOutput_WarnsWithPlainText()
    {
        var (exitCode, output) = await UpdateToScriptAsync("""
            echo 'plain text failure'
            exit 1
            """);

        JsonElement json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("updated").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("hosts_refreshed").GetBoolean(), Is.False);
            Assert.That(json.GetProperty("manual_steps").GetArrayLength(), Is.Zero);
            Assert.That(json.GetProperty("warnings").GetArrayLength(), Is.EqualTo(1));
            Assert.That(
                json.GetProperty("warnings")[0].GetString(),
                Is.EqualTo("Host refresh failed: plain text failure (run 'subcore install' to try again)"));
        }
    }

    [Test]
    [Platform("Linux")]
    public async Task Update_WhenRefreshExitsZeroWithOnlySkippedHosts_StaysSilent()
    {
        var (exitCode, output) = await UpdateToScriptAsync("""
            echo '{"ok":true,"hosts":[{"id":"cursor","status":"skipped"}]}'
            """);

        JsonElement json = JsonDocument.Parse(output).RootElement;
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exitCode, Is.EqualTo(0), output);
            Assert.That(json.GetProperty("ok").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("updated").GetBoolean(), Is.True);
            Assert.That(json.GetProperty("hosts_refreshed").GetBoolean(), Is.False);
            Assert.That(json.GetProperty("warnings").GetArrayLength(), Is.Zero);
            Assert.That(json.GetProperty("manual_steps").GetArrayLength(), Is.Zero);
        }
    }

    [TestCase("{\"ok\":false,\"error\":\"Role bad\"}", "Role bad (run 'subcore install' to try again)")]
    [TestCase("{\"ok\":false,\"error\":\"Role bad.\"}", "Role bad (run 'subcore install' to try again)")]
    public void ParseHostRefresh_FailsWithJsonErrorObject_UsesErrorText(string stdout, string expectedMessage)
    {
        var ex = Assert.Throws<SubcoreException>(() =>
            UpdateCommand.ParseHostRefresh(new ToolResult(1, stdout, stdout)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(ex!.Message, Is.EqualTo(expectedMessage));
            Assert.That(ex.Message, Does.Not.Contain(".."));
        }
    }

    [Test]
    public void ParseHostRefresh_FailsWithFailedHosts_NamesEachFailedHostAndDetail()
    {
        const string stdout = """
            {"ok":false,"hosts":[{"id":"claude-code","status":"installed"},{"id":"cursor","status":"failed","detail":"Permission denied."},{"id":"opencode","status":"error"}]}
            """;

        var ex = Assert.Throws<SubcoreException>(() =>
            UpdateCommand.ParseHostRefresh(new ToolResult(1, stdout, stdout)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(
                ex!.Message,
                Is.EqualTo("cursor: Permission denied; opencode: error (run 'subcore install' to try again)"));
            Assert.That(ex.Message, Does.Not.Contain("{"));
            Assert.That(ex.Message, Does.Not.Contain(".."));
        }
    }

    [TestCase("")]
    [TestCase("not json output")]
    [TestCase("{\"ok\":true}")]
    public void ParseHostRefresh_ExitsZeroWithoutReadableHosts_ThrowsUnreadableWarning(string stdout)
    {
        var ex = Assert.Throws<SubcoreException>(() =>
            UpdateCommand.ParseHostRefresh(new ToolResult(0, stdout, stdout)));

        Assert.That(ex!.Message, Does.Contain("could not read").And.Contain("subcore install"));
    }

    [Test]
    public void ParseHostRefresh_FailsWithPlainTextOrEmptyOutput_UsesOutputOrExitCode()
    {
        var plain = Assert.Throws<SubcoreException>(() =>
            UpdateCommand.ParseHostRefresh(new ToolResult(1, "plain text failure", "plain text failure")));
        var empty = Assert.Throws<SubcoreException>(() =>
            UpdateCommand.ParseHostRefresh(new ToolResult(2, string.Empty, string.Empty)));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(plain!.Message, Is.EqualTo("plain text failure (run 'subcore install' to try again)"));
            Assert.That(empty!.Message, Is.EqualTo("exit code 2 (run 'subcore install' to try again)"));
        }
    }

    [Test]
    public void ParseHostRefresh_ExitsZeroWithStatusFromNewerVersion_DoesNotThrow()
    {
        const string stdout = """{"ok":true,"hosts":[{"id":"codex","status":"installed"},{"id":"cursor","status":"deferred"}]}""";

        Assert.That(UpdateCommand.ParseHostRefresh(new ToolResult(0, stdout, stdout)).Refreshed, Is.True);
    }

    [Test]
    public void ParseHostRefresh_ExitsZeroWithOnlySkippedHosts_ReturnsNotRefreshedWithoutThrowing()
    {
        const string stdout = """{"ok":true,"hosts":[{"id":"cursor","status":"skipped"}]}""";
        var result = UpdateCommand.ParseHostRefresh(new ToolResult(0, stdout, stdout));

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.Refreshed, Is.False);
            Assert.That(result.ManualSteps, Is.Empty);
        }
    }

    [Test]
    [Platform("Linux")]
    public void ToolRunner_KeepsOutputMergedAndStandardOutputClean()
    {
        var result = new ToolRunner(capture: true).Run(
            "/bin/sh",
            ["-c", "echo stdout-line; echo stderr-line >&2"],
            _tempDir);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(result.ExitCode, Is.EqualTo(0));
            Assert.That(result.Output, Does.Contain("stdout-line").And.Contain("stderr-line"));
            Assert.That(result.StandardOutput, Is.EqualTo("stdout-line"));
        }
    }

    private async Task<(int ExitCode, string Output)> UpdateToScriptAsync(string newSubcore, bool json = true)
    {
        string runDir = Path.Combine(_tempDir, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(runDir);
        string tarballPath = Path.Combine(runDir, "subcore-linux-x64.tar.gz");
        await CreateSyntheticTarballAsync(tarballPath,
        [
            ("subcore", "#!/bin/sh\n" + newSubcore),
            ("subcore-mcp", "new-mcp-binary"),
        ]);
        List<string> args = ["update", "--from-tarball", tarballPath, "--install-dir", Path.Combine(runDir, "install")];
        if (json)
            args.Add("--json");
        return Cli.Run(_homeDir, [.. args]);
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
