using System.Security.Claims;
using ChordAPI.Data;
using ChordAPI.Hubs;
using ChordAPI.Models.Entities;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace ChordAPI.Tests.Hubs;

public class PresenceHubTests : IDisposable
{
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Mock<IClientProxy> _othersMock = new();
    private readonly AppDbContext _context;
    private readonly PresenceHub _hub;

    public PresenceHubTests()
    {
        _context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options);
        _context.Users.Add(new User
        {
            Id = _userId,
            Username = "alice",
            Email = "alice@example.com",
            PasswordHash = "hash",
            Status = UserStatus.Idle
        });
        _context.SaveChanges();

        var identity = new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, _userId.ToString()) }, "Test");
        var callerContextMock = new Mock<HubCallerContext>();
        callerContextMock.Setup(c => c.User).Returns(new ClaimsPrincipal(identity));

        var clientsMock = new Mock<IHubCallerClients>();
        clientsMock.Setup(c => c.Caller).Returns(new Mock<ISingleClientProxy>().Object);
        clientsMock.Setup(c => c.Others).Returns(_othersMock.Object);

        _hub = new PresenceHub(_context, new Mock<ILogger<PresenceHub>>().Object)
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
    public async Task Disconnect_LastConnection_IsOfflineAndKeepsTheChosenStatus()
    {
        await _hub.OnConnectedAsync();
        Assert.True(ConnectedUsers.Contains(_userId));

        await _hub.OnDisconnectedAsync(null);

        Assert.False(ConnectedUsers.Contains(_userId));
        VerifyOfflineSent(Times.Once());
        Assert.Equal(UserStatus.Idle, (await _context.Users.FirstAsync(u => u.Id == _userId)).Status);
    }

    [Fact]
    public async Task Disconnect_WithAnotherConnection_StaysOnline()
    {
        await _hub.OnConnectedAsync();
        await _hub.OnConnectedAsync();

        await _hub.OnDisconnectedAsync(null);

        Assert.True(ConnectedUsers.Contains(_userId));
        VerifyOfflineSent(Times.Never());
    }

    private void VerifyOfflineSent(Times times) =>
        _othersMock.Verify(
            c => c.SendCoreAsync("UserOffline", It.IsAny<object?[]>(), It.IsAny<CancellationToken>()), times);
}
