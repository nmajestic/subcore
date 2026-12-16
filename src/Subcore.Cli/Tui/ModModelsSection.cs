using Hex1b;
using Hex1b.Widgets;
using Subcore.Core;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;
using Subcore.Core.Mods;

namespace Subcore.Cli.Tui;

/// <summary>Model settings of one mod: what it takes from the global settings and what it sets itself.</summary>
internal sealed class ModModelsSection
{
    private readonly RoleEditor _roleEditor = new();
    private int _selectedRole;
    private ModelCatalog? _catalog;

    public void Reset()
    {
        _selectedRole = 0;
        _roleEditor.Error = null;
    }

    public Hex1bWidget Build(WidgetContext<VStackWidget> ctx, ConfigTuiState state, Action invalidate)
    {
        var global = state.DraftConfig.Models ?? new ModelsConfig();
        var mod = state.DraftModConfig?.Models ?? new ModModelsConfig();
        var aliases = new Dictionary<string, ModelTargetConfig>(global.Aliases, StringComparer.Ordinal);
        foreach (var (name, target) in mod.Aliases)
            aliases[name] = target;

        _catalog ??= ModelCatalog.Load(state.Host);
        var menu = new ModelMenu(_catalog, state.GetProviders(), aliases);

        return ctx.VStack(v =>
        [
            BuildTopRow(v, state, global, mod, invalidate),
            BuildRoles(v, state, global, mod, menu, invalidate),
            .. BuildStatusLine(v, state, global, mod, menu.Catalog),
        ]).FillHeight();
    }

    private static Hex1bWidget BuildTopRow(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        ModelsConfig global,
        ModModelsConfig mod,
        Action invalidate)
    {
        static string OnOff(bool enabled) => enabled ? "On" : "Off";
        var sameAsGlobal = $"Same as global ({OnOff(global.Enabled).ToLowerInvariant()})";
        DropdownOption Option(string label, bool? enabled) => new(
            label,
            () => state.UpdateMod(
                m => m with { Models = (mod with { Enabled = enabled }).NullIfEmpty() },
                $"Model routing for this mod: {label.ToLowerInvariant()}"),
            IsCurrent: mod.Enabled == enabled);

        return v.HStack(h =>
        [
            h.Text("Model routing: "),
            Dropdown.Build(
                h,
                mod.Enabled is { } enabled ? OnOff(enabled) : sameAsGlobal,
                () => [Option(sameAsGlobal, null), Option("On", true), Option("Off", false)],
                invalidate),
            h.Text(string.Empty).FillWidth(),
            h.Text("Parallel work: "),
            ParallelDropdown.Build(
                h,
                mod.Parallel,
                ParallelWork.Resolve(global.Parallel),
                parallel => state.UpdateMod(
                    m => m with { Models = (mod with { Parallel = parallel }).NullIfEmpty() },
                    parallel is null
                        ? "Parallel work for this mod: same as global"
                        : $"Parallel work for this mod: {ParallelDropdown.Describe(ParallelWork.Resolve(global.Parallel, parallel))}"),
                invalidate),
        ]).ContentHeight();
    }

    private Hex1bWidget BuildRoles(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        ModelsConfig global,
        ModModelsConfig mod,
        ModelMenu menu,
        Action invalidate)
    {
        var rows = BuiltInRoles.All.Select(r => r.Name)
            .Union(global.Roles.Keys.Union(mod.Roles.Keys).Order(StringComparer.Ordinal), StringComparer.Ordinal)
            .Select(role => mod.Roles.TryGetValue(role, out var own) ? new RoleRow(role, own, "mod")
                : global.Roles.TryGetValue(role, out var shared) ? new RoleRow(role, shared, "global")
                : new RoleRow(role, null))
            .ToList();
        _selectedRole = Math.Clamp(_selectedRole, 0, rows.Count - 1);
        var selected = rows[_selectedRole];

        return v.HStack(h =>
        [
            h.Border(left =>
            [
                RoleEditor.BuildList(left, rows, _selectedRole, menu, index =>
                {
                    _selectedRole = index;
                    invalidate();
                }),
            ]).Title("Roles").FillWidth(),

            h.Border(right => _roleEditor.BuildPanel(
                right,
                selected,
                menu,
                binding => SetRole(state, global, mod, selected.Role, binding),
                mod.Roles.ContainsKey(selected.Role)
                    ? right.HStack(b =>
                    [
                        b.Button("Use global settings").OnClick(_ =>
                        {
                            SetRole(state, global, mod, selected.Role, binding: null);
                            invalidate();
                        }),
                    ]).ContentHeight()
                    : TuiStyle.Hint(right, "Follows the global settings. Change anything here to set it for this mod only."),
                invalidate)).Title($"Role: {selected.Role}").FillWidth(),
        ]).FillHeight();
    }

    private static Hex1bWidget[] BuildStatusLine(
        WidgetContext<VStackWidget> v,
        ConfigTuiState state,
        ModelsConfig global,
        ModModelsConfig mod,
        ModelCatalog catalog)
    {
        Hex1bWidget status;
        // A global alias can disappear after the mod file was written, which leaves the mod pointing at nothing.
        if (Check(state, mod) is { } problem)
        {
            status = TuiStyle.Warning(v, problem);
        }
        else if (!(mod.Enabled ?? global.Enabled) && global.Roles.Count + mod.Roles.Count > 0)
        {
            status = TuiStyle.Warning(v, "Routing is off for this mod, so these choices wait until you turn it on.");
        }
        else
        {
            status = TuiStyle.HintLine(v, mod.Roles.Count == 0
                ? "This mod follows the global settings for every role."
                : $"Set by this mod: {string.Join(", ", mod.Roles.Keys.Order(StringComparer.Ordinal))}.");
        }

        return ModelMenu.FormatCatalogProblems(catalog.Problems) is { } catalogProblem
            ? [status, TuiStyle.Warning(v, catalogProblem)]
            : [status];
    }

    private void SetRole(ConfigTuiState state, ModelsConfig global, ModModelsConfig mod, string role, RoleBindingConfig? binding)
    {
        var roles = new Dictionary<string, RoleBindingConfig>(mod.Roles, StringComparer.Ordinal);
        var matchesGlobal = global.Roles.TryGetValue(role, out var shared)
            ? binding == shared
            : binding is not null && RoleEditor.IsBuiltInDefault(role, binding);
        if (binding is null || matchesGlobal)
            roles.Remove(role);
        else
            roles[role] = binding;

        var next = mod with { Roles = roles };
        _roleEditor.Error = Check(state, next);
        if (_roleEditor.Error is { } error)
        {
            state.SetStatus(error, isError: true);
            return;
        }

        state.UpdateMod(
            m => m with { Models = next.NullIfEmpty() },
            roles.ContainsKey(role) ? $"Set role '{role}' for this mod" : $"Role '{role}' follows the global settings");
    }

    private static string? Check(ConfigTuiState state, ModModelsConfig models)
    {
        try
        {
            var candidate = (state.DraftModConfig ?? new ModConfig()) with { Models = models };
            ModelRoutingValidator.ValidateMod(candidate);
            ModelRoutingResolver.Resolve(state.DraftConfig, candidate);
            return null;
        }
        catch (SubcoreException ex)
        {
            return ex.Message;
        }
    }
}
