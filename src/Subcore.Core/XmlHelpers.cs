using System.Xml;
using System.Xml.Linq;

namespace Subcore.Core;

internal static class XmlHelpers
{
    private static readonly XmlReaderSettings SafeReaderSettings = new()
    {
        DtdProcessing = DtdProcessing.Prohibit,
        XmlResolver = null,
    };

    public static XDocument LoadSafe(string path, LoadOptions options = LoadOptions.SetLineInfo)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = File.OpenRead(path);
        using var reader = XmlReader.Create(stream, SafeReaderSettings);
        return XDocument.Load(reader, options);
    }

    public static string? ElementText(XElement? parent, string name, bool ignoreCase = false)
    {
        if (parent is null)
            return null;

        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return parent.Elements()
            .FirstOrDefault(e => e.Name.LocalName.Equals(name, comparison))
            ?.Value
            .Trim();
    }

    public static int? LineOf(XObject? obj) =>
        obj is IXmlLineInfo info && info.HasLineInfo() ? info.LineNumber : null;

    public static List<string> ParsePackageIdList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return [];

        var result = new List<string>();
        foreach (var part in raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!string.IsNullOrWhiteSpace(part))
                result.Add(part);
        }

        return result;
    }
}
