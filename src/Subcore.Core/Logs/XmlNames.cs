using System.Xml;

namespace Subcore.Core.Logs;

/// <summary>The names in the <c>Defs</c> and <c>Patches</c> of mods.</summary>
internal sealed class XmlNames
{
    private const int MaxLength = 120;

    public NameMap Files { get; } = new(StringComparer.Ordinal);

    public NameMap Defs { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Every name a mod uses. Errors about something missing only give the name of what is missing,
    /// so this finds the mod that asked for it.
    /// </summary>
    public NameMap Values { get; } = new(StringComparer.Ordinal);

    public XmlNames(IEnumerable<LogMod> mods)
    {
        foreach (var mod in mods)
        {
            foreach (var file in ModContent.Files(mod.Root, "*.xml", "Defs", "Patches"))
                Read(file, mod.PackageId);
        }
    }

    private void Read(string file, string mod)
    {
        Files.Add(Path.GetFileName(file), mod);
        try
        {
            using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
            var element = "";
            while (reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element)
                {
                    element = reader.LocalName;
                    while (reader.MoveToNextAttribute())
                        AddValue(reader.Value, mod);
                }
                else if (reader.NodeType == XmlNodeType.Text)
                {
                    var value = reader.Value.Trim();
                    AddValue(value, mod);
                    if (element == "defName")
                        Defs.Add(value, mod);
                }
            }
        }
        catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException)
        {
            // Broken XML is often what the log is about. The names before the error still count.
        }
    }

    private void AddValue(string value, string mod)
    {
        if (value.Length is > 2 and < MaxLength && char.IsLetter(value[0]) && !value.Any(char.IsWhiteSpace))
            Values.Add(value, mod);
    }
}
