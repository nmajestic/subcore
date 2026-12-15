using System.Xml.Linq;
using Subcore.Core.Configuration;

namespace Subcore.Core.Mods;

/// <param name="Path">Relative to the mod root, with <c>/</c> separators. Empty for the root itself.</param>
/// <param name="Conditional">Whether the folder only loads depending on which other mods are active.</param>
public sealed record LoadFolder(string Version, string Path, bool Conditional);

/// <summary>Reads <c>LoadFolders.xml</c>. The rules are in docs/research/eng-924-install-and-mod-layout.md.</summary>
public static class LoadFolders
{
    public const string FileName = "LoadFolders.xml";

    /// <summary>Every folder listed for any game version. Empty when the mod has no <c>LoadFolders.xml</c>.</summary>
    public static IReadOnlyList<LoadFolder> Read(string modRoot)
    {
        // The game matches the file name without regard to case.
        var file = Directory.GetFiles(modRoot)
            .FirstOrDefault(f => Path.GetFileName(f).Equals(FileName, StringComparison.OrdinalIgnoreCase));
        if (file is null)
            return [];

        return ModRepo.ReadXml(file).Elements()
            .SelectMany(version => version.Elements("li").Select(li => new LoadFolder(
                version.Name.LocalName.TrimStart('v'),
                Normalize(li, file),
                li.Attributes().Any(a => a.Name.LocalName.StartsWith("If", StringComparison.Ordinal)))))
            .ToList();
    }

    private static string Normalize(XElement li, string file)
    {
        var raw = li.Value.Trim();
        if (raw is "" or "/" or ".")
            return "";

        var isDriveRelative = raw.Length >= 2 && char.IsAsciiLetter(raw[0]) && raw[1] == ':';
        var parts = raw.Split('/', '\\').Where(part => part is not ("" or ".")).ToList();
        if (parts.Contains("..")
            || raw.StartsWith('/')
            || raw.StartsWith('\\')
            || Path.IsPathRooted(raw)
            || HostEnvironment.IsRootedPath(raw, isWindows: true)
            || isDriveRelative)
        {
            throw new SubcoreException($"{file} lists {raw}, which is outside the mod.");
        }

        return string.Join('/', parts);
    }
}
