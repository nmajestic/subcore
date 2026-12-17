using System.Diagnostics;
using System.Text.Json;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;

namespace Subcore.Tests;

internal sealed class FakeGame : IDisposable
{
    public const string Ready = """
        log 01.000 "[Subcore Link] active-mods=ludeon.rimworld,subcore.link,test.mod"
        log 04.500 "[Subcore Link] menu-ready"
        log 12.300 "[Subcore Link] map-ready"
        exec sleep 60
        """;

    private const string StubBaseName = "RimWorldWin64";

    private int _hour = 10;

    public FakeGame()
    {
        Host = new HostEnvironment(Temp, name => name is "XDG_CACHE_HOME" or "XDG_RUNTIME_DIR" or "APPDATA" or "LOCALAPPDATA" ? Temp : null);
        Write("game/Version.txt", "1.7.5028 rev893");
        Write("game/Assembly-CSharp.dll", "");
        Write("game/Data/Core/About/About.xml", "<ModMetaData><packageId>Ludeon.RimWorld</packageId></ModMetaData>");
    }

    public string Temp { get; } = Directory.CreateTempSubdirectory("subcore-test-").FullName;

    public string Folder => Path.Combine(Temp, "game");

    public HostEnvironment Host { get; }

    public static string StubExecutablePath =>
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? $"{StubBaseName}.exe" : StubBaseName);

    public Dictionary<string, string?> McpEnvironment(string modsDir, string projectsDir) => new()
    {
        ["HOME"] = Temp,
        ["USERPROFILE"] = Temp,
        ["XDG_CONFIG_HOME"] = Path.Combine(Temp, "config"),
        ["APPDATA"] = Path.Combine(Temp, "config"),
        ["XDG_CACHE_HOME"] = Temp,
        ["XDG_RUNTIME_DIR"] = Temp,
        ["LOCALAPPDATA"] = Temp,
        ["SUBCORE_GAME_DIR"] = Folder,
        ["SUBCORE_MODS_DIR"] = modsDir,
        ["SUBCORE_PROJECTS_DIR"] = projectsDir,
    };

    public static int StartIdleProcess(ProfileLock held, string workingDir, int seconds = 60) =>
        held.Start(StubExecutablePath, ["--sleep-seconds", seconds.ToString(System.Globalization.CultureInfo.InvariantCulture)], workingDir);

    public static Process StartIdleProcess(int seconds = 60)
    {
        var psi = new ProcessStartInfo(StubExecutablePath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("--sleep-seconds");
        psi.ArgumentList.Add(seconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return Process.Start(psi)!;
    }

    public static void KillProcess(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    public static void InstallStubInto(string destinationDir)
    {
        Directory.CreateDirectory(destinationDir);
        string[] files =
        [
            OperatingSystem.IsWindows() ? $"{StubBaseName}.exe" : StubBaseName,
            $"{StubBaseName}.dll",
            $"{StubBaseName}.runtimeconfig.json",
            $"{StubBaseName}.deps.json",
        ];

        foreach (var fileName in files)
        {
            var source = Path.Combine(AppContext.BaseDirectory, fileName);
            var target = Path.Combine(destinationDir, fileName);
            if (File.Exists(source) && !File.Exists(target))
                File.Copy(source, target);
        }
    }

    public static void WriteStubScript(string destinationDir, int year, int hour, bool writeLogHeader, string before, string script)
    {
        var payload = JsonSerializer.Serialize(new
        {
            Year = year,
            Hour = hour,
            WriteLogHeader = writeLogHeader,
            Before = before,
            Script = script,
        });

        var scriptPath = Path.Combine(destinationDir, "fake-game-script.json");
        var tempPath = Path.Combine(destinationDir, $"fake-game-script-{Guid.NewGuid():N}.tmp");
        File.WriteAllText(tempPath, payload);
        File.Move(tempPath, scriptPath, overwrite: true);
    }

    public void Dispose()
    {
        foreach (var profile in TestProfile.Running(Host))
            GameStopper.Stop(profile);
        DeleteDirectoryWithRetry(Temp);
    }

    // Default year is in the far future because logs older than the run start are ignored.
    public void Does(string script, bool log = true, string before = "", int year = 2999)
    {
        _hour++;
        if (OperatingSystem.IsWindows())
        {
            InstallStubInto(Folder);
            WriteStubScript(Folder, year, _hour, log, before, script);
            return;
        }

        var file = Write("game/RimWorld", $$"""
            #!/bin/sh
            log() { echo "{{year}}-12-14 {{_hour}}:00:$1 ${4:- INFO} [${3:-Verse}] $2" >> Player.log; }
            cd "$XDG_CONFIG_HOME/unity3d/Ludeon Studios/RimWorld by Ludeon Studios" && mkdir -p Logs Crashes && cd Logs || exit 1
            {{before}}
            {{(log ? $$"""printf 'Started:   {{year}}-12-14 {{_hour}}:00:00.000 +00:00\nProcess:   pid %s\n\n' $$ > Player.log""" : "")}}
            {{script}}
            """);
        File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    public string WriteMod(string folder, string id = "test.mod")
    {
        Write($"{folder}/About/About.xml", $"""
            <ModMetaData><packageId>{id}</packageId><supportedVersions><li>1.7</li></supportedVersions></ModMetaData>
            """);
        return Path.GetFullPath(Path.Combine(Temp, folder));
    }

    public string Write(string path, string text)
    {
        var file = Path.Combine(Temp, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }

    internal static void DeleteDirectoryWithRetry(string path)
    {
        if (!Directory.Exists(path))
            return;

        var deadline = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                ClearReadOnlyAttributes(path);
                Directory.Delete(path, recursive: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && deadline.Elapsed < TimeSpan.FromSeconds(3))
            {
                Thread.Sleep(50);
            }
        }
    }

    private static void ClearReadOnlyAttributes(string rootDir)
    {
        if (!Directory.Exists(rootDir))
            return;

        foreach (var entry in Directory.EnumerateFileSystemEntries(rootDir, "*", SearchOption.AllDirectories))
        {
            try
            {
                var attrs = File.GetAttributes(entry);
                if ((attrs & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(entry, attrs & ~FileAttributes.ReadOnly);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
