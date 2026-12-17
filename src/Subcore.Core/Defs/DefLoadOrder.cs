namespace Subcore.Core.Defs;

internal static class DefLoadOrder
{
    public static int CompareByLoadOrder(
        string modA,
        string fileA,
        int lineA,
        string modB,
        string fileB,
        int lineB,
        Dictionary<string, int> loadOrderByPkg,
        StringComparison fileComparison = StringComparison.OrdinalIgnoreCase)
    {
        var orderA = loadOrderByPkg.TryGetValue(modA, out var oa) ? oa : int.MaxValue;
        var orderB = loadOrderByPkg.TryGetValue(modB, out var ob) ? ob : int.MaxValue;
        var cmp = orderA.CompareTo(orderB);
        if (cmp != 0)
            return cmp;

        cmp = string.Compare(fileA, fileB, fileComparison);
        if (cmp != 0)
            return cmp;

        return lineA.CompareTo(lineB);
    }

    public static int CompareByLoadOrder(
        RawDefRow a,
        RawDefRow b,
        Dictionary<string, int> loadOrderByPkg,
        StringComparison fileComparison = StringComparison.OrdinalIgnoreCase) =>
        CompareByLoadOrder(
            a.ModPackageId,
            a.SourceFile,
            a.StartLine,
            b.ModPackageId,
            b.SourceFile,
            b.StartLine,
            loadOrderByPkg,
            fileComparison);
}
