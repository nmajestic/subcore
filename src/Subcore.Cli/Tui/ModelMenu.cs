using Hex1b;
using Hex1b.Widgets;
using Subcore.Core.Configuration;
using Subcore.Core.Hosts;

namespace Subcore.Cli.Tui;

/// <summary>Turns models, aliases, and provider status into dropdown rows and readable labels.</summary>
internal sealed class ModelMenu(
    ModelCatalog catalog,
    ProviderAvailabilitySnapshot providers,
    IReadOnlyDictionary<string, ModelTargetConfig> aliases)
{
    public const string SessionModel = "Session model";

    private static readonly (string Tier, string Label)[] TierLabels =
    [
        ("deep", "Any deep model"),
        ("balanced", "Any balanced model"),
        ("fast", "Any fast model"),
    ];

    public ModelCatalog Catalog { get; } = catalog;

    public ProviderAvailabilitySnapshot Providers { get; } = providers;

    public static bool IsSessionModel(ModelTargetConfig? target) =>
        target is null or { Use: null, Provider: null, Model: null, Tier: null or "inherit" };

    /// <summary>Summarizes unreadable model-list files for a status warning, shortening long paths so the file name and reason stay visible.</summary>
    public static string? FormatCatalogProblems(IReadOnlyList<string> problems, int maxLength = 78)
    {
        if (problems.Count == 0)
            return null;

        var first = problems[0];
        var suffix = problems.Count > 1 ? $" (+{problems.Count - 1} more)" : string.Empty;
        if (first.Length + suffix.Length <= maxLength)
            return first + suffix;

        const string prefix = "Skipped ";
        var colonIndex = first.LastIndexOf(": ", StringComparison.Ordinal);
        if (!first.StartsWith(prefix, StringComparison.Ordinal) || colonIndex <= prefix.Length)
            return first + suffix;

        var path = first[prefix.Length..colonIndex];
        var reason = first[colonIndex..];
        var trimmedPath = path.TrimEnd('/', '\\');
        var lastSep = trimmedPath.LastIndexOfAny(['/', '\\']);
        if (lastSep < 0)
            return first + suffix;

        var sep = trimmedPath[lastSep];
        var tail = trimmedPath[(lastSep + 1)..];
        var pathBudget = maxLength - prefix.Length - reason.Length - suffix.Length;
        var searchEnd = lastSep - 1;
        while (searchEnd >= 0)
        {
            var prevSep = trimmedPath.LastIndexOfAny(['/', '\\'], searchEnd);
            if (prevSep < 0)
                break;

            var candidate = trimmedPath[(prevSep + 1)..];
            if (2 + candidate.Length > pathBudget)
                break;

            tail = candidate;
            searchEnd = prevSep - 1;
        }

        var shortened = $"…{sep}{tail}";
        var displayPath = shortened.Length < path.Length ? shortened : path;
        return $"{prefix}{displayPath}{reason}{suffix}";
    }

    public static bool SameModel(ModelTargetConfig? left, ModelTargetConfig? right)
    {
        if (IsSessionModel(left) || IsSessionModel(right))
            return IsSessionModel(left) && IsSessionModel(right);

        return string.Equals(left!.Use, right!.Use, StringComparison.Ordinal)
            && string.Equals(Canonical(left.Provider), Canonical(right.Provider), StringComparison.Ordinal)
            && string.Equals(left.Model, right.Model, StringComparison.OrdinalIgnoreCase)
            && (left.Model is not null || string.Equals(left.Tier, right.Tier, StringComparison.Ordinal));
    }

    public string Describe(ModelTargetConfig? target, string whenEmpty = SessionModel)
    {
        if (IsSessionModel(target))
            return whenEmpty;
        if (target!.Use is { } alias)
            return alias;
        if (target.Model is null)
        {
            var tier = TierLabels.FirstOrDefault(t => t.Tier == target.Tier).Label;
            return target.Provider is null
                ? tier ?? SessionModel
                : $"{ModelCatalog.ProviderLabel(target.Provider)}{(target.Tier is null ? string.Empty : $", {target.Tier}")}";
        }

        if (Catalog.Find(target.Provider, target.Model) is { } known)
            return known.Provider == "opencode" ? $"{known.Name} (OpenCode)" : known.Name;

        return target.Provider is null ? target.Model : $"{target.Provider}/{target.Model}";
    }

    /// <summary>Follows aliases to the provider and thinking level that apply in the end.</summary>
    public (string? Provider, string? Effort) Resolve(ModelTargetConfig? target)
    {
        var effort = target?.Effort;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (target?.Use is { } name && seen.Add(name))
        {
            target = aliases.GetValueOrDefault(name);
            effort ??= target?.Effort;
        }

        return (target?.Provider, effort);
    }

    public bool IsAvailable(ModelTargetConfig? target) => Providers.IsProviderAvailable(Resolve(target).Provider);

    public string UnavailableText(ModelTargetConfig? target)
    {
        var provider = Resolve(target).Provider;
        return $"{ModelCatalog.ProviderLabel(provider)} is not available here ({Providers.GetUnavailableReason(provider)})";
    }

    public IReadOnlyList<DropdownOption> Options(
        ModelTargetConfig? current,
        (string Label, string Detail) empty,
        Action<ModelTargetConfig?> pick,
        Action typeId,
        string? hiddenAlias = null)
    {
        var options = new List<DropdownOption>
        {
            new(empty.Label, () => pick(null), empty.Detail, IsSessionModel(current)),
        };

        void Add(string label, ModelTargetConfig target, string detail) =>
            options.Add(new DropdownOption(label, () => pick(target), detail, SameModel(current, target)));

        var usable = aliases.Keys.Where(a => a != hiddenAlias).Order(StringComparer.Ordinal).ToList();
        if (usable.Count > 0)
            options.Add(DropdownOption.Heading("Your aliases"));
        foreach (var alias in usable)
            Add(alias, new ModelTargetConfig { Use = alias }, Describe(aliases[alias]));

        foreach (var provider in Catalog.Providers.OrderBy(p => Providers.IsProviderAvailable(p) ? 0 : 1))
        {
            var label = ModelCatalog.ProviderLabel(provider);
            options.Add(DropdownOption.Heading(Providers.IsProviderAvailable(provider) ? label : $"{label} (not set up here)"));
            foreach (var model in Catalog.Models.Where(m => m.Provider == provider))
                Add(model.Name, new ModelTargetConfig { Provider = model.Provider, Model = model.Id, Tier = model.Tier }, model.Id);
        }

        options.Add(DropdownOption.Heading("Let the assistant choose"));
        foreach (var (tier, label) in TierLabels)
            Add(label, new ModelTargetConfig { Tier = tier }, string.Empty);

        if (!options.Any(o => o.IsCurrent))
            options.Insert(1, new DropdownOption(Describe(current), () => pick(current), "current", IsCurrent: true));

        options.Add(DropdownOption.Heading("Not listed?"));
        options.Add(new DropdownOption("Type a model ID…", typeId) { AlwaysShown = true });
        return options;
    }

    private static string? Canonical(string? provider) =>
        provider is null ? null : T3CodeSettings.CanonicalProviderKey(provider);
}

/// <summary>A model dropdown, plus the extra rows shown while a model ID is typed in by hand.</summary>
internal sealed class ModelField
{
    private const string AutomaticSpeed = "Automatic";

    private readonly TextBoxState _id = new();
    private string _provider = "claude";
    private string? _tier;
    private string? _error;
    private bool _typing;

    public void Reset()
    {
        _typing = false;
        _error = null;
    }

    public Hex1bWidget Button<TParent>(
        WidgetContext<TParent> ctx,
        ModelMenu menu,
        ModelTargetConfig? current,
        (string Label, string Detail) empty,
        Action<ModelTargetConfig?> pick,
        Action invalidate,
        string? hiddenAlias = null)
        where TParent : Hex1bWidget =>
        Dropdown.Build(
            ctx,
            menu.Describe(current, empty.Label),
            () => menu.Options(
                current,
                empty,
                target =>
                {
                    Reset();
                    pick(target);
                },
                () => StartTyping(current),
                hiddenAlias),
            invalidate);

    public IEnumerable<Hex1bWidget> TypingRows(
        WidgetContext<VStackWidget> v,
        ModelMenu menu,
        Action<ModelTargetConfig?> pick,
        Action invalidate)
    {
        if (!_typing)
            yield break;

        yield return FormRow.Build(v, "  Provider", h => Dropdown.Build(
            h,
            ModelCatalog.ProviderLabel(_provider),
            () => [.. ProviderChoices(menu).Select(p => new DropdownOption(
                ModelCatalog.ProviderLabel(p),
                () => _provider = p,
                menu.Providers.IsProviderAvailable(p) ? string.Empty : "not set up here",
                p == _provider))],
            invalidate));
        yield return FormRow.Build(v, "  Model ID", h => h.TextBox().State(_id)
            .OnTextChanged(_ => invalidate())
            .OnSubmit(_ => Commit(pick, invalidate))
            .FillWidth());
        yield return FormRow.Build(v, "  Speed class", h => Dropdown.Build(
            h,
            _tier ?? AutomaticSpeed,
            () =>
            [
                new DropdownOption(AutomaticSpeed, () => _tier = null, "from the model's name", _tier is null),
                .. ModelRoutingValidator.AllowedTiers.Where(t => t != "inherit")
                    .Select(t => new DropdownOption(t, () => _tier = t, IsCurrent: t == _tier)),
            ],
            invalidate));
        yield return FormRow.Build(v, string.Empty, h => h.HStack(b =>
        [
            b.Button("Use this model").OnClick(_ => Commit(pick, invalidate)),
            b.Text(" "),
            b.Button("Cancel").OnClick(_ =>
            {
                Reset();
                invalidate();
            }),
        ]));
        if (_error is not null)
            yield return TuiStyle.Warning(v, _error);
    }

    private IEnumerable<string> ProviderChoices(ModelMenu menu) =>
        menu.Catalog.Providers.Append("cursor").Append(_provider).Distinct(StringComparer.Ordinal);

    private void StartTyping(ModelTargetConfig? current)
    {
        _typing = true;
        _error = null;
        _provider = current?.Provider is { } provider ? T3CodeSettings.CanonicalProviderKey(provider) : _provider;
        _tier = null;
        FormRow.SetText(_id, current?.Model ?? string.Empty);
    }

    private void Commit(Action<ModelTargetConfig?> pick, Action invalidate)
    {
        var id = _id.Text.Trim();
        if (!ModelRoutingValidator.IsValidModelId(id))
        {
            _error = id.Length == 0 ? "Type the model's ID first." : $"'{id}' is not a valid model ID.";
            invalidate();
            return;
        }

        Reset();
        pick(new ModelTargetConfig { Provider = _provider, Model = id, Tier = _tier ?? ModelCatalog.GuessTier(id) });
        invalidate();
    }
}

internal static class FormRow
{
    public const int LabelWidth = 16;

    public static Hex1bWidget Build(
        WidgetContext<VStackWidget> v,
        string label,
        Func<WidgetContext<HStackWidget>, Hex1bWidget> control,
        int labelWidth = LabelWidth) =>
        v.HStack(h => [h.Text(label).FixedWidth(labelWidth), control(h)]).ContentHeight();

    public static void SetText(TextBoxState box, string text)
    {
        box.Text = text;
        box.ClearSelection();
        box.CursorPosition = text.Length;
    }
}
