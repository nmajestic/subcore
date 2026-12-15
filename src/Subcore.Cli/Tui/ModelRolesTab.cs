using System.Text.RegularExpressions;
using Hex1b;
using Hex1b.Widgets;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Cli.Tui;

internal sealed partial class ModelRolesTab : IConfigTuiTab
{
    private const string InheritOption = "(inherit)";
    private const string InlineOption = "(inline)";
    private const string NoneOption = "(none)";
    private const string EffortAliasDefaultOption = "(inherit / alias default)";
    private const string EffortHint = "Maps to thought_level (Antigravity) / effort (Claude, Codex)";

    private static readonly IReadOnlyList<string> TierOptions =
    [
        NoneOption,
        .. ModelRoutingValidator.AllowedTiers,
    ];

    private static readonly IReadOnlyList<string> RoleEffortOptions =
    [
        EffortAliasDefaultOption,
        .. ModelRoutingValidator.AllowedEfforts,
    ];

    private static readonly IReadOnlyList<string> AliasEffortOptions =
    [
        NoneOption,
        .. ModelRoutingValidator.AllowedEfforts,
    ];

    private enum SubView
    {
        Roles,
        Aliases,
    }

    private SubView _activeView = SubView.Roles;
    private int _selectedTemplateIndex;
    private int _selectedRoleIndex;
    private string? _loadedRoleName;
    private bool _roleEditorInitialized;

    // Role editor draft fields
    private string _roleTargetMode = InheritOption;
    private string _roleProvider = string.Empty;
    private string _roleModel = string.Empty;
    private string _roleTier = NoneOption;
    private string _roleEffort = EffortAliasDefaultOption;
    private string _roleFallbackMode = NoneOption;
    private string _roleFallbackProvider = string.Empty;
    private string _roleFallbackModel = string.Empty;
    private string _roleFallbackTier = NoneOption;
    private string _roleFallbackEffort = EffortAliasDefaultOption;
    private bool? _roleReadOnly;
    private string _newCustomRoleName = string.Empty;
    private string? _roleEditorError;

    private readonly TextBoxState _newCustomRoleState = new();
    private readonly TextBoxState _roleProviderState = new();
    private readonly TextBoxState _roleModelState = new();
    private readonly TextBoxState _roleFallbackProviderState = new();
    private readonly TextBoxState _roleFallbackModelState = new();

    // Alias editor draft fields
    private int _selectedAliasIndex;
    private string? _loadedAliasName;
    private bool _aliasEditorInitialized;
    private bool _creatingNewAlias;
    private string _aliasName = string.Empty;
    private string _aliasTargetMode = InlineOption;
    private string _aliasProvider = string.Empty;
    private string _aliasModel = string.Empty;
    private string _aliasTier = NoneOption;
    private string _aliasEffort = NoneOption;
    private string? _aliasEditorMessage;
    private bool _aliasEditorIsError;

    private readonly TextBoxState _aliasNameState = new();
    private readonly TextBoxState _aliasProviderState = new();
    private readonly TextBoxState _aliasModelState = new();

    public string Id => "models";

    public string Title => "Model Roles";

    public Hex1bWidget Build(WidgetContext<VStackWidget> ctx, ConfigTuiState state, Action invalidate)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(invalidate);

        var snapshot = InspectProvidersSafe(state);
        var models = state.DraftConfig.Models;
        var enabled = models?.Enabled ?? false;

        var roleNames = GetAllRoleNames(models);
        if (_selectedRoleIndex < 0 || _selectedRoleIndex >= roleNames.Count)
            _selectedRoleIndex = 0;

        var selectedRoleName = roleNames.Count > 0 ? roleNames[_selectedRoleIndex] : ModelRoutingValidator.ArchitectRoleName;
        if (!_roleEditorInitialized || !string.Equals(_loadedRoleName, selectedRoleName, StringComparison.Ordinal))
        {
            LoadRoleIntoEditor(models, selectedRoleName);
        }

        var aliasNames = GetSortedAliasNames(models);
        if (_selectedAliasIndex < 0 || _selectedAliasIndex >= aliasNames.Count)
            _selectedAliasIndex = 0;

        if (!_aliasEditorInitialized)
        {
            if (aliasNames.Count > 0)
                LoadAliasIntoEditor(models, aliasNames[_selectedAliasIndex]);
            else
                ResetAliasEditorForNew();
        }

        return ctx.VStack(v =>
        [
            BuildTopControls(v, state, snapshot, enabled, invalidate),
            BuildTemplateBar(v, state, snapshot, invalidate),
            _activeView == SubView.Roles
                ? BuildRolesView(v, state, snapshot, models, roleNames, selectedRoleName, invalidate)
                : BuildAliasesView(v, state, snapshot, models, aliasNames, invalidate),
            BuildDiagnosticsPanel(v, state, snapshot, enabled),
        ]).FillHeight();
    }

    private Hex1bWidget BuildTopControls(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        ProviderAvailabilitySnapshot snapshot,
        bool enabled,
        Action invalidate)
    {
        var label = enabled
            ? "Model Routing Enabled"
            : "Model Routing Disabled (opt-in)";

        var rolesButtonLabel = _activeView == SubView.Roles ? "[* Roles View]" : "[ Roles View ]";
        var aliasesButtonLabel = _activeView == SubView.Aliases ? "[* Aliases View]" : "[ Aliases View ]";

        return v.HStack(h =>
        [
            h.Checkbox(enabled, label).OnToggled(e =>
            {
                var nextEnabled = e.NewValue == CheckboxValue.Checked;
                state.UpdateGlobal(
                    c => c with
                    {
                        Models = (c.Models ?? new ModelsConfig()) with { Enabled = nextEnabled },
                    },
                    nextEnabled ? "Model routing enabled" : "Model routing disabled");
                invalidate();
            }),
            h.Text(string.Empty).FillWidth(),
            h.Button(rolesButtonLabel).OnClick(_ =>
            {
                _activeView = SubView.Roles;
                _roleEditorError = null;
                invalidate();
            }),
            h.Text(" "),
            h.Button(aliasesButtonLabel).OnClick(_ =>
            {
                _activeView = SubView.Aliases;
                _aliasEditorMessage = null;
                invalidate();
            }),
        ]).ContentHeight();
    }

    private Hex1bWidget BuildTemplateBar(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        ProviderAvailabilitySnapshot snapshot,
        Action invalidate)
    {
        var templates = ModelPlanTemplates.All;
        if (_selectedTemplateIndex < 0 || _selectedTemplateIndex >= templates.Count)
            _selectedTemplateIndex = 0;

        var labels = templates
            .Select(t => $"{t.Name} {t.EvaluateCompatibility(snapshot.AvailableProviders).Badge}")
            .ToArray();

        return v.HStack(h =>
        [
            h.Text("Starter Template: "),
            h.Picker(labels, _selectedTemplateIndex).OnSelectionChanged(e =>
            {
                _selectedTemplateIndex = e.SelectedIndex;
                invalidate();
            }),
            h.Text(" "),
            h.Button("Apply Template").OnClick(_ =>
            {
                var template = templates[Math.Clamp(_selectedTemplateIndex, 0, templates.Count - 1)];
                var built = template.BuildConfig();
                state.UpdateGlobal(
                    c => c with { Models = built },
                    $"Applied template '{template.Name}'");
                _selectedRoleIndex = 0;
                _selectedAliasIndex = 0;
                _newCustomRoleName = string.Empty;
                SetTextBoxState(_newCustomRoleState, string.Empty);
                _roleEditorInitialized = false;
                _aliasEditorInitialized = false;
                _roleEditorError = null;
                _aliasEditorMessage = null;
                invalidate();
            }),
        ]).ContentHeight();
    }

    private Hex1bWidget BuildRolesView(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        ProviderAvailabilitySnapshot snapshot,
        ModelsConfig? models,
        IReadOnlyList<string> roleNames,
        string selectedRoleName,
        Action invalidate)
    {
        var roleRows = roleNames
            .Select(name => FormatRoleRow(name, models, snapshot))
            .ToArray();

        var aliasNames = GetSortedAliasNames(models);
        var targetModeOptions = BuildTargetModeOptions(aliasNames);
        var fallbackModeOptions = BuildFallbackModeOptions(aliasNames);

        return v.HStack(h =>
        [
            h.Border(left =>
            [
                left.List(roleRows).FocusedIndex(_selectedRoleIndex)
                    .OnSelectionChanged(e =>
                    {
                        if (e.SelectedIndex >= 0 && e.SelectedIndex < roleNames.Count && e.SelectedIndex != _selectedRoleIndex)
                        {
                            _selectedRoleIndex = e.SelectedIndex;
                            LoadRoleIntoEditor(models, roleNames[_selectedRoleIndex]);
                            _roleEditorError = null;
                            invalidate();
                        }
                    })
                    .FillHeight(),
                left.HStack(addRow =>
                [
                    addRow.Text("Custom: "),
                    addRow.TextBox()
                        .State(_newCustomRoleState)
                        .OnTextChanged(e =>
                        {
                            _newCustomRoleName = e.NewText;
                            invalidate();
                        })
                        .FillWidth(),
                    addRow.Text(" "),
                    addRow.Button("Add Custom Role").OnClick(_ =>
                    {
                        AddCustomRole(state, models, invalidate);
                    }),
                ]).ContentHeight(),
            ]).Title("Roles").FillWidth(),

            h.Border(right =>
            [
                right.VScrollPanel(inner => BuildRoleEditorContent(
                    inner,
                    state,
                    snapshot,
                    models,
                    selectedRoleName,
                    targetModeOptions,
                    fallbackModeOptions,
                    invalidate)).FillHeight(),
            ])
            .Title($"Role Editor: {selectedRoleName}")
            .FillWidth(),
        ]).FillHeight();
    }

    private Hex1bWidget[] BuildRoleEditorContent(
        WidgetContext<VStackWidget> right,
        ConfigTuiState state,
        ProviderAvailabilitySnapshot snapshot,
        ModelsConfig? models,
        string roleName,
        IReadOnlyList<string> targetModeOptions,
        IReadOnlyList<string> fallbackModeOptions,
        Action invalidate)
    {
        var isArchitect = string.Equals(roleName, ModelRoutingValidator.ArchitectRoleName, StringComparison.Ordinal);
        BuiltInRoles.TryGet(roleName, out var builtIn);

        var rows = new List<Hex1bWidget>();

        if (isArchitect)
        {
            rows.Add(right.Text("Boundary: [read-only] (enforced — never writes code)"));
        }
        else
        {
            var boundaryLabel = FormatBoundaryLabel(_roleReadOnly, builtIn);
            rows.Add(right.HStack(r =>
            [
                r.Text("Boundary: "),
                r.Button(boundaryLabel).OnClick(_ =>
                {
                    _roleReadOnly = _roleReadOnly switch
                    {
                        null => true,
                        true => false,
                        false => null,
                    };
                    invalidate();
                }),
            ]).ContentHeight());
        }

        rows.Add(right.HStack(r =>
        [
            r.Text("Target:   "),
            r.Button($"[ {_roleTargetMode} ]").OnClick(_ =>
            {
                _roleTargetMode = CycleOption(targetModeOptions, _roleTargetMode);
                invalidate();
            }),
        ]).ContentHeight());

        if (string.Equals(_roleTargetMode, InlineOption, StringComparison.Ordinal))
        {
            rows.Add(right.HStack(r =>
            [
                r.Text("Provider: "),
                r.TextBox().State(_roleProviderState).OnTextChanged(e =>
                {
                    _roleProvider = e.NewText;
                    invalidate();
                }).FillWidth(),
                r.Text(" Model: "),
                r.TextBox().State(_roleModelState).OnTextChanged(e =>
                {
                    _roleModel = e.NewText;
                    invalidate();
                }).FillWidth(),
            ]).ContentHeight());

            rows.Add(right.HStack(r =>
            [
                r.Text("Tier:     "),
                r.Button($"[ {_roleTier} ]").OnClick(_ =>
                {
                    _roleTier = CycleOption(TierOptions, _roleTier);
                    invalidate();
                }),
            ]).ContentHeight());
        }

        rows.Add(right.HStack(r =>
        [
            r.Text("Thinking: "),
            r.Button($"[ {_roleEffort} ]").OnClick(_ =>
            {
                _roleEffort = CycleOption(RoleEffortOptions, _roleEffort);
                invalidate();
            }),
        ]).ContentHeight());
        rows.Add(right.Text(EffortHint));

        rows.Add(right.HStack(r =>
        [
            r.Text("Fallback: "),
            r.Button($"[ {_roleFallbackMode} ]").OnClick(_ =>
            {
                _roleFallbackMode = CycleOption(fallbackModeOptions, _roleFallbackMode);
                invalidate();
            }),
        ]).ContentHeight());

        if (string.Equals(_roleFallbackMode, InlineOption, StringComparison.Ordinal))
        {
            rows.Add(right.HStack(r =>
            [
                r.Text("FB Prov:  "),
                r.TextBox().State(_roleFallbackProviderState).OnTextChanged(e =>
                {
                    _roleFallbackProvider = e.NewText;
                    invalidate();
                }).FillWidth(),
                r.Text(" Model: "),
                r.TextBox().State(_roleFallbackModelState).OnTextChanged(e =>
                {
                    _roleFallbackModel = e.NewText;
                    invalidate();
                }).FillWidth(),
            ]).ContentHeight());

            rows.Add(right.HStack(r =>
            [
                r.Text("FB Tier:  "),
                r.Button($"[ {_roleFallbackTier} ]").OnClick(_ =>
                {
                    _roleFallbackTier = CycleOption(TierOptions, _roleFallbackTier);
                    invalidate();
                }),
            ]).ContentHeight());
        }

        if (!string.Equals(_roleFallbackMode, NoneOption, StringComparison.Ordinal))
        {
            rows.Add(right.HStack(r =>
            [
                r.Text("FB Think: "),
                r.Button($"[ {_roleFallbackEffort} ]").OnClick(_ =>
                {
                    _roleFallbackEffort = CycleOption(RoleEffortOptions, _roleFallbackEffort);
                    invalidate();
                }),
            ]).ContentHeight());
        }

        rows.Add(!string.IsNullOrEmpty(_roleEditorError)
            ? right.Text($"ERROR: {_roleEditorError}")
            : right.Text(string.Empty));

        var roleDiag = GetRoleDiagnosticBadge(roleName, models, snapshot);
        if (!string.IsNullOrEmpty(roleDiag))
            rows.Add(right.Text($"Status:   {roleDiag}"));

        rows.Add(right.HStack(r =>
        [
            r.Button("Apply Role").OnClick(_ => ApplyRoleEdit(state, models, roleName, invalidate)),
            r.Text(" "),
            r.Button("Reset Role to Inherit").OnClick(_ => ResetRoleToInherit(state, models, roleName, invalidate)),
        ]).ContentHeight());

        return [.. rows];
    }

    private Hex1bWidget BuildAliasesView(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        ProviderAvailabilitySnapshot snapshot,
        ModelsConfig? models,
        IReadOnlyList<string> aliasNames,
        Action invalidate)
    {
        var aliasRows = aliasNames.Count > 0
            ? aliasNames.Select(name => FormatAliasRow(name, models, snapshot)).ToArray()
            : ["(no aliases configured)"];

        var chainOptions = new List<string> { InlineOption };
        var currentAliasName = _aliasNameState.Text.Trim();
        foreach (var existing in aliasNames)
        {
            if (string.Equals(existing, currentAliasName, StringComparison.Ordinal))
                continue;
            if (!_creatingNewAlias
                && !string.IsNullOrWhiteSpace(_loadedAliasName)
                && string.Equals(existing, _loadedAliasName, StringComparison.Ordinal))
            {
                continue;
            }

            chainOptions.Add(existing);
        }

        return v.HStack(h =>
        [
            h.Border(left =>
            [
                left.List(aliasRows).FocusedIndex(_selectedAliasIndex)
                    .OnSelectionChanged(e =>
                    {
                        if (aliasNames.Count > 0 && e.SelectedIndex >= 0 && e.SelectedIndex < aliasNames.Count
                            && (e.SelectedIndex != _selectedAliasIndex || _creatingNewAlias))
                        {
                            _selectedAliasIndex = e.SelectedIndex;
                            LoadAliasIntoEditor(models, aliasNames[_selectedAliasIndex]);
                            _aliasEditorMessage = null;
                            _aliasEditorIsError = false;
                            invalidate();
                        }
                    })
                    .FillHeight(),
                left.HStack(actions =>
                [
                    actions.Button("New Alias").OnClick(_ =>
                    {
                        ResetAliasEditorForNew();
                        _aliasEditorMessage = null;
                        _aliasEditorIsError = false;
                        invalidate();
                    }),
                ]).ContentHeight(),
            ]).Title("Aliases").FillWidth(),

            h.Border(right =>
            [
                right.VScrollPanel(inner =>
                {
                    var rows = new List<Hex1bWidget>
                    {
                        inner.HStack(r =>
                        [
                            r.Text("Name:     "),
                            r.TextBox().State(_aliasNameState).OnTextChanged(e =>
                            {
                                _aliasName = e.NewText;
                                invalidate();
                            }).FillWidth(),
                        ]).ContentHeight(),
                        inner.HStack(r =>
                        [
                            r.Text("Target:   "),
                            r.Button($"[ {_aliasTargetMode} ]").OnClick(_ =>
                            {
                                _aliasTargetMode = CycleOption(chainOptions, _aliasTargetMode);
                                invalidate();
                            }),
                        ]).ContentHeight(),
                    };

                    if (string.Equals(_aliasTargetMode, InlineOption, StringComparison.Ordinal))
                    {
                        rows.Add(inner.HStack(r =>
                        [
                            r.Text("Provider: "),
                            r.TextBox().State(_aliasProviderState).OnTextChanged(e =>
                            {
                                _aliasProvider = e.NewText;
                                invalidate();
                            }).FillWidth(),
                        ]).ContentHeight());
                        rows.Add(inner.HStack(r =>
                        [
                            r.Text("Model:    "),
                            r.TextBox().State(_aliasModelState).OnTextChanged(e =>
                            {
                                _aliasModel = e.NewText;
                                invalidate();
                            }).FillWidth(),
                        ]).ContentHeight());
                        rows.Add(inner.HStack(r =>
                        [
                            r.Text("Tier:     "),
                            r.Button($"[ {_aliasTier} ]").OnClick(_ =>
                            {
                                _aliasTier = CycleOption(TierOptions, _aliasTier);
                                invalidate();
                            }),
                        ]).ContentHeight());
                    }

                    rows.Add(inner.HStack(r =>
                    [
                        r.Text("Thinking: "),
                        r.Button($"[ {_aliasEffort} ]").OnClick(_ =>
                        {
                            _aliasEffort = CycleOption(AliasEffortOptions, _aliasEffort);
                            invalidate();
                        }),
                    ]).ContentHeight());

                    var messageText = string.IsNullOrEmpty(_aliasEditorMessage)
                        ? string.Empty
                        : $"{(_aliasEditorIsError ? "WARNING: " : string.Empty)}{_aliasEditorMessage}";
                    rows.Add(inner.Text(messageText));

                    rows.Add(inner.HStack(r =>
                    [
                        r.Button("Save Alias").OnClick(_ => SaveAlias(state, models, invalidate)),
                        r.Text(" "),
                        r.Button("Delete Alias").OnClick(_ => DeleteAlias(state, models, aliasNames, invalidate)),
                    ]).ContentHeight());

                    return [.. rows];
                }).FillHeight(),
            ]).Title(_creatingNewAlias ? "Alias Editor: (new)" : $"Alias Editor: {_loadedAliasName ?? "(none)"}").FillWidth(),
        ]).FillHeight();
    }

    private Hex1bWidget BuildDiagnosticsPanel(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        ProviderAvailabilitySnapshot snapshot,
        bool enabled)
    {
        var detected = snapshot.AvailableProviders.Count > 0
            ? string.Join(", ", snapshot.AvailableProviders.OrderBy(p => p, StringComparer.Ordinal))
            : "none";

        return v.Border(b =>
        {
            var lines = new List<Hex1bWidget>
            {
                b.Text($"Detected providers: {detected}"),
            };

            if (!enabled)
            {
                lines.Add(b.Text("Routing is disabled (opt-in). Enable or apply a template to activate role routing."));
            }
            else
            {
                try
                {
                    var items = ModelRoutingDiagnostics.CheckModelRoutingOnly(state.Host, state.DraftConfig, system: state.System);
                    var warnings = items.Where(i => i.Status != CheckStatus.Ok).ToList();
                    if (warnings.Count == 0)
                    {
                        lines.Add(b.Text("Diagnostics: All configured role providers are available."));
                    }
                    else
                    {
                        foreach (var warning in warnings.Take(2))
                            lines.Add(b.Text($"{warning.Status.ToString().ToUpperInvariant()} [{warning.Name}]: {warning.Detail}"));

                        if (warnings.Count > 2)
                            lines.Add(b.Text($"... and {warnings.Count - 2} more diagnostic warning(s)."));
                    }
                }
                catch (Exception ex) when (ex is SubcoreException or ArgumentException or NotSupportedException or PathTooLongException)
                {
                    lines.Add(b.Text($"Validation error: {ex.Message}"));
                }
            }

            return [.. lines];
        }).Title("Provider & Fallback Diagnostics").ContentHeight();
    }

    private void LoadRoleIntoEditor(ModelsConfig? models, string roleName)
    {
        _loadedRoleName = roleName;
        _roleEditorInitialized = true;
        _roleEditorError = null;

        RoleBindingConfig? binding = null;
        models?.Roles.TryGetValue(roleName, out binding);

        if (binding is null)
        {
            _roleTargetMode = InheritOption;
            _roleProvider = string.Empty;
            _roleModel = string.Empty;
            _roleTier = NoneOption;
            _roleEffort = EffortAliasDefaultOption;
            _roleFallbackMode = NoneOption;
            _roleFallbackProvider = string.Empty;
            _roleFallbackModel = string.Empty;
            _roleFallbackTier = NoneOption;
            _roleFallbackEffort = EffortAliasDefaultOption;
            _roleReadOnly = null;
        }
        else
        {
            if (!string.IsNullOrEmpty(binding.Use))
            {
                _roleTargetMode = binding.Use;
                _roleProvider = string.Empty;
                _roleModel = string.Empty;
                _roleTier = NoneOption;
            }
            else
            {
                _roleTargetMode = InlineOption;
                _roleProvider = binding.Provider ?? string.Empty;
                _roleModel = binding.Model ?? string.Empty;
                _roleTier = binding.Tier ?? NoneOption;
            }

            _roleEffort = binding.Effort ?? EffortAliasDefaultOption;
            _roleReadOnly = string.Equals(roleName, ModelRoutingValidator.ArchitectRoleName, StringComparison.Ordinal)
                ? true
                : binding.ReadOnly;

            if (binding.Fallback is null)
            {
                _roleFallbackMode = NoneOption;
                _roleFallbackProvider = string.Empty;
                _roleFallbackModel = string.Empty;
                _roleFallbackTier = NoneOption;
                _roleFallbackEffort = EffortAliasDefaultOption;
            }
            else if (!string.IsNullOrEmpty(binding.Fallback.Use))
            {
                _roleFallbackMode = binding.Fallback.Use;
                _roleFallbackProvider = string.Empty;
                _roleFallbackModel = string.Empty;
                _roleFallbackTier = NoneOption;
                _roleFallbackEffort = binding.Fallback.Effort ?? EffortAliasDefaultOption;
            }
            else
            {
                _roleFallbackMode = InlineOption;
                _roleFallbackProvider = binding.Fallback.Provider ?? string.Empty;
                _roleFallbackModel = binding.Fallback.Model ?? string.Empty;
                _roleFallbackTier = binding.Fallback.Tier ?? NoneOption;
                _roleFallbackEffort = binding.Fallback.Effort ?? EffortAliasDefaultOption;
            }
        }

        SetTextBoxState(_roleProviderState, _roleProvider);
        SetTextBoxState(_roleModelState, _roleModel);
        SetTextBoxState(_roleFallbackProviderState, _roleFallbackProvider);
        SetTextBoxState(_roleFallbackModelState, _roleFallbackModel);
    }

    private void ApplyRoleEdit(
        ConfigTuiState state,
        ModelsConfig? models,
        string roleName,
        Action invalidate)
    {
        if (string.Equals(_roleTargetMode, InheritOption, StringComparison.Ordinal))
        {
            if (!string.Equals(_roleEffort, EffortAliasDefaultOption, StringComparison.Ordinal)
                || !string.Equals(_roleFallbackMode, NoneOption, StringComparison.Ordinal))
            {
                _roleEditorError = "Select an alias or (inline) target before setting thinking level or fallback.";
                state.SetStatus(_roleEditorError, isError: true);
                invalidate();
                return;
            }

            ResetRoleToInherit(state, models, roleName, invalidate);
            return;
        }

        var effort = string.Equals(_roleEffort, EffortAliasDefaultOption, StringComparison.Ordinal) ? null : _roleEffort;
        RoleFallbackConfig? fallback = null;
        if (!string.Equals(_roleFallbackMode, NoneOption, StringComparison.Ordinal))
        {
            var fbEffort = string.Equals(_roleFallbackEffort, EffortAliasDefaultOption, StringComparison.Ordinal)
                ? null
                : _roleFallbackEffort;

            fallback = string.Equals(_roleFallbackMode, InlineOption, StringComparison.Ordinal)
                ? new RoleFallbackConfig
                {
                    Provider = NullIfWhiteSpace(_roleFallbackProviderState.Text),
                    Model = NullIfWhiteSpace(_roleFallbackModelState.Text),
                    Tier = string.Equals(_roleFallbackTier, NoneOption, StringComparison.Ordinal) ? null : _roleFallbackTier,
                    Effort = fbEffort,
                }
                : new RoleFallbackConfig
                {
                    Use = _roleFallbackMode,
                    Effort = fbEffort,
                };
        }

        var isArchitect = string.Equals(roleName, ModelRoutingValidator.ArchitectRoleName, StringComparison.Ordinal);
        bool? readOnly = isArchitect ? null : _roleReadOnly;

        var binding = string.Equals(_roleTargetMode, InlineOption, StringComparison.Ordinal)
            ? new RoleBindingConfig
            {
                Provider = NullIfWhiteSpace(_roleProviderState.Text),
                Model = NullIfWhiteSpace(_roleModelState.Text),
                Tier = string.Equals(_roleTier, NoneOption, StringComparison.Ordinal) ? null : _roleTier,
                Effort = effort,
                Fallback = fallback,
                ReadOnly = readOnly,
            }
            : new RoleBindingConfig
            {
                Use = _roleTargetMode,
                Effort = effort,
                Fallback = fallback,
                ReadOnly = readOnly,
            };

        var baseModels = models ?? new ModelsConfig();
        var nextRoles = new Dictionary<string, RoleBindingConfig>(baseModels.Roles, StringComparer.Ordinal)
        {
            [roleName] = binding,
        };
        var candidateModels = baseModels with { Roles = nextRoles };
        var candidateConfig = state.DraftConfig with { Models = candidateModels };

        try
        {
            ModelRoutingValidator.ValidateGlobal(candidateConfig, state.GlobalConfigPath);
            ModelRoutingResolver.Resolve(candidateConfig);
        }
        catch (SubcoreException ex)
        {
            _roleEditorError = ex.Message;
            state.SetStatus(ex.Message, isError: true);
            invalidate();
            return;
        }

        _roleEditorError = null;
        state.UpdateGlobal(c => c with { Models = candidateModels }, $"Updated role '{roleName}'");
        LoadRoleIntoEditor(candidateModels, roleName);
        invalidate();
    }

    private void ResetRoleToInherit(
        ConfigTuiState state,
        ModelsConfig? models,
        string roleName,
        Action invalidate)
    {
        if (models is null || !models.Roles.ContainsKey(roleName))
        {
            LoadRoleIntoEditor(models, roleName);
            state.SetStatus($"Role '{roleName}' already inherits session default");
            invalidate();
            return;
        }

        var nextRoles = new Dictionary<string, RoleBindingConfig>(models.Roles, StringComparer.Ordinal);
        nextRoles.Remove(roleName);
        var nextModels = models with { Roles = nextRoles };
        state.UpdateGlobal(c => c with { Models = nextModels }, $"Reset role '{roleName}' to inherit");

        var updatedNames = GetAllRoleNames(nextModels);
        var idx = IndexOfOrdinal(updatedNames, roleName);
        if (idx >= 0)
        {
            _selectedRoleIndex = idx;
            LoadRoleIntoEditor(nextModels, roleName);
        }
        else
        {
            _selectedRoleIndex = updatedNames.Count > 0
                ? Math.Clamp(_selectedRoleIndex, 0, updatedNames.Count - 1)
                : 0;
            var fallbackRole = updatedNames.Count > 0
                ? updatedNames[_selectedRoleIndex]
                : ModelRoutingValidator.ArchitectRoleName;
            LoadRoleIntoEditor(nextModels, fallbackRole);
        }

        invalidate();
    }

    private void AddCustomRole(ConfigTuiState state, ModelsConfig? models, Action invalidate)
    {
        var name = _newCustomRoleState.Text.Trim();
        if (!IdentifierRegex().IsMatch(name))
        {
            _roleEditorError = $"Invalid role name '{name}'. Must match ^[a-z][a-z0-9_-]{{0,47}}$.";
            state.SetStatus(_roleEditorError, isError: true);
            invalidate();
            return;
        }

        var existingNames = GetAllRoleNames(models);
        if (existingNames.Contains(name, StringComparer.Ordinal))
        {
            _roleEditorError = $"Role '{name}' already exists.";
            state.SetStatus(_roleEditorError, isError: true);
            invalidate();
            return;
        }

        var baseModels = models ?? new ModelsConfig();
        var nextRoles = new Dictionary<string, RoleBindingConfig>(baseModels.Roles, StringComparer.Ordinal)
        {
            [name] = new RoleBindingConfig { Tier = "inherit" },
        };
        var nextModels = baseModels with { Roles = nextRoles };
        state.UpdateGlobal(c => c with { Models = nextModels }, $"Added custom role '{name}'");

        _newCustomRoleName = string.Empty;
        SetTextBoxState(_newCustomRoleState, string.Empty);
        var updatedNames = GetAllRoleNames(nextModels);
        var idx = IndexOfOrdinal(updatedNames, name);
        if (idx >= 0)
            _selectedRoleIndex = idx;

        LoadRoleIntoEditor(nextModels, name);
        invalidate();
    }

    private void LoadAliasIntoEditor(ModelsConfig? models, string aliasName)
    {
        _loadedAliasName = aliasName;
        _aliasEditorInitialized = true;
        _creatingNewAlias = false;

        if (models is null || !models.Aliases.TryGetValue(aliasName, out var target))
        {
            ResetAliasEditorForNew();
            return;
        }

        _aliasName = aliasName;
        if (!string.IsNullOrEmpty(target.Use))
        {
            _aliasTargetMode = target.Use;
            _aliasProvider = string.Empty;
            _aliasModel = string.Empty;
            _aliasTier = NoneOption;
        }
        else
        {
            _aliasTargetMode = InlineOption;
            _aliasProvider = target.Provider ?? string.Empty;
            _aliasModel = target.Model ?? string.Empty;
            _aliasTier = target.Tier ?? NoneOption;
        }

        _aliasEffort = target.Effort ?? NoneOption;
        SetTextBoxState(_aliasNameState, _aliasName);
        SetTextBoxState(_aliasProviderState, _aliasProvider);
        SetTextBoxState(_aliasModelState, _aliasModel);
    }

    private void ResetAliasEditorForNew()
    {
        _loadedAliasName = null;
        _aliasEditorInitialized = true;
        _creatingNewAlias = true;
        _aliasName = string.Empty;
        _aliasTargetMode = InlineOption;
        _aliasProvider = string.Empty;
        _aliasModel = string.Empty;
        _aliasTier = NoneOption;
        _aliasEffort = NoneOption;
        SetTextBoxState(_aliasNameState, string.Empty);
        SetTextBoxState(_aliasProviderState, string.Empty);
        SetTextBoxState(_aliasModelState, string.Empty);
    }

    private void SaveAlias(ConfigTuiState state, ModelsConfig? models, Action invalidate)
    {
        var name = _aliasNameState.Text.Trim();
        var effort = string.Equals(_aliasEffort, NoneOption, StringComparison.Ordinal) ? null : _aliasEffort;
        var target = string.Equals(_aliasTargetMode, InlineOption, StringComparison.Ordinal)
            ? new ModelTargetConfig
            {
                Provider = NullIfWhiteSpace(_aliasProviderState.Text),
                Model = NullIfWhiteSpace(_aliasModelState.Text),
                Tier = string.Equals(_aliasTier, NoneOption, StringComparison.Ordinal) ? null : _aliasTier,
                Effort = effort,
            }
            : new ModelTargetConfig
            {
                Use = _aliasTargetMode,
                Effort = effort,
            };

        var baseModels = models ?? new ModelsConfig();
        var isRename = !_creatingNewAlias
            && _loadedAliasName is not null
            && !string.Equals(_loadedAliasName, name, StringComparison.Ordinal);

        if ((_creatingNewAlias || isRename) && baseModels.Aliases.ContainsKey(name))
        {
            var duplicateMessage = $"Alias '{name}' already exists.";
            _aliasEditorMessage = duplicateMessage;
            _aliasEditorIsError = true;
            state.SetStatus(duplicateMessage, isError: true);
            invalidate();
            return;
        }

        var nextAliases = new Dictionary<string, ModelTargetConfig>(baseModels.Aliases, StringComparer.Ordinal);
        var nextRoles = baseModels.Roles;
        string statusMessage;

        if (isRename)
        {
            var oldName = _loadedAliasName!;
            nextAliases.Remove(oldName);

            foreach (var key in nextAliases.Keys.ToArray())
            {
                var existingTarget = nextAliases[key];
                if (string.Equals(existingTarget.Use, oldName, StringComparison.Ordinal))
                    nextAliases[key] = existingTarget with { Use = name };
            }

            nextAliases[name] = target;

            var updatedRoles = new Dictionary<string, RoleBindingConfig>(baseModels.Roles, StringComparer.Ordinal);
            foreach (var (roleKey, binding) in baseModels.Roles)
            {
                var updatedBinding = binding;
                var changed = false;
                if (string.Equals(binding.Use, oldName, StringComparison.Ordinal))
                {
                    updatedBinding = updatedBinding with { Use = name };
                    changed = true;
                }

                if (binding.Fallback is not null && string.Equals(binding.Fallback.Use, oldName, StringComparison.Ordinal))
                {
                    updatedBinding = updatedBinding with
                    {
                        Fallback = binding.Fallback with { Use = name },
                    };
                    changed = true;
                }

                if (changed)
                    updatedRoles[roleKey] = updatedBinding;
            }

            nextRoles = updatedRoles;
            statusMessage = $"Renamed alias '{oldName}' -> '{name}'";
        }
        else
        {
            nextAliases[name] = target;
            statusMessage = $"Saved alias '{name}'";
        }

        var candidateModels = baseModels with { Aliases = nextAliases, Roles = nextRoles };
        var candidateConfig = state.DraftConfig with { Models = candidateModels };

        try
        {
            ModelRoutingValidator.ValidateGlobal(candidateConfig, state.GlobalConfigPath);
            ModelRoutingResolver.Resolve(candidateConfig);
        }
        catch (SubcoreException ex)
        {
            _aliasEditorMessage = ex.Message;
            _aliasEditorIsError = true;
            state.SetStatus(ex.Message, isError: true);
            invalidate();
            return;
        }

        state.UpdateGlobal(c => c with { Models = candidateModels }, statusMessage);
        _roleEditorInitialized = false;
        var sorted = GetSortedAliasNames(candidateModels);
        var idx = IndexOfOrdinal(sorted, name);
        if (idx >= 0)
            _selectedAliasIndex = idx;

        LoadAliasIntoEditor(candidateModels, name);
        _aliasEditorMessage = statusMessage;
        _aliasEditorIsError = false;
        invalidate();
    }

    private void DeleteAlias(
        ConfigTuiState state,
        ModelsConfig? models,
        IReadOnlyList<string> aliasNames,
        Action invalidate)
    {
        if (models is null || aliasNames.Count == 0)
        {
            _aliasEditorMessage = "No alias selected to delete.";
            _aliasEditorIsError = true;
            invalidate();
            return;
        }

        var targetName = _loadedAliasName ?? aliasNames[Math.Clamp(_selectedAliasIndex, 0, aliasNames.Count - 1)];
        if (!models.Aliases.ContainsKey(targetName))
        {
            _aliasEditorMessage = $"Alias '{targetName}' does not exist.";
            _aliasEditorIsError = true;
            invalidate();
            return;
        }

        var referencingRoles = new List<string>();
        foreach (var (roleName, binding) in models.Roles.OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            if (string.Equals(binding.Use, targetName, StringComparison.Ordinal)
                || string.Equals(binding.Fallback?.Use, targetName, StringComparison.Ordinal))
            {
                referencingRoles.Add(roleName);
            }
        }

        var referencingAliases = new List<string>();
        foreach (var (otherAlias, aliasTarget) in models.Aliases.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            if (!string.Equals(otherAlias, targetName, StringComparison.Ordinal)
                && string.Equals(aliasTarget.Use, targetName, StringComparison.Ordinal))
            {
                referencingAliases.Add(otherAlias);
            }
        }

        if (referencingRoles.Count > 0 || referencingAliases.Count > 0)
        {
            var parts = new List<string>();
            if (referencingRoles.Count > 0)
                parts.Add($"roles: {string.Join(", ", referencingRoles)}");
            if (referencingAliases.Count > 0)
                parts.Add($"aliases: {string.Join(", ", referencingAliases)}");

            _aliasEditorMessage = $"Cannot delete '{targetName}' — referenced by {string.Join("; ", parts)}";
            _aliasEditorIsError = true;
            state.SetStatus(_aliasEditorMessage, isError: true);
            invalidate();
            return;
        }

        var nextAliases = new Dictionary<string, ModelTargetConfig>(models.Aliases, StringComparer.Ordinal);
        nextAliases.Remove(targetName);
        var nextModels = models with { Aliases = nextAliases };
        state.UpdateGlobal(c => c with { Models = nextModels }, $"Deleted alias '{targetName}'");
        _roleEditorInitialized = false;

        var remaining = GetSortedAliasNames(nextModels);
        if (remaining.Count > 0)
        {
            _selectedAliasIndex = Math.Clamp(_selectedAliasIndex, 0, remaining.Count - 1);
            LoadAliasIntoEditor(nextModels, remaining[_selectedAliasIndex]);
        }
        else
        {
            _selectedAliasIndex = 0;
            ResetAliasEditorForNew();
        }

        _aliasEditorMessage = $"Deleted alias '{targetName}'";
        _aliasEditorIsError = false;
        invalidate();
    }

    private static ProviderAvailabilitySnapshot InspectProvidersSafe(ConfigTuiState state)
    {
        try
        {
            return ModelRoutingDiagnostics.InspectProviders(state.Host, state.DraftConfig, state.System);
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

    private static IReadOnlyList<string> GetAllRoleNames(ModelsConfig? models)
    {
        var names = BuiltInRoles.All.Select(r => r.Name).ToList();
        if (models is null)
            return names;

        foreach (var custom in models.Roles.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (!BuiltInRoles.IsBuiltIn(custom))
                names.Add(custom);
        }

        return names;
    }

    private static IReadOnlyList<string> GetSortedAliasNames(ModelsConfig? models)
    {
        if (models is null || models.Aliases.Count == 0)
            return [];

        return models.Aliases.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
    }

    private static IReadOnlyList<string> BuildTargetModeOptions(IReadOnlyList<string> aliasNames)
    {
        var options = new List<string>(2 + aliasNames.Count) { InheritOption, InlineOption };
        options.AddRange(aliasNames);
        return options;
    }

    private static IReadOnlyList<string> BuildFallbackModeOptions(IReadOnlyList<string> aliasNames)
    {
        var options = new List<string>(2 + aliasNames.Count) { NoneOption, InlineOption };
        options.AddRange(aliasNames);
        return options;
    }

    private static string FormatRoleRow(
        string roleName,
        ModelsConfig? models,
        ProviderAvailabilitySnapshot snapshot)
    {
        BuiltInRoles.TryGet(roleName, out var builtIn);
        RoleBindingConfig? binding = null;
        models?.Roles.TryGetValue(roleName, out binding);

        var isReadOnly = builtIn?.EnforceReadOnly == true
            ? true
            : binding?.ReadOnly ?? builtIn?.DefaultReadOnly ?? false;
        var roBadge = isReadOnly ? "[RO]" : "[RW]";

        if (binding is null)
            return $"{roleName} {roBadge} | (inherit)";

        var targetSummary = !string.IsNullOrEmpty(binding.Use)
            ? binding.Use
            : FormatInlineSummary(binding.Provider, binding.Model, binding.Tier);

        var resolvedTarget = ResolveTargetForDisplay(binding.Use, binding.Provider, binding.Model, binding.Tier, binding.Effort, models);
        var effortText = resolvedTarget.Effort is not null ? $" | think:{resolvedTarget.Effort}" : string.Empty;

        var fbSummary = string.Empty;
        if (binding.Fallback is not null)
        {
            var fbTarget = !string.IsNullOrEmpty(binding.Fallback.Use)
                ? binding.Fallback.Use
                : FormatInlineSummary(binding.Fallback.Provider, binding.Fallback.Model, binding.Fallback.Tier);
            fbSummary = $" -> {fbTarget}";
        }

        var diagBadge = string.Empty;
        if (models?.Enabled == true)
        {
            var primaryAvail = snapshot.IsProviderAvailable(resolvedTarget.Provider);
            if (primaryAvail)
            {
                diagBadge = " [ok]";
            }
            else if (binding.Fallback is not null)
            {
                var fbResolved = ResolveTargetForDisplay(
                    binding.Fallback.Use,
                    binding.Fallback.Provider,
                    binding.Fallback.Model,
                    binding.Fallback.Tier,
                    binding.Fallback.Effort,
                    models);
                diagBadge = snapshot.IsProviderAvailable(fbResolved.Provider)
                    ? " [warn->fb]"
                    : " [warn:degrades]";
            }
            else
            {
                diagBadge = " [warn:degrades]";
            }
        }

        return $"{roleName} {roBadge} | {targetSummary}{effortText}{fbSummary}{diagBadge}";
    }

    private static string GetRoleDiagnosticBadge(
        string roleName,
        ModelsConfig? models,
        ProviderAvailabilitySnapshot snapshot)
    {
        if (models?.Enabled != true)
            return string.Empty;

        if (!models.Roles.TryGetValue(roleName, out var binding))
            return "[ok: inherits session model]";

        var resolvedTarget = ResolveTargetForDisplay(binding.Use, binding.Provider, binding.Model, binding.Tier, binding.Effort, models);
        if (snapshot.IsProviderAvailable(resolvedTarget.Provider))
            return "[ok]";

        if (binding.Fallback is not null)
        {
            var fbResolved = ResolveTargetForDisplay(
                binding.Fallback.Use,
                binding.Fallback.Provider,
                binding.Fallback.Model,
                binding.Fallback.Tier,
                binding.Fallback.Effort,
                models);
            if (snapshot.IsProviderAvailable(fbResolved.Provider))
                return "[warn: provider unavailable -> fallback]";
        }

        return "[warn: degrades to inherit]";
    }

    private static string FormatAliasRow(
        string aliasName,
        ModelsConfig? models,
        ProviderAvailabilitySnapshot snapshot)
    {
        if (models is null || !models.Aliases.TryGetValue(aliasName, out var target))
            return aliasName;

        var resolved = ResolveTargetForDisplay(target.Use, target.Provider, target.Model, target.Tier, target.Effort, models);
        var summary = !string.IsNullOrEmpty(target.Use)
            ? $"use:{target.Use}"
            : FormatInlineSummary(target.Provider, target.Model, target.Tier);
        var effort = resolved.Effort is not null ? $" think:{resolved.Effort}" : string.Empty;
        var diag = snapshot.IsProviderAvailable(resolved.Provider) ? "[ok]" : "[unavailable]";
        return $"{aliasName} -> {summary}{effort} {diag}";
    }

    private static (string? Provider, string? Effort) ResolveTargetForDisplay(
        string? use,
        string? provider,
        string? model,
        string? tier,
        string? effort,
        ModelsConfig? models)
    {
        if (string.IsNullOrEmpty(use) || models is null)
            return (provider, effort);

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var currentAlias = use;
        string? resolvedProvider = provider;
        string? resolvedEffort = effort;

        while (!string.IsNullOrEmpty(currentAlias)
            && visited.Add(currentAlias)
            && models.Aliases.TryGetValue(currentAlias, out var aliasTarget))
        {
            resolvedEffort ??= aliasTarget.Effort;
            if (!string.IsNullOrEmpty(aliasTarget.Use))
            {
                currentAlias = aliasTarget.Use;
            }
            else
            {
                resolvedProvider = aliasTarget.Provider;
                break;
            }
        }

        return (resolvedProvider, resolvedEffort);
    }

    private static string FormatInlineSummary(string? provider, string? model, string? tier)
    {
        if (!string.IsNullOrEmpty(provider) && !string.IsNullOrEmpty(model))
            return $"{provider}/{model}";
        if (!string.IsNullOrEmpty(provider))
            return provider;
        if (!string.IsNullOrEmpty(model))
            return model;
        return tier ?? "(inline)";
    }

    private static string FormatBoundaryLabel(bool? readOnly, RoleDefinition? builtIn) => readOnly switch
    {
        true => "[read-only]",
        false => "[read-write]",
        null => builtIn?.DefaultReadOnly == true ? "[default: read-only]" : "[default: read-write]",
    };

    private static string CycleOption(IReadOnlyList<string> options, string current)
    {
        if (options.Count == 0)
            return current;

        for (var i = 0; i < options.Count; i++)
        {
            if (string.Equals(options[i], current, StringComparison.Ordinal))
                return options[(i + 1) % options.Count];
        }

        return options[0];
    }

    private static void SetTextBoxState(TextBoxState state, string value)
    {
        state.Text = value;
        state.ClearSelection();
        state.CursorPosition = value.Length;
    }

    private static int IndexOfOrdinal(IReadOnlyList<string> items, string value)
    {
        for (var i = 0; i < items.Count; i++)
        {
            if (string.Equals(items[i], value, StringComparison.Ordinal))
                return i;
        }

        return -1;
    }

    private static string? NullIfWhiteSpace(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex("^[a-z][a-z0-9_-]{0,47}$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierRegex();
}
