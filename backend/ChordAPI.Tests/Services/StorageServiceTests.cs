using ChordAPI.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Minio;
using Moq;
using Xunit;

namespace ChordAPI.Tests.Services;

public class StorageServiceTests
{
    private readonly StorageService _storageService;

    public StorageServiceTests()
    {
        var configMock = new Mock<IConfiguration>();
        configMock.Setup(c => c["Minio:BucketName"]).Returns("chord-uploads");
        configMock.Setup(c => c["Minio:PublicEndpoint"]).Returns("http://localhost:9000");

        // Presigning is local (no request) as long as the region is set
        var minioClient = new MinioClient()
            .WithEndpoint("localhost:9000")
            .WithCredentials("testkey", "testsecret")
            .WithRegion("us-east-1")
            .Build();

        _storageService = new StorageService(minioClient, configMock.Object, new Mock<ILogger<StorageService>>().Object);
    }

    [Theory]
    [InlineData("http://localhost:9000/chord-uploads/avatars/user.webp")]
    [InlineData("http://localhost:9000/chord-uploads/avatars/user.webp?v=1700000000000")]
    public async Task GeneratePresignedUrlAsync_IgnoresVersionSuffix(string fileUrl)
    {
        var result = new Uri(await _storageService.GeneratePresignedUrlAsync(fileUrl));

        Assert.Equal("/chord-uploads/avatars/user.webp", result.AbsolutePath);
        Assert.DoesNotContain("v=1700000000000", result.Query);
    }

    private const string BaseUrl = "http://localhost:9000/chord-uploads/";
    private static readonly Guid UserId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Theory]
    [InlineData("11111111-1111-1111-1111-111111111111/1700000000000-abc.pdf")]
    [InlineData("11111111-1111-1111-1111-111111111111/1700000000000-abc")]
    [InlineData("avatars/11111111-1111-1111-1111-111111111111.webp")]
    [InlineData("avatars/11111111-1111-1111-1111-111111111111.webp?v=1700000000000")]
    public void IsUserFile_OwnObject_ReturnsTrue(string path)
    {
        Assert.True(_storageService.IsUserFile(BaseUrl + path, UserId));
    }

    [Theory]
    // Other objects
    [InlineData(BaseUrl + "22222222-2222-2222-2222-222222222222/file.pdf")]
    [InlineData(BaseUrl + "avatars/22222222-2222-2222-2222-222222222222.webp")]
    [InlineData(BaseUrl + "avatars/11111111-1111-1111-1111-111111111111.webp.bak")]
    [InlineData(BaseUrl + "guilds/11111111-1111-1111-1111-111111111111/icon.webp")]
    // The user's ID outside the start of the object name
    [InlineData(BaseUrl + "22222222-2222-2222-2222-222222222222/file.pdf?11111111-1111-1111-1111-111111111111/")]
    [InlineData(BaseUrl + "22222222-2222-2222-2222-222222222222/file.pdf#11111111-1111-1111-1111-111111111111/")]
    [InlineData("http://localhost:9000/11111111-1111-1111-1111-111111111111/chord-uploads/avatars/22222222-2222-2222-2222-222222222222.webp")]
    [InlineData("http://example.com/chord-uploads/11111111-1111-1111-1111-111111111111/file.pdf")]
    // Path variants
    [InlineData(BaseUrl + "11111111-1111-1111-1111-111111111111/../22222222-2222-2222-2222-222222222222/file.pdf")]
    [InlineData(BaseUrl + "11111111-1111-1111-1111-111111111111/./file.pdf")]
    [InlineData(BaseUrl + "11111111-1111-1111-1111-111111111111//file.pdf")]
    [InlineData(BaseUrl + "/11111111-1111-1111-1111-111111111111/file.pdf")]
    [InlineData(BaseUrl + "11111111-1111-1111-1111-111111111111/")]
    [InlineData(BaseUrl + "11111111-1111-1111-1111-111111111111/%2e%2e/22222222-2222-2222-2222-222222222222/file.pdf")]
    [InlineData(BaseUrl + "11111111-1111-1111-1111-111111111111%2Ffile.pdf")]
    [InlineData(BaseUrl + "11111111-1111-1111-1111-111111111111/..\\file.pdf")]
    [InlineData(BaseUrl + "11111111-1111-1111-1111-111111111111/file.pdf\n")]
    [InlineData(BaseUrl)]
    [InlineData("")]
    [InlineData(null)]
    public void IsUserFile_AnythingElse_ReturnsFalse(string? fileUrl)
    {
        Assert.False(_storageService.IsUserFile(fileUrl, UserId));
    }
}
