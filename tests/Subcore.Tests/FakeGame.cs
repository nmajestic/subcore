using System.Runtime.Versioning;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;

namespace Subcore.Tests;

[SupportedOSPlatform("linux")]
internal sealed class FakeGame : IDisposable
{
    public const string Ready = """
        log 01.000 "[Subcore Link] active-mods=ludeon.rimworld,subcore.link,test.mod"
        log 04.500 "[Subcore Link] menu-ready"
        log 12.300 "[Subcore Link] map-ready"
        exec sleep 60
        """;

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

    public void Dispose()
    {
        foreach (var profile in TestProfile.Running(Host))
            GameStopper.Stop(profile);
        Directory.Delete(Temp, recursive: true);
    }

    // Default year is in the far future because logs older than the run start are ignored.
    public void Does(string script, bool log = true, string before = "", int year = 2999)
    {
        _hour++;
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
        return Path.Combine(Temp, folder);
    }

    public string Write(string path, string text)
    {
        var file = Path.Combine(Temp, path);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, text);
        return file;
    }
}
