using System.Buffers.Binary;
using System.Text;

namespace Subcore.Core.Lint;

/// <summary>
/// Indexes texture and asset relative paths from RimWorld 1.7 packed <c>Assets.zip</c> archives
/// (including compression method 93 Zstandard) and unpacked <c>Textures/</c> directories without
/// decompressing entries.
/// </summary>
public sealed class AssetArchiveIndex
{
    private const uint EocdSignature = 0x06054b50;
    private const uint Zip64LocatorSignature = 0x07064b50;
    private const uint Zip64EocdSignature = 0x06064b50;
    private const uint CentralDirHeaderSignature = 0x02014b50;

    private static readonly string[] CardinalSuffixes = ["_south", "_north", "_east", "_west"];
    private static readonly string[] ImageExtensions = [".png", ".jpg", ".jpeg"];

    private readonly HashSet<string> _textures = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _folders = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _allFiles = new(StringComparer.OrdinalIgnoreCase);

    public int Count => _textures.Count;

    public static AssetArchiveIndex FromGameDir(string gameDir, IEnumerable<string>? extraModRoots = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameDir);

        var index = new AssetArchiveIndex();
        if (!Directory.Exists(gameDir))
            return index;

        var rootZip = Path.Combine(gameDir, "Assets.zip");
        if (File.Exists(rootZip))
            index.AddZip(rootZip);

        var dataDir = Path.Combine(gameDir, "Data");
        if (Directory.Exists(dataDir))
        {
            foreach (var subDir in Directory.GetDirectories(dataDir))
            {
                var zip = Path.Combine(subDir, "Assets.zip");
                if (File.Exists(zip))
                    index.AddZip(zip);

                var textures = Path.Combine(subDir, "Textures");
                if (Directory.Exists(textures))
                    index.AddTexturesDirectory(textures);
            }
        }

        var modsDir = Path.Combine(gameDir, "Mods");
        if (Directory.Exists(modsDir))
        {
            foreach (var modDir in Directory.GetDirectories(modsDir))
                index.AddModAssets(modDir);
        }

        if (extraModRoots is not null)
        {
            foreach (var modRoot in extraModRoots)
            {
                if (Directory.Exists(modRoot))
                    index.AddModAssets(modRoot);
            }
        }

        return index;
    }

    public void AddModAssets(string modDir)
    {
        var zip = Path.Combine(modDir, "Assets.zip");
        if (File.Exists(zip))
            AddZip(zip);

        foreach (var candidate in new[]
        {
            Path.Combine(modDir, "Textures"),
            Path.Combine(modDir, "Common", "Textures"),
            Path.Combine(modDir, "1.7", "Textures"),
        })
        {
            if (Directory.Exists(candidate))
                AddTexturesDirectory(candidate);
        }
    }

    public void AddTexturesDirectory(string texturesDir)
    {
        if (!Directory.Exists(texturesDir))
            return;

        foreach (var file in Directory.GetFiles(texturesDir, "*.*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(texturesDir, file).Replace('\\', '/');
            IndexRelativePath(rel);
        }
    }

    public void AddZip(string zipPath)
    {
        foreach (var entry in ReadZipCentralDirectoryEntries(zipPath))
            IndexRelativePath(entry);
    }

    public bool HasTexture(string texPath)
    {
        if (string.IsNullOrWhiteSpace(texPath))
            return false;

        var normalized = NormalizeTexPath(texPath);
        if (normalized.Length == 0)
            return false;

        if (_textures.Contains(normalized) || _folders.Contains(normalized))
            return true;

        foreach (var suffix in CardinalSuffixes)
        {
            if (_textures.Contains(normalized + suffix))
                return true;
        }

        return false;
    }

    public bool HasAssetFile(string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
            return false;

        var normalized = relativePath.Replace('\\', '/').Trim('/');
        return _allFiles.Contains(normalized);
    }

    /// <summary>
    /// Reads entry paths from a ZIP archive's Central Directory using <see cref="BinaryReader"/>,
    /// without opening or decompressing any entry (supports method 93 Zstandard and ZIP64).
    /// </summary>
    public static IReadOnlyList<string> ReadZipCentralDirectoryEntries(string zipPath)
    {
        using var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length < 22)
            return [];

        var tailSize = (int)Math.Min(stream.Length, 22 + 65535);
        var tailOffset = stream.Length - tailSize;
        stream.Seek(tailOffset, SeekOrigin.Begin);

        var tail = new byte[tailSize];
        stream.ReadExactly(tail);

        var eocdLocalPos = FindEocd(tail);
        if (eocdLocalPos < 0)
            throw new InvalidDataException($"ZIP End-of-Central-Directory record not found in '{zipPath}'.");

        var eocdSpan = tail.AsSpan(eocdLocalPos);
        ulong totalEntries = BinaryPrimitives.ReadUInt16LittleEndian(eocdSpan.Slice(10, 2));
        ulong cdSize = BinaryPrimitives.ReadUInt32LittleEndian(eocdSpan.Slice(12, 4));
        ulong cdOffset = BinaryPrimitives.ReadUInt32LittleEndian(eocdSpan.Slice(16, 4));

        var eocdAbsPos = tailOffset + eocdLocalPos;
        if (cdOffset == uint.MaxValue || cdSize == uint.MaxValue || totalEntries == ushort.MaxValue)
            ReadZip64Eocd(stream, eocdAbsPos, ref totalEntries, ref cdSize, ref cdOffset);

        if (cdOffset > (ulong)stream.Length)
            throw new InvalidDataException($"ZIP Central Directory offset {cdOffset} is past EOF in '{zipPath}'.");

        stream.Seek((long)cdOffset, SeekOrigin.Begin);
        using var reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);

        var entries = new List<string>((int)Math.Min(totalEntries, 65536));
        var cdEnd = (long)(cdOffset + cdSize);

        for (ulong i = 0; i < totalEntries && stream.Position < cdEnd; i++)
        {
            if (stream.Position + 46 > stream.Length)
                break;

            var sig = reader.ReadUInt32();
            if (sig != CentralDirHeaderSignature)
                throw new InvalidDataException($"Invalid Central Directory header signature 0x{sig:X8} in '{zipPath}'.");

            reader.ReadUInt16(); // version made by
            reader.ReadUInt16(); // version needed
            var flags = reader.ReadUInt16();
            reader.ReadUInt16(); // compression method (may be 93 for Zstd; never decompressed)
            reader.ReadUInt16(); // mod time
            reader.ReadUInt16(); // mod date
            reader.ReadUInt32(); // crc32
            reader.ReadUInt32(); // compressed size
            reader.ReadUInt32(); // uncompressed size
            var fileNameLen = reader.ReadUInt16();
            var extraLen = reader.ReadUInt16();
            var commentLen = reader.ReadUInt16();
            reader.ReadUInt16(); // disk number start
            reader.ReadUInt16(); // internal attributes
            reader.ReadUInt32(); // external attributes
            reader.ReadUInt32(); // local header offset

            var nameBytes = reader.ReadBytes(fileNameLen);
            if (extraLen + commentLen > 0)
                stream.Seek(extraLen + commentLen, SeekOrigin.Current);

            var encoding = (flags & 0x0800) != 0 ? Encoding.UTF8 : Encoding.Latin1;
            var name = encoding.GetString(nameBytes);
            if (!name.EndsWith('/'))
                entries.Add(name);
        }

        return entries;
    }

    private static int FindEocd(byte[] tail)
    {
        for (var i = tail.Length - 22; i >= 0; i--)
        {
            if (BinaryPrimitives.ReadUInt32LittleEndian(tail.AsSpan(i, 4)) != EocdSignature)
                continue;

            var commentLen = BinaryPrimitives.ReadUInt16LittleEndian(tail.AsSpan(i + 20, 2));
            if (i + 22 + commentLen == tail.Length)
                return i;
        }

        return -1;
    }

    private static void ReadZip64Eocd(
        Stream stream,
        long eocdAbsPos,
        ref ulong totalEntries,
        ref ulong cdSize,
        ref ulong cdOffset)
    {
        if (eocdAbsPos < 20)
            return;

        stream.Seek(eocdAbsPos - 20, SeekOrigin.Begin);
        Span<byte> locator = stackalloc byte[20];
        stream.ReadExactly(locator);

        if (BinaryPrimitives.ReadUInt32LittleEndian(locator[..4]) != Zip64LocatorSignature)
            return;

        var zip64EocdOffset = BinaryPrimitives.ReadUInt64LittleEndian(locator.Slice(8, 8));
        if (zip64EocdOffset + 56 > (ulong)stream.Length)
            return;

        stream.Seek((long)zip64EocdOffset, SeekOrigin.Begin);
        Span<byte> z64 = stackalloc byte[56];
        stream.ReadExactly(z64);

        if (BinaryPrimitives.ReadUInt32LittleEndian(z64[..4]) != Zip64EocdSignature)
            return;

        totalEntries = BinaryPrimitives.ReadUInt64LittleEndian(z64.Slice(32, 8));
        cdSize = BinaryPrimitives.ReadUInt64LittleEndian(z64.Slice(40, 8));
        cdOffset = BinaryPrimitives.ReadUInt64LittleEndian(z64.Slice(48, 8));
    }

    private void IndexRelativePath(string rawEntry)
    {
        var normalized = rawEntry.Replace('\\', '/').TrimStart('/');
        if (normalized.Length == 0)
            return;

        _allFiles.Add(normalized);

        if (normalized.StartsWith("Textures/", StringComparison.OrdinalIgnoreCase))
        {
            var texRel = normalized["Textures/".Length..];
            AddTextureEntry(texRel);
            return;
        }

        var marker = normalized.IndexOf("/Textures/", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0)
        {
            var texRel = normalized[(marker + "/Textures/".Length)..];
            AddTextureEntry(texRel);
            return;
        }

        AddTextureEntry(normalized);
    }

    private void AddTextureEntry(string relativePath)
    {
        var noExt = StripImageExtension(relativePath);
        if (noExt.Length == 0)
            return;

        _textures.Add(noExt);

        var idx = noExt.LastIndexOf('/');
        while (idx > 0)
        {
            var folder = noExt[..idx];
            if (!_folders.Add(folder))
                break;

            idx = folder.LastIndexOf('/');
        }
    }

    private static string NormalizeTexPath(string texPath)
    {
        var normalized = texPath.Replace('\\', '/').Trim('/');
        if (normalized.StartsWith("Textures/", StringComparison.OrdinalIgnoreCase))
            normalized = normalized["Textures/".Length..];

        return StripImageExtension(normalized);
    }

    private static string StripImageExtension(string path)
    {
        foreach (var ext in ImageExtensions)
        {
            if (path.EndsWith(ext, StringComparison.OrdinalIgnoreCase))
                return path[..^ext.Length];
        }

        return path;
    }
}
