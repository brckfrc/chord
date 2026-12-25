using System.Security.Claims;
using ChordAPI.Data;
using ChordAPI.Hubs;
using ChordAPI.Models.DTOs;
using ChordAPI.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace ChordAPI.Tests.Hubs;

public class ChatHubTests : IDisposable
{
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _channelId = Guid.NewGuid();
    private readonly Mock<IChannelService> _channelServiceMock = new();
    private readonly AppDbContext _context;
    private readonly ChatHub _hub;

    public ChatHubTests()
    {
        _context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options);

        var identity = new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, _userId.ToString()) }, "Test");
        var callerContextMock = new Mock<HubCallerContext>();
        callerContextMock.Setup(c => c.User).Returns(new ClaimsPrincipal(identity));

        _hub = new ChatHub(
            _context,
            new Mock<IMessageService>().Object,
            new Mock<IReactionService>().Object,
            new Mock<IReadStateService>().Object,
            new Mock<IMentionService>().Object,
            new Mock<IVoiceService>().Object,
            _channelServiceMock.Object,
            new Mock<IDMChannelService>().Object,
            new Mock<ILogger<ChatHub>>().Object)
        {
            Context = callerContextMock.Object
        };
    }

    public void Dispose()
    {
        _hub.Dispose();
        _context.Dispose();
    }

    [Fact]
    public async Task GetVoiceChannelUsers_NonMember_Throws()
    {
        _channelServiceMock.Setup(s => s.GetChannelByIdAsync(_channelId, _userId))
            .ThrowsAsync(new UnauthorizedAccessException("denied"));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _hub.GetVoiceChannelUsers(_channelId.ToString()));
    }

    [Fact]
    public async Task GetVoiceChannelUsers_Member_ReturnsUsers()
    {
        _channelServiceMock.Setup(s => s.GetChannelByIdAsync(_channelId, _userId))
            .ReturnsAsync(new ChannelResponseDto { Id = _channelId });

        Assert.Empty(await _hub.GetVoiceChannelUsers(_channelId.ToString()));
    }
}
