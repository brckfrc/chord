using ChordAPI.Data;
using ChordAPI.Models.DTOs;
using ChordAPI.Models.Entities;
using Microsoft.EntityFrameworkCore;
using ChordAPI.Mappings;

namespace ChordAPI.Services;

public class DirectMessageService : IDirectMessageService
{
    private readonly AppDbContext _context;
    private readonly ILogger<DirectMessageService> _logger;
    private readonly IFriendshipService _friendshipService;

    public DirectMessageService(
        AppDbContext context,
        ILogger<DirectMessageService> logger,
        IFriendshipService friendshipService)
    {
        _context = context;
        _logger = logger;
        _friendshipService = friendshipService;
    }

    public async Task<List<DirectMessageDto>> GetMessagesAsync(Guid userId, Guid channelId, int page = 1, int pageSize = 50, Guid? before = null)
    {
        // Validate channel exists and user has access
        var channel = await _context.DirectMessageChannels
            .FirstOrDefaultAsync(dmc => dmc.Id == channelId);

        if (channel == null)
        {
            throw new KeyNotFoundException("DM channel not found");
        }

        if (channel.User1Id != userId && channel.User2Id != userId)
        {
            throw new UnauthorizedAccessException("You do not have access to this DM channel");
        }

        var query = _context.DirectMessages
            .Where(dm => dm.ChannelId == channelId && !dm.IsDeleted);

        if (before != null)
        {
            // The cursor message may have been deleted in the meantime, its position is still valid
            var cursorTime = await _context.DirectMessages
                .Where(dm => dm.Id == before && dm.ChannelId == channelId)
                .Select(dm => (DateTime?)dm.CreatedAt)
                .FirstOrDefaultAsync() ?? throw new KeyNotFoundException("Message not found");

            // <= so that messages created at the same instant are not skipped, clients drop duplicates
            query = query.Where(dm => dm.CreatedAt <= cursorTime && dm.Id != before);
            page = 1;
        }

        // Get messages with pagination
        var messages = await query
            .Include(dm => dm.Sender)
            .OrderByDescending(dm => dm.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        // Reverse to get chronological order
        messages.Reverse();

        return messages.Select(dm => new DirectMessageDto
        {
            Id = dm.Id,
            ChannelId = dm.ChannelId,
            SenderId = dm.SenderId,
            Content = dm.Content,
            CreatedAt = dm.CreatedAt,
            EditedAt = dm.EditedAt,
            IsDeleted = dm.IsDeleted,
            Sender = dm.Sender.ToPublicDto()
        }).ToList();
    }

    public async Task<DirectMessageDto> SendMessageAsync(Guid userId, Guid channelId, string content)
    {
        // Validate channel exists and user has access
        var channel = await _context.DirectMessageChannels
            .FirstOrDefaultAsync(dmc => dmc.Id == channelId);

        if (channel == null)
        {
            throw new KeyNotFoundException("DM channel not found");
        }

        if (channel.User1Id != userId && channel.User2Id != userId)
        {
            throw new UnauthorizedAccessException("You do not have access to this DM channel");
        }

        // Get the other user's ID
        var otherUserId = channel.User1Id == userId ? channel.User2Id : channel.User1Id;

        // Check if sender is blocked by recipient or vice versa
        var isBlocked = await _friendshipService.IsBlockedAsync(userId, otherUserId);
        if (isBlocked)
        {
            throw new UnauthorizedAccessException("Cannot send message to this user");
        }

        // Validate content
        if (string.IsNullOrWhiteSpace(content) || content.Length > 2000)
        {
            throw new ArgumentException("Message content must be between 1 and 2000 characters");
        }

        // Create message
        var message = new DirectMessage
        {
            Id = Guid.NewGuid(),
            ChannelId = channelId,
            SenderId = userId,
            Content = content.Trim(),
            CreatedAt = DateTime.UtcNow
        };

        _context.DirectMessages.Add(message);

        // Update channel's LastMessageAt
        channel.LastMessageAt = message.CreatedAt;

        await _context.SaveChangesAsync();

        // Load sender data
        var messageWithSender = await _context.DirectMessages
            .Include(dm => dm.Sender)
            .FirstAsync(dm => dm.Id == message.Id);

        return new DirectMessageDto
        {
            Id = messageWithSender.Id,
            ChannelId = messageWithSender.ChannelId,
            SenderId = messageWithSender.SenderId,
            Content = messageWithSender.Content,
            CreatedAt = messageWithSender.CreatedAt,
            EditedAt = messageWithSender.EditedAt,
            IsDeleted = messageWithSender.IsDeleted,
            Sender = messageWithSender.Sender.ToPublicDto()
        };
    }

    public async Task<DirectMessageDto> EditMessageAsync(Guid userId, Guid messageId, string content)
    {
        var message = await _context.DirectMessages
            .Include(dm => dm.Sender)
            .Include(dm => dm.Channel)
            .FirstOrDefaultAsync(dm => dm.Id == messageId);

        if (message == null || message.IsDeleted)
        {
            throw new KeyNotFoundException("Message not found");
        }

        // Only sender can edit
        if (message.SenderId != userId)
        {
            throw new UnauthorizedAccessException("You can only edit your own messages");
        }

        // Validate user still has access to channel
        if (message.Channel.User1Id != userId && message.Channel.User2Id != userId)
        {
            throw new UnauthorizedAccessException("You do not have access to this DM channel");
        }

        // Validate content
        if (string.IsNullOrWhiteSpace(content) || content.Length > 2000)
        {
            throw new ArgumentException("Message content must be between 1 and 2000 characters");
        }

        message.Content = content.Trim();
        message.EditedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();

        return new DirectMessageDto
        {
            Id = message.Id,
            ChannelId = message.ChannelId,
            SenderId = message.SenderId,
            Content = message.Content,
            CreatedAt = message.CreatedAt,
            EditedAt = message.EditedAt,
            IsDeleted = message.IsDeleted,
            Sender = message.Sender.ToPublicDto()
        };
    }

    public async Task DeleteMessageAsync(Guid userId, Guid messageId)
    {
        var message = await _context.DirectMessages
            .Include(dm => dm.Channel)
            .FirstOrDefaultAsync(dm => dm.Id == messageId);

        if (message == null || message.IsDeleted)
        {
            throw new KeyNotFoundException("Message not found");
        }

        // Only sender can delete
        if (message.SenderId != userId)
        {
            throw new UnauthorizedAccessException("You can only delete your own messages");
        }

        // Validate user still has access to channel
        if (message.Channel.User1Id != userId && message.Channel.User2Id != userId)
        {
            throw new UnauthorizedAccessException("You do not have access to this DM channel");
        }

        // Soft delete
        message.IsDeleted = true;

        await _context.SaveChangesAsync();
    }
}

