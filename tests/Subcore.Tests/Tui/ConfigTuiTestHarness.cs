using Hex1b;
using Hex1b.Automation;
using Subcore.Cli.Tui;
using Subcore.Core.Configuration;
using Subcore.Core.Mods;

namespace Subcore.Tests.Tui;

internal sealed class ConfigTuiTestHarness : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();

    private ConfigTuiTestHarness(
        string tempDir,
        HostEnvironment host,
        ConfigTuiState state,
        Hex1bTerminal terminal)
    {
        TempDir = tempDir;
        Host = host;
        State = state;
        Terminal = terminal;
        Automator = new Hex1bTerminalAutomator(terminal, defaultTimeout: TimeSpan.FromSeconds(5));
        RunTask = terminal.RunAsync(_cts.Token);
    }

    public string TempDir { get; }

    public HostEnvironment Host { get; }

    public ConfigTuiState State { get; }

    public Hex1bTerminal Terminal { get; }

    public Hex1bTerminalAutomator Automator { get; }

    public Task RunTask { get; }

    public static ConfigTuiTestHarness StartGlobal(
        SubcoreConfig? config = null,
        int width = 120,
        int height = 36,
        IReadOnlyList<IConfigTuiTab>? tabs = null)
    {
        var tempDir = Directory.CreateTempSubdirectory("subcore-tui-test-").FullName;
        var host = CreateIsolatedHost(tempDir);
        var configPath = SubcoreConfig.FilePath(host);
        var initialConfig = config ?? new SubcoreConfig();
        var state = ConfigTuiState.CreateGlobal(host, configPath, initialConfig);
        var terminal = ConfigTuiApp.BuildHeadlessTerminal(state, width, height, tabs: tabs);
        return new ConfigTuiTestHarness(tempDir, host, state, terminal);
    }

    public static ConfigTuiTestHarness StartMod(
        ModConfig? modConfig = null,
        SubcoreConfig? globalConfig = null,
        string modFolderName = "TestMod",
        int width = 120,
        int height = 36,
        IModConfigTuiView? modView = null)
    {
        var tempDir = Directory.CreateTempSubdirectory("subcore-tui-mod-test-").FullName;
        var host = CreateIsolatedHost(tempDir);
        var globalPath = SubcoreConfig.FilePath(host);
        var modDir = Path.Combine(tempDir, "mods", modFolderName);
        Directory.CreateDirectory(modDir);
        var modConfigPath = Path.Combine(modDir, ModConfig.FileName);
        var state = ConfigTuiState.CreateMod(
            host,
            globalPath,
            globalConfig ?? new SubcoreConfig(),
            modDir,
            modConfigPath,
            modConfig ?? new ModConfig());
        var terminal = ConfigTuiApp.BuildHeadlessTerminal(state, width, height, modView: modView);
        return new ConfigTuiTestHarness(tempDir, host, state, terminal);
    }

    public string GetScreenText() => Automator.CreateSnapshot().GetScreenText();

    public Task WaitForExitAsync(TimeSpan? timeout = null) =>
        RunTask.WaitAsync(timeout ?? TimeSpan.FromSeconds(5));

    public async ValueTask DisposeAsync()
    {
        if (!RunTask.IsCompleted)
        {
            await _cts.CancelAsync();
            try
            {
                await RunTask.WaitAsync(TimeSpan.FromSeconds(5));
            }
            catch (OperationCanceledException)
            {
            }
        }

        await Terminal.DisposeAsync();
        _cts.Dispose();

        try
        {
            if (Directory.Exists(TempDir))
                Directory.Delete(TempDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static HostEnvironment CreateIsolatedHost(string tempDir)
    {
        var home = Path.Combine(tempDir, "home");
        var xdgConfig = Path.Combine(tempDir, "xdg-config");
        var appData = Path.Combine(tempDir, "appdata");
        var localAppData = Path.Combine(tempDir, "localappdata");
        var xdgCache = Path.Combine(tempDir, "xdg-cache");

        Directory.CreateDirectory(home);
        Directory.CreateDirectory(xdgConfig);
        Directory.CreateDirectory(appData);
        Directory.CreateDirectory(localAppData);
        Directory.CreateDirectory(xdgCache);

        return new HostEnvironment(
            home,
            name => name switch
            {
                "HOME" => home,
                "XDG_CONFIG_HOME" => xdgConfig,
                "APPDATA" => appData,
                "LOCALAPPDATA" => localAppData,
                "XDG_CACHE_HOME" => xdgCache,
                _ => null,
            });
    }
}
