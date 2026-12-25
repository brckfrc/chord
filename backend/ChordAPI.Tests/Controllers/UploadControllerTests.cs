using System.Security.Claims;
using ChordAPI.Controllers;
using ChordAPI.Data;
using ChordAPI.Models.DTOs;
using ChordAPI.Models.Entities;
using ChordAPI.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace ChordAPI.Tests.Controllers;

public class UploadControllerTests : IDisposable
{
    private const string PublicUrl = "http://localhost:9000/chord-uploads/";

    private readonly AppDbContext _context;
    private readonly Mock<IStorageService> _storageServiceMock;
    private readonly UploadController _controller;
    private readonly Guid _userId = Guid.NewGuid();

    public UploadControllerTests()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        _context = new AppDbContext(options);

        _storageServiceMock = new Mock<IStorageService>();
        _storageServiceMock
            .Setup(s => s.UploadBytesAsync(It.IsAny<byte[]>(), It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync((byte[] _, string objectName, string _) => PublicUrl + objectName);

        var imageServiceMock = new Mock<IImageService>();
        imageServiceMock.Setup(s => s.IsValidImageFormat(It.IsAny<string>())).Returns(true);
        imageServiceMock.Setup(s => s.ProcessAvatarAsync(It.IsAny<Stream>(), It.IsAny<int>()))
            .ReturnsAsync(new byte[] { 1 });

        var identity = new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, _userId.ToString()) }, "Test");

        _controller = new UploadController(
            _storageServiceMock.Object,
            imageServiceMock.Object,
            _context,
            new Mock<ILogger<UploadController>>().Object)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
            }
        };
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    [Fact]
    public async Task UploadAvatar_SavesVersionedUrlForSameObject()
    {
        _context.Users.Add(new User
        {
            Id = _userId,
            Username = "testuser",
            Email = "test@example.com",
            PasswordHash = "hash"
        });
        await _context.SaveChangesAsync();

        var result = await _controller.UploadAvatar(CreateImageFile());

        var url = GetUrl(result);
        Assert.Matches($@"^{PublicUrl}avatars/{_userId}\.webp\?v=\d+$", url);
        Assert.Equal(url, (await _context.Users.FindAsync(_userId))!.AvatarUrl);
        _storageServiceMock.Verify(s => s.UploadBytesAsync(
            It.IsAny<byte[]>(), $"avatars/{_userId}.webp", "image/webp"), Times.Once);
    }

    [Fact]
    public async Task UploadGuildIcon_SavesVersionedUrlForSameObject()
    {
        var guildId = Guid.NewGuid();
        _context.Guilds.Add(new Guild { Id = guildId, Name = "Test Guild", OwnerId = _userId });
        await _context.SaveChangesAsync();

        var result = await _controller.UploadGuildIcon(guildId, CreateImageFile());

        var url = GetUrl(result);
        Assert.Matches($@"^{PublicUrl}guilds/{guildId}/icon\.webp\?v=\d+$", url);
        Assert.Equal(url, (await _context.Guilds.FindAsync(guildId))!.IconUrl);
        _storageServiceMock.Verify(s => s.UploadBytesAsync(
            It.IsAny<byte[]>(), $"guilds/{guildId}/icon.webp", "image/webp"), Times.Once);
    }

    [Fact]
    public async Task DeleteFile_OwnFile_DeletesIt()
    {
        var fileUrl = $"{PublicUrl}{_userId}/file.pdf";
        _storageServiceMock.Setup(s => s.IsUserFile(fileUrl, _userId)).Returns(true);

        Assert.IsType<NoContentResult>(await _controller.DeleteFile(fileUrl));

        _storageServiceMock.Verify(s => s.DeleteFileAsync(fileUrl), Times.Once);
    }

    [Fact]
    public async Task DeleteFile_NotOwnFile_Returns403()
    {
        var fileUrl = $"{PublicUrl}{Guid.NewGuid()}/file.pdf";
        _storageServiceMock.Setup(s => s.IsUserFile(fileUrl, _userId)).Returns(false);

        var result = Assert.IsType<ObjectResult>(await _controller.DeleteFile(fileUrl));

        Assert.Equal(StatusCodes.Status403Forbidden, result.StatusCode);
        _storageServiceMock.Verify(s => s.DeleteFileAsync(It.IsAny<string>()), Times.Never);
    }

    private static string GetUrl(ActionResult<AvatarUploadResponseDto> result)
    {
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        return Assert.IsType<AvatarUploadResponseDto>(ok.Value).AvatarUrl;
    }

    private static FormFile CreateImageFile() =>
        new(new MemoryStream(new byte[] { 1 }), 0, 1, "file", "image.png")
        {
            Headers = new HeaderDictionary(),
            ContentType = "image/png"
        };
}
