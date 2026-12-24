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
}
