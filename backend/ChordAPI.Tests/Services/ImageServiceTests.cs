using System.Buffers.Binary;
using ChordAPI.Services;
using Microsoft.Extensions.Logging;
using Moq;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.PixelFormats;
using Xunit;

namespace ChordAPI.Tests.Services;

public class ImageServiceTests
{
    private readonly ImageService _service = new(new Mock<ILogger<ImageService>>().Object);

    [Fact]
    public async Task ProcessAvatarAsync_ReturnsSquareWebp()
    {
        using var stream = new MemoryStream();
        using (var image = new Image<Rgba32>(640, 480))
        {
            await image.SaveAsPngAsync(stream);
        }
        stream.Position = 0;

        var info = Image.Identify(await _service.ProcessAvatarAsync(stream));

        Assert.Equal((256, 256), (info.Width, info.Height));
        Assert.IsType<WebpFormat>(info.Metadata.DecodedImageFormat);
    }

    [Fact]
    public async Task ProcessAvatarAsync_KeepsAnimation()
    {
        using var stream = new MemoryStream();
        using (var image = new Image<Rgba32>(64, 64))
        {
            image.Frames.AddFrame(image.Frames.RootFrame);
            image.Frames.AddFrame(image.Frames.RootFrame);
            await image.SaveAsGifAsync(stream);
        }
        stream.Position = 0;

        using var result = Image.Load(await _service.ProcessAvatarAsync(stream));

        Assert.Equal(3, result.Frames.Count);
    }

    [Fact]
    public async Task ProcessAvatarAsync_HugeDimensions_IsRejectedWithoutDecoding()
    {
        using var stream = new MemoryStream();
        using (var image = new Image<Rgba32>(1, 1))
        {
            await image.SaveAsPngAsync(stream);
        }
        // Only the header claims 30000x30000; the size and CRC of the IHDR chunk are at fixed offsets
        var png = stream.ToArray();
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), 30000);
        BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), 30000);
        BinaryPrimitives.WriteUInt32BigEndian(png.AsSpan(29), Crc32(png.AsSpan(12, 17)));

        var ex = await Assert.ThrowsAsync<ArgumentException>(
            () => _service.ProcessAvatarAsync(new MemoryStream(png)));

        Assert.Contains("30000x30000", ex.Message);
    }

    [Fact]
    public async Task ProcessAvatarAsync_NotAnImage_IsRejected()
    {
        await Assert.ThrowsAsync<ArgumentException>(
            () => _service.ProcessAvatarAsync(new MemoryStream("<html></html>"u8.ToArray())));
    }

    private static uint Crc32(ReadOnlySpan<byte> data)
    {
        var crc = uint.MaxValue;
        foreach (var b in data)
        {
            crc ^= b;
            for (var i = 0; i < 8; i++)
            {
                crc = (crc & 1) != 0 ? (crc >> 1) ^ 0xEDB88320 : crc >> 1;
            }
        }
        return ~crc;
    }
}
