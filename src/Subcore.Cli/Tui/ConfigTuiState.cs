using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;
using Subcore.Core.Launch;
using Subcore.Core.Mods;

namespace Subcore.Cli.Tui;

internal sealed class ConfigTuiState
{
    private static readonly JsonSerializerOptions CanonicalJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private ConfigTuiState(
        HostEnvironment host,
        SystemPaths system,
        string globalConfigPath,
        SubcoreConfig globalConfig,
        bool isModMode,
        string? modDir,
        string? modName,
        string? modConfigPath,
        ModConfig? modConfig)
    {
        Host = host;
        System = system;
        GlobalConfigPath = globalConfigPath;
        OriginalConfig = globalConfig;
        DraftConfig = globalConfig;
        IsModMode = isModMode;
        ModDir = modDir;
        ModName = modName;
        ModConfigPath = modConfigPath;
        OriginalModConfig = modConfig;
        DraftModConfig = modConfig;
    }

    public HostEnvironment Host { get; }

    public SystemPaths System { get; }

    public string GlobalConfigPath { get; }

    public SubcoreConfig OriginalConfig { get; private set; }

    public SubcoreConfig DraftConfig { get; private set; }

    public bool IsModMode { get; }

    public string? ModDir { get; }

    public string? ModName { get; }

    public string? ModConfigPath { get; }

    public ModConfig? OriginalModConfig { get; private set; }

    public ModConfig? DraftModConfig { get; private set; }

    public int ActiveTabIndex { get; set; }

    public string? StatusMessage { get; private set; }

    public bool StatusIsError { get; private set; }

    public bool ConfirmingDiscard { get; set; }

    public bool ShowSyncModal { get; set; }

    public TuiSyncOutcome? LastSyncOutcome { get; private set; }

    private ProviderAvailabilitySnapshot? _providerSnapshot;
    private HostOverridesConfig? _providerSnapshotHosts;

    public Func<ConfigTuiState, TuiSyncOutcome>? SaveAndSyncHandler { get; set; }

    internal Func<HostEnvironment, SubcoreConfig, SystemPaths, ProviderAvailabilitySnapshot> ProviderInspector { get; set; } =
        ModelRoutingDiagnostics.InspectProviders;

    private volatile Action? _invalidate;
    private volatile int _terminalHeight = 36;

    internal Action? Invalidate
    {
        get => _invalidate;
        set => _invalidate = value;
    }

    internal int TerminalHeight
    {
        get => _terminalHeight;
        set => _terminalHeight = value;
    }

    private volatile bool _isDirty;
    private volatile bool _modelsOrHostsChanged;
    private string? _originalJson;
    private string? _originalModelsOrHostsJson;

    public bool IsDirty => _isDirty;

    public bool ModelsOrHostsChanged => _modelsOrHostsChanged;

    public string ActiveConfigPath => IsModMode ? ModConfigPath ?? string.Empty : GlobalConfigPath;

    public static ConfigTuiState CreateGlobal(
        HostEnvironment host,
        string configPath,
        SubcoreConfig config,
        SystemPaths? system = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(configPath);
        ArgumentNullException.ThrowIfNull(config);

        return new ConfigTuiState(
            host,
            system ?? SystemPaths.For(host),
            configPath,
            config,
            isModMode: false,
            modDir: null,
            modName: null,
            modConfigPath: null,
            modConfig: null)
        {
            SaveAndSyncHandler = SaveAndSyncFlow.Execute,
        };
    }

    public static ConfigTuiState CreateMod(
        HostEnvironment host,
        string globalConfigPath,
        SubcoreConfig globalConfig,
        string modDir,
        string modConfigPath,
        ModConfig modConfig,
        SystemPaths? system = null)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(globalConfigPath);
        ArgumentNullException.ThrowIfNull(globalConfig);
        ArgumentException.ThrowIfNullOrWhiteSpace(modDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(modConfigPath);
        ArgumentNullException.ThrowIfNull(modConfig);

        var trimmed = Path.TrimEndingDirectorySeparator(modDir);
        var modName = Path.GetFileName(trimmed);
        if (string.IsNullOrWhiteSpace(modName))
            modName = trimmed;

        return new ConfigTuiState(
            host,
            system ?? SystemPaths.For(host),
            globalConfigPath,
            globalConfig,
            isModMode: true,
            modDir: modDir,
            modName: modName,
            modConfigPath: modConfigPath,
            modConfig: modConfig)
        {
            SaveAndSyncHandler = SaveAndSyncFlow.Execute,
        };
    }

    public void UpdateGlobal(Func<SubcoreConfig, SubcoreConfig> mutator, string? status = null)
    {
        ArgumentNullException.ThrowIfNull(mutator);
        var next = mutator(DraftConfig);
        if (!ReferenceEquals(next, DraftConfig))
        {
            DraftConfig = next;
            if (!IsModMode)
                RefreshDirtyState();
        }
        if (status is not null)
            SetStatus(status);
    }

    public void UpdateMod(Func<ModConfig, ModConfig> mutator, string? status = null)
    {
        ArgumentNullException.ThrowIfNull(mutator);
        var previous = DraftModConfig;
        var next = mutator(previous ?? new ModConfig());
        DraftModConfig = next;
        if (IsModMode && !ReferenceEquals(next, previous))
            RefreshDirtyState();
        if (status is not null)
            SetStatus(status);
    }

    private void RefreshDirtyState()
    {
        if (IsModMode)
        {
            _originalJson ??= JsonSerializer.Serialize(OriginalModConfig ?? new ModConfig(), CanonicalJson);
            var isDirty = !string.Equals(
                JsonSerializer.Serialize(DraftModConfig ?? new ModConfig(), CanonicalJson),
                _originalJson,
                StringComparison.Ordinal);
            _isDirty = isDirty;

            if (!isDirty)
            {
                _modelsOrHostsChanged = false;
                return;
            }

            _originalModelsOrHostsJson ??= JsonSerializer.Serialize(OriginalModConfig?.Models, CanonicalJson);
            _modelsOrHostsChanged = !string.Equals(
                JsonSerializer.Serialize(DraftModConfig?.Models, CanonicalJson),
                _originalModelsOrHostsJson,
                StringComparison.Ordinal);
        }
        else
        {
            _originalJson ??= JsonSerializer.Serialize(OriginalConfig, CanonicalJson);
            var isDirty = !string.Equals(
                JsonSerializer.Serialize(DraftConfig, CanonicalJson),
                _originalJson,
                StringComparison.Ordinal);
            _isDirty = isDirty;

            if (!isDirty)
            {
                _modelsOrHostsChanged = false;
                return;
            }

            _originalModelsOrHostsJson ??= JsonSerializer.Serialize(
                new { OriginalConfig.Models, OriginalConfig.Hosts, OriginalConfig.McpCommand },
                CanonicalJson);
            _modelsOrHostsChanged = !string.Equals(
                JsonSerializer.Serialize(
                    new { DraftConfig.Models, DraftConfig.Hosts, DraftConfig.McpCommand },
                    CanonicalJson),
                _originalModelsOrHostsJson,
                StringComparison.Ordinal);
        }
    }

    private void ResetDirtyState()
    {
        _isDirty = false;
        _modelsOrHostsChanged = false;
        _originalJson = null;
        _originalModelsOrHostsJson = null;
    }

    public void SetStatus(string message, bool isError = false)
    {
        StatusMessage = message;
        StatusIsError = isError;
    }

    public ProviderAvailabilitySnapshot GetProviders()
    {
        var hosts = DraftConfig.Hosts;
        if (_providerSnapshot is not null && Equals(_providerSnapshotHosts, hosts))
            return _providerSnapshot;

        _providerSnapshot = InspectProvidersSafe();
        _providerSnapshotHosts = hosts;
        return _providerSnapshot;
    }

    public void InvalidateProviders()
    {
        _providerSnapshot = null;
        _providerSnapshotHosts = null;
    }

    private ProviderAvailabilitySnapshot InspectProvidersSafe()
    {
        try
        {
            return ProviderInspector(Host, DraftConfig, System);
        }
        catch (Exception ex) when (ex is SubcoreException or ArgumentException or NotSupportedException or PathTooLongException)
        {
            return new ProviderAvailabilitySnapshot(
                new HashSet<string>(StringComparer.Ordinal),
                new HashSet<string>(StringComparer.Ordinal),
                new Dictionary<string, string>(StringComparer.Ordinal),
                []);
        }
    }

    internal static string? ValidateModFolder(string? folder)
    {
        if (folder is null)
            return null;

        if (string.IsNullOrWhiteSpace(folder))
            return "Mod folder name cannot be empty or whitespace.";
        if (folder.StartsWith('.'))
            return $"Mod folder '{folder}' cannot start with '.'.";
        if (folder.Contains('/') || folder.Contains('\\'))
            return $"Mod folder '{folder}' cannot contain '/' or '\\'.";

        return null;
    }

    public IReadOnlyList<string> ValidateDraft()
    {
        var errors = new List<string>();

        if (IsModMode)
        {
            var mod = DraftModConfig ?? new ModConfig();
            try
            {
                mod.Validate(ModConfigPath);
                ModelRoutingResolver.Resolve(DraftConfig, mod);
            }
            catch (SubcoreException ex)
            {
                errors.Add(ex.Message);
            }

            if (ValidateModFolder(mod.Folder) is { } folderError)
                errors.Add(folderError);
        }
        else
        {
            try
            {
                DraftConfig.Validate(GlobalConfigPath);
                ModelRoutingResolver.Resolve(DraftConfig);
            }
            catch (SubcoreException ex)
            {
                errors.Add(ex.Message);
            }

            foreach (var profileName in DraftConfig.Profiles.Keys.OrderBy(k => k, StringComparer.Ordinal))
            {
                if (!TestProfile.IsValidName(profileName))
                {
                    errors.Add(
                        $"'{profileName}' is not a valid profile name. Use only lowercase letters, digits, '-' and '_', and start with a letter or digit.");
                }
            }
        }

        return errors;
    }

    public bool TrySave(out string? error)
    {
        var errors = ValidateDraft();
        if (errors.Count > 0)
        {
            error = errors[0];
            SetStatus(error, isError: true);
            return false;
        }

        var targetPath = ActiveConfigPath;
        try
        {
            if (IsModMode)
            {
                var toSave = DraftModConfig ?? new ModConfig();
                toSave.Save(targetPath);
                OriginalModConfig = toSave;
                DraftModConfig = toSave;
            }
            else
            {
                DraftConfig.Save(targetPath);
                OriginalConfig = DraftConfig;
            }
        }
        catch (Exception ex) when (ex is SubcoreException or IOException or UnauthorizedAccessException)
        {
            error = ex.Message;
            SetStatus(error, isError: true);
            return false;
        }

        ResetDirtyState();
        ConfirmingDiscard = false;
        InvalidateProviders();
        error = null;
        SetStatus($"Saved {Path.GetFileName(targetPath)}", isError: false);
        return true;
    }

    public bool TrySaveAndSync(out string? error)
    {
        if (!TrySave(out error))
            return false;

        if (SaveAndSyncHandler is not null)
        {
            var outcome = SaveAndSyncHandler(this);
            InvalidateProviders();
            LastSyncOutcome = outcome;
            ShowSyncModal = true;
            SetStatus(outcome.Summary, isError: !outcome.Ok);
        }
        else
        {
            SetStatus("Saved (no host sync handler configured)", isError: false);
        }

        return true;
    }
}
