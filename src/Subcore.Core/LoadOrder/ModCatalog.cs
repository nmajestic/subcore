using System.Xml.Linq;
using Subcore.Core.Game;
using Subcore.Core.Mods;

namespace Subcore.Core.LoadOrder;

/// <summary>
/// Every mod the game would find: Core, the installed expansions, <c>&lt;game&gt;/Mods</c> and the
/// subscribed Workshop mods. The rules are in docs/findings/v0.1.0.md, under "Paths and detection rules".
/// </summary>
public sealed class ModCatalog
{
    private const string CoreId = "ludeon.rimworld";

    private readonly List<InstalledMod> _mods = [];
    private readonly List<string> _warnings = [];
    private readonly List<string> _unreadable = [];

    private ModCatalog(string gameDir)
    {
        ModsDir = Path.Combine(gameDir, "Mods");
        AddOfficial(gameDir);

        // Not sorted: of two local mods with one packageId the game keeps the first it comes
        // across, and this lists them in the same order.
        foreach (var root in Directory.Exists(ModsDir) ? Directory.GetDirectories(ModsDir) : [])
        {
            if (TryAdd(root, ModSource.Local) is { } problem)
                _warnings.Add($"The game cannot use a mod in its Mods folder. {problem}");
        }

        foreach (var root in SteamLocator.WorkshopMods(gameDir))
            TryAdd(root, ModSource.Workshop);
    }

    /// <summary>
    /// Core, the expansions in release order, local mods, then Workshop mods. When several copies
    /// share a packageId, the first is the one Subcore uses.
    /// </summary>
    public IReadOnlyList<InstalledMod> Mods => _mods;

    /// <summary>The folder the game loads local mods from.</summary>
    public string ModsDir { get; }

    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Mods left out because their About.xml is broken, as messages that name the file.</summary>
    public IReadOnlyList<string> Unreadable => _unreadable;

    public static ModCatalog Load(string gameDir) => new(gameDir);

    /// <summary>
    /// The mod to use for a packageId in any letter case, or null. With <c>_steam</c> at the end it
    /// is the Workshop copy of a mod that is also installed locally.
    /// </summary>
    public InstalledMod? Find(string id) =>
        _mods.Find(mod => mod.ActiveId.Equals(id.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? _mods.Find(mod => mod.PackageId == ModRules.NormalizeId(id));

    private void AddOfficial(string gameDir)
    {
        var official = Directory.GetDirectories(Path.Combine(gameDir, "Data"))
            .Select(root => (Root: root, About: AboutFile(root)))
            .Where(folder => folder.About is not null)
            .Select(folder => (folder.Root, About: ModRepo.ReadXml(folder.About!)))
            .Select(folder => (folder.Root, folder.About, Id: PackageId(folder.About), AppId: (string?)folder.About.Element("steamAppId")))
            .ToList();

        var core = official.Find(folder => folder.Id == CoreId);
        if (core.Id is null)
            throw new SubcoreException($"No mod in {gameDir}/Data has the packageId {CoreId}. Verify the game files in Steam.");
        Add(core.Root, core.About, CoreId, ModSource.Core);

        // App ids grow with every release, so they give the release order.
        var expansions = official
            .Where(folder => folder.Id?.StartsWith(CoreId + ".", StringComparison.Ordinal) == true)
            .OrderBy(folder => int.TryParse(folder.AppId, out var id) ? id : int.MaxValue)
            .ThenBy(folder => folder.Id, StringComparer.Ordinal)
            .ToList();
        if (SteamLocator.ManifestFor(gameDir) is { } manifest)
        {
            // Steam can leave the folder of a removed expansion behind.
            var installed = (manifest.Block("InstalledDepots")?.Blocks ?? []).Select(depot => depot.Value("dlcappid")).ToHashSet();
            expansions.RemoveAll(folder => !installed.Contains(folder.AppId?.Trim()));
        }
        else if (expansions.Count > 0)
        {
            _warnings.Add($"{gameDir} is not in a Steam library, so every expansion in its Data folder counts as installed.");
        }

        foreach (var (root, about, id, _) in expansions)
            Add(root, about, id!, ModSource.Dlc);
    }

    /// <summary>Returns what is wrong with the mod, or null. A folder that holds no mod is skipped.</summary>
    private string? TryAdd(string root, ModSource source)
    {
        if (AboutFile(root) is not { } file)
            return null;

        string problem;
        try
        {
            var about = ModRepo.ReadXml(file);
            if (PackageId(about) is { } id)
            {
                Add(root, about, id, source);
                return null;
            }

            problem = $"{file} has no packageId.";
        }
        catch (SubcoreException e)
        {
            problem = e.Message;
        }

        _unreadable.Add(problem);
        return problem;
    }

    private void Add(string root, XElement about, string id, ModSource source)
    {
        var renamed = source == ModSource.Workshop && _mods.Exists(mod => mod.PackageId == id && mod.Source != ModSource.Workshop);
        var name = about.Element("name")?.Value.Trim();
        if (string.IsNullOrEmpty(name))
            name = source == ModSource.Workshop ? $"Workshop mod {Path.GetFileName(root)}" : Path.GetFileName(root);
        _mods.Add(new InstalledMod(id, renamed ? id + ModRules.WorkshopSuffix : id, name, root, source, ModRules.Read(about)));
    }

    private static string? PackageId(XElement about) =>
        about.Element("packageId")?.Value.Trim().ToLowerInvariant() is { Length: > 0 } id ? id : null;

    // The game matches the file name, but not the folder name, without regard to case.
    private static string? AboutFile(string root)
    {
        var folder = Path.Combine(root, "About");
        return Directory.Exists(folder)
            ? Directory.GetFiles(folder).FirstOrDefault(f => Path.GetFileName(f).Equals("About.xml", StringComparison.OrdinalIgnoreCase))
            : null;
    }
}
