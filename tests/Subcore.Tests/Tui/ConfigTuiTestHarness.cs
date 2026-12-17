using System.Text.RegularExpressions;
using Hex1b;
using Hex1b.Automation;
using NUnit.Framework;
using Subcore.Cli.Tui;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;
using Subcore.Core.Mods;

namespace Subcore.Tests.Tui;

internal sealed class ConfigTuiTestHarness : IAsyncDisposable
{
    private readonly CancellationTokenSource _cts = new();

    private ConfigTuiTestHarness(
        string tempDir,
        HostEnvironment host,
        ConfigTuiState state,
        Hex1bTerminal terminal,
        HeadlessPresentationAdapter presentation)
    {
        TempDir = tempDir;
        Host = host;
        State = state;
        Terminal = terminal;
        Presentation = presentation;
        Automator = new Hex1bTerminalAutomator(terminal, defaultTimeout: TimeSpan.FromSeconds(5));
        RunTask = terminal.RunAsync(_cts.Token);
    }

    public string TempDir { get; }

    public HostEnvironment Host { get; }

    public ConfigTuiState State { get; }

    public Hex1bTerminal Terminal { get; }

    public HeadlessPresentationAdapter Presentation { get; }

    public Hex1bTerminalAutomator Automator { get; }

    public Task RunTask { get; }

    public static ConfigTuiTestHarness StartGlobal(
        SubcoreConfig? config = null,
        int width = 120,
        int height = 36,
        IReadOnlyList<IConfigTuiTab>? tabs = null,
        SystemPaths? system = null,
        Func<HostEnvironment, SubcoreConfig, SystemPaths, ProviderAvailabilitySnapshot>? providerInspector = null,
        Action<HostEnvironment>? prepareHost = null,
        IReadOnlyDictionary<string, string>? extraEnvVars = null)
    {
        var tempDir = Directory.CreateTempSubdirectory("subcore-tui-test-").FullName;
        var host = CreateIsolatedHost(tempDir, extraEnvVars);
        prepareHost?.Invoke(host);
        var configPath = SubcoreConfig.FilePath(host);
        var initialConfig = config ?? new SubcoreConfig();
        var state = ConfigTuiState.CreateGlobal(
            host,
            configPath,
            initialConfig,
            system ?? CreateIsolatedSystemPaths(tempDir));
        if (providerInspector is not null)
            state.ProviderInspector = providerInspector;
        var presentation = new HeadlessPresentationAdapter(width, height);
        var terminal = ConfigTuiApp.BuildHeadlessTerminal(state, width, height, tabs: tabs, presentation: presentation);
        return new ConfigTuiTestHarness(tempDir, host, state, terminal, presentation);
    }

    public static ConfigTuiTestHarness StartMod(
        ModConfig? modConfig = null,
        SubcoreConfig? globalConfig = null,
        string modFolderName = "TestMod",
        int width = 120,
        int height = 36,
        IModConfigTuiView? modView = null,
        SystemPaths? system = null,
        Func<HostEnvironment, SubcoreConfig, SystemPaths, ProviderAvailabilitySnapshot>? providerInspector = null,
        Action<HostEnvironment>? prepareHost = null,
        IReadOnlyDictionary<string, string>? extraEnvVars = null)
    {
        var tempDir = Directory.CreateTempSubdirectory("subcore-tui-mod-test-").FullName;
        var host = CreateIsolatedHost(tempDir, extraEnvVars);
        prepareHost?.Invoke(host);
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
            modConfig ?? new ModConfig(),
            system ?? CreateIsolatedSystemPaths(tempDir));
        if (providerInspector is not null)
            state.ProviderInspector = providerInspector;
        var presentation = new HeadlessPresentationAdapter(width, height);
        var terminal = ConfigTuiApp.BuildHeadlessTerminal(state, width, height, modView: modView, presentation: presentation);
        return new ConfigTuiTestHarness(tempDir, host, state, terminal, presentation);
    }

    public void Resize(int width, int height) => Presentation.TriggerResize(width, height);

    public string GetScreenText() => Automator.CreateSnapshot().GetScreenText();

    /// <summary>Clicks the last place on screen that shows <paramref name="text"/>.</summary>
    public async Task ClickAsync(string text)
    {
        await Automator.WaitUntilTextAsync(text);
        var (x, y) = Find(new Regex(Regex.Escape(text)));
        await Automator.ClickAtAsync(x, y);
    }

    /// <summary>Opens the dropdown next to <paramref name="label"/> and picks the option found by <paramref name="option"/>.</summary>
    public async Task ChooseAsync(string label, string option)
    {
        await OpenDropdownAsync(label);
        if (GetScreenText().Contains("Find:", StringComparison.Ordinal))
        {
            await Automator.TypeAsync(option);
            await Automator.WaitUntilTextAsync($"Find: {option}");
            await Automator.EnterAsync();
            await Automator.WaitUntilNoTextAsync("Find:");
            return;
        }

        var popupScreen = GetScreenText();
        await ClickAsync(option);
        await Automator.WaitUntilAsync(s => s.GetScreenText() != popupScreen, description: $"dropdown '{label}' closes");
    }

    public async Task OpenDropdownAsync(string label)
    {
        // Same row, same panel: the text between the label and the arrow may not cross a border.
        var pattern = new Regex($@"{Regex.Escape(label)}\s+[^│▼]*▼");
        await Automator.WaitUntilAsync(s => pattern.IsMatch(s.GetScreenText()), description: $"dropdown '{label}'");
        var beforeText = GetScreenText();
        var (x, y) = Find(pattern, atEnd: true);
        await Automator.ClickAtAsync(x, y);
        await Automator.WaitUntilAsync(s => s.GetScreenText() != beforeText, description: $"dropdown '{label}' opens");
        if (GetScreenText().Contains("Find:", StringComparison.Ordinal))
            await Automator.WaitUntilAsync(IsFilterInputFocused, description: $"dropdown '{label}' filter focused");
    }

    public int CaptureVisualFingerprint()
    {
        using var snapshot = Automator.CreateSnapshot();
        return VisualFingerprint(snapshot);
    }

    public static int VisualFingerprint(Hex1bTerminalSnapshot snapshot)
    {
        var hash = new HashCode();
        hash.Add(snapshot.CursorX);
        hash.Add(snapshot.CursorY);
        for (var y = 0; y < snapshot.Height; y++)
        {
            for (var x = 0; x < snapshot.Width; x++)
            {
                var cell = snapshot.GetCell(x, y);
                hash.Add(cell.Character, StringComparer.Ordinal);
                hash.Add(cell.Foreground);
                hash.Add(cell.Background);
                hash.Add(cell.Attributes);
            }
        }

        return hash.ToHashCode();
    }

    private static bool IsFilterInputFocused(Hex1bTerminalSnapshot snapshot)
    {
        var lines = snapshot.GetScreenText().Split('\n');
        for (var y = 0; y < lines.Length; y++)
        {
            var idx = lines[y].IndexOf(" Find: ", StringComparison.Ordinal);
            if (idx < 0)
                continue;

            var inputX = idx + " Find: ".Length;
            if (snapshot.CursorY == y && snapshot.CursorX >= inputX)
                return true;

            if (inputX < snapshot.Width)
            {
                var cell = snapshot.GetCell(inputX, y);
                if (cell.Background is not null || cell.IsReverse)
                    return true;
            }
        }

        return false;
    }

    public string LineWith(string text) =>
        GetScreenText().Split('\n').FirstOrDefault(l => l.Contains(text, StringComparison.Ordinal)) ?? string.Empty;

    private (int X, int Y) Find(Regex pattern, bool atEnd = false)
    {
        var lines = GetScreenText().Split('\n');
        for (var y = lines.Length - 1; y >= 0; y--)
        {
            if (pattern.Matches(lines[y]).LastOrDefault() is { } match)
                return (atEnd ? match.Index + match.Length - 1 : match.Index, y);
        }

        throw new AssertionException($"'{pattern}' is not on screen:\n{GetScreenText()}");
    }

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

    private static HostEnvironment CreateIsolatedHost(string tempDir, IReadOnlyDictionary<string, string>? extraEnvVars = null)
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
            name =>
            {
                if (extraEnvVars is not null && extraEnvVars.TryGetValue(name, out var value))
                    return value;

                return name switch
                {
                    "HOME" => home,
                    "USERPROFILE" => home,
                    "XDG_CONFIG_HOME" => xdgConfig,
                    "APPDATA" => appData,
                    "LOCALAPPDATA" => localAppData,
                    "XDG_CACHE_HOME" => xdgCache,
                    "ProgramFiles" => Path.Combine(tempDir, "program-files"),
                    "ProgramFiles(x86)" => Path.Combine(tempDir, "program-files-x86"),
                    _ => null,
                };
            });
    }

    private static SystemPaths CreateIsolatedSystemPaths(string tempDir)
    {
        var sys = Path.Combine(tempDir, "sys");
        Directory.CreateDirectory(sys);
        return new SystemPaths(
            PathDirs: [],
            ApplicationDirs: [],
            OptDir: Path.Combine(sys, "opt"),
            UsrBinDir: Path.Combine(sys, "usr-bin"),
            UsrLocalBinDir: Path.Combine(sys, "usr-local-bin"),
            UsrLibDir: Path.Combine(sys, "usr-lib"),
            UsrShareDocDir: Path.Combine(sys, "usr-share-doc"),
            UsrShareLicensesDir: Path.Combine(sys, "usr-share-licenses"),
            EtcDir: Path.Combine(sys, "etc"));
    }
}
