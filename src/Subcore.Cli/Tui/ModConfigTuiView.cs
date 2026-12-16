using Hex1b;
using Hex1b.Widgets;
using Subcore.Core.Launch;
using Subcore.Core.Mods;

namespace Subcore.Cli.Tui;

internal sealed class ModConfigTuiView : IModConfigTuiView
{
    private const string NoneProfileOption = "(none / default)";

    private ConfigTuiState? _boundState;
    private int _activeSection;

    private readonly TextBoxState _folderState = new();
    private readonly TextBoxState _solutionState = new();
    private readonly TextBoxState _docsSlugState = new();
    private readonly TextBoxState _extraFileInputState = new();
    private string _extraFileInput = string.Empty;
    private int _selectedExtraFileIndex;
    private readonly ModModelsSection _models = new();

    public Hex1bWidget Build(WidgetContext<VStackWidget> ctx, ConfigTuiState state, Action invalidate)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(invalidate);

        SyncStateIfNeeded(state);

        return ctx.VStack(v =>
        [
            BuildSectionBar(v, invalidate),
            _activeSection == 0
                ? BuildModSettingsSection(v, state, invalidate)
                : _models.Build(v, state, invalidate),
        ]).FillHeight();
    }

    private void SyncStateIfNeeded(ConfigTuiState state)
    {
        if (ReferenceEquals(_boundState, state))
            return;

        _boundState = state;
        var mod = state.DraftModConfig ?? new ModConfig();
        SetTextBoxState(_folderState, mod.Folder ?? string.Empty);
        SetTextBoxState(_solutionState, mod.Solution ?? string.Empty);
        SetTextBoxState(_docsSlugState, mod.DocsSlug ?? string.Empty);
        SetTextBoxState(_extraFileInputState, string.Empty);
        _extraFileInput = string.Empty;
        _selectedExtraFileIndex = 0;
        _models.Reset();
    }

    private Hex1bWidget BuildSectionBar(WidgetContext<VStackWidget> v, Action invalidate)
    {
        var settingsLabel = _activeSection == 0 ? "● Mod Settings" : "  Mod Settings";
        var modelsLabel = _activeSection == 1 ? "● Model Overrides" : "  Model Overrides";

        return v.HStack(h =>
        [
            h.Button(settingsLabel).OnClick(_ =>
            {
                _activeSection = 0;
                invalidate();
            }),
            h.Text(" "),
            h.Button(modelsLabel).OnClick(_ =>
            {
                _activeSection = 1;
                invalidate();
            }),
        ]).ContentHeight();
    }

    private Hex1bWidget BuildModSettingsSection(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        Action invalidate)
    {
        var mod = state.DraftModConfig ?? new ModConfig();
        var folderError = GetFolderValidationError(mod.Folder);
        var profileOptions = BuildTestProfileOptions(state, mod.TestProfile);
        var profileIndex = ResolveSelectedProfileIndex(profileOptions, mod.TestProfile);

        var rows = new List<Hex1bWidget>
        {
            v.HStack(h =>
            [
                h.Text("folder:       ").FixedWidth(15),
                h.TextBox().State(_folderState).OnTextChanged(e =>
                {
                    state.UpdateMod(m => m with { Folder = NormalizeOptional(e.NewText) });
                    ClearErrorStatusIfNeeded(state);
                    invalidate();
                }).FixedWidth(36),
                h.Text("  (deployed folder override; blank = auto)"),
            ]).ContentHeight(),
        };

        if (folderError is not null)
        {
            rows.Add(v.Text($"  ! {folderError}"));
        }

        rows.Add(v.HStack(h =>
        [
            h.Text("solution:     ").FixedWidth(15),
            h.TextBox().State(_solutionState).OnTextChanged(e =>
            {
                state.UpdateMod(m => m with { Solution = NormalizeOptional(e.NewText) });
                ClearErrorStatusIfNeeded(state);
                invalidate();
            }).FixedWidth(48),
            h.Text("  (relative .slnx/.sln; blank = auto)"),
        ]).ContentHeight());

        rows.Add(v.HStack(h =>
        [
            h.Text("docs_slug:    ").FixedWidth(15),
            h.TextBox().State(_docsSlugState).OnTextChanged(e =>
            {
                state.UpdateMod(m => m with { DocsSlug = NormalizeOptional(e.NewText) });
                ClearErrorStatusIfNeeded(state);
                invalidate();
            }).FixedWidth(36),
            h.Text("  (Starlight docs slug; blank = none)"),
        ]).ContentHeight());

        rows.Add(v.HStack(h =>
        [
            h.Text("test_profile: ").FixedWidth(15),
            h.Picker(profileOptions, profileIndex).OnSelectionChanged(e =>
            {
                var nextProfile = e.SelectedIndex == 0 ? null : e.SelectedText;
                state.UpdateMod(m => m with { TestProfile = nextProfile });
                invalidate();
            }),
        ]).ContentHeight());

        rows.Add(v.Text(string.Empty));
        rows.Add(v.Text($"extra_files ({mod.ExtraFiles.Count}):"));

        if (mod.ExtraFiles.Count == 0)
        {
            rows.Add(v.Text("  (none)"));
        }
        else
        {
            var selectedExtraIdx = Math.Clamp(_selectedExtraFileIndex, 0, mod.ExtraFiles.Count - 1);
            var extraFileItems = mod.ExtraFiles.Select(file => $"  - {file}").ToArray();
            rows.Add(v.List(extraFileItems)
                .FocusedIndex(selectedExtraIdx)
                .OnFocusChanged(e =>
                {
                    if (e.FocusedIndex >= 0 && e.FocusedIndex < mod.ExtraFiles.Count && e.FocusedIndex != _selectedExtraFileIndex)
                    {
                        _selectedExtraFileIndex = e.FocusedIndex;
                        invalidate();
                    }
                })
                .FixedHeight(Math.Min(6, Math.Max(2, mod.ExtraFiles.Count))));
            rows.Add(v.HStack(h =>
            [
                h.Button("Remove Selected").OnClick(_ => RemoveSelectedExtraFile(state, invalidate)),
            ]).ContentHeight());
        }

        Hex1bWidget addInput = v.TextBox()
            .State(_extraFileInputState)
            .OnTextChanged(e => _extraFileInput = e.NewText)
            .OnSubmit(_ => AddExtraFile(state, invalidate))
            .FixedWidth(36);

        rows.Add(v.HStack(h =>
        [
            h.Text("Add pattern:  ").FixedWidth(15),
            addInput,
            h.Text(" "),
            h.Button("Add Extra File").OnClick(_ => AddExtraFile(state, invalidate)),
        ]).ContentHeight());

        rows.Add(v.Text(string.Empty));
        rows.Add(BuildSaveActionsRow(v, state, invalidate));

        return v.Border(b =>
            [
                b.VScrollPanel(_ => [.. rows]).FillHeight(),
            ])
            .Title("Mod Settings (subcore.json)")
            .FillHeight();
    }

    private Hex1bWidget BuildSaveActionsRow(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        Action invalidate)
    {
        return v.HStack(h =>
        [
            h.Button("Save (s)").OnClick(e =>
            {
                state.TrySave(out _);
                invalidate();
            }),
            h.Text(" "),
            h.Button("Save & Sync AGENTS.md (S)").OnClick(e =>
            {
                state.TrySaveAndSync(out _);
                invalidate();
            }),
        ]).ContentHeight();
    }

    private void AddExtraFile(ConfigTuiState state, Action invalidate)
    {
        var mod = state.DraftModConfig ?? new ModConfig();
        var trimmed = _extraFileInput.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            _extraFileInput = string.Empty;
            SetTextBoxState(_extraFileInputState, string.Empty);
            invalidate();
            return;
        }

        if (mod.ExtraFiles.Contains(trimmed, StringComparer.Ordinal))
        {
            state.SetStatus($"'{trimmed}' is already in extra_files.", isError: true);
            _extraFileInput = string.Empty;
            SetTextBoxState(_extraFileInputState, string.Empty);
            invalidate();
            return;
        }

        state.UpdateMod(m => m with { ExtraFiles = [.. m.ExtraFiles, trimmed] },
            $"Added '{trimmed}' to extra_files");
        _selectedExtraFileIndex = mod.ExtraFiles.Count;
        _extraFileInput = string.Empty;
        SetTextBoxState(_extraFileInputState, string.Empty);
        invalidate();
    }

    private void RemoveSelectedExtraFile(ConfigTuiState state, Action invalidate)
    {
        var mod = state.DraftModConfig ?? new ModConfig();
        if (mod.ExtraFiles.Count == 0)
            return;

        var idx = Math.Clamp(_selectedExtraFileIndex, 0, mod.ExtraFiles.Count - 1);
        var file = mod.ExtraFiles[idx];
        state.UpdateMod(m => m with
        {
            ExtraFiles = m.ExtraFiles.Where((_, i) => i != idx).ToArray(),
        }, $"Removed '{file}' from extra_files");
        _selectedExtraFileIndex = Math.Max(0, Math.Min(_selectedExtraFileIndex, mod.ExtraFiles.Count - 2));
        invalidate();
    }

    private static IReadOnlyList<string> BuildTestProfileOptions(ConfigTuiState state, string? currentProfile)
    {
        var items = new List<string> { NoneProfileOption, TestProfile.DefaultName };
        var seen = new HashSet<string>(StringComparer.Ordinal) { NoneProfileOption, TestProfile.DefaultName };

        foreach (var key in state.DraftConfig.Profiles.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (seen.Add(key))
                items.Add(key);
        }

        if (!string.IsNullOrWhiteSpace(currentProfile) && seen.Add(currentProfile))
            items.Add(currentProfile);

        return items;
    }

    private static int ResolveSelectedProfileIndex(IReadOnlyList<string> options, string? currentProfile)
    {
        if (string.IsNullOrWhiteSpace(currentProfile))
            return 0;

        for (var i = 0; i < options.Count; i++)
        {
            if (string.Equals(options[i], currentProfile, StringComparison.Ordinal))
                return i;
        }

        return 0;
    }

    private static string? GetFolderValidationError(string? folder)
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

    private static void ClearErrorStatusIfNeeded(ConfigTuiState state)
    {
        if (state.StatusIsError)
            state.SetStatus(state.IsDirty ? "Unsaved changes" : "Ready", isError: false);
    }

    private static void SetTextBoxState(TextBoxState state, string value)
    {
        state.Text = value;
        state.ClearSelection();
        state.CursorPosition = value.Length;
    }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
