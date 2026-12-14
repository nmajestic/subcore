using System.IO.Compression;

namespace Subcore.Core.Mods;

/// <summary>Writes a mod's release zip. The same files always give the same bytes.</summary>
public static class ModPackage
{
    private static readonly DateTimeOffset Timestamp = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    /// <summary>Returns the path of the zip, <c>artifacts/&lt;folder&gt;-&lt;version&gt;.zip</c> in the mod repo.</summary>
    public static string Create(ModRepo mod, IEnumerable<PlayerFile> files)
    {
        var output = Directory.CreateDirectory(Path.Combine(mod.Root, "artifacts")).FullName;
        var zip = Path.Combine(output, mod.Version is null ? $"{mod.FolderName}.zip" : $"{mod.FolderName}-{mod.Version}.zip");

        // Written under another name first, so a failed run never leaves half a zip behind.
        var partial = zip + ".tmp";
        File.Delete(partial);
        try
        {
            using (var archive = ZipFile.Open(partial, ZipArchiveMode.Create))
            {
                foreach (var file in files.OrderBy(file => file.Path, StringComparer.Ordinal))
                {
                    var entry = archive.CreateEntry($"{mod.FolderName}/{file.Path}");
                    entry.LastWriteTime = Timestamp;
                    using var to = entry.Open();
                    using var from = File.OpenRead(file.FullPath);
                    from.CopyTo(to);
                }
            }

            File.Move(partial, zip, overwrite: true);
            return zip;
        }
        finally
        {
            File.Delete(partial);
        }
    }
}
