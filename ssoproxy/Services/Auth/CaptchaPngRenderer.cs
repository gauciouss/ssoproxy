using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace ssoproxy.Services.Auth;

/// <summary>
/// 零外部依賴的純 C# 點陣 PNG 圖形驗證碼繪製器（相容 Alpine Linux，無需系統字型或原生繪圖庫）。
/// </summary>
internal static class CaptchaPngRenderer
{
    internal const int ImageWidth = 140;
    internal const int ImageHeight = 46;
    private const int BytesPerPixel = 3;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private static readonly Dictionary<char, byte[]> Font5x7 = new()
    {
        ['2'] = [0b01110, 0b10001, 0b00001, 0b00110, 0b01000, 0b10000, 0b11111],
        ['3'] = [0b11110, 0b00001, 0b00001, 0b01110, 0b00001, 0b00001, 0b11110],
        ['4'] = [0b00010, 0b00110, 0b01010, 0b10010, 0b11111, 0b00010, 0b00010],
        ['5'] = [0b11111, 0b10000, 0b11110, 0b00001, 0b00001, 0b10001, 0b01110],
        ['6'] = [0b00110, 0b01000, 0b10000, 0b11110, 0b10001, 0b10001, 0b01110],
        ['7'] = [0b11111, 0b00001, 0b00010, 0b00100, 0b01000, 0b01000, 0b01000],
        ['8'] = [0b01110, 0b10001, 0b10001, 0b01110, 0b10001, 0b10001, 0b01110],
        ['9'] = [0b01110, 0b10001, 0b10001, 0b01111, 0b00001, 0b00010, 0b01100],
        ['A'] = [0b01110, 0b10001, 0b10001, 0b11111, 0b10001, 0b10001, 0b10001],
        ['B'] = [0b11110, 0b10001, 0b10001, 0b11110, 0b10001, 0b10001, 0b11110],
        ['C'] = [0b01110, 0b10001, 0b10000, 0b10000, 0b10000, 0b10001, 0b01110],
        ['D'] = [0b11100, 0b10010, 0b10001, 0b10001, 0b10001, 0b10010, 0b11100],
        ['E'] = [0b11111, 0b10000, 0b10000, 0b11110, 0b10000, 0b10000, 0b11111],
        ['F'] = [0b11111, 0b10000, 0b10000, 0b11110, 0b10000, 0b10000, 0b10000],
        ['G'] = [0b01110, 0b10001, 0b10000, 0b10111, 0b10001, 0b10001, 0b01111],
        ['H'] = [0b10001, 0b10001, 0b10001, 0b11111, 0b10001, 0b10001, 0b10001],
        ['J'] = [0b00111, 0b00010, 0b00010, 0b00010, 0b10010, 0b10010, 0b01100],
        ['K'] = [0b10001, 0b10010, 0b10100, 0b11000, 0b10100, 0b10010, 0b10001],
        ['L'] = [0b10000, 0b10000, 0b10000, 0b10000, 0b10000, 0b10000, 0b11111],
        ['M'] = [0b10001, 0b11011, 0b10101, 0b10101, 0b10001, 0b10001, 0b10001],
        ['N'] = [0b10001, 0b11001, 0b10101, 0b10011, 0b10001, 0b10001, 0b10001],
        ['P'] = [0b11110, 0b10001, 0b10001, 0b11110, 0b10000, 0b10000, 0b10000],
        ['Q'] = [0b01110, 0b10001, 0b10001, 0b10001, 0b10101, 0b10010, 0b01101],
        ['R'] = [0b11110, 0b10001, 0b10001, 0b11110, 0b10100, 0b10010, 0b10001],
        ['S'] = [0b01111, 0b10000, 0b10000, 0b01110, 0b00001, 0b00001, 0b11110],
        ['T'] = [0b11111, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100],
        ['U'] = [0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b01110],
        ['V'] = [0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b01010, 0b00100],
        ['W'] = [0b10001, 0b10001, 0b10001, 0b10101, 0b10101, 0b11011, 0b10001],
        ['X'] = [0b10001, 0b10001, 0b01010, 0b00100, 0b01010, 0b10001, 0b10001],
        ['Y'] = [0b10001, 0b10001, 0b01010, 0b00100, 0b00100, 0b00100, 0b00100],
        ['Z'] = [0b11111, 0b00001, 0b00010, 0b00100, 0b01000, 0b10000, 0b11111]
    };

    /// <summary>
    /// 將指定驗證碼文字繪製成 24-bit RGB PNG 位元組陣列。
    /// </summary>
    public static byte[] Render(string code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            throw new ArgumentException("Captcha code cannot be empty.", nameof(code));
        }

        var pixels = new byte[ImageWidth * ImageHeight * BytesPerPixel];
        FillBackground(pixels);
        DrawInterferenceLines(pixels);
        DrawCodeCharacters(pixels, code);

        var warped = ApplyWaveDistortion(pixels);
        DrawNoiseDots(warped);

        return EncodePng(warped, ImageWidth, ImageHeight);
    }

    private static void FillBackground(byte[] pixels)
    {
        for (var y = 0; y < ImageHeight; y++)
        {
            for (var x = 0; x < ImageWidth; x++)
            {
                var jitter = RandomNumberGenerator.GetInt32(-4, 5);
                var r = ClampByte(0xF3 + jitter);
                var g = ClampByte(0xF6 + jitter);
                var b = ClampByte(0xFA + jitter);
                SetPixel(pixels, x, y, r, g, b);
            }
        }
    }

    private static void DrawInterferenceLines(byte[] pixels)
    {
        var lineCount = RandomNumberGenerator.GetInt32(4, 6);
        for (var i = 0; i < lineCount; i++)
        {
            var r = (byte)RandomNumberGenerator.GetInt32(130, 201);
            var g = (byte)RandomNumberGenerator.GetInt32(130, 201);
            var b = (byte)RandomNumberGenerator.GetInt32(130, 201);

            var x0 = RandomNumberGenerator.GetInt32(0, ImageWidth / 3);
            var y0 = RandomNumberGenerator.GetInt32(2, ImageHeight - 2);
            var x1 = RandomNumberGenerator.GetInt32(ImageWidth / 3, (ImageWidth * 2) / 3);
            var y1 = RandomNumberGenerator.GetInt32(2, ImageHeight - 2);
            var x2 = RandomNumberGenerator.GetInt32((ImageWidth * 2) / 3, ImageWidth);
            var y2 = RandomNumberGenerator.GetInt32(2, ImageHeight - 2);

            const int steps = 80;
            for (var s = 0; s <= steps; s++)
            {
                var t = s / (double)steps;
                var inv = 1.0 - t;
                var px = (int)Math.Round(inv * inv * x0 + 2 * inv * t * x1 + t * t * x2);
                var py = (int)Math.Round(inv * inv * y0 + 2 * inv * t * y1 + t * t * y2);
                SetPixelSafe(pixels, px, py, r, g, b);
            }
        }
    }

    private static void DrawCodeCharacters(byte[] pixels, string code)
    {
        var length = code.Length;
        var horizontalPadding = 10;
        var availableWidth = ImageWidth - horizontalPadding * 2;
        var cellWidth = availableWidth / (double)length;

        for (var index = 0; index < length; index++)
        {
            var ch = char.ToUpperInvariant(code[index]);
            if (!Font5x7.TryGetValue(ch, out var glyph))
            {
                continue;
            }

            var r = (byte)RandomNumberGenerator.GetInt32(15, 96);
            var g = (byte)RandomNumberGenerator.GetInt32(15, 96);
            var b = (byte)RandomNumberGenerator.GetInt32(15, 96);

            var scale = 3.4 + RandomNumberGenerator.GetInt32(0, 61) / 100.0;
            if (length > 5)
            {
                scale = Math.Max(2.5, scale * (5.0 / length));
            }

            var angleDegrees = RandomNumberGenerator.GetInt32(-16, 17);
            var angleRad = angleDegrees * Math.PI / 180.0;
            var cos = Math.Cos(angleRad);
            var sin = Math.Sin(angleRad);

            var centerX = horizontalPadding + (index + 0.5) * cellWidth + RandomNumberGenerator.GetInt32(-2, 3);
            var centerY = ImageHeight / 2.0 + RandomNumberGenerator.GetInt32(-3, 4);

            var halfW = 5 * scale / 2.0;
            var halfH = 7 * scale / 2.0;
            var bound = (int)Math.Ceiling(Math.Sqrt(halfW * halfW + halfH * halfH)) + 2;

            var minX = Math.Max(0, (int)Math.Floor(centerX - bound));
            var maxX = Math.Min(ImageWidth - 1, (int)Math.Ceiling(centerX + bound));
            var minY = Math.Max(0, (int)Math.Floor(centerY - bound));
            var maxY = Math.Min(ImageHeight - 1, (int)Math.Ceiling(centerY + bound));

            for (var py = minY; py <= maxY; py++)
            {
                for (var px = minX; px <= maxX; px++)
                {
                    var dx = px - centerX;
                    var dy = py - centerY;

                    // 反向旋轉映射回原始字形座標
                    var srcX = (dx * cos + dy * sin) / scale + 2.5;
                    var srcY = (-dx * sin + dy * cos) / scale + 3.5;

                    if (IsGlyphPixelHit(glyph, srcX, srcY))
                    {
                        SetPixelSafe(pixels, px, py, r, g, b);
                        SetPixelSafe(pixels, px + 1, py, r, g, b);
                    }
                }
            }
        }
    }

    private static bool IsGlyphPixelHit(byte[] glyph, double srcX, double srcY)
    {
        var gx = (int)Math.Floor(srcX);
        var gy = (int)Math.Floor(srcY);

        if (gx < 0 || gx >= 5 || gy < 0 || gy >= 7)
        {
            return false;
        }

        var bitMask = 1 << (4 - gx);
        return (glyph[gy] & bitMask) != 0;
    }

    private static byte[] ApplyWaveDistortion(byte[] source)
    {
        var result = new byte[source.Length];
        var ampX = 1.2 + RandomNumberGenerator.GetInt32(0, 61) / 100.0;
        var ampY = 1.2 + RandomNumberGenerator.GetInt32(0, 61) / 100.0;
        var phaseX = RandomNumberGenerator.GetInt32(0, 628) / 100.0;
        var phaseY = RandomNumberGenerator.GetInt32(0, 628) / 100.0;

        for (var y = 0; y < ImageHeight; y++)
        {
            for (var x = 0; x < ImageWidth; x++)
            {
                var srcX = (int)Math.Round(x + ampX * Math.Sin(y * 0.16 + phaseX));
                var srcY = (int)Math.Round(y + ampY * Math.Sin(x * 0.10 + phaseY));

                srcX = Math.Clamp(srcX, 0, ImageWidth - 1);
                srcY = Math.Clamp(srcY, 0, ImageHeight - 1);

                var srcOffset = (srcY * ImageWidth + srcX) * BytesPerPixel;
                var dstOffset = (y * ImageWidth + x) * BytesPerPixel;

                result[dstOffset] = source[srcOffset];
                result[dstOffset + 1] = source[srcOffset + 1];
                result[dstOffset + 2] = source[srcOffset + 2];
            }
        }

        return result;
    }

    private static void DrawNoiseDots(byte[] pixels)
    {
        var dotCount = RandomNumberGenerator.GetInt32(65, 85);
        for (var i = 0; i < dotCount; i++)
        {
            var x = RandomNumberGenerator.GetInt32(0, ImageWidth);
            var y = RandomNumberGenerator.GetInt32(0, ImageHeight);
            var r = (byte)RandomNumberGenerator.GetInt32(145, 216);
            var g = (byte)RandomNumberGenerator.GetInt32(145, 216);
            var b = (byte)RandomNumberGenerator.GetInt32(145, 216);

            SetPixelSafe(pixels, x, y, r, g, b);
            if (i % 3 == 0)
            {
                SetPixelSafe(pixels, x + 1, y, r, g, b);
            }
        }
    }

    private static byte[] EncodePng(byte[] rgbPixels, int width, int height)
    {
        using var output = new MemoryStream();
        output.Write(PngSignature);

        Span<byte> ihdrData = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdrData[..4], (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdrData[4..8], (uint)height);
        ihdrData[8] = 8; // Bit depth
        ihdrData[9] = 2; // Color type: Truecolor RGB
        ihdrData[10] = 0; // Compression method
        ihdrData[11] = 0; // Filter method
        ihdrData[12] = 0; // Interlace method
        WriteChunk(output, "IHDR", ihdrData);

        byte[] compressedIdat;
        using (var compressedStream = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressedStream, CompressionLevel.Fastest, leaveOpen: true))
            {
                var rowStride = width * BytesPerPixel;
                var scanline = new byte[1 + rowStride];
                for (var y = 0; y < height; y++)
                {
                    scanline[0] = 0; // Filter type: None
                    Buffer.BlockCopy(rgbPixels, y * rowStride, scanline, 1, rowStride);
                    zlib.Write(scanline, 0, scanline.Length);
                }
            }

            compressedIdat = compressedStream.ToArray();
        }

        WriteChunk(output, "IDAT", compressedIdat);
        WriteChunk(output, "IEND", ReadOnlySpan<byte>.Empty);

        return output.ToArray();
    }

    private static void WriteChunk(Stream stream, string chunkType, ReadOnlySpan<byte> data)
    {
        Span<byte> lengthBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lengthBytes, (uint)data.Length);
        stream.Write(lengthBytes);

        var typeBytes = Encoding.ASCII.GetBytes(chunkType);
        stream.Write(typeBytes);

        if (!data.IsEmpty)
        {
            stream.Write(data);
        }

        var crc = ComputeCrc32(typeBytes, data);
        Span<byte> crcBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(crcBytes, crc);
        stream.Write(crcBytes);
    }

    private static uint ComputeCrc32(ReadOnlySpan<byte> typeBytes, ReadOnlySpan<byte> data)
    {
        var crc = 0xFFFFFFFFu;
        foreach (var b in typeBytes)
        {
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        foreach (var b in data)
        {
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        }

        return crc ^ 0xFFFFFFFFu;
    }

    private static uint[] BuildCrc32Table()
    {
        var table = new uint[256];
        for (uint n = 0; n < 256; n++)
        {
            var c = n;
            for (var k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            }

            table[n] = c;
        }

        return table;
    }

    private static void SetPixel(byte[] pixels, int x, int y, byte r, byte g, byte b)
    {
        var offset = (y * ImageWidth + x) * BytesPerPixel;
        pixels[offset] = r;
        pixels[offset + 1] = g;
        pixels[offset + 2] = b;
    }

    private static void SetPixelSafe(byte[] pixels, int x, int y, byte r, byte g, byte b)
    {
        if (x < 0 || x >= ImageWidth || y < 0 || y >= ImageHeight)
        {
            return;
        }

        SetPixel(pixels, x, y, r, g, b);
    }

    private static byte ClampByte(int value)
    {
        return (byte)Math.Clamp(value, 0, 255);
    }
}
