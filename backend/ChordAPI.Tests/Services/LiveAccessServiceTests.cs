using System.Security.Claims;
using ChordAPI.Data;
using ChordAPI.Hubs;
using ChordAPI.Models.Entities;
using ChordAPI.Services;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace ChordAPI.Tests.Services;

public class LiveAccessServiceTests : IDisposable
{
    private readonly AppDbContext _context = new(new DbContextOptionsBuilder<AppDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString())
        .Options);
    private readonly Mock<IGroupManager> _groupsMock = new();
    private readonly Mock<IVoiceService> _voiceServiceMock = new();
    private readonly Guid _guildId = Guid.NewGuid();

    public void Dispose()
    {
        _context.Dispose();
    }

    [Fact]
    public async Task EndGuildAccessAsync_LeavesGroupsOfThatGuildOnly()
    {
        var userId = Guid.NewGuid();
        var text = AddChannel(_guildId, ChannelType.Text);
        var voice = AddChannel(_guildId, ChannelType.Voice);
        var otherGuildChannel = AddChannel(Guid.NewGuid(), ChannelType.Voice);
        await _context.SaveChangesAsync();
        await ConnectAsync(userId, "removed-1");
        await ConnectAsync(userId, "removed-2");
        await ConnectAsync(Guid.NewGuid(), "someone-else");

        await CreateService().EndGuildAccessAsync(_guildId, userId);

        foreach (var connectionId in new[] { "removed-1", "removed-2" })
        {
            VerifyLeft(connectionId, text.Id.ToString(), Times.Once());
            VerifyLeft(connectionId, voice.Id.ToString(), Times.Once());
            VerifyLeft(connectionId, $"voice_{voice.Id}", Times.Once());
            VerifyLeft(connectionId, $"guild_{_guildId}", Times.Once());
            VerifyLeft(connectionId, otherGuildChannel.Id.ToString(), Times.Never());
        }
        _groupsMock.Verify(
            g => g.RemoveFromGroupAsync("someone-else", It.IsAny<string>(), It.IsAny<CancellationToken>()),
            Times.Never());
        _voiceServiceMock.Verify(v => v.RemoveParticipantAsync(userId, voice.Id), Times.Once());
        _voiceServiceMock.VerifyNoOtherCalls();
    }

    private Channel AddChannel(Guid guildId, ChannelType type)
    {
        var channel = new Channel { Id = Guid.NewGuid(), GuildId = guildId, Name = "channel", Type = type };
        _context.Channels.Add(channel);
        return channel;
    }

    private void VerifyLeft(string connectionId, string group, Times times)
    {
        _groupsMock.Verify(g => g.RemoveFromGroupAsync(connectionId, group, It.IsAny<CancellationToken>()), times);
    }

    private async Task ConnectAsync(Guid userId, string connectionId)
    {
        var callerContextMock = new Mock<HubCallerContext>();
        callerContextMock.Setup(c => c.ConnectionId).Returns(connectionId);
        callerContextMock.Setup(c => c.User).Returns(new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, userId.ToString()) }, "Test")));
        using var hub = new ChatHub(
            _context,
            new Mock<IMessageService>().Object,
            new Mock<IReactionService>().Object,
            new Mock<IReadStateService>().Object,
            new Mock<IMentionService>().Object,
            _voiceServiceMock.Object,
            new Mock<IChannelService>().Object,
            new Mock<IDMChannelService>().Object,
            new Mock<ILogger<ChatHub>>().Object)
        {
            Context = callerContextMock.Object
        };
        await hub.OnConnectedAsync();
    }

    private LiveAccessService CreateService()
    {
        var hubContextMock = new Mock<IHubContext<ChatHub>>();
        hubContextMock.Setup(h => h.Groups).Returns(_groupsMock.Object);
        return new LiveAccessService(_context, hubContextMock.Object, _voiceServiceMock.Object);
    }
}
