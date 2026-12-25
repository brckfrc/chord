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
    private readonly Mock<IMessageService> _messageServiceMock = new();
    private readonly Mock<IClientProxy> _groupMock = new();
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

        var clientsMock = new Mock<IHubCallerClients>();
        clientsMock.Setup(c => c.Group(_channelId.ToString())).Returns(_groupMock.Object);

        _hub = new ChatHub(
            _context,
            _messageServiceMock.Object,
            new Mock<IReactionService>().Object,
            new Mock<IReadStateService>().Object,
            new Mock<IMentionService>().Object,
            new Mock<IVoiceService>().Object,
            _channelServiceMock.Object,
            new Mock<IDMChannelService>().Object,
            new Mock<ILogger<ChatHub>>().Object)
        {
            Context = callerContextMock.Object,
            Clients = clientsMock.Object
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

    [Fact]
    public async Task SendMessage_Saved_BroadcastsToChannel()
    {
        var dto = new CreateMessageDto { Content = "hi" };
        var message = new MessageResponseDto { Id = Guid.NewGuid(), Content = "hi" };
        _messageServiceMock.Setup(s => s.CreateMessageAsync(_channelId, _userId, dto)).ReturnsAsync(message);

        await _hub.SendMessage(_channelId.ToString(), dto);

        VerifyBroadcast("ReceiveMessage", Times.Once());
    }

    [Fact]
    public async Task SendMessage_Rejected_FailsWithTheReason()
    {
        var dto = new CreateMessageDto();
        _messageServiceMock.Setup(s => s.CreateMessageAsync(_channelId, _userId, dto))
            .ThrowsAsync(new ArgumentException("too long"));

        var error = await Assert.ThrowsAsync<HubException>(() => _hub.SendMessage(_channelId.ToString(), dto));

        Assert.Equal("Failed to send message: too long", error.Message);
        VerifyBroadcast("ReceiveMessage", Times.Never());
    }

    [Fact]
    public async Task SendMessage_UnexpectedError_HidesTheDetails()
    {
        var dto = new CreateMessageDto { Content = "hi" };
        _messageServiceMock.Setup(s => s.CreateMessageAsync(_channelId, _userId, dto))
            .ThrowsAsync(new Exception("connection string"));

        var error = await Assert.ThrowsAsync<HubException>(() => _hub.SendMessage(_channelId.ToString(), dto));

        Assert.Equal("Failed to send message", error.Message);
    }

    [Fact]
    public async Task EditMessage_Rejected_FailsWithTheReason()
    {
        var messageId = Guid.NewGuid();
        var dto = new UpdateMessageDto();
        _messageServiceMock.Setup(s => s.UpdateMessageAsync(messageId, _userId, dto))
            .ThrowsAsync(new ArgumentException("too long"));

        var error = await Assert.ThrowsAsync<HubException>(
            () => _hub.EditMessage(_channelId.ToString(), messageId.ToString(), dto));

        Assert.Equal("Failed to edit message: too long", error.Message);
        VerifyBroadcast("MessageEdited", Times.Never());
    }

    private void VerifyBroadcast(string method, Times times) =>
        _groupMock.Verify(
            c => c.SendCoreAsync(method, It.IsAny<object?[]>(), It.IsAny<CancellationToken>()), times);
}
