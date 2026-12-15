using System.Text.RegularExpressions;

namespace Subcore.Core.Logs;

/// <summary>
/// Finds the mod that a name in the log belongs to. Mod files are read when a name first needs
/// them, and only once, so share one index between readers.
/// </summary>
public sealed partial class ModIndex
{
    // More owners than this, and a name says nothing about who is at fault.
    private const int MaxOwners = 3;

    private readonly NameMap _ids = new(StringComparer.OrdinalIgnoreCase);
    private readonly NameMap _names = new(StringComparer.Ordinal);
    private readonly NameMap _folders = new(StringComparer.Ordinal);
    private readonly List<string> _parents;
    private readonly Lazy<CodeNames> _code;
    private readonly Lazy<XmlNames> _xml;

    /// <param name="mods">The active mods.</param>
    public ModIndex(IEnumerable<LogMod> mods)
    {
        var list = mods.ToList();
        foreach (var mod in list)
        {
            _ids.Add(WithoutSuffix(mod.PackageId), mod.PackageId);
            _names.Add(mod.Name, mod.PackageId);
            _folders.Add(FolderKey(mod.Root), mod.PackageId);
        }

        _parents = list.Select(mod => $"/{FolderKey(mod.Root).Split('/')[0]}/").Distinct().ToList();
        _code = new(() => new CodeNames(list));
        _xml = new(() => new XmlNames(list));
    }

    internal string? WithId(string packageId) => _ids.Owner(WithoutSuffix(packageId));

    internal string? OwnerOfAssembly(string name) => _code.Value.Assemblies.Owner(name);

    /// <summary>The mod that declares a type, or the namespace it is in.</summary>
    internal string? OwnerOfCode(string name)
    {
        // Frames write nested types with a dot or a plus, and generic types with their arguments.
        name = name.Split('[', 2)[0].Replace('+', '.');
        for (var part = name; part != ""; part = part[..Math.Max(part.LastIndexOf('.'), 0)])
        {
            if ((_code.Value.Types.Owner(part) ?? _code.Value.Namespaces.Owner(part)) is { } mod)
                return mod;
        }

        return null;
    }

    /// <summary>Mods the message names itself: by path, name, package id, type or missing assembly.</summary>
    internal IReadOnlyList<string> Stated(string message)
    {
        var found = new List<string?>();
        var normalized = message.Contains('\\') ? message.Replace('\\', '/') : message;
        foreach (var parent in _parents)
        {
            for (var at = normalized.IndexOf(parent, StringComparison.Ordinal); at >= 0; at = normalized.IndexOf(parent, at + 1, StringComparison.Ordinal))
            {
                var folder = normalized.AsSpan(at + parent.Length);
                if (folder.IndexOf('/') is > 0 and var length)
                    found.Add(_folders.Owner($"{parent[1..]}{folder[..length]}"));
            }
        }

        if (message.StartsWith('[') && message.IndexOf(']') is > 0 and var close)
            found.Add(_names.Owner(message[1..close]));
        foreach (Match match in ModWord().Matches(message))
            found.Add(_names.LongestAt(message, match.Index + match.Length));
        foreach (Match match in DottedName().Matches(message))
            found.Add(WithId(match.Value) ?? (CodeNames.IsShared(match.Value) ? null : OwnerOfCode(match.Value)));
        foreach (Match match in MissingAssembly().Matches(message))
            found.Add(_code.Value.References.Owner(match.Groups[1].Value));

        var mods = found.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return mods.Count > MaxOwners ? [] : mods;
    }

    /// <summary>Mods whose XML holds the file, def or missing thing the message is about.</summary>
    internal IReadOnlyList<string> Named(string message)
    {
        return Find(XmlFile(), names => names.Files)
            ?? Find(DefName(), names => names.Defs)
            ?? Find(MissingName(), names => names.Values)
            ?? Find(Identifier(), names => names.Defs)
            ?? [];

        IReadOnlyList<string>? Find(Regex pattern, Func<XmlNames, NameMap> map)
        {
            foreach (Match match in pattern.Matches(message))
            {
                if (map(_xml.Value).TryGetValue(match.Groups[1].Value, out var owners) && owners.Count <= MaxOwners)
                    return owners;
            }

            return null;
        }
    }

    // The last two parts of the path, so it does not matter through which link the game was found.
    private static string FolderKey(string root)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return $"{Path.GetFileName(Path.GetDirectoryName(root))}/{Path.GetFileName(root)}";
    }

    internal static string WithoutSuffix(string packageId) =>
        packageId.EndsWith("_steam", StringComparison.OrdinalIgnoreCase) ? packageId[..^"_steam".Length] : packageId;

    [GeneratedRegex(@"\b[Mm]od:? [""'\[]?")]
    private static partial Regex ModWord();

    [GeneratedRegex(@"[A-Za-z_]\w*(?:[.+][A-Za-z_][\w-]*)+")]
    private static partial Regex DottedName();

    [GeneratedRegex(@"Could not load (?:type '[^']*' from|file or) assembly '([^',]+)")]
    private static partial Regex MissingAssembly();

    [GeneratedRegex(@"([^\s/\\:""'<>]+\.xml)\b", RegexOptions.IgnoreCase)]
    private static partial Regex XmlFile();

    [GeneratedRegex(@"(?:\bConfig error in |\b[Dd]ef |<defName>|\w+Def )[""']?([\w.-]+)")]
    private static partial Regex DefName();

    [GeneratedRegex(@"\b(?:Could not (?:find|resolve|load)|No \S+)\b[^\n]*? (?:named |at )[""']?([^\s""'<>,()]+)")]
    private static partial Regex MissingName();

    // A name that is not a plain word, such as SomeThing or some_thing.
    [GeneratedRegex(@"\b((?=\w*(?:_|[a-z][A-Z]))\w+)\b")]
    private static partial Regex Identifier();
}
