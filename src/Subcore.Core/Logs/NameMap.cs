namespace Subcore.Core.Logs;

/// <summary>Names and the package ids of the mods that use them.</summary>
internal sealed class NameMap(StringComparer comparer) : Dictionary<string, List<string>>(comparer)
{
    public void Add(string name, string packageId)
    {
        if (!TryGetValue(name, out var owners))
            base.Add(name, owners = new List<string>(1));
        if (!owners.Contains(packageId, StringComparer.OrdinalIgnoreCase))
            owners.Add(packageId);
    }

    /// <summary>The mod with that name, or null when there is none or several share it.</summary>
    public string? Owner(string name) => TryGetValue(name, out var owners) && owners.Count == 1 ? owners[0] : null;

    /// <summary>The mod whose name is in the text at that position. "Some Mod 2" wins over "Some Mod".</summary>
    public string? LongestAt(string text, int index) => Keys
        .Where(name => name.Length > 0 && string.CompareOrdinal(text, index, name, 0, name.Length) == 0
            && (index + name.Length == text.Length || !char.IsLetterOrDigit(text[index + name.Length])))
        .MaxBy(name => name.Length) is { } found ? Owner(found) : null;
}
