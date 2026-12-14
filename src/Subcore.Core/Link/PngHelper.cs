using System.Buffers.Binary;
using System.IO.Compression;

namespace Subcore.Core.Link;

/// <summary>
/// Decoded RGBA8 image with row-major, top-to-bottom pixel data.
/// </summary>
public sealed record PngImage(int Width, int Height, byte[] RgbaPixels);

/// <summary>
/// Zero-dependency PNG decoder, cropper, downscaler, and encoder for Link visual captures.
/// </summary>
public static class PngHelper
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly uint[] CrcTable = BuildCrcTable();

    public static PngImage Decode(byte[] pngBytes)
    {
        ArgumentNullException.ThrowIfNull(pngBytes);

        if (pngBytes.Length < PngSignature.Length ||
            !pngBytes.AsSpan(0, PngSignature.Length).SequenceEqual(PngSignature))
        {
            throw new InvalidDataException("Invalid PNG signature.");
        }

        var offset = PngSignature.Length;
        var hasIhdr = false;
        var hasIend = false;
        var width = 0;
        var height = 0;
        byte colorType = 0;

        using var idatStream = new MemoryStream();

        while (offset < pngBytes.Length)
        {
            if (offset + 12 > pngBytes.Length)
                throw new InvalidDataException("Truncated PNG chunk header.");

            var length = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(offset, 4));
            if (length < 0 || offset + 12L + length > pngBytes.Length)
                throw new InvalidDataException("Invalid PNG chunk length.");

            var typeSpan = pngBytes.AsSpan(offset + 4, 4);
            var dataSpan = pngBytes.AsSpan(offset + 8, length);
            var expectedCrc = BinaryPrimitives.ReadUInt32BigEndian(pngBytes.AsSpan(offset + 8 + length, 4));
            var actualCrc = ComputeCrc32(pngBytes.AsSpan(offset + 4, 4 + length));
            if (actualCrc != expectedCrc)
                throw new InvalidDataException("PNG chunk CRC mismatch.");

            offset += 12 + length;

            if (typeSpan.SequenceEqual("IHDR"u8))
            {
                if (hasIhdr)
                    throw new InvalidDataException("Duplicate IHDR chunk.");
                if (length != 13)
                    throw new InvalidDataException("Invalid IHDR chunk length.");

                width = BinaryPrimitives.ReadInt32BigEndian(dataSpan[..4]);
                height = BinaryPrimitives.ReadInt32BigEndian(dataSpan.Slice(4, 4));
                var bitDepth = dataSpan[8];
                colorType = dataSpan[9];
                var compression = dataSpan[10];
                var filter = dataSpan[11];
                var interlace = dataSpan[12];

                if (width <= 0 || height <= 0)
                    throw new InvalidDataException($"Invalid PNG dimensions: {width}x{height}.");
                if (bitDepth != 8)
                    throw new InvalidDataException($"Unsupported PNG bit depth: {bitDepth}.");
                if (colorType is not (2 or 6))
                    throw new InvalidDataException($"Unsupported PNG color type: {colorType}.");
                if (compression != 0 || filter != 0 || interlace != 0)
                    throw new InvalidDataException("Unsupported PNG compression, filter, or interlace method.");

                hasIhdr = true;
            }
            else if (typeSpan.SequenceEqual("IDAT"u8))
            {
                if (!hasIhdr)
                    throw new InvalidDataException("IDAT chunk encountered before IHDR.");

                idatStream.Write(dataSpan);
            }
            else if (typeSpan.SequenceEqual("IEND"u8))
            {
                hasIend = true;
                break;
            }
            else if (!hasIhdr)
            {
                throw new InvalidDataException("IHDR must be the first PNG chunk.");
            }
        }

        if (!hasIhdr || !hasIend || idatStream.Length == 0)
            throw new InvalidDataException("Incomplete PNG data.");

        var bytesPerPixel = colorType == 6 ? 4 : 3;
        var stride = checked(width * bytesPerPixel);
        var expectedRawLength = checked((long)height * (1 + stride));

        idatStream.Position = 0;
        using var zlib = new ZLibStream(idatStream, CompressionMode.Decompress);
        using var rawStream = new MemoryStream();
        zlib.CopyTo(rawStream);

        if (rawStream.Length != expectedRawLength)
        {
            throw new InvalidDataException(
                $"Unexpected decompressed PNG length: expected {expectedRawLength}, got {rawStream.Length}.");
        }

        var raw = rawStream.GetBuffer();
        var rgba = new byte[checked(width * height * 4)];
        var previousRow = new byte[stride];
        var currentRow = new byte[stride];

        for (var y = 0; y < height; y++)
        {
            var rowOffset = y * (1 + stride);
            var filterType = raw[rowOffset];
            var srcRow = raw.AsSpan(rowOffset + 1, stride);

            UnfilterScanline(filterType, srcRow, previousRow, currentRow, bytesPerPixel);

            var dstOffset = y * width * 4;
            if (colorType == 6)
            {
                currentRow.CopyTo(rgba, dstOffset);
            }
            else
            {
                for (var x = 0; x < width; x++)
                {
                    var s = x * 3;
                    var d = dstOffset + (x * 4);
                    rgba[d] = currentRow[s];
                    rgba[d + 1] = currentRow[s + 1];
                    rgba[d + 2] = currentRow[s + 2];
                    rgba[d + 3] = 255;
                }
            }

            Buffer.BlockCopy(currentRow, 0, previousRow, 0, stride);
        }

        return new PngImage(width, height, rgba);
    }

    public static PngImage DecodeFile(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        return Decode(File.ReadAllBytes(path));
    }

    public static byte[] Encode(PngImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(image.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(image.Height);

        var expectedLength = checked(image.Width * image.Height * 4);
        if (image.RgbaPixels.Length != expectedLength)
        {
            throw new ArgumentException(
                $"Expected {expectedLength} RGBA bytes for {image.Width}x{image.Height}, got {image.RgbaPixels.Length}.",
                nameof(image));
        }

        var stride = image.Width * 4;
        var compressedIdat = CompressScanlines(image.RgbaPixels, image.Height, stride);

        using var output = new MemoryStream();
        output.Write(PngSignature);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[..4], image.Width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.Slice(4, 4), image.Height);
        ihdr[8] = 8; // bit depth
        ihdr[9] = 6; // RGBA
        ihdr[10] = 0; // compression
        ihdr[11] = 0; // filter
        ihdr[12] = 0; // interlace
        WriteChunk(output, "IHDR"u8, ihdr);
        WriteChunk(output, "IDAT"u8, compressedIdat);
        WriteChunk(output, "IEND"u8, []);

        return output.ToArray();
    }

    public static void EncodeFile(PngImage image, string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var bytes = Encode(image);
        WriteBytesAtomically(path, bytes);
    }

    public static PngImage Crop(PngImage source, int x, int y, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);

        var x1 = Math.Clamp((long)x, 0L, source.Width);
        var y1 = Math.Clamp((long)y, 0L, source.Height);
        var x2 = Math.Clamp((long)x + width, 0L, source.Width);
        var y2 = Math.Clamp((long)y + height, 0L, source.Height);

        var clampedWidth = (int)(x2 - x1);
        var clampedHeight = (int)(y2 - y1);

        if (clampedWidth <= 0 || clampedHeight <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "Crop rectangle does not overlap source image.");

        var cropped = new byte[checked(clampedWidth * clampedHeight * 4)];
        var srcStride = source.Width * 4;
        var dstStride = clampedWidth * 4;
        var srcStartX = (int)x1 * 4;

        for (var row = 0; row < clampedHeight; row++)
        {
            var srcOffset = ((int)(y1 + row) * srcStride) + srcStartX;
            var dstOffset = row * dstStride;
            Buffer.BlockCopy(source.RgbaPixels, srcOffset, cropped, dstOffset, dstStride);
        }

        return new PngImage(clampedWidth, clampedHeight, cropped);
    }

    public static PngImage DownscaleToFit(PngImage source, int maxDimension)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxDimension);

        if (source.Width <= maxDimension && source.Height <= maxDimension)
            return source;

        int newWidth;
        int newHeight;
        if (source.Width >= source.Height)
        {
            newWidth = maxDimension;
            newHeight = Math.Max(1, (int)Math.Round((double)source.Height * maxDimension / source.Width));
        }
        else
        {
            newHeight = maxDimension;
            newWidth = Math.Max(1, (int)Math.Round((double)source.Width * maxDimension / source.Height));
        }

        var dst = new byte[checked(newWidth * newHeight * 4)];
        var src = source.RgbaPixels;
        var scaleX = (double)source.Width / newWidth;
        var scaleY = (double)source.Height / newHeight;

        for (var dy = 0; dy < newHeight; dy++)
        {
            var sy0 = dy * scaleY;
            var sy1 = (dy + 1) * scaleY;
            var iy0 = Math.Max(0, (int)Math.Floor(sy0));
            var iy1 = Math.Min(source.Height - 1, (int)Math.Ceiling(sy1) - 1);

            for (var dx = 0; dx < newWidth; dx++)
            {
                var sx0 = dx * scaleX;
                var sx1 = (dx + 1) * scaleX;
                var ix0 = Math.Max(0, (int)Math.Floor(sx0));
                var ix1 = Math.Min(source.Width - 1, (int)Math.Ceiling(sx1) - 1);

                double sumR = 0;
                double sumG = 0;
                double sumB = 0;
                double sumA = 0;
                double totalWeight = 0;

                for (var sy = iy0; sy <= iy1; sy++)
                {
                    var wy = Math.Min(sy + 1.0, sy1) - Math.Max(sy, sy0);
                    if (wy <= 0)
                        continue;

                    var rowBase = sy * source.Width * 4;
                    for (var sx = ix0; sx <= ix1; sx++)
                    {
                        var wx = Math.Min(sx + 1.0, sx1) - Math.Max(sx, sx0);
                        if (wx <= 0)
                            continue;

                        var weight = wx * wy;
                        var idx = rowBase + (sx * 4);
                        sumR += src[idx] * weight;
                        sumG += src[idx + 1] * weight;
                        sumB += src[idx + 2] * weight;
                        sumA += src[idx + 3] * weight;
                        totalWeight += weight;
                    }
                }

                var dstIdx = ((dy * newWidth) + dx) * 4;
                dst[dstIdx] = (byte)Math.Clamp((int)Math.Round(sumR / totalWeight), 0, 255);
                dst[dstIdx + 1] = (byte)Math.Clamp((int)Math.Round(sumG / totalWeight), 0, 255);
                dst[dstIdx + 2] = (byte)Math.Clamp((int)Math.Round(sumB / totalWeight), 0, 255);
                dst[dstIdx + 3] = (byte)Math.Clamp((int)Math.Round(sumA / totalWeight), 0, 255);
            }
        }

        return new PngImage(newWidth, newHeight, dst);
    }

    public static (int Width, int Height, int OriginalWidth, int OriginalHeight) CropAndDownscaleFile(
        string inputPath,
        string outputPath,
        (int X, int Y, int Width, int Height)? cropRect = null,
        int? maxDimension = 640)
    {
        var original = DecodeFile(inputPath);
        var originalWidth = original.Width;
        var originalHeight = original.Height;

        var current = cropRect is { } rect
            ? Crop(original, rect.X, rect.Y, rect.Width, rect.Height)
            : original;

        if (maxDimension is > 0)
            current = DownscaleToFit(current, maxDimension.Value);

        EncodeFile(current, outputPath);
        return (current.Width, current.Height, originalWidth, originalHeight);
    }

    private static void UnfilterScanline(
        byte filterType,
        ReadOnlySpan<byte> src,
        ReadOnlySpan<byte> previousRow,
        Span<byte> dst,
        int bytesPerPixel)
    {
        switch (filterType)
        {
            case 0: // None
                src.CopyTo(dst);
                break;

            case 1: // Sub
                for (var i = 0; i < src.Length; i++)
                {
                    var left = i >= bytesPerPixel ? dst[i - bytesPerPixel] : 0;
                    dst[i] = (byte)(src[i] + left);
                }
                break;

            case 2: // Up
                for (var i = 0; i < src.Length; i++)
                    dst[i] = (byte)(src[i] + previousRow[i]);
                break;

            case 3: // Average
                for (var i = 0; i < src.Length; i++)
                {
                    var left = i >= bytesPerPixel ? dst[i - bytesPerPixel] : 0;
                    var up = previousRow[i];
                    dst[i] = (byte)(src[i] + ((left + up) >> 1));
                }
                break;

            case 4: // Paeth
                for (var i = 0; i < src.Length; i++)
                {
                    var left = i >= bytesPerPixel ? dst[i - bytesPerPixel] : 0;
                    var up = previousRow[i];
                    var upperLeft = i >= bytesPerPixel ? previousRow[i - bytesPerPixel] : 0;
                    dst[i] = (byte)(src[i] + PaethPredictor(left, up, upperLeft));
                }
                break;

            default:
                throw new InvalidDataException($"Unsupported PNG scanline filter type: {filterType}.");
        }
    }

    private static int PaethPredictor(int a, int b, int c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);

        if (pa <= pb && pa <= pc)
            return a;

        return pb <= pc ? b : c;
    }

    private static byte[] CompressScanlines(byte[] rgbaPixels, int height, int stride)
    {
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            Span<byte> filterByte = [0];
            for (var y = 0; y < height; y++)
            {
                zlib.Write(filterByte);
                zlib.Write(rgbaPixels, y * stride, stride);
            }
        }

        return compressed.ToArray();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> chunkType, ReadOnlySpan<byte> data)
    {
        Span<byte> header = stackalloc byte[8];
        BinaryPrimitives.WriteInt32BigEndian(header[..4], data.Length);
        chunkType.CopyTo(header[4..]);
        output.Write(header);

        if (!data.IsEmpty)
            output.Write(data);

        var crc = 0xFFFFFFFFu;
        crc = UpdateCrc32(crc, chunkType);
        crc = UpdateCrc32(crc, data);
        crc ^= 0xFFFFFFFFu;

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static void WriteBytesAtomically(string path, byte[] bytes)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        var tempPath = Path.Combine(directory ?? ".", $".{Path.GetFileName(fullPath)}.{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllBytes(tempPath, bytes);
            File.Move(tempPath, fullPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    private static uint[] BuildCrcTable()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[n] = c;
        }

        return table;
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> data)
        => UpdateCrc32(0xFFFFFFFFu, data) ^ 0xFFFFFFFFu;

    private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
            crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }
}
