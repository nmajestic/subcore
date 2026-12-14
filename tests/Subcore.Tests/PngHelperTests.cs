using System.Buffers.Binary;
using System.IO.Compression;
using NUnit.Framework;
using Subcore.Core.Link;

namespace Subcore.Tests;

public class PngHelperTests
{
    [Test]
    public void Encode_and_decode_rgba_round_trips_exact_pixels()
    {
        var pixels = new byte[]
        {
            255, 0, 0, 255, 0, 255, 0, 128,
            0, 0, 255, 64, 255, 255, 255, 0,
        };
        var image = new PngImage(2, 2, pixels);

        var encoded = PngHelper.Encode(image);
        var decoded = PngHelper.Decode(encoded);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(decoded.Width, Is.EqualTo(2));
            Assert.That(decoded.Height, Is.EqualTo(2));
            Assert.That(decoded.RgbaPixels, Is.EqualTo(pixels));
        }
    }

    [Test]
    public void Decode_rgb_png_expands_to_rgba_with_opaque_alpha()
    {
        var rgbRows = new byte[][]
        {
            [10, 20, 30, 40, 50, 60],
            [70, 80, 90, 100, 110, 120],
        };
        var png = BuildRawPng(2, 2, colorType: 2, [0, 0], rgbRows);

        var decoded = PngHelper.Decode(png);

        var expectedRgba = new byte[]
        {
            10, 20, 30, 255, 40, 50, 60, 255,
            70, 80, 90, 255, 100, 110, 120, 255,
        };
        using (Assert.EnterMultipleScope())
        {
            Assert.That(decoded.Width, Is.EqualTo(2));
            Assert.That(decoded.Height, Is.EqualTo(2));
            Assert.That(decoded.RgbaPixels, Is.EqualTo(expectedRgba));
        }
    }

    [TestCase((byte)0)]
    [TestCase((byte)1)]
    [TestCase((byte)2)]
    [TestCase((byte)3)]
    [TestCase((byte)4)]
    public void Decode_reverses_all_five_png_scanline_filters(byte filterType)
    {
        const int width = 3;
        const int height = 3;
        const int bpp = 4;
        var expected = new byte[width * height * bpp];
        for (var i = 0; i < expected.Length; i++)
            expected[i] = (byte)((i * 37 + 13) & 0xFF);

        var stride = width * bpp;
        var filteredRows = new byte[height][];
        var prevRow = new byte[stride];

        for (var y = 0; y < height; y++)
        {
            var srcRow = expected.AsSpan(y * stride, stride);
            var filtered = new byte[stride];
            for (var i = 0; i < stride; i++)
            {
                var left = i >= bpp ? srcRow[i - bpp] : (byte)0;
                var up = prevRow[i];
                var upperLeft = i >= bpp ? prevRow[i - bpp] : (byte)0;

                byte predictor = filterType switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (byte)((left + up) >> 1),
                    4 => Paeth(left, up, upperLeft),
                    _ => throw new ArgumentOutOfRangeException(nameof(filterType)),
                };
                filtered[i] = (byte)(srcRow[i] - predictor);
            }

            filteredRows[y] = filtered;
            srcRow.CopyTo(prevRow);
        }

        var png = BuildRawPng(width, height, colorType: 6, [filterType, filterType, filterType], filteredRows);
        var decoded = PngHelper.Decode(png);

        Assert.That(decoded.RgbaPixels, Is.EqualTo(expected));
    }

    [Test]
    public void Crop_extracts_exact_pixels_and_clamps_partially_out_of_bounds_rectangles()
    {
        var pixels = new byte[4 * 4 * 4];
        for (var y = 0; y < 4; y++)
        {
            for (var x = 0; x < 4; x++)
            {
                var idx = ((y * 4) + x) * 4;
                pixels[idx] = (byte)(x * 10);
                pixels[idx + 1] = (byte)(y * 10);
                pixels[idx + 2] = 99;
                pixels[idx + 3] = 255;
            }
        }

        var source = new PngImage(4, 4, pixels);

        var exact = PngHelper.Crop(source, 1, 2, 2, 2);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(exact.Width, Is.EqualTo(2));
            Assert.That(exact.Height, Is.EqualTo(2));
            // (1,2) -> R=10, G=20; (2,2) -> R=20, G=20
            Assert.That(exact.RgbaPixels[0], Is.EqualTo(10));
            Assert.That(exact.RgbaPixels[1], Is.EqualTo(20));
            Assert.That(exact.RgbaPixels[4], Is.EqualTo(20));
            Assert.That(exact.RgbaPixels[5], Is.EqualTo(20));
            // (1,3) -> R=10, G=30
            Assert.That(exact.RgbaPixels[8], Is.EqualTo(10));
            Assert.That(exact.RgbaPixels[9], Is.EqualTo(30));
        }

        var clamped = PngHelper.Crop(source, -1, 2, 3, 5);
        using (Assert.EnterMultipleScope())
        {
            Assert.That(clamped.Width, Is.EqualTo(2));
            Assert.That(clamped.Height, Is.EqualTo(2));
            // (0,2) -> R=0, G=20
            Assert.That(clamped.RgbaPixels[0], Is.EqualTo(0));
            Assert.That(clamped.RgbaPixels[1], Is.EqualTo(20));
        }

        Assert.Throws<ArgumentOutOfRangeException>(() => PngHelper.Crop(source, 10, 10, 2, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => PngHelper.Crop(source, 0, 0, 0, 2));
    }

    [Test]
    public void DownscaleToFit_preserves_aspect_ratio_and_leaves_smaller_images_unchanged()
    {
        var wide = SolidImage(1200, 600, 120, 180, 240, 255);
        var scaledWide = PngHelper.DownscaleToFit(wide, 640);

        using (Assert.EnterMultipleScope())
        {
            Assert.That(scaledWide.Width, Is.EqualTo(640));
            Assert.That(scaledWide.Height, Is.EqualTo(320));
            Assert.That(scaledWide.RgbaPixels[0], Is.EqualTo(120));
            Assert.That(scaledWide.RgbaPixels[1], Is.EqualTo(180));
            Assert.That(scaledWide.RgbaPixels[2], Is.EqualTo(240));
            Assert.That(scaledWide.RgbaPixels[3], Is.EqualTo(255));
        }

        var small = SolidImage(320, 240, 10, 20, 30, 255);
        var unchanged = PngHelper.DownscaleToFit(small, 640);
        Assert.That(unchanged, Is.SameAs(small));
    }

    [Test]
    public void CropAndDownscaleFile_crops_downscales_and_writes_valid_png()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"subcore-png-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var inputPath = Path.Combine(tempDir, "input.png");
            var outputPath = Path.Combine(tempDir, "output.png");
            var source = SolidImage(1600, 900, 42, 84, 126, 255);
            PngHelper.EncodeFile(source, inputPath);

            var result = PngHelper.CropAndDownscaleFile(inputPath, outputPath, (100, 100, 1200, 600), 640);
            var decoded = PngHelper.DecodeFile(outputPath);

            using (Assert.EnterMultipleScope())
            {
                Assert.That(result, Is.EqualTo((640, 320, 1600, 900)));
                Assert.That(decoded.Width, Is.EqualTo(640));
                Assert.That(decoded.Height, Is.EqualTo(320));
            }
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public void Decode_throws_InvalidDataException_on_invalid_or_unsupported_pngs()
    {
        Assert.Throws<InvalidDataException>(() => PngHelper.Decode([1, 2, 3, 4]));

        var valid = PngHelper.Encode(SolidImage(2, 2, 1, 2, 3, 255));
        var corrupted = (byte[])valid.Clone();
        corrupted[^1] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => PngHelper.Decode(corrupted));

        var badFilter = BuildRawPng(1, 1, colorType: 6, [9], [[0, 0, 0, 0]]);
        Assert.Throws<InvalidDataException>(() => PngHelper.Decode(badFilter));
    }

    private static PngImage SolidImage(int width, int height, byte r, byte g, byte b, byte a)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = r;
            pixels[i + 1] = g;
            pixels[i + 2] = b;
            pixels[i + 3] = a;
        }

        return new PngImage(width, height, pixels);
    }

    private static byte Paeth(byte a, byte b, byte c)
    {
        var p = a + b - c;
        var pa = Math.Abs(p - a);
        var pb = Math.Abs(p - b);
        var pc = Math.Abs(p - c);
        if (pa <= pb && pa <= pc)
            return a;
        return pb <= pc ? b : c;
    }

    private static byte[] BuildRawPng(int width, int height, byte colorType, byte[] filters, byte[][] scanlines)
    {
        using var compressed = new MemoryStream();
        using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, leaveOpen: true))
        {
            for (var y = 0; y < height; y++)
            {
                zlib.WriteByte(filters[y]);
                zlib.Write(scanlines[y]);
            }
        }

        using var output = new MemoryStream();
        output.Write([137, 80, 78, 71, 13, 10, 26, 10]);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr[..4], width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.Slice(4, 4), height);
        ihdr[8] = 8;
        ihdr[9] = colorType;
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;

        WriteChunk(output, "IHDR"u8, ihdr);
        WriteChunk(output, "IDAT"u8, compressed.ToArray());
        WriteChunk(output, "IEND"u8, []);
        return output.ToArray();
    }

    private static void WriteChunk(Stream output, ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(len, data.Length);
        output.Write(len);
        output.Write(type);
        if (!data.IsEmpty)
            output.Write(data);

        var crc = 0xFFFFFFFFu;
        crc = Crc32(crc, type);
        crc = Crc32(crc, data);
        crc ^= 0xFFFFFFFFu;

        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        output.Write(crcBytes);
    }

    private static uint Crc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
        {
            crc ^= b;
            for (var k = 0; k < 8; k++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320u : crc >> 1;
        }

        return crc;
    }
}
