using System.Buffers.Binary;
using System.Text;
using captchaservice.Services;
using Xunit;

namespace captchaservice.Tests;

public sealed class CaptchaImageRendererTests
{
    private static readonly byte[] PngSignature = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];

    [Theory]
    [InlineData("7K9P")]
    [InlineData("12-5=?")]
    [InlineData("9+14=?")]
    [InlineData("ABCDEFGH")]
    public void TC07_Render_ProducesValidPngWithExpectedDimensionsAndChunks(string displayText)
    {
        var renderer = new CaptchaImageRenderer();

        var pngBytes = renderer.Render(displayText);

        Assert.NotNull(pngBytes);
        Assert.True(pngBytes.Length > 100);
        Assert.Equal(PngSignature, pngBytes[..8]);

        var offset = 8;
        var foundIhdr = false;
        var foundIdat = false;
        var foundIend = false;

        while (offset + 12 <= pngBytes.Length)
        {
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(pngBytes.AsSpan(offset, 4));
            var chunkType = Encoding.ASCII.GetString(pngBytes, offset + 4, 4);
            var dataSpan = pngBytes.AsSpan(offset + 8, length);

            if (chunkType == "IHDR")
            {
                foundIhdr = true;
                Assert.Equal((uint)CaptchaImageRenderer.ImageWidth, BinaryPrimitives.ReadUInt32BigEndian(dataSpan[..4]));
                Assert.Equal((uint)CaptchaImageRenderer.ImageHeight, BinaryPrimitives.ReadUInt32BigEndian(dataSpan[4..8]));
            }
            else if (chunkType == "IDAT")
            {
                foundIdat = true;
            }
            else if (chunkType == "IEND")
            {
                foundIend = true;
            }

            offset += 12 + length;
        }

        Assert.True(foundIhdr);
        Assert.True(foundIdat);
        Assert.True(foundIend);
    }
}
