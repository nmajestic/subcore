using System.Xml.Linq;

namespace Subcore.Core.LoadOrder;

/// <param name="PackageId">In the form <see cref="ModRules.NormalizeId"/> gives.</param>
/// <param name="Alternatives">Other mods that satisfy the dependency just as well.</param>
/// <param name="Url">Where to get the mod, or null when About.xml does not say.</param>
public sealed record ModDependency(string PackageId, IReadOnlyList<string> Alternatives, string? Name, string? Url);

/// <summary>
/// What a mod's About.xml says about the mods around it, as it applies to RimWorld 1.7.
/// <c>forceLoadBefore</c> and <c>forceLoadAfter</c> are part of the plain lists.
/// </summary>
public sealed record ModRules(
    bool SupportsGame,
    IReadOnlyList<ModDependency> Dependencies,
    IReadOnlyList<string> LoadBefore,
    IReadOnlyList<string> LoadAfter,
    IReadOnlyList<string> IncompatibleWith)
{
    /// <summary>What the game adds to a Workshop mod's id when a local mod has the same one.</summary>
    public const string WorkshopSuffix = "_steam";

    private static readonly Version Game = new(1, 7);

    /// <summary>A packageId as it is compared: lowercase, and without the suffix for a second Workshop copy.</summary>
    public static string NormalizeId(string id)
    {
        id = id.Trim().ToLowerInvariant();
        return id.EndsWith(WorkshopSuffix, StringComparison.Ordinal) ? id[..^WorkshopSuffix.Length] : id;
    }

    internal static ModRules Read(XElement about)
    {
        var supported = Items(about.Element("supportedVersions"))
            .Select(li => Version.TryParse(li.Value.Trim(), out var version) ? new Version(version.Major, version.Minor) : null)
            .OfType<Version>()
            .ToList();

        // The entry for the game's version replaces the plain list. A mod that was never updated
        // gets the entry for the newest version it does support.
        var version = supported.Contains(Game) ? Game : supported.Where(v => v < Game).Max();
        return new ModRules(
            supported.Contains(Game),
            Items(ForVersion("modDependencies")).Select(Dependency).OfType<ModDependency>().ToList(),
            Ids(ForVersion("loadBefore"), about.Element("forceLoadBefore")),
            Ids(ForVersion("loadAfter"), about.Element("forceLoadAfter")),
            Ids(ForVersion("incompatibleWith")));

        XElement? ForVersion(string name)
        {
            var versions = about.Element(name + "ByVersion");
            return Entry(versions, Game) ?? Entry(versions, version) ?? about.Element(name);
        }
    }

    private static XElement? Entry(XElement? versions, Version? version) =>
        versions?.Elements().FirstOrDefault(e => e.Name.LocalName.TrimStart('v', 'V') == version?.ToString());

    private static ModDependency? Dependency(XElement li)
    {
        return Text("packageId") is { } id
            ? new ModDependency(NormalizeId(id), Ids(li.Element("alternativePackageIds")), Text("displayName"), Text("steamWorkshopUrl") ?? Text("downloadUrl"))
            : null;

        string? Text(string name) => li.Element(name)?.Value.Trim() is { Length: > 0 } value ? value : null;
    }

    private static List<string> Ids(params XElement?[] lists) =>
        lists.SelectMany(Items).Select(li => NormalizeId(li.Value)).Where(id => id.Length > 0).Distinct().ToList();

    private static IEnumerable<XElement> Items(XElement? list) => list?.Elements("li") ?? [];
}
