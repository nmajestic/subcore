using Hex1b;
using Hex1b.Widgets;
using Subcore.Core.Configuration;

namespace Subcore.Cli.Tui;

internal sealed record RoleRow(string Role, RoleBindingConfig? Binding, string Source = "");

/// <summary>The role list and the settings of one role, shared by the global and the per-mod screen.</summary>
internal sealed class RoleEditor
{
    private const int NameWidth = 14;
    private const int ThinkingWidth = 9;
    private const int SourceWidth = 7;

    private readonly ModelField _model = new();
    private readonly ModelField _fallback = new();
    private string? _role;

    public string? Error { get; set; }

    public static bool IsBuiltInDefault(string role, RoleBindingConfig binding) =>
        BuiltInRoles.IsBuiltIn(role)
        && binding is { Effort: null, Fallback: null, ReadOnly: null }
        && ModelMenu.IsSessionModel(TargetOf(binding));

    public static Hex1bWidget BuildList(
        WidgetContext<VStackWidget> v,
        IReadOnlyList<RoleRow> rows,
        int cursor,
        ModelMenu menu,
        Action<int> select)
    {
        var showSource = rows.Any(r => r.Source.Length > 0);
        return v.VStack(list =>
        [
            TuiStyle.Heading(list, list.HStack(h =>
            [
                h.Text("  Role").FixedWidth(NameWidth + 2),
                h.Text("Model").FillWidth(),
                h.Text("Thinking").FixedWidth(ThinkingWidth),
                .. showSource ? [h.Text("Set by").FixedWidth(SourceWidth)] : Array.Empty<Hex1bWidget>(),
            ]).ContentHeight()),
            list.List(rows)
                .FocusedIndex(cursor)
                .ItemTemplate(row => BuildRow(list, row, menu, showSource))
                .OnFocusChanged(e =>
                {
                    if (e.FocusedIndex >= 0 && e.FocusedIndex < rows.Count && e.FocusedIndex != cursor)
                        select(e.FocusedIndex);
                })
                .FillHeight(),
        ]).FillHeight();
    }

    /// <summary>
    /// The content of the role's panel. Only the form scrolls: a scroll panel measures wrapped text too short,
    /// so messages and the footer sit below it.
    /// </summary>
    public Hex1bWidget[] BuildPanel(
        WidgetContext<VStackWidget> v,
        RoleRow row,
        ModelMenu menu,
        Action<RoleBindingConfig> apply,
        Hex1bWidget? footer,
        Action invalidate)
    {
        if (!string.Equals(_role, row.Role, StringComparison.Ordinal))
        {
            _role = row.Role;
            _model.Reset();
            _fallback.Reset();
            Error = null;
        }

        return
        [
            v.VScrollPanel(inner => [.. BuildRows(inner, row, menu, apply, invalidate)]).FillHeight(),
            Error is null ? StatusText(v, row.Binding, menu) : TuiStyle.Warning(v, Error),
            .. footer is null ? Array.Empty<Hex1bWidget>() : [footer],
        ];
    }

    private IEnumerable<Hex1bWidget> BuildRows(
        WidgetContext<VStackWidget> v,
        RoleRow row,
        ModelMenu menu,
        Action<RoleBindingConfig> apply,
        Action invalidate)
    {
        var binding = row.Binding ?? new RoleBindingConfig { Tier = "inherit" };
        var target = TargetOf(binding);
        var fallback = TargetOf(binding.Fallback);
        var followsSession = ModelMenu.IsSessionModel(target);

        void PickModel(ModelTargetConfig? picked)
        {
            var dropFallback = ModelMenu.IsSessionModel(picked) || ModelMenu.SameModel(picked, fallback);
            apply(binding with
            {
                Use = picked?.Use,
                Provider = picked?.Provider,
                Model = picked?.Model,
                Tier = picked is null ? "inherit" : picked.Tier,
                Fallback = dropFallback ? null : binding.Fallback,
            });
        }

        void PickFallback(ModelTargetConfig? picked) => apply(binding with
        {
            Fallback = picked is null
                ? null
                : new RoleFallbackConfig
                {
                    Use = picked.Use,
                    Provider = picked.Provider,
                    Model = picked.Model,
                    Tier = picked.Tier,
                    Effort = binding.Fallback?.Effort,
                },
        });

        yield return FormRow.Build(v, "Model", h => _model.Button(
            h, menu, target, (ModelMenu.SessionModel, "the one your assistant is running"), PickModel, invalidate));
        foreach (var typing in _model.TypingRows(v, menu, PickModel, invalidate))
            yield return typing;

        yield return FormRow.Build(v, "Thinking", h => EffortDropdown(
            h, binding.Effort, menu.Resolve(target).Effort, effort => apply(binding with { Effort = effort }), invalidate));

        if (!followsSession)
        {
            yield return FormRow.Build(v, "If unavailable", h => _fallback.Button(
                h, menu, fallback, (ModelMenu.SessionModel, "no other model"), PickFallback, invalidate, hiddenAlias: target!.Use));
            foreach (var typing in _fallback.TypingRows(v, menu, PickFallback, invalidate))
                yield return typing;
        }

        if (binding.Fallback is { } current)
        {
            yield return FormRow.Build(v, "  its thinking", h => EffortDropdown(
                h,
                current.Effort,
                menu.Resolve(fallback).Effort,
                effort => apply(binding with { Fallback = current with { Effort = effort } }),
                invalidate));
        }

        yield return FormRow.Build(v, "File access", h => AccessControl(h, row.Role, binding, apply, invalidate));
    }

    public static Hex1bWidget EffortDropdown<TParent>(
        WidgetContext<TParent> ctx,
        string? effort,
        string? inherited,
        Action<string?> pick,
        Action invalidate)
        where TParent : Hex1bWidget
    {
        var defaultLabel = inherited is null ? "Default" : $"Default ({inherited})";
        return Dropdown.Build(
            ctx,
            effort ?? defaultLabel,
            () =>
            [
                new DropdownOption(defaultLabel, () => pick(null), IsCurrent: effort is null),
                .. ModelRoutingValidator.AllowedEfforts.Select(level =>
                    new DropdownOption(level, () => pick(level), IsCurrent: level == effort)),
            ],
            invalidate);
    }

    public static ModelTargetConfig? TargetOf(RoleBindingConfig? binding) => binding is null
        ? null
        : new ModelTargetConfig { Use = binding.Use, Provider = binding.Provider, Model = binding.Model, Tier = binding.Tier };

    private static ModelTargetConfig? TargetOf(RoleFallbackConfig? fallback) => fallback is null
        ? null
        : new ModelTargetConfig { Use = fallback.Use, Provider = fallback.Provider, Model = fallback.Model, Tier = fallback.Tier };

    private static Hex1bWidget BuildRow(
        WidgetContext<VStackWidget> ctx,
        ListItemContext<RoleRow> row,
        ModelMenu menu,
        bool showSource)
    {
        var target = TargetOf(row.Item.Binding);
        var marker = menu.IsAvailable(target) ? " " : "!";
        Hex1bWidget content = ctx.HStack(h =>
        [
            h.Text($"{(row.IsFocused ? "▸" : " ")}{marker}{row.Item.Role}").Ellipsis().FixedWidth(NameWidth + 1),
            h.Text(" "),
            h.Text(menu.Describe(target)).Ellipsis().FillWidth(),
            h.Text($" {row.Item.Binding?.Effort ?? menu.Resolve(target).Effort ?? "-"}").FixedWidth(ThinkingWidth),
            .. showSource ? [h.Text(row.Item.Source).FixedWidth(SourceWidth)] : Array.Empty<Hex1bWidget>(),
        ]);
        return row is { IsFocused: true, OwnerHasFocus: true } ? TuiStyle.Selected(ctx, content) : content;
    }

    private static Hex1bWidget AccessControl(
        WidgetContext<HStackWidget> ctx,
        string role,
        RoleBindingConfig binding,
        Action<RoleBindingConfig> apply,
        Action invalidate)
    {
        if (string.Equals(role, ModelRoutingValidator.ArchitectRoleName, StringComparison.Ordinal))
            return ctx.Text("Read-only (fixed)");

        BuiltInRoles.TryGet(role, out var builtIn);
        static string Name(bool readOnly) => readOnly ? "Read-only" : "Can edit files";
        var byDefault = $"Default ({Name(builtIn?.DefaultReadOnly ?? false).ToLowerInvariant()})";
        return Dropdown.Build(
            ctx,
            binding.ReadOnly is { } chosen ? Name(chosen) : byDefault,
            () =>
            [
                new DropdownOption(byDefault, () => apply(binding with { ReadOnly = null }), IsCurrent: binding.ReadOnly is null),
                new DropdownOption(Name(true), () => apply(binding with { ReadOnly = true }), IsCurrent: binding.ReadOnly == true),
                new DropdownOption(Name(false), () => apply(binding with { ReadOnly = false }), IsCurrent: binding.ReadOnly == false),
            ],
            invalidate);
    }

    private static Hex1bWidget StatusText(WidgetContext<VStackWidget> v, RoleBindingConfig? binding, ModelMenu menu)
    {
        var target = TargetOf(binding);
        var fallback = TargetOf(binding?.Fallback);
        if (menu.IsAvailable(target))
            return TuiStyle.Hint(v, ModelMenu.IsSessionModel(target) ? "Uses the model of the session it runs in." : "Ready to use.");

        var instead = fallback is not null && menu.IsAvailable(fallback) ? menu.Describe(fallback) : "the session model";
        return TuiStyle.Warning(v, $"{menu.UnavailableText(target)}. Uses {instead} instead.");
    }
}
