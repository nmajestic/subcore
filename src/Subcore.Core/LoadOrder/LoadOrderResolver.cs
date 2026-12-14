namespace Subcore.Core.LoadOrder;

/// <param name="Mods">Everything to activate, in load order, with Core and the expansions.</param>
/// <param name="KnownExpansions">The packageIds of the installed expansions, in release order.</param>
public sealed record ResolvedOrder(
    IReadOnlyList<InstalledMod> Mods, IReadOnlyList<string> KnownExpansions, IReadOnlyList<string> Warnings);

/// <summary>
/// Works out what has to be active to test one mod, and in which order. Only dependencies pull
/// a mod in. Load rules about mods that are not needed are ignored, as the game does.
/// </summary>
public static class LoadOrderResolver
{
    /// <param name="modPackageId">The mod under test. It loads last unless a load rule says otherwise.</param>
    /// <param name="extraMods">PackageIds of mods to always add.</param>
    /// <param name="strict">Whether a mod that does not list 1.7 as supported is an error instead of a warning.</param>
    public static ResolvedOrder Resolve(ModCatalog catalog, string modPackageId, IReadOnlyList<string> extraMods, bool strict)
    {
        var target = catalog.Find(modPackageId) ?? throw new SubcoreException(
            $"No installed mod has the packageId {modPackageId}. Deploy it to {catalog.ModsDir} or subscribe to it on the Workshop.{Unreadable(catalog)}");

        var (mods, needs) = Include(catalog, target, extraMods);
        RejectIncompatible(mods);

        var warnings = new List<string>(catalog.Warnings);
        warnings.AddRange(mods.Select(mod => CopiesWarning(catalog, mod)).OfType<string>());
        var outdated = mods.Where(mod => !mod.IsOfficial && !mod.Rules.SupportsGame)
            .Select(mod => $"{Label(mod)} does not list 1.7 in supportedVersions.")
            .ToList();
        if (strict && outdated.Count > 0)
            throw new SubcoreException(string.Join('\n', outdated));
        warnings.AddRange(outdated);

        return new ResolvedOrder(
            Sort(mods, needs),
            mods.Where(mod => mod.Source == ModSource.Dlc).Select(mod => mod.PackageId).ToList(),
            warnings);
    }

    /// <summary>
    /// Follows dependencies from the mod under test and the extra mods. Returns the mods in the order
    /// they would load if there were no rules, and every dependency between them.
    /// </summary>
    private static (List<InstalledMod> Mods, List<Rule> Needs) Include(ModCatalog catalog, InstalledMod target, IReadOnlyList<string> extraMods)
    {
        var missing = new List<(ModDependency Mod, string NeededBy)>();
        var extras = new List<InstalledMod>();
        foreach (var id in extraMods)
        {
            if (catalog.Find(id) is { } extra)
                extras.Add(extra);
            else
                missing.Add((new ModDependency(id, [], null, null), "this launch"));
        }

        // Keyed by packageId, so two copies of one mod can never both be active.
        var included = new Dictionary<string, InstalledMod>();
        foreach (var mod in catalog.Mods.Where(mod => mod.IsOfficial).Append(target).Concat(extras))
            included.TryAdd(mod.PackageId, mod);

        var needs = new List<Rule>();
        var open = new Queue<InstalledMod>(included.Values);
        while (open.TryDequeue(out var mod))
        {
            foreach (var dependency in mod.Rules.Dependencies)
            {
                string[] ids = [dependency.PackageId, .. dependency.Alternatives];
                var found = ids.Select(id => included.GetValueOrDefault(id)).FirstOrDefault(m => m is not null)
                    ?? ids.Select(catalog.Find).FirstOrDefault(m => m is not null);
                if (found is null)
                {
                    missing.Add((dependency, mod.PackageId));
                    continue;
                }

                if (included.TryAdd(found.PackageId, found))
                    open.Enqueue(found);
                needs.Add(new Rule(found, mod, $"{mod.PackageId} depends on {found.PackageId}"));
            }
        }

        if (missing.Count > 0)
            throw new SubcoreException(MissingMessage(catalog, missing));

        return (included.Values.OrderBy(Rank).ToList(), needs);

        int Rank(InstalledMod mod) => mod.IsOfficial ? 0 : mod == target ? 3 : extras.Contains(mod) ? 2 : 1;
    }

    private static List<InstalledMod> Sort(List<InstalledMod> mods, List<Rule> needs)
    {
        var official = mods.Where(mod => mod.IsOfficial).ToList();
        var rules = official.Zip(official.Skip(1), (before, after) => new Rule(before, after, "the game's own order")).ToList();
        foreach (var mod in mods)
        {
            rules.AddRange(Included(mod.Rules.LoadBefore).Select(other => new Rule(mod, other, $"{mod.PackageId} has loadBefore {other.PackageId}")));
            rules.AddRange(Included(mod.Rules.LoadAfter).Select(other => new Rule(other, mod, $"{mod.PackageId} has loadAfter {other.PackageId}")));

            IEnumerable<InstalledMod> Included(IReadOnlyList<string> ids) =>
                ids.Select(id => mods.Find(m => m.PackageId == id)).OfType<InstalledMod>().Where(other => other != mod);
        }

        // To the game a dependency only means "also active". It normally loads first, but a load
        // rule that says the opposite wins.
        var all = rules.Concat(needs.Where(need => need.Before != need.After && !LoadsBefore(need.After, need.Before, []))).ToLookup(rule => rule.After);

        // Each mod goes right after everything that has to load before it. Core comes first, so
        // only what Core has to wait for ends up ahead of it.
        var sorted = new List<InstalledMod>();
        foreach (var mod in mods)
            Place(mod, []);
        return sorted;

        bool LoadsBefore(InstalledMod first, InstalledMod second, HashSet<InstalledMod> seen) =>
            seen.Add(second) && rules.Any(rule => rule.After == second && (rule.Before == first || LoadsBefore(first, rule.Before, seen)));

        void Place(InstalledMod mod, IReadOnlyList<Rule> path)
        {
            if (sorted.Contains(mod))
                return;
            if (path.Any(rule => rule.After == mod))
                throw new SubcoreException(
                    "No load order works, because these contradict each other:" +
                    string.Concat(path.SkipWhile(rule => rule.After != mod).Select(rule => $"\n  {rule.Before.PackageId} before {rule.After.PackageId}: {rule.Reason}")));

            foreach (var rule in all[mod])
                Place(rule.Before, [.. path, rule]);
            sorted.Add(mod);
        }
    }

    private static void RejectIncompatible(List<InstalledMod> mods)
    {
        var pairs = mods
            .SelectMany(mod => mods.Where(other => other != mod && mod.Rules.IncompatibleWith.Contains(other.PackageId))
                .Select(other => $"\n  {Label(mod)} says it is incompatible with {Label(other)}"))
            .ToList();
        if (pairs.Count > 0)
            throw new SubcoreException("These mods would all be active, but do not work together:" + string.Concat(pairs));
    }

    private static string? CopiesWarning(ModCatalog catalog, InstalledMod used)
    {
        var others = catalog.Mods.Where(mod => mod.PackageId == used.PackageId && mod != used).Select(mod => mod.Root).ToList();
        return others.Count > 0
            ? $"{used.PackageId} is installed more than once. Using {used.Root}, not {string.Join(" or ", others)}."
            : null;
    }

    private static string MissingMessage(ModCatalog catalog, List<(ModDependency Mod, string NeededBy)> missing)
    {
        var lines = missing.GroupBy(m => m.Mod.PackageId).Select(group =>
        {
            var names = group.Select(m => m.Mod);
            var name = names.Select(m => m.Name).FirstOrDefault(n => n is not null);
            var url = names.Select(m => m.Url).FirstOrDefault(u => u is not null);
            return $"\n  {(name is null ? group.Key : $"{name} ({group.Key})")}, needed by {string.Join(" and ", group.Select(m => m.NeededBy).Distinct())}" +
                (url is null ? "" : $": {url}");
        });
        return $"Not installed:{string.Concat(lines)}\nSubscribe to them on the Workshop, or put them in {catalog.ModsDir}.{Unreadable(catalog)}";
    }

    /// <summary>A mod that seems to be missing may be one whose About.xml is broken.</summary>
    private static string Unreadable(ModCatalog catalog) =>
        catalog.Unreadable.Count == 0 ? "" : $"\nThese mods were skipped:{string.Concat(catalog.Unreadable.Select(problem => $"\n  {problem}"))}";

    private static string Label(InstalledMod mod) => $"{mod.Name} ({mod.PackageId})";

    /// <summary>One mod has to load before another, and why.</summary>
    private sealed record Rule(InstalledMod Before, InstalledMod After, string Reason);
}
