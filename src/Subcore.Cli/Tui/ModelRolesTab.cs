using Hex1b;
using Hex1b.Widgets;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Cli.Tui;

internal sealed class ModelRolesTab : IConfigTuiTab
{
    private enum SubView
    {
        Templates,
        Roles,
        Aliases,
    }

    private const int CompactTerminalHeightThreshold = 31;

    private readonly RoleEditor _roleEditor = new();
    private readonly TextBoxState _newRoleName = new();
    private int _selectedRole;

    private readonly Dictionary<string, ModelTargetConfig?> _slotChoices = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModelField> _slotFields = new(StringComparer.Ordinal);
    private ModelPlanTemplate? _template;

    private readonly TextBoxState _aliasName = new();
    private readonly ModelField _aliasModel = new();
    private ModelTargetConfig? _newAliasTarget;
    private string? _editedAlias;
    private bool _addingAlias;
    private string? _aliasError;

    private SubView? _view;
    private ModelCatalog? _catalog;

    public string Id => "models";

    public string Title => "Model Roles";

    public Hex1bWidget Build(WidgetContext<VStackWidget> ctx, ConfigTuiState state, Action invalidate)
    {
        ArgumentNullException.ThrowIfNull(ctx);
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(invalidate);

        var models = state.DraftConfig.Models ?? new ModelsConfig();
        _catalog ??= ModelCatalog.Load(state.Host);
        _view ??= models.Aliases.Count + models.Roles.Count == 0 ? SubView.Templates : SubView.Roles;
        var menu = new ModelMenu(_catalog, state.GetProviders(), models.Aliases);

        return ctx.VStack(v =>
        [
            BuildTopRow(v, state, models, invalidate),
            BuildViewRow(v, models, invalidate),
            _view switch
            {
                SubView.Templates => BuildTemplatesView(v, state, menu, invalidate),
                SubView.Aliases => BuildAliasesView(v, state, models, menu, invalidate),
                _ => BuildRolesView(v, state, models, menu, invalidate),
            },
            .. BuildStatusLine(v, models, menu),
        ]).FillHeight();
    }

    private static Hex1bWidget BuildTopRow(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        ModelsConfig models,
        Action invalidate)
    {
        return v.HStack(h =>
        [
            h.Checkbox(models.Enabled, models.Enabled ? "Model Routing Enabled" : "Model Routing Disabled (opt-in)")
                .OnToggled(e =>
                {
                    var enabled = e.NewValue == CheckboxValue.Checked;
                    state.UpdateGlobal(
                        c => c with { Models = (c.Models ?? new ModelsConfig()) with { Enabled = enabled } },
                        enabled ? "Model routing enabled" : "Model routing disabled");
                    invalidate();
                }),
            h.Text(string.Empty).FillWidth(),
            h.Text("Parallel work: "),
            ParallelDropdown.Build(
                h,
                models.Parallel,
                inherited: null,
                parallel => state.UpdateGlobal(
                    c => c with { Models = (c.Models ?? new ModelsConfig()) with { Parallel = parallel } },
                    $"Parallel work: {ParallelDropdown.Describe(ParallelWork.Resolve(parallel))}"),
                invalidate),
        ]).ContentHeight();
    }

    private Hex1bWidget BuildViewRow(WidgetContext<VStackWidget> v, ModelsConfig models, Action invalidate)
    {
        Hex1bWidget ViewButton(WidgetContext<HStackWidget> h, SubView view, string label) =>
            h.Button(_view == view ? $"● {label}" : $"  {label}").OnClick(_ =>
            {
                _view = view;
                _roleEditor.Error = null;
                _aliasError = null;
                invalidate();
            });

        return v.HStack(h =>
        [
            ViewButton(h, SubView.Templates, "Templates"),
            h.Text(" "),
            ViewButton(h, SubView.Roles, "Roles"),
            h.Text(" "),
            ViewButton(h, SubView.Aliases, $"Aliases ({models.Aliases.Count})"),
        ]).ContentHeight();
    }

    private static Hex1bWidget[] BuildStatusLine(WidgetContext<VStackWidget> v, ModelsConfig models, ModelMenu menu)
    {
        var found = menu.Catalog.Providers.Append("cursor")
            .Where(menu.Providers.AvailableProviders.Contains).Select(ModelCatalog.ProviderLabel).ToList();
        var foundText = found.Count == 0 ? "No AI assistant found here yet." : $"Set up here: {string.Join(", ", found)}.";
        Hex1bWidget status;
        if (models is { Enabled: false } && models.Roles.Count > 0)
        {
            status = TuiStyle.Warning(v, $"{foundText} Routing is off, so these choices wait until you turn it on.");
        }
        else
        {
            var waiting = models.Roles.Count(r => !menu.IsAvailable(RoleEditor.TargetOf(r.Value)));
            status = waiting == 0
                ? TuiStyle.HintLine(v, foundText)
                : TuiStyle.Warning(v, $"{foundText} Roles marked ! use a provider that is not ({waiting}).");
        }

        return ModelMenu.FormatCatalogProblems(menu.Catalog.Problems) is { } problem
            ? [status, TuiStyle.Warning(v, problem)]
            : [status];
    }

    private Hex1bWidget BuildTemplatesView(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        ModelMenu menu,
        Action invalidate)
    {
        var template = _template ??= SuggestTemplate(menu.Providers);
        var compatibility = template.EvaluateCompatibility(menu.Providers.AvailableProviders);
        var compact = state.TerminalHeight < CompactTerminalHeightThreshold;

        return v.Border(b =>
        [
            b.VScrollPanel(inner =>
            {
                var rows = new List<Hex1bWidget>
                {
                    FormRow.Build(inner, "Template", h => Dropdown.Build(
                        h,
                        template.Name,
                        () => [.. ModelPlanTemplates.All.Select(t => new DropdownOption(
                            t.Name,
                            () => SelectTemplate(t),
                            DescribeNeeds(t.EvaluateCompatibility(menu.Providers.AvailableProviders)),
                            t.Id == template.Id))],
                        invalidate)),
                    TuiStyle.Hint(inner, template.Description),
                };

                if (!compatibility.AllProvidersAvailable)
                    rows.Add(TuiStyle.Warning(inner, $"Not set up here: {Labels(compatibility.MissingProviders)}. Pick other models below, or set it up first."));

                rows.Add(inner.VStack(spacer => compact ? [] : [spacer.Text(string.Empty)]).ContentHeight());
                foreach (var slot in template.Slots)
                    rows.Add(BuildSlot(inner, template, slot, menu, compact, invalidate));

                return [.. rows];
            }).FillHeight(),
            b.HStack(h =>
            [
                h.Button("Use this template").OnClick(_ => ApplyTemplate(state, template, invalidate)),
                h.Text("  "),
                TuiStyle.HintLine(h, "Replaces your current aliases and roles."),
            ]).ContentHeight(),
        ]).Title("Start from a template").FillHeight();
    }

    private Hex1bWidget BuildSlot(
        WidgetContext<VStackWidget> v,
        ModelPlanTemplate template,
        ModelPlanSlot slot,
        ModelMenu menu,
        bool compact,
        Action invalidate)
    {
        if (!_slotFields.TryGetValue(slot.Alias, out var field))
            _slotFields[slot.Alias] = field = new ModelField();

        var current = _slotChoices.TryGetValue(slot.Alias, out var choice) ? choice : slot.Default;
        void Pick(ModelTargetConfig? target) =>
            _slotChoices[slot.Alias] = target is null ? null : target with { Effort = slot.Default?.Effort };

        // The template brings its own aliases, so the current ones are not on offer here.
        var slotMenu = new ModelMenu(menu.Catalog, menu.Providers, new Dictionary<string, ModelTargetConfig>());
        return v.VStack(sv =>
        [
            FormRow.Build(sv, slot.Label, h => field.Button(
                h, slotMenu, current, (ModelMenu.SessionModel, "these roles follow your session"), Pick, invalidate)),
            sv.VStack(hint => compact
                ? []
                : [TuiStyle.HintLine(hint, $"  for {string.Join(", ", template.RolesUsing(slot.Alias))}")])
                .ContentHeight(),
            .. field.TypingRows(sv, slotMenu, Pick, invalidate),
        ]).ContentHeight();
    }

    private void SelectTemplate(ModelPlanTemplate template)
    {
        _template = template;
        _slotChoices.Clear();
        _slotFields.Clear();
    }

    private void ApplyTemplate(ConfigTuiState state, ModelPlanTemplate template, Action invalidate)
    {
        var built = template.BuildConfig(_slotChoices);
        if (built.Aliases.Count == 0)
        {
            state.SetStatus("Pick a model for at least one job first.", isError: true);
            invalidate();
            return;
        }

        state.UpdateGlobal(
            c => c with { Models = built with { Parallel = c.Models?.Parallel } },
            $"Applied template '{template.Name}'");
        _selectedRole = 0;
        _editedAlias = null;
        _addingAlias = false;
        _view = SubView.Roles;
        invalidate();
    }

    private static ModelPlanTemplate SuggestTemplate(ProviderAvailabilitySnapshot providers) =>
        ModelPlanTemplates.All
            .Where(t => t.EvaluateCompatibility(providers.AvailableProviders).AllProvidersAvailable)
            .MaxBy(t => t.RequiredProviders.Count) ?? ModelPlanTemplates.All[0];

    private static string DescribeNeeds(ModelPlanTemplateCompatibility compatibility) =>
        compatibility.AllProvidersAvailable ? "ready" : $"needs {Labels(compatibility.MissingProviders)}";

    private static string Labels(IReadOnlyList<string> providers) =>
        string.Join(", ", providers.Select(ModelCatalog.ProviderLabel));

    private Hex1bWidget BuildRolesView(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        ModelsConfig models,
        ModelMenu menu,
        Action invalidate)
    {
        var rows = GetRoleNames(models).Select(name => new RoleRow(name, models.Roles.GetValueOrDefault(name))).ToList();
        _selectedRole = Math.Clamp(_selectedRole, 0, rows.Count - 1);
        var selected = rows[_selectedRole];
        var isCustom = !BuiltInRoles.IsBuiltIn(selected.Role);

        return v.HStack(h =>
        [
            h.Border(left =>
            [
                RoleEditor.BuildList(left, rows, _selectedRole, menu, index =>
                {
                    _selectedRole = index;
                    invalidate();
                }),
                left.HStack(add =>
                [
                    add.Text("New role: "),
                    add.TextBox().State(_newRoleName)
                        .OnTextChanged(_ => invalidate())
                        .OnSubmit(_ => AddRole(state, models, invalidate))
                        .FillWidth(),
                    add.Text(" "),
                    add.Button("Add").OnClick(_ => AddRole(state, models, invalidate)),
                ]).ContentHeight(),
            ]).Title("Roles").FillWidth(),

            h.Border(right => _roleEditor.BuildPanel(
                right,
                selected,
                menu,
                binding => SetRole(state, models, selected.Role, binding),
                selected.Binding is null ? null : right.HStack(b =>
                [
                    b.Button(isCustom ? "Delete role" : "Reset role").OnClick(_ =>
                    {
                        SetRole(state, models, selected.Role, binding: null);
                        invalidate();
                    }),
                ]).ContentHeight(),
                invalidate)).Title($"Role: {selected.Role}").FillWidth(),
        ]).FillHeight();
    }

    private void SetRole(ConfigTuiState state, ModelsConfig models, string role, RoleBindingConfig? binding)
    {
        var roles = new Dictionary<string, RoleBindingConfig>(models.Roles, StringComparer.Ordinal);
        if (binding is null || RoleEditor.IsBuiltInDefault(role, binding))
            roles.Remove(role);
        else
            roles[role] = binding;

        _roleEditor.Error = TryUpdate(state, models with { Roles = roles }, binding is null ? $"Reset role '{role}'" : $"Updated role '{role}'");
    }

    private void AddRole(ConfigTuiState state, ModelsConfig models, Action invalidate)
    {
        var name = _newRoleName.Text.Trim();
        if (!ModelRoutingValidator.IsValidIdentifier(name))
        {
            state.SetStatus(InvalidNameText(name), isError: true);
        }
        else if (GetRoleNames(models).Contains(name, StringComparer.Ordinal))
        {
            state.SetStatus($"Role '{name}' already exists.", isError: true);
        }
        else
        {
            SetRole(state, models, name, new RoleBindingConfig { Tier = "inherit" });
            FormRow.SetText(_newRoleName, string.Empty);
            var names = GetRoleNames(state.DraftConfig.Models ?? new ModelsConfig());
            _selectedRole = Math.Max(0, names.IndexOf(name));
        }

        invalidate();
    }

    private Hex1bWidget BuildAliasesView(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        ModelsConfig models,
        ModelMenu menu,
        Action invalidate)
    {
        var names = models.Aliases.Keys.Order(StringComparer.Ordinal).ToList();
        if (names.Count == 0)
            _addingAlias = true;
        if (!_addingAlias && (_editedAlias is null || !models.Aliases.ContainsKey(_editedAlias)))
            EditAlias(names[0]);

        var cursor = Math.Max(0, names.IndexOf(_editedAlias ?? string.Empty));
        return v.HStack(h =>
        [
            h.Border(left =>
            [
                left.List(names)
                    .FocusedIndex(cursor)
                    .ItemTemplate(row => BuildAliasRow(left, row, models, menu))
                    .OnFocusChanged(e =>
                    {
                        if (e.FocusedIndex >= 0 && e.FocusedIndex < names.Count && (_addingAlias || e.FocusedIndex != cursor))
                        {
                            EditAlias(names[e.FocusedIndex]);
                            invalidate();
                        }
                    })
                    .FillHeight(),
                left.HStack(b =>
                [
                    b.Button("New alias").OnClick(_ =>
                    {
                        EditAlias(null);
                        invalidate();
                    }),
                ]).ContentHeight(),
            ]).Title("Aliases").FillWidth(),

            h.Border(right => BuildAliasPanel(right, state, models, menu, invalidate)).Title(_addingAlias ? "New alias" : $"Alias: {_editedAlias}").FillWidth(),
        ]).FillHeight();
    }

    private static Hex1bWidget BuildAliasRow(
        WidgetContext<VStackWidget> ctx,
        ListItemContext<string> row,
        ModelsConfig models,
        ModelMenu menu)
    {
        var target = models.Aliases.GetValueOrDefault(row.Item ?? string.Empty);
        Hex1bWidget content = ctx.HStack(h =>
        [
            h.Text($"{(row.IsFocused ? "▸" : " ")}{(menu.IsAvailable(target) ? " " : "!")}{row.Item}").Ellipsis().FixedWidth(15),
            h.Text(" "),
            h.Text(menu.Describe(target)).Ellipsis().FillWidth(),
            h.Text($" {menu.Resolve(target).Effort ?? "-"}").FixedWidth(9),
        ]);
        return row is { IsFocused: true, OwnerHasFocus: true } ? TuiStyle.Selected(ctx, content) : content;
    }

    private Hex1bWidget[] BuildAliasPanel(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        ModelsConfig models,
        ModelMenu menu,
        Action invalidate)
    {
        var target = _addingAlias ? _newAliasTarget : models.Aliases.GetValueOrDefault(_editedAlias!);

        void Change(ModelTargetConfig? next)
        {
            if (_addingAlias)
                _newAliasTarget = next;
            else
                SaveAlias(state, models, _editedAlias!, _editedAlias!, next ?? new ModelTargetConfig { Tier = "inherit" }, keepTypedName: true);
        }

        void PickModel(ModelTargetConfig? picked) =>
            Change((picked ?? new ModelTargetConfig { Tier = "inherit" }) with { Effort = target?.Effort });

        void SubmitName()
        {
            SaveAlias(state, models, _addingAlias ? null : _editedAlias, _aliasName.Text.Trim(), target ?? new ModelTargetConfig { Tier = "inherit" });
            invalidate();
        }

        return
        [
            v.VScrollPanel(inner =>
            [
                FormRow.Build(inner, "Name", h => h.TextBox().State(_aliasName)
                    .OnTextChanged(_ => invalidate())
                    .OnSubmit(_ => SubmitName())
                    .FillWidth()),
                FormRow.Build(inner, "Model", h => _aliasModel.Button(
                    h, menu, target, (ModelMenu.SessionModel, "the one your assistant is running"), PickModel, invalidate, hiddenAlias: _editedAlias)),
                .. _aliasModel.TypingRows(inner, menu, PickModel, invalidate),
                FormRow.Build(inner, "Thinking", h => RoleEditor.EffortDropdown(
                    h,
                    target?.Effort,
                    menu.Resolve(target is null ? null : target with { Effort = null }).Effort,
                    effort => Change((target ?? new ModelTargetConfig { Tier = "inherit" }) with { Effort = effort }),
                    invalidate)),
            ]).FillHeight(),
            _aliasError is null
                ? TuiStyle.Hint(v, "An alias is a short name for a model. Change it here and every role that uses it follows.")
                : TuiStyle.Warning(v, _aliasError),
            v.HStack(b => _addingAlias
                ? [b.Button("Create alias").OnClick(_ => SubmitName())]
                :
                [
                    b.Button("Rename").OnClick(_ => SubmitName()),
                    b.Text(" "),
                    b.Button("Delete").OnClick(_ =>
                    {
                        DeleteAlias(state, models, _editedAlias!);
                        invalidate();
                    }),
                ]).ContentHeight(),
        ];
    }

    private void EditAlias(string? name)
    {
        _editedAlias = name;
        _addingAlias = name is null;
        _newAliasTarget = null;
        _aliasError = null;
        _aliasModel.Reset();
        FormRow.SetText(_aliasName, name ?? string.Empty);
    }

    private void SaveAlias(
        ConfigTuiState state,
        ModelsConfig models,
        string? oldName,
        string name,
        ModelTargetConfig target,
        bool keepTypedName = false)
    {
        if (!ModelRoutingValidator.IsValidIdentifier(name))
        {
            FailAlias(state, InvalidNameText(name));
            return;
        }

        if (name != oldName && models.Aliases.ContainsKey(name))
        {
            FailAlias(state, $"Alias '{name}' already exists.");
            return;
        }

        var aliases = new Dictionary<string, ModelTargetConfig>(models.Aliases, StringComparer.Ordinal);
        IReadOnlyDictionary<string, RoleBindingConfig> roles = models.Roles;
        if (oldName is not null && name != oldName)
        {
            aliases.Remove(oldName);
            foreach (var (key, other) in aliases.Where(a => a.Value.Use == oldName).ToArray())
                aliases[key] = other with { Use = name };
            roles = models.Roles.ToDictionary(r => r.Key, r => RenameAlias(r.Value, oldName, name), StringComparer.Ordinal);
        }

        aliases[name] = target;
        var status = oldName is null ? $"Created alias '{name}'"
            : oldName != name ? $"Renamed alias '{oldName}' -> '{name}'"
            : $"Updated alias '{name}'";
        _aliasError = TryUpdate(state, models with { Aliases = aliases, Roles = roles }, status);
        if (_aliasError is null && !keepTypedName)
            EditAlias(name);
    }

    private static RoleBindingConfig RenameAlias(RoleBindingConfig binding, string oldName, string name) => binding with
    {
        Use = binding.Use == oldName ? name : binding.Use,
        Fallback = binding.Fallback?.Use == oldName ? binding.Fallback with { Use = name } : binding.Fallback,
    };

    private void DeleteAlias(ConfigTuiState state, ModelsConfig models, string name)
    {
        var roles = models.Roles.Where(r => r.Value.Use == name || r.Value.Fallback?.Use == name).Select(r => r.Key);
        var aliases = models.Aliases.Where(a => a.Value.Use == name).Select(a => a.Key);
        string[] users = [.. roles.Order(StringComparer.Ordinal), .. aliases.Order(StringComparer.Ordinal)];
        if (users.Length > 0)
        {
            FailAlias(state, $"Cannot delete '{name}': used by {string.Join(", ", users)}.");
            return;
        }

        var next = new Dictionary<string, ModelTargetConfig>(models.Aliases, StringComparer.Ordinal);
        next.Remove(name);
        _aliasError = TryUpdate(state, models with { Aliases = next }, $"Deleted alias '{name}'");
        _editedAlias = null;
        if (next.Count == 0)
            EditAlias(null);
    }

    private void FailAlias(ConfigTuiState state, string error)
    {
        _aliasError = error;
        state.SetStatus(error, isError: true);
    }

    /// <summary>Puts the change in the draft if it is valid. Returns what is wrong with it otherwise.</summary>
    private static string? TryUpdate(ConfigTuiState state, ModelsConfig next, string status)
    {
        try
        {
            ModelRoutingResolver.Resolve(state.DraftConfig with { Models = next });
        }
        catch (SubcoreException ex)
        {
            state.SetStatus(ex.Message, isError: true);
            return ex.Message;
        }

        state.UpdateGlobal(c => c with { Models = next }, status);
        return null;
    }

    private static string InvalidNameText(string name) => name.Length == 0
        ? "Type a name first."
        : $"'{name}' is not a valid name: start with a lowercase letter, then use lowercase letters, digits, - or _.";

    private static List<string> GetRoleNames(ModelsConfig models) =>
    [
        .. BuiltInRoles.All.Select(r => r.Name),
        .. models.Roles.Keys.Where(name => !BuiltInRoles.IsBuiltIn(name)).Order(StringComparer.Ordinal),
    ];
}
