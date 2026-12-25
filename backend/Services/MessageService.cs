using ChordAPI.Data;
using ChordAPI.Models.DTOs;
using ChordAPI.Models.Entities;
using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using System.Text.RegularExpressions;
using ChordAPI.Mappings;

namespace ChordAPI.Services;

public class MessageService : IMessageService
{
    private readonly AppDbContext _context;
    private readonly ILogger<MessageService> _logger;
    private readonly IPermissionService _permissionService;
    private readonly IAuditLogService _auditLogService;
    private readonly IStorageService _storageService;

    private const int MaxContentLength = 4000;
    private const int MaxAttachments = 10;
    private const int MaxAttachmentsLength = 8000;
    private const int MaxAttachmentNameLength = 255;
    private static readonly JsonSerializerOptions AttachmentJsonOptions = new(JsonSerializerDefaults.Web);

    public MessageService(
        AppDbContext context,
        ILogger<MessageService> logger,
        IPermissionService permissionService,
        IAuditLogService auditLogService,
        IStorageService storageService)
    {
        _context = context;
        _logger = logger;
        _permissionService = permissionService;
        _auditLogService = auditLogService;
        _storageService = storageService;
    }

    public async Task<MessageResponseDto> CreateMessageAsync(Guid channelId, Guid userId, CreateMessageDto dto)
    {
        // Check if channel exists
        var channel = await _context.Channels
            .Include(c => c.Guild)
            .ThenInclude(g => g.Members)
            .FirstOrDefaultAsync(c => c.Id == channelId);

        if (channel == null)
        {
            throw new KeyNotFoundException("Channel not found");
        }

        // Check if user is a member of the guild
        var isMember = channel.Guild.Members.Any(m => m.UserId == userId);
        if (!isMember)
        {
            throw new UnauthorizedAccessException("You are not a member of this guild");
        }

        ValidateContent(dto.Content);
        var attachments = NormalizeAttachments(dto.Attachments);

        var message = new Message
        {
            Id = Guid.NewGuid(),
            ChannelId = channelId,
            AuthorId = userId,
            Content = dto.Content,
            Attachments = attachments,
            CreatedAt = DateTime.UtcNow,
            IsEdited = false
        };

        _context.Messages.Add(message);
        await _context.SaveChangesAsync();

        _logger.LogInformation("Message {MessageId} created in channel {ChannelId} by user {UserId}",
            message.Id, channelId, userId);

        // Log audit event
        await _auditLogService.LogActionAsync(
            userId,
            AuditAction.MessageSent,
            "Message",
            message.Id,
            new { ChannelId = channelId, HasAttachments = attachments != null },
            channel.GuildId);

        // Extract and save mentions
        await ExtractAndSaveMentionsAsync(message.Id, channelId, dto.Content);

        // Load author information
        var messageWithAuthor = await _context.Messages
            .Include(m => m.Author)
            .FirstAsync(m => m.Id == message.Id);

        return messageWithAuthor.ToDto();
    }

    // Same limits as the DTO attributes, which hub calls skip.
    private static void ValidateContent(string? content)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > MaxContentLength)
        {
            throw new ArgumentException($"Message content must be between 1 and {MaxContentLength} characters");
        }
    }

    /// <summary>
    /// Validate the attachments JSON and keep only the known fields.
    /// Runs here because hub calls skip the DTO validation attributes.
    /// </summary>
    private string? NormalizeAttachments(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        if (json.Length > MaxAttachmentsLength)
        {
            throw new ArgumentException("Attachments are too long");
        }

        List<AttachmentDto?>? attachments;
        try
        {
            attachments = JsonSerializer.Deserialize<List<AttachmentDto?>>(json, AttachmentJsonOptions);
        }
        catch (JsonException)
        {
            throw new ArgumentException("Attachments are not valid");
        }

        if (attachments == null || attachments.Count == 0)
        {
            return null;
        }

        if (attachments.Count > MaxAttachments)
        {
            throw new ArgumentException($"A message can have at most {MaxAttachments} attachments");
        }

        if (!attachments.All(IsValidAttachment))
        {
            throw new ArgumentException("Attachments are not valid");
        }

        return JsonSerializer.Serialize(attachments, AttachmentJsonOptions);
    }

    private bool IsValidAttachment(AttachmentDto? attachment)
    {
        return attachment is { Type: "image" or "video" or "document", Size: >= 0 }
            && !string.IsNullOrWhiteSpace(attachment.Name)
            && attachment.Name.Length <= MaxAttachmentNameLength
            && _storageService.GetObjectName(attachment.Url) != null;
    }

    /// <summary>
    /// Extract @username mentions from message content and save them to database
    /// </summary>
    private async Task ExtractAndSaveMentionsAsync(Guid messageId, Guid channelId, string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return;
        }

        // Regex pattern: @username (word characters, case-insensitive)
        // Matches: @username, @user_name, @user123
        // Doesn't match: @ (alone), @@username, @user name (with space)
        var mentionPattern = @"@(\w+)";
        var matches = Regex.Matches(content, mentionPattern, RegexOptions.IgnoreCase);

        if (matches.Count == 0)
        {
            return;
        }

        // Get channel and guild to find members
        var channel = await _context.Channels
            .Include(c => c.Guild)
            .ThenInclude(g => g.Members)
            .ThenInclude(m => m.User)
            .FirstOrDefaultAsync(c => c.Id == channelId);

        if (channel == null)
        {
            return;
        }

        // Extract unique usernames from matches
        var mentionedUsernames = matches
            .Cast<Match>()
            .Select(m => m.Groups[1].Value.ToLowerInvariant())
            .Distinct()
            .ToList();

        // Find users by username in the guild
        var mentionedUsers = channel.Guild.Members
            .Where(m => mentionedUsernames.Contains(m.User.Username.ToLowerInvariant()))
            .Select(m => m.User)
            .Distinct()
            .ToList();

        // Create MessageMention records
        var mentions = mentionedUsers.Select(user => new MessageMention
        {
            Id = Guid.NewGuid(),
            MessageId = messageId,
            MentionedUserId = user.Id,
            IsRead = false,
            CreatedAt = DateTime.UtcNow
        }).ToList();

        if (mentions.Any())
        {
            _context.MessageMentions.AddRange(mentions);
            await _context.SaveChangesAsync();

            _logger.LogInformation("Created {Count} mentions for message {MessageId}",
                mentions.Count, messageId);
        }
    }

    public async Task<PaginatedMessagesDto> GetChannelMessagesAsync(Guid channelId, Guid userId, int page = 1, int pageSize = 50, Guid? before = null)
    {
        // Validate page and pageSize
        if (page < 1) page = 1;
        if (pageSize < 1 || pageSize > 100) pageSize = 50;

        // Check if channel exists
        var channel = await _context.Channels
            .Include(c => c.Guild)
            .ThenInclude(g => g.Members)
            .FirstOrDefaultAsync(c => c.Id == channelId);

        if (channel == null)
        {
            throw new KeyNotFoundException("Channel not found");
        }

        // Check if user is a member of the guild
        var isMember = channel.Guild.Members.Any(m => m.UserId == userId);
        if (!isMember)
        {
            throw new UnauthorizedAccessException("You are not a member of this guild");
        }

        // Get total count (excluding soft deleted messages)
        var query = _context.Messages
            .Where(m => m.ChannelId == channelId && m.DeletedAt == null);
        var totalCount = await query.CountAsync();
        var availableCount = totalCount;

        if (before != null)
        {
            // The cursor message may have been deleted in the meantime, its position is still valid
            var cursorTime = await _context.Messages
                .Where(m => m.Id == before && m.ChannelId == channelId)
                .Select(m => (DateTime?)m.CreatedAt)
                .FirstOrDefaultAsync() ?? throw new KeyNotFoundException("Message not found");

            // <= so that messages created at the same instant are not skipped, clients drop duplicates
            query = query.Where(m => m.CreatedAt <= cursorTime && m.Id != before);
            availableCount = await query.CountAsync();
            page = 1;
        }

        // Get paginated messages (ordered by CreatedAt descending - newest first)
        var messages = await query
            .Include(m => m.Author)
            .OrderByDescending(m => m.CreatedAt)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync();

        var messageDtos = messages.Select(x => x.ToDto()).ToList();

        return new PaginatedMessagesDto
        {
            Messages = messageDtos,
            TotalCount = totalCount,
            PageSize = pageSize,
            CurrentPage = page,
            HasMore = (page * pageSize) < availableCount
        };
    }

    public async Task<MessageResponseDto> GetMessageByIdAsync(Guid messageId, Guid userId)
    {
        var message = await _context.Messages
            .Include(m => m.Author)
            .Include(m => m.Channel)
            .ThenInclude(c => c.Guild)
            .ThenInclude(g => g.Members)
            .FirstOrDefaultAsync(m => m.Id == messageId && m.DeletedAt == null);

        if (message == null)
        {
            throw new KeyNotFoundException("Message not found");
        }

        // Check if user is a member of the guild
        var isMember = message.Channel.Guild.Members.Any(m => m.UserId == userId);
        if (!isMember)
        {
            throw new UnauthorizedAccessException("You are not a member of this guild");
        }

        return message.ToDto();
    }

    public async Task<MessageResponseDto> UpdateMessageAsync(Guid messageId, Guid userId, UpdateMessageDto dto)
    {
        var message = await _context.Messages
            .Include(m => m.Author)
            .FirstOrDefaultAsync(m => m.Id == messageId && m.DeletedAt == null);

        if (message == null)
        {
            throw new KeyNotFoundException("Message not found");
        }

        // Check if user is the author
        if (message.AuthorId != userId)
        {
            throw new UnauthorizedAccessException("Only the message author can edit this message");
        }

        ValidateContent(dto.Content);

        message.Content = dto.Content;
        message.UpdatedAt = DateTime.UtcNow;
        message.IsEdited = true;

        await _context.SaveChangesAsync();

        _logger.LogInformation("Message {MessageId} updated by user {UserId}", messageId, userId);

        return message.ToDto();
    }

    public async Task DeleteMessageAsync(Guid messageId, Guid userId)
    {
        var message = await _context.Messages
            .Include(m => m.Channel)
            .ThenInclude(c => c.Guild)
            .FirstOrDefaultAsync(m => m.Id == messageId && m.DeletedAt == null);

        if (message == null)
        {
            throw new KeyNotFoundException("Message not found");
        }

        // Check if user is the author or has ManageMessages permission
        var isAuthor = message.AuthorId == userId;
        var hasManageMessages = await _permissionService.HasPermissionAsync(
            message.Channel.GuildId, userId, GuildPermission.ManageMessages);

        if (!isAuthor && !hasManageMessages)
        {
            throw new UnauthorizedAccessException("Only the message author or users with ManageMessages permission can delete this message");
        }

        // Soft delete
        message.DeletedAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        _logger.LogInformation("Message {MessageId} deleted by user {UserId}", messageId, userId);
    }

    public async Task<MessageResponseDto> PinMessageAsync(Guid channelId, Guid messageId, Guid userId)
    {
        var message = await _context.Messages
            .Include(m => m.Channel)
            .ThenInclude(c => c.Guild)
            .Include(m => m.Author)
            .FirstOrDefaultAsync(m => m.Id == messageId && m.ChannelId == channelId && m.DeletedAt == null);

        if (message == null)
        {
            throw new KeyNotFoundException("Message not found");
        }

        // Check if user has ManageMessages permission
        await _permissionService.CheckPermissionAsync(message.Channel.GuildId, userId, GuildPermission.ManageMessages,
            "You don't have permission to pin messages");

        // Check if already pinned
        if (message.IsPinned)
        {
            throw new InvalidOperationException("Message is already pinned");
        }

        message.IsPinned = true;
        message.PinnedAt = DateTime.UtcNow;
        message.PinnedByUserId = userId;

        await _context.SaveChangesAsync();

        _logger.LogInformation("Message {MessageId} pinned by user {UserId} in channel {ChannelId}",
            messageId, userId, channelId);

        return message.ToDto();
    }

    public async Task UnpinMessageAsync(Guid channelId, Guid messageId, Guid userId)
    {
        var message = await _context.Messages
            .Include(m => m.Channel)
            .ThenInclude(c => c.Guild)
            .FirstOrDefaultAsync(m => m.Id == messageId && m.ChannelId == channelId && m.DeletedAt == null);

        if (message == null)
        {
            throw new KeyNotFoundException("Message not found");
        }

        // Check if user has ManageMessages permission
        await _permissionService.CheckPermissionAsync(message.Channel.GuildId, userId, GuildPermission.ManageMessages,
            "You don't have permission to unpin messages");

        // Check if not pinned
        if (!message.IsPinned)
        {
            throw new InvalidOperationException("Message is not pinned");
        }

        message.IsPinned = false;
        message.PinnedAt = null;
        message.PinnedByUserId = null;

        await _context.SaveChangesAsync();

        _logger.LogInformation("Message {MessageId} unpinned by user {UserId} in channel {ChannelId}",
            messageId, userId, channelId);
    }

    public async Task<List<MessageResponseDto>> GetPinnedMessagesAsync(Guid channelId, Guid userId)
    {
        // Check if channel exists
        var channel = await _context.Channels
            .Include(c => c.Guild)
            .ThenInclude(g => g.Members)
            .FirstOrDefaultAsync(c => c.Id == channelId);

        if (channel == null)
        {
            throw new KeyNotFoundException("Channel not found");
        }

        // Check if user is a member of the guild
        var isMember = channel.Guild.Members.Any(m => m.UserId == userId);
        if (!isMember)
        {
            throw new UnauthorizedAccessException("You are not a member of this guild");
        }

        // Get all pinned messages in the channel (ordered by pinned date, newest first)
        var pinnedMessages = await _context.Messages
            .Include(m => m.Author)
            .Where(m => m.ChannelId == channelId && m.IsPinned && m.DeletedAt == null)
            .OrderByDescending(m => m.PinnedAt)
            .ToListAsync();

        return pinnedMessages.Select(x => x.ToDto()).ToList();
    }
}

