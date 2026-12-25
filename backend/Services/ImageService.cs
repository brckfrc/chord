using SixLabors.ImageSharp;
using SixLabors.ImageSharp.Formats;
using SixLabors.ImageSharp.Formats.Webp;
using SixLabors.ImageSharp.Processing;

namespace ChordAPI.Services;

public class ImageService : IImageService
{
    private readonly ILogger<ImageService> _logger;

    private const long MaxFramePixels = 50_000_000; // 200 MB decoded
    private const long MaxAnimationPixels = 100_000_000; // all frames together; later frames are dropped

    private static readonly HashSet<string> SupportedContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/jpeg",
        "image/jpg",
        "image/png",
        "image/gif",
        "image/webp"
    };

    public ImageService(ILogger<ImageService> logger)
    {
        _logger = logger;
    }

    public async Task<byte[]> ProcessAvatarAsync(Stream inputStream, int size = 256)
    {
        // A small file can decode to a huge image, so the size is read from the header first
        ImageInfo info;
        try
        {
            info = await Image.IdentifyAsync(inputStream);
        }
        catch (ImageFormatException)
        {
            throw new ArgumentException("The file is not a valid image");
        }

        long framePixels = (long)info.Width * info.Height;
        if (framePixels > MaxFramePixels)
        {
            throw new ArgumentException($"Image dimensions are too large ({info.Width}x{info.Height})");
        }

        inputStream.Position = 0;
        using var image = await Image.LoadAsync(
            new DecoderOptions { MaxFrames = (uint)Math.Max(1, MaxAnimationPixels / framePixels) }, inputStream);

        // Calculate crop dimensions for center square
        int cropSize = Math.Min(image.Width, image.Height);
        int cropX = (image.Width - cropSize) / 2;
        int cropY = (image.Height - cropSize) / 2;

        // Crop to square and resize
        image.Mutate(x => x
            .Crop(new Rectangle(cropX, cropY, cropSize, cropSize))
            .Resize(size, size));

        // Convert to WebP
        using var outputStream = new MemoryStream();
        await image.SaveAsync(outputStream, new WebpEncoder
        {
            Quality = 85,
            FileFormat = WebpFileFormatType.Lossy
        });

        _logger.LogDebug("Processed image to {Size}x{Size} WebP", size, size);

        return outputStream.ToArray();
    }

    public bool IsValidImageFormat(string contentType)
    {
        return SupportedContentTypes.Contains(contentType);
    }
}



