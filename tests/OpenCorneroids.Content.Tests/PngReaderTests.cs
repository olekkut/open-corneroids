using OpenCorneroids.Content.Imaging;
using OpenCorneroids.Content.Tests.Support;

namespace OpenCorneroids.Content.Tests;

public class PngReaderTests
{
    [Fact]
    public void Decodes_what_was_encoded()
    {
        var png = TestPng.Encode(7, 5, (x, y) => ((byte)(x * 30), (byte)(y * 40), (byte)(x + y), (byte)(x * y * 9)));

        var image = PngReader.Read(png);

        Assert.Equal((7, 5), (image.Width, image.Height));
        for (int y = 0; y < 5; y++)
        for (int x = 0; x < 7; x++)
        {
            int i = (y * 7 + x) * 4;
            Assert.Equal(((byte)(x * 30), (byte)(y * 40), (byte)(x + y), (byte)(x * y * 9)),
                (image.Pixels[i], image.Pixels[i + 1], image.Pixels[i + 2], image.Pixels[i + 3]));
        }
        Assert.Equal((7, 5), PngReader.ReadSize(new MemoryStream(png)));
    }

    [Fact]
    public void Refuses_files_that_are_not_PNGs() =>
        Assert.Throws<InvalidDataException>(() => PngReader.Read("GIF89a not a png"u8.ToArray()));

    [Fact]
    public void MalformedChunkLengthOverflow_AndShortIhdr_ThrowInvalidDataException()
    {
        // 1. Chunk length = int.MaxValue - 10 (0x7FFFFFF5): pos + 12 + length overflows signed Int32
        byte[] overflowChunk =
        [
            137, 80, 78, 71, 13, 10, 26, 10,
            0x7F, 0xFF, 0xFF, 0xF5,
            (byte)'I', (byte)'H', (byte)'D', (byte)'R',
            0, 0, 0, 0
        ];
        Assert.Throws<InvalidDataException>(() => PngReader.Read(overflowChunk));

        // 2. Short IHDR chunk with declared length 4 (< 13 required bytes)
        byte[] shortIhdr =
        [
            137, 80, 78, 71, 13, 10, 26, 10,
            0, 0, 0, 4,
            (byte)'I', (byte)'H', (byte)'D', (byte)'R',
            0, 0, 0, 1,
            0, 0, 0, 0
        ];
        Assert.Throws<InvalidDataException>(() => PngReader.Read(shortIhdr));
        Assert.Throws<InvalidDataException>(() => PngReader.ReadSize(new MemoryStream(shortIhdr)));
    }
}
