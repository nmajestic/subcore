using Subcore.Core.LoadOrder;

namespace Subcore.Core.Index;

/// <summary>Summary of vanilla and DLC XML files copied into a build's <c>defs-snapshot</c> directory.</summary>
public sealed record DefsSnapshotSummary(int OfficialMods, int XmlFilesCopied, long BytesCopied);

/// <summary>
/// Copies official Core and DLC <c>About/About.xml</c>, <c>Defs/</c>, and <c>Patches/</c> XML files
/// into a per-build snapshot directory so historical game builds remain queryable after updates.
/// </summary>
public static class DefsSnapshotter
{
    public static DefsSnapshotSummary Snapshot(string gameDir, string snapshotDir)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDir);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotDir);

        var catalog = ModCatalog.Load(gameDir);
        var officialMods = catalog.Mods
            .Where(m => m.Source is ModSource.Core or ModSource.Dlc)
            .ToList();

        if (Directory.Exists(snapshotDir))
            Directory.Delete(snapshotDir, recursive: true);

        Directory.CreateDirectory(snapshotDir);

        var xmlFilesCopied = 0;
        var bytesCopied = 0L;

        foreach (var mod in officialMods)
        {
            var modRoot = Path.TrimEndingDirectorySeparator(mod.Root);
            var folderName = Path.GetFileName(modRoot);
            var destModRoot = Path.Combine(snapshotDir, folderName);

            var aboutDir = Path.Combine(modRoot, "About");
            if (Directory.Exists(aboutDir))
            {
                var aboutXml = Directory.EnumerateFiles(aboutDir)
                    .FirstOrDefault(f => Path.GetFileName(f).Equals("About.xml", StringComparison.OrdinalIgnoreCase));
                if (aboutXml is not null)
                {
                    var destAbout = Path.Combine(destModRoot, "About", "About.xml");
                    bytesCopied += CopyFile(aboutXml, destAbout);
                    xmlFilesCopied++;
                }
            }

            foreach (var subDirName in new[] { "Defs", "Patches" })
            {
                var srcSubDir = Path.Combine(modRoot, subDirName);
                if (!Directory.Exists(srcSubDir))
                    continue;

                foreach (var srcFile in Directory.EnumerateFiles(srcSubDir, "*", SearchOption.AllDirectories))
                {
                    if (!srcFile.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                        continue;

                    var relPath = Path.GetRelativePath(srcSubDir, srcFile);
                    var destFile = Path.Combine(destModRoot, subDirName, relPath);
                    bytesCopied += CopyFile(srcFile, destFile);
                    xmlFilesCopied++;
                }
            }
        }

        return new DefsSnapshotSummary(officialMods.Count, xmlFilesCopied, bytesCopied);
    }

    private static long CopyFile(string sourceFile, string destinationFile)
    {
        var destDir = Path.GetDirectoryName(destinationFile);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        File.Copy(sourceFile, destinationFile, overwrite: true);
        return new FileInfo(sourceFile).Length;
    }
}
