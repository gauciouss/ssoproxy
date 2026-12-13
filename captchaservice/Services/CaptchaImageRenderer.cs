using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using captchaservice.Core;
using gd.Core;
using gd.Util;

namespace captchaservice.Services;

/// <summary>
/// 升級版純 C# 零外部依賴 PNG 圖形驗證碼繪製引擎（完全相容 Alpine Linux 與離線／氣隙環境）。
/// 支援英數與算術符號高清晰字形、每字元隨機旋轉／錯切／抖動、正弦波紋扭曲、貝茲干擾曲線與噪點。
/// </summary>
public sealed class CaptchaImageRenderer : ICaptchaImageRenderer
{
    public const int ImageWidth = 160;
    public const int ImageHeight = 52;
    private const int BytesPerPixel = 3;
    private const int GlyphWidth = 7;
    private const int GlyphHeight = 9;

    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private static readonly (byte R, byte G, byte B)[] InkPalette =
    [
        (24, 54, 118),
        (134, 32, 62),
        (24, 96, 68),
        (88, 38, 122),
        (36, 76, 102),
        (142, 68, 24)
    ];

    // 7x9 高清晰點陣字形（含 0-9、A-Z 與算術運算符號 + - = ?）
    private static readonly Dictionary<char, byte[]> Font7x9 = new()
    {
        ['0'] = [0b0111110, 0b1100011, 0b1100111, 0b1101011, 0b1110011, 0b1100011, 0b1100011, 0b1100011, 0b0111110],
        ['1'] = [0b0011000, 0b0111000, 0b1111000, 0b0011000, 0b0011000, 0b0011000, 0b0011000, 0b0011000, 0b1111110],
        ['2'] = [0b0111110, 0b1100011, 0b0000011, 0b0000110, 0b0011100, 0b0110000, 0b1100000, 0b1100011, 0b1111111],
        ['3'] = [0b0111110, 0b1100011, 0b0000011, 0b0011110, 0b0000011, 0b0000011, 0b0000011, 0b1100011, 0b0111110],
        ['4'] = [0b0000110, 0b0001110, 0b0011110, 0b0110110, 0b1100110, 0b1111111, 0b0000110, 0b0000110, 0b0000110],
        ['5'] = [0b1111111, 0b1100000, 0b1100000, 0b1111110, 0b0000011, 0b0000011, 0b0000011, 0b1100011, 0b0111110],
        ['6'] = [0b0011110, 0b0110000, 0b1100000, 0b1111110, 0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b0111110],
        ['7'] = [0b1111111, 0b1100011, 0b0000110, 0b0001100, 0b0011000, 0b0011000, 0b0011000, 0b0011000, 0b0011000],
        ['8'] = [0b0111110, 0b1100011, 0b1100011, 0b0111110, 0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b0111110],
        ['9'] = [0b0111110, 0b1100011, 0b1100011, 0b1100011, 0b0111111, 0b0000011, 0b0000110, 0b0001100, 0b0111000],
        ['A'] = [0b0011100, 0b0110110, 0b1100011, 0b1100011, 0b1111111, 0b1100011, 0b1100011, 0b1100011, 0b1100011],
        ['B'] = [0b1111110, 0b1100011, 0b1100011, 0b1111110, 0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b1111110],
        ['C'] = [0b0111110, 0b1100011, 0b1100000, 0b1100000, 0b1100000, 0b1100000, 0b1100000, 0b1100011, 0b0111110],
        ['D'] = [0b1111100, 0b1100110, 0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b1100110, 0b1111100],
        ['E'] = [0b1111111, 0b1100000, 0b1100000, 0b1111110, 0b1100000, 0b1100000, 0b1100000, 0b1100000, 0b1111111],
        ['F'] = [0b1111111, 0b1100000, 0b1100000, 0b1111110, 0b1100000, 0b1100000, 0b1100000, 0b1100000, 0b1100000],
        ['G'] = [0b0111110, 0b1100011, 0b1100000, 0b1100000, 0b1101111, 0b1100011, 0b1100011, 0b1100011, 0b0111111],
        ['H'] = [0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b1111111, 0b1100011, 0b1100011, 0b1100011, 0b1100011],
        ['J'] = [0b0011111, 0b0000110, 0b0000110, 0b0000110, 0b0000110, 0b0000110, 0b1100110, 0b1100110, 0b0111100],
        ['K'] = [0b1100011, 0b1100110, 0b1101100, 0b1111000, 0b1111000, 0b1101100, 0b1100110, 0b1100011, 0b1100011],
        ['L'] = [0b1100000, 0b1100000, 0b1100000, 0b1100000, 0b1100000, 0b1100000, 0b1100000, 0b1100000, 0b1111111],
        ['M'] = [0b1100011, 0b1110111, 0b1111111, 0b1101011, 0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b1100011],
        ['N'] = [0b1100011, 0b1110011, 0b1111011, 0b1101111, 0b1100111, 0b1100011, 0b1100011, 0b1100011, 0b1100011],
        ['P'] = [0b1111110, 0b1100011, 0b1100011, 0b1100011, 0b1111110, 0b1100000, 0b1100000, 0b1100000, 0b1100000],
        ['Q'] = [0b0111110, 0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b1101011, 0b1100110, 0b0111101, 0b0000011],
        ['R'] = [0b1111110, 0b1100011, 0b1100011, 0b1100011, 0b1111110, 0b1101100, 0b1100110, 0b1100011, 0b1100011],
        ['S'] = [0b0111110, 0b1100011, 0b1100000, 0b0111000, 0b0001110, 0b0000011, 0b0000011, 0b1100011, 0b0111110],
        ['T'] = [0b1111111, 0b0011000, 0b0011000, 0b0011000, 0b0011000, 0b0011000, 0b0011000, 0b0011000, 0b0011000],
        ['U'] = [0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b0111110],
        ['V'] = [0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b0110110, 0b0110110, 0b0011100, 0b0001000],
        ['W'] = [0b1100011, 0b1100011, 0b1100011, 0b1100011, 0b1101011, 0b1101011, 0b1111111, 0b1110111, 0b1100011],
        ['X'] = [0b1100011, 0b1100011, 0b0110110, 0b0011100, 0b0011100, 0b0110110, 0b1100011, 0b1100011, 0b1100011],
        ['Y'] = [0b1100011, 0b1100011, 0b0110110, 0b0011100, 0b0011000, 0b0011000, 0b0011000, 0b0011000, 0b0011000],
        ['Z'] = [0b1111111, 0b0000011, 0b0000110, 0b0001100, 0b0011000, 0b0110000, 0b1100000, 0b1100000, 0b1111111],
        ['+'] = [0b0000000, 0b0001000, 0b0001000, 0b0001000, 0b1111111, 0b0001000, 0b0001000, 0b0001000, 0b0000000],
        ['-'] = [0b0000000, 0b0000000, 0b0000000, 0b0000000, 0b1111111, 0b0000000, 0b0000000, 0b0000000, 0b0000000],
        ['='] = [0b0000000, 0b0000000, 0b0000000, 0b1111111, 0b0000000, 0b1111111, 0b0000000, 0b0000000, 0b0000000],
        ['?'] = [0b0111110, 0b1100011, 0b0000011, 0b0000110, 0b0001100, 0b0001100, 0b0000000, 0b0001100, 0b0001100],
        [' '] = [0, 0, 0, 0, 0, 0, 0, 0, 0]
    };

    public byte[] Render(string displayText)
    {
        if (StringUtil.IsNullOrWhiteSpace(displayText))
        {
            throw new GDException(CaptchaExCode.RenderFailed, "Captcha display text cannot be empty.");
        }

        try
        {
            var pixels = new byte[ImageWidth * ImageHeight * BytesPerPixel];
            FillGradientBackground(pixels);

            // 背景淺色空心干擾圓環
            var circleCount = RandomNumberGenerator.GetInt32(3, 6);
            for (var i = 0; i < circleCount; i++)
            {
                var cx = RandomNumberGenerator.GetInt32(8, ImageWidth - 8);
                var cy = RandomNumberGenerator.GetInt32(6, ImageHeight - 6);
                var radius = RandomNumberGenerator.GetInt32(6, 15);
                var r = (byte)RandomNumberGenerator.GetInt32(185, 224);
                var g = (byte)RandomNumberGenerator.GetInt32(185, 224);
                var b = (byte)RandomNumberGenerator.GetInt32(195, 232);
                DrawCircleOutline(pixels, cx, cy, radius, r, g, b, 0.55f);
            }

            // 先繪製文字圖層至暫存 RGBA 緩衝區，再進行全圖輕微正弦波紋扭曲疊合
            var textLayer = new byte[ImageWidth * ImageHeight * 4];
            RenderCharactersToLayer(textLayer, displayText.Trim().ToUpperInvariant());
            CompositeWithWaveWarp(pixels, textLayer);

            // 前景貝茲干擾曲線（3～5 條）
            var curveCount = RandomNumberGenerator.GetInt32(3, 6);
            for (var i = 0; i < curveCount; i++)
            {
                var x0 = RandomNumberGenerator.GetInt32(0, 28);
                var y0 = RandomNumberGenerator.GetInt32(4, ImageHeight - 4);
                var cx = RandomNumberGenerator.GetInt32(ImageWidth / 4, ImageWidth * 3 / 4);
                var cy = RandomNumberGenerator.GetInt32(0, ImageHeight);
                var x1 = RandomNumberGenerator.GetInt32(ImageWidth - 28, ImageWidth);
                var y1 = RandomNumberGenerator.GetInt32(4, ImageHeight - 4);

                var r = (byte)RandomNumberGenerator.GetInt32(115, 185);
                var g = (byte)RandomNumberGenerator.GetInt32(115, 185);
                var b = (byte)RandomNumberGenerator.GetInt32(125, 195);
                DrawQuadraticBezier(pixels, x0, y0, cx, cy, x1, y1, r, g, b, 0.65f);
            }

            // 細微隨機噪點
            var noiseCount = RandomNumberGenerator.GetInt32(110, 160);
            for (var i = 0; i < noiseCount; i++)
            {
                var x = RandomNumberGenerator.GetInt32(0, ImageWidth);
                var y = RandomNumberGenerator.GetInt32(0, ImageHeight);
                var r = (byte)RandomNumberGenerator.GetInt32(145, 215);
                var g = (byte)RandomNumberGenerator.GetInt32(145, 215);
                var b = (byte)RandomNumberGenerator.GetInt32(150, 220);
                BlendPixel(pixels, x, y, r, g, b, 0.7f);
            }

            return EncodePng(pixels, ImageWidth, ImageHeight);
        }
        catch (GDException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new GDException(CaptchaExCode.RenderFailed, ex);
        }
    }

    private static void FillGradientBackground(byte[] pixels)
    {
        var r0 = RandomNumberGenerator.GetInt32(238, 250);
        var g0 = RandomNumberGenerator.GetInt32(240, 252);
        var b0 = RandomNumberGenerator.GetInt32(244, 255);
        var r1 = RandomNumberGenerator.GetInt32(230, 246);
        var g1 = RandomNumberGenerator.GetInt32(234, 248);
        var b1 = RandomNumberGenerator.GetInt32(240, 254);

        for (var y = 0; y < ImageHeight; y++)
        {
            var ty = y / (float)(ImageHeight - 1);
            for (var x = 0; x < ImageWidth; x++)
            {
                var tx = x / (float)(ImageWidth - 1);
                var t = (tx * 0.65f) + (ty * 0.35f);
                var offset = (y * ImageWidth + x) * BytesPerPixel;
                pixels[offset] = (byte)(r0 + (r1 - r0) * t);
                pixels[offset + 1] = (byte)(g0 + (g1 - g0) * t);
                pixels[offset + 2] = (byte)(b0 + (b1 - b0) * t);
            }
        }
    }

    private static void RenderCharactersToLayer(byte[] layer, string text)
    {
        const int horizontalMargin = 10;
        var usableWidth = ImageWidth - (horizontalMargin * 2);
        var charSlotWidth = usableWidth / (float)Math.Max(1, text.Length);

        var scale = Math.Clamp(charSlotWidth / (GlyphWidth + 2.2f), 1.75f, 3.0f);
        var dotRadius = Math.Max(0.85f, scale * 0.52f);

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (!Font7x9.TryGetValue(ch, out var bitmap))
            {
                continue;
            }

            var (inkR, inkG, inkB) = InkPalette[RandomNumberGenerator.GetInt32(InkPalette.Length)];
            var centerX = horizontalMargin + (i + 0.5f) * charSlotWidth;
            var centerY = (ImageHeight / 2.0f) + (RandomFloat(-1f, 1f) * 3.8f);
            var angleRad = RandomFloat(-14f, 14f) * (MathF.PI / 180f);
            var shearX = RandomFloat(-0.14f, 0.14f);

            var cos = MathF.Cos(angleRad);
            var sin = MathF.Sin(angleRad);

            var halfW = (GlyphWidth - 1) / 2.0f;
            var halfH = (GlyphHeight - 1) / 2.0f;

            for (var row = 0; row < GlyphHeight; row++)
            {
                var rowMask = bitmap[row];
                for (var col = 0; col < GlyphWidth; col++)
                {
                    if ((rowMask & (1 << (GlyphWidth - 1 - col))) == 0)
                    {
                        continue;
                    }

                    var localX = (col - halfW) * scale;
                    var localY = (row - halfH) * scale;

                    // 錯切 + 旋轉變換
                    var shearedX = localX + (localY * shearX);
                    var rotX = (shearedX * cos) - (localY * sin);
                    var rotY = (shearedX * sin) + (localY * cos);

                    DrawAntiAliasedDot(layer, centerX + rotX, centerY + rotY, dotRadius, inkR, inkG, inkB);
                }
            }
        }
    }

    private static void DrawAntiAliasedDot(
        byte[] layer,
        float cx,
        float cy,
        float radius,
        byte r,
        byte g,
        byte b)
    {
        var minX = Math.Max(0, (int)MathF.Floor(cx - radius - 1f));
        var maxX = Math.Min(ImageWidth - 1, (int)MathF.Ceiling(cx + radius + 1f));
        var minY = Math.Max(0, (int)MathF.Floor(cy - radius - 1f));
        var maxY = Math.Min(ImageHeight - 1, (int)MathF.Ceiling(cy + radius + 1f));

        for (var y = minY; y <= maxY; y++)
        {
            var dy = y - cy;
            for (var x = minX; x <= maxX; x++)
            {
                var dx = x - cx;
                var dist = MathF.Sqrt((dx * dx) + (dy * dy));
                if (dist > radius + 0.75f)
                {
                    continue;
                }

                var alpha = dist <= radius - 0.35f
                    ? 1.0f
                    : Math.Clamp((radius + 0.75f - dist) / 1.1f, 0f, 1f);

                var idx = (y * ImageWidth + x) * 4;
                var newAlpha = (byte)Math.Clamp((int)(alpha * 255f), 0, 255);
                if (newAlpha > layer[idx + 3])
                {
                    layer[idx] = r;
                    layer[idx + 1] = g;
                    layer[idx + 2] = b;
                    layer[idx + 3] = newAlpha;
                }
            }
        }
    }

    private static void CompositeWithWaveWarp(byte[] pixels, byte[] textLayer)
    {
        var amplitudeY = RandomFloat(1.1f, 2.1f);
        var freqY = RandomFloat(0.055f, 0.085f);
        var phaseY = RandomFloat(0f, MathF.Tau);

        var amplitudeX = RandomFloat(0.6f, 1.3f);
        var freqX = RandomFloat(0.09f, 0.14f);
        var phaseX = RandomFloat(0f, MathF.Tau);

        for (var y = 0; y < ImageHeight; y++)
        {
            var shiftX = MathF.Sin((y * freqX) + phaseX) * amplitudeX;
            for (var x = 0; x < ImageWidth; x++)
            {
                var shiftY = MathF.Sin((x * freqY) + phaseY) * amplitudeY;
                var srcX = (int)MathF.Round(x + shiftX);
                var srcY = (int)MathF.Round(y + shiftY);

                if (srcX < 0 || srcX >= ImageWidth || srcY < 0 || srcY >= ImageHeight)
                {
                    continue;
                }

                var srcIdx = (srcY * ImageWidth + srcX) * 4;
                var alphaByte = textLayer[srcIdx + 3];
                if (alphaByte == 0)
                {
                    continue;
                }

                BlendPixel(
                    pixels,
                    x,
                    y,
                    textLayer[srcIdx],
                    textLayer[srcIdx + 1],
                    textLayer[srcIdx + 2],
                    alphaByte / 255f);
            }
        }
    }

    private static void DrawQuadraticBezier(
        byte[] pixels,
        float x0,
        float y0,
        float cx,
        float cy,
        float x1,
        float y1,
        byte r,
        byte g,
        byte b,
        float alpha)
    {
        const int steps = 140;
        for (var i = 0; i <= steps; i++)
        {
            var t = i / (float)steps;
            var inv = 1f - t;
            var px = (inv * inv * x0) + (2f * inv * t * cx) + (t * t * x1);
            var py = (inv * inv * y0) + (2f * inv * t * cy) + (t * t * y1);
            var ix = (int)MathF.Round(px);
            var iy = (int)MathF.Round(py);
            BlendPixel(pixels, ix, iy, r, g, b, alpha);
        }
    }

    private static void DrawCircleOutline(
        byte[] pixels,
        int cx,
        int cy,
        int radius,
        byte r,
        byte g,
        byte b,
        float alpha)
    {
        const int steps = 64;
        for (var i = 0; i < steps; i++)
        {
            var angle = (i / (float)steps) * MathF.Tau;
            var x = (int)MathF.Round(cx + MathF.Cos(angle) * radius);
            var y = (int)MathF.Round(cy + MathF.Sin(angle) * radius);
            BlendPixel(pixels, x, y, r, g, b, alpha);
        }
    }

    private static void BlendPixel(byte[] pixels, int x, int y, byte r, byte g, byte b, float alpha)
    {
        if (x < 0 || x >= ImageWidth || y < 0 || y >= ImageHeight)
        {
            return;
        }

        var offset = (y * ImageWidth + x) * BytesPerPixel;
        var inv = 1f - alpha;
        pixels[offset] = (byte)Math.Clamp((int)(pixels[offset] * inv + r * alpha), 0, 255);
        pixels[offset + 1] = (byte)Math.Clamp((int)(pixels[offset + 1] * inv + g * alpha), 0, 255);
        pixels[offset + 2] = (byte)Math.Clamp((int)(pixels[offset + 2] * inv + b * alpha), 0, 255);
    }

    private static float RandomFloat(float minInclusive, float maxExclusive)
    {
        var unit = RandomNumberGenerator.GetInt32(0, 10_000) / 10_000f;
        return minInclusive + ((maxExclusive - minInclusive) * unit);
    }

    private static byte[] EncodePng(byte[] rgbPixels, int width, int height)
    {
        var stride = width * BytesPerPixel;
        var rawScanlines = new byte[(stride + 1) * height];

        for (var y = 0; y < height; y++)
        {
            var dstOffset = y * (stride + 1);
            rawScanlines[dstOffset] = 0; // PNG Filter type 0 (None)
            Buffer.BlockCopy(rgbPixels, y * stride, rawScanlines, dstOffset + 1, stride);
        }

        byte[] compressedData;
        using (var compressedStream = new MemoryStream())
        {
            using (var zlib = new ZLibStream(compressedStream, CompressionLevel.Fastest, leaveOpen: true))
            {
                zlib.Write(rawScanlines, 0, rawScanlines.Length);
            }

            compressedData = compressedStream.ToArray();
        }

        using var pngStream = new MemoryStream();
        pngStream.Write(PngSignature, 0, PngSignature.Length);

        Span<byte> ihdr = stackalloc byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[0..4], (uint)width);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr[4..8], (uint)height);
        ihdr[8] = 8; // Bit depth
        ihdr[9] = 2; // Color type: Truecolor RGB
        ihdr[10] = 0;
        ihdr[11] = 0;
        ihdr[12] = 0;
        WriteChunk(pngStream, "IHDR", ihdr);
        WriteChunk(pngStream, "IDAT", compressedData);
        WriteChunk(pngStream, "IEND", ReadOnlySpan<byte>.Empty);

        return pngStream.ToArray();
    }

    private static void WriteChunk(Stream stream, string chunkType, ReadOnlySpan<byte> data)
    {
        Span<byte> lengthBytes = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(lengthBytes, (uint)data.Length);
        stream.Write(lengthBytes);

        var typeBytes = Encoding.ASCII.GetBytes(chunkType);
        stream.Write(typeBytes, 0, 4);
        stream.Write(data);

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
}
