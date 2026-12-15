using Hex1b;
using Hex1b.Widgets;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;
using Subcore.Core.Mods;

namespace Subcore.Cli.Tui;

internal sealed class ModConfigTuiView : IModConfigTuiView
{
    private const string NoneProfileOption = "(none / default)";
    private const string TargetInherit = "(inherit from global)";
    private const string TargetInline = "(inline)";
    private const string FallbackInherit = "(inherit from global)";
    private const string FallbackNone = "(none)";
    private const string FallbackInline = "(inline)";
    private const string AliasDefaultEffort = "(alias default)";
    private const string EffortInheritGlobal = "(inherit from global)";
    private const string NoTierOption = "(none)";

    private ConfigTuiState? _boundState;
    private int _activeSection;

    private readonly TextBoxState _folderState = new();
    private readonly TextBoxState _solutionState = new();
    private readonly TextBoxState _docsSlugState = new();
    private readonly TextBoxState _extraFileInputState = new();
    private string _extraFileInput = string.Empty;
    private int _selectedExtraFileIndex;

    private string _selectedRole = ModelRoutingValidator.ArchitectRoleName;
    private int _selectedRoleIndex;
    private int _editorRevision;
    private string? _editorError;

    private string _editTargetMode = TargetInherit;
    private readonly TextBoxState _editProviderState = new();
    private readonly TextBoxState _editModelState = new();
    private string _editProvider = string.Empty;
    private string _editModel = string.Empty;
    private string _editTier = string.Empty;
    private string _editEffort = string.Empty;

    private string _editFallbackMode = FallbackNone;
    private readonly TextBoxState _editFallbackProviderState = new();
    private readonly TextBoxState _editFallbackModelState = new();
    private string _editFallbackProvider = string.Empty;
    private string _editFallbackModel = string.Empty;
    private string _editFallbackTier = string.Empty;
    private string _editFallbackEffort = string.Empty;

    private bool? _editReadOnly;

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
                : BuildModelOverridesSection(v, state, invalidate),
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
        _selectedRoleIndex = 0;
        _selectedRole = BuiltInRoles.All[0].Name;
        LoadRoleEditor(state, _selectedRole);
    }

    private Hex1bWidget BuildSectionBar(WidgetContext<VStackWidget> v, Action invalidate)
    {
        var settingsLabel = _activeSection == 0 ? "[*] Mod Settings" : "[ ] Mod Settings";
        var modelsLabel = _activeSection == 1 ? "[*] Model Overrides" : "[ ] Model Overrides";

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
            h.Text("   (Use Tab / Shift+Tab / Enter to navigate)"),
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

    private Hex1bWidget BuildModelOverridesSection(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        Action invalidate)
    {
        var globalResolved = TryResolve(state.DraftConfig, null, out var globalError);
        var effectiveResolved = TryResolve(state.DraftConfig, state.DraftModConfig, out var modError);
        var resolveError = modError ?? globalError;

        var globalByRole = globalResolved?.Roles.ToDictionary(r => r.Role, StringComparer.Ordinal)
            ?? new Dictionary<string, ResolvedRoleBinding>(StringComparer.Ordinal);
        var effectiveRoles = effectiveResolved?.Roles ?? [];

        var globalEnabledLabel = state.DraftConfig.Models?.Enabled == true ? "enabled" : "disabled";
        var enabledOptions = new[]
        {
            $"Inherit global (currently {globalEnabledLabel})",
            "Force Enabled",
            "Force Disabled",
        };
        var enabledIndex = state.DraftModConfig?.Models?.Enabled switch
        {
            true => 1,
            false => 2,
            null => 0,
        };

        var mergedAliases = CollectMergedAliases(state);

        var content = new List<Hex1bWidget>
        {
            v.HStack(h =>
            [
                h.Text("models.enabled: ").FixedWidth(16),
                h.Picker(enabledOptions, enabledIndex).OnSelectionChanged(e =>
                {
                    bool? nextEnabled = e.SelectedIndex switch
                    {
                        1 => true,
                        2 => false,
                        _ => null,
                    };
                    UpdateModModels(state, m => m with { Enabled = nextEnabled }, "Updated mod models.enabled");
                    invalidate();
                }),
            ]).ContentHeight(),
        };

        if (resolveError is not null)
        {
            content.Add(v.Text($"! Model resolution error: {resolveError}"));
        }

        content.Add(BuildRolesTable(v, state, effectiveRoles, globalByRole, invalidate));
        content.Add(BuildSelectedRoleEditor(v, state, globalByRole, mergedAliases, invalidate));

        return v.VStack(_ => [.. content]).FillHeight();
    }

    private Hex1bWidget BuildRolesTable(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        IReadOnlyList<ResolvedRoleBinding> effectiveRoles,
        IReadOnlyDictionary<string, ResolvedRoleBinding> globalByRole,
        Action invalidate)
    {
        var roleRows = effectiveRoles.Count > 0
            ? effectiveRoles
            : BuiltInRoles.All.Select(r => new ResolvedRoleBinding(
                r.Name,
                IsBuiltIn: true,
                ReadOnly: r.DefaultReadOnly,
                Source: RoleBindingSource.Inherit,
                Target: null,
                Fallback: null)).ToList();

        var selectedIdx = Math.Clamp(_selectedRoleIndex, 0, Math.Max(0, roleRows.Count - 1));
        if (roleRows.Count > 0 && !string.Equals(roleRows[selectedIdx].Role, _selectedRole, StringComparison.Ordinal))
        {
            var found = false;
            for (var i = 0; i < roleRows.Count; i++)
            {
                if (string.Equals(roleRows[i].Role, _selectedRole, StringComparison.Ordinal))
                {
                    selectedIdx = i;
                    _selectedRoleIndex = i;
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                _selectedRoleIndex = selectedIdx;
                _selectedRole = roleRows[_selectedRoleIndex].Role;
                LoadRoleEditor(state, _selectedRole);
            }
        }

        var labels = roleRows.Select(role =>
        {
            var isSelected = string.Equals(role.Role, _selectedRole, StringComparison.Ordinal);
            var marker = isSelected ? ">" : " ";
            var rwBadge = role.ReadOnly ? "[RO]" : "[RW]";
            var sourceBadge = role.Source switch
            {
                RoleBindingSource.Mod => "[mod override]",
                RoleBindingSource.Global => "[inherited: global]",
                _ => "[inherit]",
            };

            globalByRole.TryGetValue(role.Role, out var globalBinding);
            var globalText = FormatTargetSummary(globalBinding?.Target, globalBinding?.Fallback);
            var effectiveText = FormatTargetSummary(role.Target, role.Fallback);
            return $"{marker} {role.Role,-12} {rwBadge} {sourceBadge,-19} | Global: {globalText} | Effective: {effectiveText}";
        }).ToArray();

        return v.Border(b =>
        [
            b.List(labels)
                .FocusedIndex(selectedIdx)
                .OnFocusChanged(e =>
                {
                    if (e.FocusedIndex >= 0 && e.FocusedIndex < roleRows.Count && e.FocusedIndex != _selectedRoleIndex)
                    {
                        _selectedRoleIndex = e.FocusedIndex;
                        LoadRoleEditor(state, roleRows[_selectedRoleIndex].Role);
                        invalidate();
                    }
                })
                .FillHeight(),
        ]).Title($"Roles ({roleRows.Count})").FillHeight();
    }

    private Hex1bWidget BuildSelectedRoleEditor(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        IReadOnlyDictionary<string, ResolvedRoleBinding> globalByRole,
        IReadOnlyList<string> mergedAliases,
        Action invalidate)
    {
        globalByRole.TryGetValue(_selectedRole, out var globalBinding);
        RoleBindingConfig? globalRole = null;
        state.DraftConfig.Models?.Roles.TryGetValue(_selectedRole, out globalRole);

        var inheritedTarget = FormatTargetOnly(globalBinding?.Target);
        var inheritedEffort = globalBinding?.Target?.Effort ?? "(default)";
        var inheritedFallback = FormatFallbackOnly(globalBinding?.Fallback);
        var inheritedLine = $"Inherited global: {inheritedTarget} | thinking: {inheritedEffort} | fallback: {inheritedFallback}";

        var isArchitect = string.Equals(_selectedRole, ModelRoutingValidator.ArchitectRoleName, StringComparison.Ordinal);

        Hex1bWidget editorBody = _editorRevision % 2 == 0
            ? v.VScrollPanel(e => BuildRoleEditorRows(e, state, inheritedLine, isArchitect, globalRole, mergedAliases, invalidate)).FillHeight()
            : v.HStack(e =>
            [
                e.VScrollPanel(inner => BuildRoleEditorRows(inner, state, inheritedLine, isArchitect, globalRole, mergedAliases, invalidate))
                    .FillWidth()
                    .FillHeight(),
            ]).FillHeight();

        return v.Border(_ => [editorBody])
            .Title($"Selected Role Mod Override: {_selectedRole}")
            .FillHeight();
    }

    private Hex1bWidget[] BuildRoleEditorRows(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        string inheritedLine,
        bool isArchitect,
        RoleBindingConfig? globalRole,
        IReadOnlyList<string> mergedAliases,
        Action invalidate)
    {
        var targetOptions = new List<string> { TargetInherit, TargetInline };
        targetOptions.AddRange(mergedAliases);
        if (!string.IsNullOrEmpty(_editTargetMode) && !targetOptions.Contains(_editTargetMode, StringComparer.Ordinal))
            targetOptions.Add(_editTargetMode);
        var targetIndex = Math.Max(0, targetOptions.IndexOf(_editTargetMode));

        var showInheritEffort = string.Equals(_editTargetMode, TargetInherit, StringComparison.Ordinal)
            && globalRole?.Effort is not null;
        var effortOptions = new List<string>();
        if (showInheritEffort)
            effortOptions.Add(EffortInheritGlobal);
        effortOptions.Add(AliasDefaultEffort);
        effortOptions.AddRange(ModelRoutingValidator.AllowedEfforts);
        var effortIndex = string.IsNullOrEmpty(_editEffort)
            ? Math.Max(0, effortOptions.IndexOf(AliasDefaultEffort))
            : Math.Max(0, effortOptions.IndexOf(_editEffort));

        var fbEffortOptions = new List<string> { AliasDefaultEffort };
        fbEffortOptions.AddRange(ModelRoutingValidator.AllowedEfforts);

        var fallbackOptions = new List<string> { FallbackInherit, FallbackNone, FallbackInline };
        fallbackOptions.AddRange(mergedAliases);
        if (!string.IsNullOrEmpty(_editFallbackMode) && !fallbackOptions.Contains(_editFallbackMode, StringComparer.Ordinal))
            fallbackOptions.Add(_editFallbackMode);
        var fallbackIndex = Math.Max(0, fallbackOptions.IndexOf(_editFallbackMode));

        var fbEffortIndex = string.IsNullOrEmpty(_editFallbackEffort)
            ? 0
            : Math.Max(0, fbEffortOptions.IndexOf(_editFallbackEffort));

        var tierOptions = new List<string> { NoTierOption };
        tierOptions.AddRange(ModelRoutingValidator.AllowedTiers);

        var targetBlockRows = new List<Hex1bWidget>
        {
            v.HStack(h =>
            [
                h.Text("Target: ").FixedWidth(10),
                h.Picker(targetOptions, targetIndex).OnSelectionChanged(e =>
                {
                    var wasInline = string.Equals(_editTargetMode, TargetInline, StringComparison.Ordinal);
                    var isInline = string.Equals(e.SelectedText, TargetInline, StringComparison.Ordinal);
                    var wasShowInheritEffort = string.Equals(_editTargetMode, TargetInherit, StringComparison.Ordinal)
                        && globalRole?.Effort is not null;
                    var isShowInheritEffort = string.Equals(e.SelectedText, TargetInherit, StringComparison.Ordinal)
                        && globalRole?.Effort is not null;
                    _editTargetMode = e.SelectedText;
                    if (!isShowInheritEffort
                        && string.Equals(_editEffort, EffortInheritGlobal, StringComparison.Ordinal))
                    {
                        _editEffort = string.Empty;
                    }

                    _editorError = null;
                    if (wasInline != isInline || wasShowInheritEffort != isShowInheritEffort)
                        _editorRevision++;
                    invalidate();
                }),
                h.Text("   Thinking (effort): "),
                h.Picker(effortOptions, effortIndex).OnSelectionChanged(e =>
                {
                    _editEffort = string.Equals(e.SelectedText, AliasDefaultEffort, StringComparison.Ordinal)
                        ? string.Empty
                        : e.SelectedText;
                    _editorError = null;
                    invalidate();
                }),
            ]).ContentHeight(),
        };

        if (string.Equals(_editTargetMode, TargetInline, StringComparison.Ordinal))
        {
            var tierIndex = string.IsNullOrEmpty(_editTier) ? 0 : Math.Max(0, tierOptions.IndexOf(_editTier));
            targetBlockRows.Add(v.HStack(h =>
            [
                h.Text("  Provider: "),
                h.TextBox().State(_editProviderState).OnTextChanged(e => _editProvider = e.NewText).FixedWidth(16),
                h.Text("  Model: "),
                h.TextBox().State(_editModelState).OnTextChanged(e => _editModel = e.NewText).FixedWidth(24),
                h.Text("  Tier: "),
                h.Picker(tierOptions, tierIndex).OnSelectionChanged(e =>
                {
                    _editTier = e.SelectedIndex == 0 ? string.Empty : e.SelectedText;
                    _editorError = null;
                    invalidate();
                }),
            ]).ContentHeight());
        }

        var fallbackBlockRows = new List<Hex1bWidget>
        {
            v.HStack(h =>
            [
                h.Text("Fallback: ").FixedWidth(10),
                h.Picker(fallbackOptions, fallbackIndex).OnSelectionChanged(e =>
                {
                    var wasInline = string.Equals(_editFallbackMode, FallbackInline, StringComparison.Ordinal);
                    var isInline = string.Equals(e.SelectedText, FallbackInline, StringComparison.Ordinal);
                    _editFallbackMode = e.SelectedText;
                    _editorError = null;
                    if (wasInline != isInline)
                        _editorRevision++;
                    invalidate();
                }),
                h.Text("   FB Thinking: "),
                h.Picker(fbEffortOptions, fbEffortIndex).OnSelectionChanged(e =>
                {
                    _editFallbackEffort = e.SelectedIndex == 0 ? string.Empty : e.SelectedText;
                    _editorError = null;
                    invalidate();
                }),
            ]).ContentHeight(),
        };

        if (string.Equals(_editFallbackMode, FallbackInline, StringComparison.Ordinal))
        {
            var fbTierIndex = string.IsNullOrEmpty(_editFallbackTier) ? 0 : Math.Max(0, tierOptions.IndexOf(_editFallbackTier));
            fallbackBlockRows.Add(v.HStack(h =>
            [
                h.Text("  FB Prov:  "),
                h.TextBox().State(_editFallbackProviderState).OnTextChanged(e => _editFallbackProvider = e.NewText).FixedWidth(16),
                h.Text("  FB Model: "),
                h.TextBox().State(_editFallbackModelState).OnTextChanged(e => _editFallbackModel = e.NewText).FixedWidth(24),
                h.Text("  Tier: "),
                h.Picker(tierOptions, fbTierIndex).OnSelectionChanged(e =>
                {
                    _editFallbackTier = e.SelectedIndex == 0 ? string.Empty : e.SelectedText;
                    _editorError = null;
                    invalidate();
                }),
            ]).ContentHeight());
        }

        var rows = new List<Hex1bWidget>
        {
            v.Text(inheritedLine),
            v.VStack(_ => [.. targetBlockRows]).ContentHeight(),
            v.VStack(_ => [.. fallbackBlockRows]).ContentHeight(),
        };

        if (isArchitect)
        {
            rows.Add(v.Text("Read-only: Locked ON (architect is strictly read-only)"));
        }
        else
        {
            var readOnlyOptions = new[] { "(inherit)", "Read-Only (true)", "Read-Write (false)" };
            var roIndex = _editReadOnly switch
            {
                true => 1,
                false => 2,
                null => 0,
            };
            rows.Add(v.HStack(h =>
            [
                h.Text("Read-only: "),
                h.Picker(readOnlyOptions, roIndex).OnSelectionChanged(e =>
                {
                    _editReadOnly = e.SelectedIndex switch
                    {
                        1 => true,
                        2 => false,
                        _ => null,
                    };
                    _editorError = null;
                    invalidate();
                }),
            ]).ContentHeight());
        }

        if (_editorError is not null)
        {
            rows.Add(v.Text($"! {_editorError}"));
        }

        rows.Add(v.HStack(h =>
        [
            h.Button("Apply Mod Override").OnClick(_ => ApplyRoleOverride(state, invalidate)),
            h.Text(" "),
            h.Button("Clear Mod Override").OnClick(_ => ClearRoleOverride(state, invalidate)),
            h.Text("   "),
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
        ]).ContentHeight());

        return [.. rows];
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

    private void LoadRoleEditor(ConfigTuiState state, string roleName)
    {
        _selectedRole = roleName;
        _editorError = null;
        _editorRevision++;

        RoleBindingConfig? modRole = null;
        state.DraftModConfig?.Models?.Roles.TryGetValue(roleName, out modRole);

        RoleBindingConfig? globalRole = null;
        state.DraftConfig.Models?.Roles.TryGetValue(roleName, out globalRole);

        if (modRole is null)
        {
            _editTargetMode = TargetInherit;
            _editProvider = string.Empty;
            _editModel = string.Empty;
            _editTier = string.Empty;
            _editEffort = globalRole?.Effort is not null ? EffortInheritGlobal : string.Empty;
            _editFallbackMode = globalRole?.Fallback is not null ? FallbackInherit : FallbackNone;
            _editFallbackProvider = string.Empty;
            _editFallbackModel = string.Empty;
            _editFallbackTier = string.Empty;
            _editFallbackEffort = string.Empty;
            _editReadOnly = null;
            SetTextBoxState(_editProviderState, string.Empty);
            SetTextBoxState(_editModelState, string.Empty);
            SetTextBoxState(_editFallbackProviderState, string.Empty);
            SetTextBoxState(_editFallbackModelState, string.Empty);
            return;
        }

        if (modRole.Use is not null)
            _editTargetMode = modRole.Use;
        else if (modRole.Provider is not null || modRole.Model is not null || modRole.Tier is not null)
            _editTargetMode = TargetInline;
        else
            _editTargetMode = TargetInherit;

        _editProvider = modRole.Provider ?? string.Empty;
        _editModel = modRole.Model ?? string.Empty;
        _editTier = modRole.Tier ?? string.Empty;
        _editEffort = modRole.Effort ?? string.Empty;

        if (modRole.Fallback is null)
            _editFallbackMode = FallbackNone;
        else if (modRole.Fallback.Use is not null)
            _editFallbackMode = modRole.Fallback.Use;
        else
            _editFallbackMode = FallbackInline;

        _editFallbackProvider = modRole.Fallback?.Provider ?? string.Empty;
        _editFallbackModel = modRole.Fallback?.Model ?? string.Empty;
        _editFallbackTier = modRole.Fallback?.Tier ?? string.Empty;
        _editFallbackEffort = modRole.Fallback?.Effort ?? string.Empty;
        _editReadOnly = modRole.ReadOnly;

        SetTextBoxState(_editProviderState, _editProvider);
        SetTextBoxState(_editModelState, _editModel);
        SetTextBoxState(_editFallbackProviderState, _editFallbackProvider);
        SetTextBoxState(_editFallbackModelState, _editFallbackModel);
    }

    private void ApplyRoleOverride(ConfigTuiState state, Action invalidate)
    {
        var isArchitect = string.Equals(_selectedRole, ModelRoutingValidator.ArchitectRoleName, StringComparison.Ordinal);
        if (isArchitect && _editReadOnly == false)
        {
            _editorError = $"Role '{ModelRoutingValidator.ArchitectRoleName}' is strictly read-only and cannot set read_only to false.";
            state.SetStatus(_editorError, isError: true);
            invalidate();
            return;
        }

        string? use = null;
        string? provider = null;
        string? model = null;
        string? tier = null;

        RoleBindingConfig? globalRole = null;
        state.DraftConfig.Models?.Roles.TryGetValue(_selectedRole, out globalRole);

        if (string.Equals(_editTargetMode, TargetInherit, StringComparison.Ordinal))
        {
            if (globalRole is not null)
            {
                use = globalRole.Use;
                provider = globalRole.Provider;
                model = globalRole.Model;
                tier = globalRole.Tier;
            }
            else
            {
                _editorError = "Select a target alias or inline provider/model/tier for this role override.";
                state.SetStatus(_editorError, isError: true);
                invalidate();
                return;
            }
        }
        else if (string.Equals(_editTargetMode, TargetInline, StringComparison.Ordinal))
        {
            provider = NormalizeOptional(_editProvider);
            model = NormalizeOptional(_editModel);
            tier = NormalizeOptional(_editTier);
        }
        else
        {
            use = _editTargetMode;
        }

        RoleFallbackConfig? fallback = null;
        if (string.Equals(_editFallbackMode, FallbackInherit, StringComparison.Ordinal))
        {
            if (globalRole?.Fallback is not null)
            {
                fallback = new RoleFallbackConfig
                {
                    Use = globalRole.Fallback.Use,
                    Provider = globalRole.Fallback.Provider,
                    Model = globalRole.Fallback.Model,
                    Tier = globalRole.Fallback.Tier,
                    Effort = NormalizeOptional(_editFallbackEffort) ?? globalRole.Fallback.Effort,
                };
            }
        }
        else if (string.Equals(_editFallbackMode, FallbackInline, StringComparison.Ordinal))
        {
            fallback = new RoleFallbackConfig
            {
                Provider = NormalizeOptional(_editFallbackProvider),
                Model = NormalizeOptional(_editFallbackModel),
                Tier = NormalizeOptional(_editFallbackTier),
                Effort = NormalizeOptional(_editFallbackEffort),
            };
        }
        else if (!string.Equals(_editFallbackMode, FallbackNone, StringComparison.Ordinal))
        {
            fallback = new RoleFallbackConfig
            {
                Use = _editFallbackMode,
                Effort = NormalizeOptional(_editFallbackEffort),
            };
        }

        var isInheritTarget = string.Equals(_editTargetMode, TargetInherit, StringComparison.Ordinal);
        var effort = string.Equals(_editEffort, EffortInheritGlobal, StringComparison.Ordinal)
            ? (isInheritTarget ? globalRole?.Effort : null)
            : NormalizeOptional(_editEffort);
        var readOnly = isArchitect
            ? null
            : _editReadOnly ?? (isInheritTarget ? globalRole?.ReadOnly : null);

        var binding = new RoleBindingConfig
        {
            Use = use,
            Provider = provider,
            Model = model,
            Tier = tier,
            Effort = effort,
            Fallback = fallback,
            ReadOnly = readOnly,
        };

        var currentMod = state.DraftModConfig ?? new ModConfig();
        var currentModels = currentMod.Models ?? new ModModelsConfig();
        var nextRoles = new Dictionary<string, RoleBindingConfig>(currentModels.Roles, StringComparer.Ordinal)
        {
            [_selectedRole] = binding,
        };
        var candidateModels = currentModels with { Roles = nextRoles };
        var candidateMod = currentMod with { Models = candidateModels };

        try
        {
            candidateMod.Validate(state.ModConfigPath);
            ModelRoutingResolver.Resolve(state.DraftConfig, candidateMod);
        }
        catch (SubcoreException ex)
        {
            _editorError = ex.Message;
            state.SetStatus(ex.Message, isError: true);
            invalidate();
            return;
        }

        _editorError = null;
        state.UpdateMod(_ => candidateMod, $"Applied mod override for '{_selectedRole}'");
        LoadRoleEditor(state, _selectedRole);
        invalidate();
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

    private void ClearRoleOverride(ConfigTuiState state, Action invalidate)
    {
        var currentModels = state.DraftModConfig?.Models;
        if (currentModels is null || !currentModels.Roles.ContainsKey(_selectedRole))
        {
            LoadRoleEditor(state, _selectedRole);
            state.SetStatus($"No mod override to clear for '{_selectedRole}'");
            invalidate();
            return;
        }

        var clearedRole = _selectedRole;
        var nextRoles = new Dictionary<string, RoleBindingConfig>(currentModels.Roles, StringComparer.Ordinal);
        nextRoles.Remove(clearedRole);
        var cleaned = CleanupModModels(currentModels with { Roles = nextRoles });

        state.UpdateMod(m => m with { Models = cleaned }, $"Cleared mod override for '{clearedRole}'");

        var effectiveResolved = TryResolve(state.DraftConfig, state.DraftModConfig, out _);
        var roleRows = effectiveResolved?.Roles ?? [];
        if (roleRows.Count > 0 && !roleRows.Any(r => string.Equals(r.Role, _selectedRole, StringComparison.Ordinal)))
        {
            _selectedRoleIndex = Math.Clamp(_selectedRoleIndex, 0, roleRows.Count - 1);
            _selectedRole = roleRows[_selectedRoleIndex].Role;
        }

        LoadRoleEditor(state, _selectedRole);
        invalidate();
    }

    private static void UpdateModModels(
        ConfigTuiState state,
        Func<ModModelsConfig, ModModelsConfig> mutator,
        string status)
    {
        state.UpdateMod(m =>
        {
            var next = mutator(m.Models ?? new ModModelsConfig());
            return m with { Models = CleanupModModels(next) };
        }, status);
    }

    private static ModModelsConfig? CleanupModModels(ModModelsConfig models) =>
        models.Enabled is null && models.Aliases.Count == 0 && models.Roles.Count == 0
            ? null
            : models;

    private static ResolvedModelsConfig? TryResolve(SubcoreConfig global, ModConfig? mod, out string? error)
    {
        try
        {
            error = null;
            return ModelRoutingResolver.Resolve(global, mod);
        }
        catch (SubcoreException ex)
        {
            error = ex.Message;
            return null;
        }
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

    private static IReadOnlyList<string> CollectMergedAliases(ConfigTuiState state)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        if (state.DraftConfig.Models is not null)
        {
            foreach (var key in state.DraftConfig.Models.Aliases.Keys)
                names.Add(key);
        }

        if (state.DraftModConfig?.Models is not null)
        {
            foreach (var key in state.DraftModConfig.Models.Aliases.Keys)
                names.Add(key);
        }

        return [.. names];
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

    private static string FormatTargetOnly(ResolvedModelTarget? target)
    {
        if (target is null)
            return "(none)";

        if (target.AliasName is not null)
            return target.AliasName;

        var provider = target.Provider ?? "*";
        var model = target.Model ?? "*";
        var tier = target.Tier is not null ? $" [{target.Tier}]" : string.Empty;
        return $"{provider}/{model}{tier}";
    }

    private static string FormatFallbackOnly(ResolvedModelTarget? fallback)
    {
        if (fallback is null)
            return "(none)";

        var baseText = FormatTargetOnly(fallback);
        return fallback.Effort is not null ? $"{baseText} ({fallback.Effort})" : baseText;
    }

    private static string FormatTargetSummary(ResolvedModelTarget? target, ResolvedModelTarget? fallback)
    {
        if (target is null)
            return "(none)";

        var effort = target.Effort is not null ? $" ({target.Effort})" : string.Empty;
        var fb = fallback is not null ? $" fb:{FormatFallbackOnly(fallback)}" : string.Empty;
        return $"{FormatTargetOnly(target)}{effort}{fb}";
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
