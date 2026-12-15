using Hex1b;
using Hex1b.Widgets;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;

namespace Subcore.Cli.Tui;

internal sealed class TestProfilesTab : IConfigTuiTab
{
    private string? _selectedProfileName;
    private readonly TextBoxState _newProfileState = new();
    private readonly TextBoxState _renameProfileState = new();
    private string? _profileError;

    private int _selectedModIndex;
    private readonly TextBoxState _newModIdState = new();
    private string? _modError;

    private int _selectedInstalledIndex;

    private bool _hasCachedModsKey;
    private (string? GameDirCfg, string? ModsDirCfg, string? EnvGame, string? EnvMods) _cachedModsKey;
    private string? _cachedModsDir;
    private IReadOnlyList<InstalledModSummary> _cachedInstalledMods = [];

    public string Id => "profiles";

    public string Title => "Test Profiles";

    public Hex1bWidget Build(WidgetContext<VStackWidget> ctx, ConfigTuiState state, Action invalidate)
    {
        var profileNames = state.DraftConfig.Profiles.Keys
            .OrderBy(k => k, StringComparer.Ordinal)
            .ToArray();

        SyncSelectedProfile(profileNames);

        return ctx.HStack(h =>
        [
            BuildLeftPane(h, profileNames, state, invalidate),
            BuildRightPane(h, state, invalidate),
        ]).FillHeight();
    }

    private void SyncSelectedProfile(string[] profileNames)
    {
        if (profileNames.Length == 0)
        {
            if (_selectedProfileName is not null)
            {
                _selectedProfileName = null;
                SetTextBoxState(_renameProfileState, string.Empty);
                _selectedModIndex = 0;
            }
            return;
        }

        if (_selectedProfileName is null ||
            Array.IndexOf(profileNames, _selectedProfileName) < 0)
        {
            _selectedProfileName = profileNames[0];
            SetTextBoxState(_renameProfileState, _selectedProfileName);
            _selectedModIndex = 0;
        }
    }

    private Hex1bWidget BuildLeftPane(
        WidgetContext<HStackWidget> h,
        string[] profileNames,
        ConfigTuiState state,
        Action invalidate)
    {
        var listItems = profileNames.Length > 0
            ? profileNames
            : ["(no configured profiles)"];

        var selectedProfileIdx = _selectedProfileName is null
            ? 0
            : Math.Max(0, Array.IndexOf(profileNames, _selectedProfileName));

        var widgets = new List<Hex1bWidget>
        {
            h.Text("\"default\" works implicitly if unlisted."),
            h.List(listItems)
                .FocusedIndex(selectedProfileIdx)
                .OnSelectionChanged(e =>
                {
                    if (profileNames.Length == 0)
                        return;

                    var index = Math.Clamp(e.SelectedIndex, 0, profileNames.Length - 1);
                    var nextName = profileNames[index];
                    if (!string.Equals(_selectedProfileName, nextName, StringComparison.Ordinal))
                    {
                        _selectedProfileName = nextName;
                        SetTextBoxState(_renameProfileState, nextName);
                        _selectedModIndex = 0;
                        _profileError = null;
                        _modError = null;
                    }
                    invalidate();
                })
                .FillHeight(),
            h.Text("New profile:"),
            h.HStack(row =>
            [
                row.TextBox()
                    .State(_newProfileState)
                    .OnTextChanged(e =>
                    {
                        _profileError = ValidateCandidateNewName(e.NewText, state.DraftConfig.Profiles);
                        invalidate();
                    })
                    .OnSubmit(_ => AddProfile(state, invalidate))
                    .FillWidth(),
                row.Text(" "),
                row.Button("Add Profile").OnClick(_ => AddProfile(state, invalidate)),
            ]).ContentHeight(),
        };

        if (_selectedProfileName is not null)
        {
            widgets.Add(h.Text($"Rename '{_selectedProfileName}':"));
            widgets.Add(h.HStack(row =>
            [
                row.TextBox()
                    .State(_renameProfileState)
                    .OnTextChanged(e =>
                    {
                        _profileError = ValidateCandidateRename(_selectedProfileName, e.NewText, state.DraftConfig.Profiles);
                        invalidate();
                    })
                    .OnSubmit(_ => RenameSelectedProfile(state, invalidate))
                    .FillWidth(),
                row.Text(" "),
                row.Button("Rename").OnClick(_ => RenameSelectedProfile(state, invalidate)),
            ]).ContentHeight());

            widgets.Add(h.Button("Delete Profile").OnClick(_ => DeleteSelectedProfile(state, invalidate)));
        }

        widgets.Add(h.Text(!string.IsNullOrWhiteSpace(_profileError) ? $"Error: {_profileError}" : string.Empty));

        return h.VStack(v =>
        [
            v.Border(b => widgets.Select(w => w).ToArray())
                .Title($"Profiles ({profileNames.Length})")
                .FillHeight(),
        ]).FixedWidth(44).FillHeight();
    }

    private Hex1bWidget BuildRightPane(
        WidgetContext<HStackWidget> h,
        ConfigTuiState state,
        Action invalidate)
    {
        if (_selectedProfileName is null ||
            !state.DraftConfig.Profiles.TryGetValue(_selectedProfileName, out var profile))
        {
            return h.VStack(v =>
            [
                v.Border(b =>
                [
                    b.Text("Select or create a profile on the left to edit its mods."),
                ]).Title("Profile Mods").FillHeight(),
            ]).FillWidth().FillHeight();
        }

        var mods = profile?.Mods ?? [];
        _selectedModIndex = mods.Count == 0 ? 0 : Math.Clamp(_selectedModIndex, 0, mods.Count - 1);

        var modItems = mods.Count > 0
            ? mods.ToArray()
            : ["(no mods in this profile)"];

        var modsEditorWidgets = new List<Hex1bWidget>
        {
            BuildModList(h, modItems, mods.Count, invalidate),
            h.HStack(actions =>
            [
                actions.Button("Remove Mod").OnClick(_ => RemoveSelectedMod(state, mods, invalidate)),
                actions.Text(" "),
                actions.Button("Move Up").OnClick(_ => MoveSelectedMod(state, mods, -1, invalidate)),
                actions.Text(" "),
                actions.Button("Move Down").OnClick(_ => MoveSelectedMod(state, mods, 1, invalidate)),
            ]).ContentHeight(),
            h.HStack(addRow =>
            [
                addRow.TextBox()
                    .State(_newModIdState)
                    .OnTextChanged(_ =>
                    {
                        _modError = null;
                        invalidate();
                    })
                    .OnSubmit(_ => AddManualMod(state, mods, invalidate))
                    .FillWidth(),
                addRow.Text(" "),
                addRow.Button("Add Mod ID").OnClick(_ => AddManualMod(state, mods, invalidate)),
            ]).ContentHeight(),
        };

        if (!string.IsNullOrWhiteSpace(_modError))
            modsEditorWidgets.Add(h.Text($"Error: {_modError}"));

        return h.VStack(right =>
        [
            right.Border(_ => [.. modsEditorWidgets])
                .Title($"Mods in '{_selectedProfileName}' ({mods.Count})")
                .FillHeight(),
            BuildInstalledModsPicker(right, state, mods, invalidate),
        ]).FillWidth().FillHeight();
    }

    private Hex1bWidget BuildModList(
        WidgetContext<HStackWidget> h,
        string[] modItems,
        int modCount,
        Action invalidate)
    {
        return h.List(modItems)
            .FocusedIndex(_selectedModIndex)
            .OnSelectionChanged(e =>
            {
                if (modCount > 0)
                {
                    _selectedModIndex = Math.Clamp(e.SelectedIndex, 0, modCount - 1);
                    invalidate();
                }
            })
            .FillHeight();
    }

    private Hex1bWidget BuildInstalledModsPicker(
        WidgetContext<VStackWidget> right,
        ConfigTuiState state,
        IReadOnlyList<string> profileMods,
        Action invalidate)
    {
        var installedMods = GetInstalledMods(state);

        if (installedMods.Count == 0)
        {
            return right.Border(b =>
            [
                b.Text("No mods discovered in mods_dir — enter package IDs manually above"),
                b.Button("Refresh Mods").OnClick(_ => RefreshInstalledMods(state, invalidate)),
            ]).Title("Installed Mods (mods_dir)").ContentHeight();
        }

        _selectedInstalledIndex = Math.Clamp(_selectedInstalledIndex, 0, installedMods.Count - 1);
        var activeSet = new HashSet<string>(profileMods, StringComparer.OrdinalIgnoreCase);

        var pickerItems = installedMods
            .Select(m => activeSet.Contains(m.PackageId)
                ? $"{m.PackageId} — {m.Name} [added]"
                : $"{m.PackageId} — {m.Name}")
            .ToArray();

        return right.Border(b =>
        [
            b.List(pickerItems)
                .FocusedIndex(_selectedInstalledIndex)
                .OnSelectionChanged(e =>
                {
                    _selectedInstalledIndex = Math.Clamp(e.SelectedIndex, 0, installedMods.Count - 1);
                    invalidate();
                })
                .OnItemActivated(e =>
                {
                    var idx = Math.Clamp(e.ActivatedIndex, 0, installedMods.Count - 1);
                    ToggleInstalledMod(state, profileMods, installedMods[idx].PackageId, invalidate);
                })
                .FillHeight(),
            b.HStack(row =>
            [
                row.Button("Toggle Selected Mod").OnClick(_ =>
                {
                    var mod = installedMods[_selectedInstalledIndex];
                    ToggleInstalledMod(state, profileMods, mod.PackageId, invalidate);
                }),
                row.Text(" "),
                row.Button("Refresh Mods").OnClick(_ => RefreshInstalledMods(state, invalidate)),
            ]).ContentHeight(),
        ]).Title($"Installed Mods ({installedMods.Count})").FillHeight();
    }

    private IReadOnlyList<InstalledModSummary> GetInstalledMods(ConfigTuiState state, bool forceRefresh = false)
    {
        var key = (
            state.DraftConfig.GameDir,
            state.DraftConfig.ModsDir,
            state.Host.Variable("SUBCORE_GAME_DIR"),
            state.Host.Variable("SUBCORE_MODS_DIR"));

        if (forceRefresh || !_hasCachedModsKey || _cachedModsKey != key)
        {
            var modsDir = ResolveModsDir(state, key);
            if (forceRefresh || !_hasCachedModsKey || !string.Equals(_cachedModsDir, modsDir, StringComparison.Ordinal))
            {
                _cachedInstalledMods = ConfigPathDiagnostics.ScanInstalledMods(modsDir);
                _cachedModsDir = modsDir;
            }

            _cachedModsKey = key;
            _hasCachedModsKey = true;
        }

        return _cachedInstalledMods;
    }

    private void RefreshInstalledMods(ConfigTuiState state, Action invalidate)
    {
        var mods = GetInstalledMods(state, forceRefresh: true);
        state.SetStatus($"Refreshed mods ({mods.Count} found)");
        invalidate();
    }

    private static string? ResolveModsDir(
        ConfigTuiState state,
        (string? GameDirCfg, string? ModsDirCfg, string? EnvGame, string? EnvMods) key)
    {
        try
        {
            if (key.EnvMods is { } envMods)
                return state.Host.FullPath(envMods, Environment.CurrentDirectory);

            if (!string.IsNullOrWhiteSpace(key.ModsDirCfg))
            {
                var configDir = Path.GetDirectoryName(SubcoreConfig.FilePath(state.Host))!;
                return state.Host.FullPath(key.ModsDirCfg, configDir);
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        return ConfigPathDiagnostics.InspectPaths(state.Host, state.DraftConfig)
            .FirstOrDefault(p => p.Key == "mods_dir")?.ResolvedPath;
    }

    private void AddProfile(ConfigTuiState state, Action invalidate)
    {
        var candidate = _newProfileState.Text.Trim();
        var error = ValidateProfileNameForAdd(candidate, state.DraftConfig.Profiles);
        if (error is not null)
        {
            _profileError = error;
            state.SetStatus(error, isError: true);
            invalidate();
            return;
        }

        state.UpdateGlobal(c =>
        {
            var next = new Dictionary<string, ProfileConfig>(c.Profiles, StringComparer.Ordinal)
            {
                [candidate] = new ProfileConfig(),
            };
            return c with { Profiles = next };
        }, $"Added profile '{candidate}'");

        _selectedProfileName = candidate;
        SetTextBoxState(_renameProfileState, candidate);
        SetTextBoxState(_newProfileState, string.Empty);
        _selectedModIndex = 0;
        _profileError = null;
        _modError = null;
        invalidate();
    }

    private void RenameSelectedProfile(ConfigTuiState state, Action invalidate)
    {
        if (_selectedProfileName is null)
            return;

        var oldName = _selectedProfileName;
        var newName = _renameProfileState.Text.Trim();
        var error = ValidateProfileNameForRename(oldName, newName, state.DraftConfig.Profiles);
        if (error is not null)
        {
            _profileError = error;
            state.SetStatus(error, isError: true);
            invalidate();
            return;
        }

        if (string.Equals(oldName, newName, StringComparison.Ordinal))
        {
            _profileError = null;
            invalidate();
            return;
        }

        state.UpdateGlobal(c =>
        {
            var next = new Dictionary<string, ProfileConfig>(c.Profiles, StringComparer.Ordinal);
            var existing = next.TryGetValue(oldName, out var found) ? found : new ProfileConfig();
            next.Remove(oldName);
            next[newName] = existing;
            return c with { Profiles = next };
        }, $"Renamed profile '{oldName}' to '{newName}'");

        _selectedProfileName = newName;
        SetTextBoxState(_renameProfileState, newName);
        _profileError = null;
        invalidate();
    }

    private void DeleteSelectedProfile(ConfigTuiState state, Action invalidate)
    {
        if (_selectedProfileName is null)
            return;

        var toDelete = _selectedProfileName;
        state.UpdateGlobal(c =>
        {
            var next = new Dictionary<string, ProfileConfig>(c.Profiles, StringComparer.Ordinal);
            next.Remove(toDelete);
            return c with { Profiles = next };
        }, $"Deleted profile '{toDelete}'");

        _selectedProfileName = null;
        SetTextBoxState(_renameProfileState, string.Empty);
        _selectedModIndex = 0;
        _profileError = null;
        _modError = null;
        invalidate();
    }

    private void AddManualMod(ConfigTuiState state, IReadOnlyList<string> currentMods, Action invalidate)
    {
        if (_selectedProfileName is null)
            return;

        var packageId = _newModIdState.Text.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(packageId))
        {
            _modError = "Package ID cannot be blank.";
            invalidate();
            return;
        }

        if (currentMods.Any(m => string.Equals(m, packageId, StringComparison.OrdinalIgnoreCase)))
        {
            _modError = $"'{packageId}' is already in '{_selectedProfileName}'.";
            invalidate();
            return;
        }

        UpdateSelectedProfileMods(
            state,
            currentMods.Append(packageId).ToArray(),
            $"Added '{packageId}' to '{_selectedProfileName}'");

        SetTextBoxState(_newModIdState, string.Empty);
        _modError = null;
        _selectedModIndex = currentMods.Count;
        invalidate();
    }

    private void RemoveSelectedMod(ConfigTuiState state, IReadOnlyList<string> currentMods, Action invalidate)
    {
        if (_selectedProfileName is null || currentMods.Count == 0)
            return;

        var index = Math.Clamp(_selectedModIndex, 0, currentMods.Count - 1);
        var removed = currentMods[index];
        var nextMods = currentMods.Where((_, i) => i != index).ToArray();

        UpdateSelectedProfileMods(state, nextMods, $"Removed '{removed}' from '{_selectedProfileName}'");
        _selectedModIndex = nextMods.Length == 0 ? 0 : Math.Clamp(index, 0, nextMods.Length - 1);
        _modError = null;
        invalidate();
    }

    private void MoveSelectedMod(ConfigTuiState state, IReadOnlyList<string> currentMods, int delta, Action invalidate)
    {
        if (_selectedProfileName is null || currentMods.Count < 2)
            return;

        var index = Math.Clamp(_selectedModIndex, 0, currentMods.Count - 1);
        var target = index + delta;
        if (target < 0 || target >= currentMods.Count)
            return;

        var nextMods = currentMods.ToList();
        (nextMods[index], nextMods[target]) = (nextMods[target], nextMods[index]);

        UpdateSelectedProfileMods(state, nextMods, $"Reordered mods in '{_selectedProfileName}'");
        _selectedModIndex = target;
        invalidate();
    }

    private void ToggleInstalledMod(
        ConfigTuiState state,
        IReadOnlyList<string> currentMods,
        string packageId,
        Action invalidate)
    {
        if (_selectedProfileName is null)
            return;

        var existingIndex = -1;
        for (var i = 0; i < currentMods.Count; i++)
        {
            if (string.Equals(currentMods[i], packageId, StringComparison.OrdinalIgnoreCase))
            {
                existingIndex = i;
                break;
            }
        }

        if (existingIndex >= 0)
        {
            var nextMods = currentMods.Where((_, i) => i != existingIndex).ToArray();
            UpdateSelectedProfileMods(state, nextMods, $"Removed '{packageId}' from '{_selectedProfileName}'");
            _selectedModIndex = nextMods.Length == 0 ? 0 : Math.Clamp(_selectedModIndex, 0, nextMods.Length - 1);
        }
        else
        {
            var nextMods = currentMods.Append(packageId).ToArray();
            UpdateSelectedProfileMods(state, nextMods, $"Added '{packageId}' to '{_selectedProfileName}'");
            _selectedModIndex = nextMods.Length - 1;
        }

        _modError = null;
        invalidate();
    }

    private void UpdateSelectedProfileMods(ConfigTuiState state, IReadOnlyList<string> nextMods, string status)
    {
        if (_selectedProfileName is null)
            return;

        var targetName = _selectedProfileName;
        state.UpdateGlobal(c =>
        {
            var next = new Dictionary<string, ProfileConfig>(c.Profiles, StringComparer.Ordinal)
            {
                [targetName] = new ProfileConfig { Mods = nextMods },
            };
            return c with { Profiles = next };
        }, status);
    }

    private static string? ValidateCandidateNewName(
        string raw,
        IReadOnlyDictionary<string, ProfileConfig> existing)
    {
        if (string.IsNullOrEmpty(raw))
            return null;

        return ValidateProfileNameForAdd(raw.Trim(), existing);
    }

    private static string? ValidateProfileNameForAdd(
        string candidate,
        IReadOnlyDictionary<string, ProfileConfig> existing)
    {
        if (string.IsNullOrEmpty(candidate))
            return "Profile name cannot be empty.";

        if (!TestProfile.IsValidName(candidate))
            return $"'{candidate}' is invalid. Use lowercase letters, digits, '-' and '_', starting with a letter or digit.";

        if (existing.ContainsKey(candidate))
            return $"Profile '{candidate}' already exists.";

        return null;
    }

    private static string? ValidateCandidateRename(
        string currentName,
        string raw,
        IReadOnlyDictionary<string, ProfileConfig> existing)
    {
        if (string.IsNullOrEmpty(raw))
            return "Profile name cannot be empty.";

        return ValidateProfileNameForRename(currentName, raw.Trim(), existing);
    }

    private static string? ValidateProfileNameForRename(
        string currentName,
        string candidate,
        IReadOnlyDictionary<string, ProfileConfig> existing)
    {
        if (string.IsNullOrEmpty(candidate))
            return "Profile name cannot be empty.";

        if (!TestProfile.IsValidName(candidate))
            return $"'{candidate}' is invalid. Use lowercase letters, digits, '-' and '_', starting with a letter or digit.";

        if (!string.Equals(currentName, candidate, StringComparison.Ordinal) &&
            existing.ContainsKey(candidate))
        {
            return $"Profile '{candidate}' already exists.";
        }

        return null;
    }

    private static void SetTextBoxState(TextBoxState state, string value)
    {
        state.Text = value;
        state.ClearSelection();
        state.CursorPosition = value.Length;
    }
}
