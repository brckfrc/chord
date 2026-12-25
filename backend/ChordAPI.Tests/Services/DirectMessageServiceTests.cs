using ChordAPI.Data;
using ChordAPI.Models.Entities;
using ChordAPI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace ChordAPI.Tests.Services;

public class DirectMessageServiceTests : IDisposable
{
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _otherUserId = Guid.NewGuid();
    private readonly Guid _dmId = Guid.NewGuid();
    private readonly List<Guid> _messageIds = new(); // oldest first
    private readonly AppDbContext _context;
    private readonly DirectMessageService _service;

    public DirectMessageServiceTests()
    {
        _context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options);
        _service = new DirectMessageService(
            _context,
            new Mock<ILogger<DirectMessageService>>().Object,
            new Mock<IFriendshipService>().Object);

        _context.Users.Add(new User { Id = _userId, Username = "alice", Email = "alice@example.com", PasswordHash = "hash" });
        _context.Users.Add(new User { Id = _otherUserId, Username = "bob", Email = "bob@example.com", PasswordHash = "hash" });
        _context.DirectMessageChannels.Add(new DirectMessageChannel
        {
            Id = _dmId,
            User1Id = _userId,
            User2Id = _otherUserId,
            CreatedAt = DateTime.UtcNow
        });

        var start = DateTime.UtcNow.AddHours(-1);
        for (var i = 0; i < 5; i++)
        {
            var message = new DirectMessage
            {
                Id = Guid.NewGuid(),
                ChannelId = _dmId,
                SenderId = _otherUserId,
                Content = $"message {i}",
                CreatedAt = start.AddMinutes(i)
            };
            _context.DirectMessages.Add(message);
            _messageIds.Add(message.Id);
        }

        _context.SaveChanges();
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    [Fact]
    public async Task GetMessagesAsync_Page_ReturnsNewestInChronologicalOrder()
    {
        var messages = await _service.GetMessagesAsync(_userId, _dmId, 1, 2);

        Assert.Equal(_messageIds.Skip(3), messages.Select(m => m.Id));
    }

    [Fact]
    public async Task GetMessagesAsync_Before_ReturnsOlderInChronologicalOrder()
    {
        var messages = await _service.GetMessagesAsync(_userId, _dmId, pageSize: 2, before: _messageIds[3]);

        Assert.Equal(_messageIds.Skip(1).Take(2), messages.Select(m => m.Id));
    }

    [Fact]
    public async Task GetMessagesAsync_BeforeUnknownMessage_ThrowsKeyNotFoundException()
    {
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => _service.GetMessagesAsync(_userId, _dmId, before: Guid.NewGuid()));
    }
}
