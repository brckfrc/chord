using ChordAPI.Data;
using ChordAPI.Models.DTOs;
using ChordAPI.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using System.Security.Claims;

namespace ChordAPI.Hubs;

[Authorize]
public class ChatHub : Hub
{
    private readonly AppDbContext _context;
    private readonly IMessageService _messageService;
    private readonly IReactionService _reactionService;
    private readonly IReadStateService _readStateService;
    private readonly IMentionService _mentionService;
    private readonly IVoiceService _voiceService;
    private readonly IChannelService _channelService;
    private readonly ILogger<ChatHub> _logger;
    private readonly IDMChannelService _dmChannelService;

    // In-memory storage for voice channel users
    // TODO: Migrate to Redis when scaling to multiple instances
    private static readonly Dictionary<string, HashSet<VoiceChannelUserInfo>> _voiceChannelUsers = new();

    // Connection tracking: connectionId -> userId
    private static readonly Dictionary<string, string> _connectionToUserId = new();

    /// <summary>
    /// Connections a user has open on this server instance
    /// </summary>
    public static IReadOnlyList<string> GetConnectionIds(Guid userId)
    {
        var id = userId.ToString();
        lock (_connectionToUserId)
        {
            return _connectionToUserId.Where(c => c.Value == id).Select(c => c.Key).ToList();
        }
    }

    private class VoiceChannelUserInfo : IEquatable<VoiceChannelUserInfo>
    {
        public string UserId { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public string DisplayName { get; set; } = string.Empty;
        public bool IsMuted { get; set; }
        public bool IsDeafened { get; set; }
        public int Status { get; set; }
        public string GuildId { get; set; } = string.Empty;

        public bool Equals(VoiceChannelUserInfo? other)
        {
            if (other is null) return false;
            return UserId == other.UserId;
        }

        public override int GetHashCode()
        {
            return UserId.GetHashCode();
        }
    }

    public ChatHub(
        AppDbContext context,
        IMessageService messageService,
        IReactionService reactionService,
        IReadStateService readStateService,
        IMentionService mentionService,
        IVoiceService voiceService,
        IChannelService channelService,
        IDMChannelService dmChannelService,
        ILogger<ChatHub> logger)
    {
        _context = context;
        _messageService = messageService;
        _reactionService = reactionService;
        _readStateService = readStateService;
        _mentionService = mentionService;
        _voiceService = voiceService;
        _channelService = channelService;
        _dmChannelService = dmChannelService;
        _logger = logger;
    }

    private Guid GetUserId()
    {
        return Guid.Parse(Context.User?.FindFirstValue(ClaimTypes.NameIdentifier)!);
    }

    // A HubException makes the client's invoke() fail with this message.
    // Unexpected errors keep their details in the log.
    private static HubException Rejection(string prefix, Exception ex)
    {
        var isExpected = ex is ArgumentException or KeyNotFoundException or UnauthorizedAccessException;
        return new HubException(isExpected ? $"{prefix}: {ex.Message}" : prefix);
    }

    public override async Task OnConnectedAsync()
    {
        var userId = GetUserId();
        var connectionId = Context.ConnectionId;

        // Track connection
        lock (_connectionToUserId)
        {
            _connectionToUserId[connectionId] = userId.ToString();
        }

        // Check if user has old connections in voice channels
        // If yes, clean them up (user reconnected)
        lock (_voiceChannelUsers)
        {
            foreach (var kvp in _voiceChannelUsers)
            {
                var userInfo = kvp.Value.FirstOrDefault(u => u.UserId == userId.ToString());
                if (userInfo != null)
                {
                    // User reconnected - this is normal, no need to broadcast leave
                    _logger.LogInformation("User {UserId} reconnected, already in voice channel {ChannelId}", userId, kvp.Key);
                }
            }
        }

        _logger.LogInformation("User {UserId} connected to ChatHub with connection {ConnectionId}",
            userId, connectionId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        var connectionId = Context.ConnectionId;
        string? userIdentifier = null;

        // Get userId from connection tracking
        lock (_connectionToUserId)
        {
            if (_connectionToUserId.TryGetValue(connectionId, out var userId))
            {
                userIdentifier = userId;
                _connectionToUserId.Remove(connectionId);
            }
        }

        // Fallback to GetUserId() if not found in tracking
        if (string.IsNullOrEmpty(userIdentifier))
        {
            try
            {
                var userId = GetUserId();
                userIdentifier = userId.ToString();
                _logger.LogInformation("User {UserId} disconnected from ChatHub (from GetUserId)", userIdentifier);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Cannot determine userId during disconnect, skipping voice channel cleanup");
                await base.OnDisconnectedAsync(exception);
                return;
            }
        }
        else
        {
            _logger.LogInformation("User {UserId} disconnected from ChatHub (from connection tracking)", userIdentifier);
        }

        _logger.LogInformation("User {UserId} disconnected from ChatHub. Checking voice channels...", userIdentifier);

        // Find all voice channels the user was in before removing them
        var channelsToNotify = new List<(string ChannelId, string GuildId)>();

        lock (_voiceChannelUsers)
        {
            // Log dictionary state at Information level
            _logger.LogInformation("Voice channel users dictionary has {Count} channels", _voiceChannelUsers.Count);

            if (_voiceChannelUsers.Count == 0)
            {
                _logger.LogInformation("No voice channels found in dictionary for disconnected user {UserId}", userIdentifier);
            }

            var channelsToClean = new List<string>();
            foreach (var kvp in _voiceChannelUsers)
            {
                // Log at Information level
                _logger.LogInformation("Checking channel {ChannelId} with {UserCount} users", kvp.Key, kvp.Value.Count);

                // Log all user IDs in this channel for debugging
                var userIdsInChannel = string.Join(", ", kvp.Value.Select(u => u.UserId));
                _logger.LogInformation("User IDs in channel {ChannelId}: {UserIds}. Looking for: {TargetUserId}",
                    kvp.Key, userIdsInChannel, userIdentifier);

                // Find the user info before removing to get GuildId
                var userInfo = kvp.Value.FirstOrDefault(u => u.UserId == userIdentifier);
                if (userInfo != null)
                {
                    _logger.LogInformation("Found user {UserId} in channel {ChannelId} with GuildId {GuildId}",
                        userIdentifier, kvp.Key, userInfo.GuildId);

                    var userToRemove = new VoiceChannelUserInfo { UserId = userIdentifier };
                    if (kvp.Value.Remove(userToRemove))
                    {
                        // User was in this channel, need to notify others
                        channelsToNotify.Add((kvp.Key, userInfo.GuildId));
                        _logger.LogInformation("Added channel {ChannelId} (GuildId: {GuildId}) to notify list",
                            kvp.Key, userInfo.GuildId);

                        if (kvp.Value.Count == 0)
                        {
                            channelsToClean.Add(kvp.Key);
                        }
                    }
                }
                else
                {
                    _logger.LogInformation("User {UserId} not found in channel {ChannelId}", userIdentifier, kvp.Key);
                }
            }

            foreach (var channelId in channelsToClean)
            {
                _voiceChannelUsers.Remove(channelId);
            }
        }

        _logger.LogInformation("Found {Count} channels to notify for disconnected user {UserId}",
            channelsToNotify.Count, userIdentifier);

        // Broadcast UserLeftVoiceChannel for each channel the user was in
        foreach (var (channelId, guildId) in channelsToNotify)
        {
            try
            {
                var leaveData = new
                {
                    userId = userIdentifier,
                    channelId
                };

                _logger.LogInformation("Broadcasting UserLeftVoiceChannel for user {UserId} from channel {ChannelId} to guild {GuildId}",
                    userIdentifier, channelId, guildId);

                // Broadcast to voice group AND guild group so all guild members see the update
                await Clients.Group($"voice_{channelId}").SendAsync("UserLeftVoiceChannel", leaveData);
                if (!string.IsNullOrEmpty(guildId))
                {
                    await Clients.Group($"guild_{guildId}").SendAsync("UserLeftVoiceChannel", leaveData);
                    _logger.LogInformation("Sent UserLeftVoiceChannel to voice_{ChannelId} and guild_{GuildId}",
                        channelId, guildId);
                }
                else
                {
                    _logger.LogWarning("GuildId is empty for channel {ChannelId}, only sent to voice group", channelId);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to broadcast UserLeftVoiceChannel for disconnected user {UserId} from channel {ChannelId}",
                    userIdentifier, channelId);
            }
        }

        await base.OnDisconnectedAsync(exception);
    }

    /// <summary>
    /// Join a channel to receive messages
    /// </summary>
    public async Task JoinChannel(string channelId)
    {
        var userId = GetUserId();

        try
        {
            // Verify user has access to the channel
            await _messageService.GetChannelMessagesAsync(Guid.Parse(channelId), userId, 1, 1);

            // Get channel to find guild ID
            var channel = await _channelService.GetChannelByIdAsync(Guid.Parse(channelId), userId);

            // Add to channel SignalR group
            await Groups.AddToGroupAsync(Context.ConnectionId, channelId);

            // Also add to guild group for voice channel updates
            if (channel != null)
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, $"guild_{channel.GuildId}");
            }

            _logger.LogInformation("User {UserId} joined channel {ChannelId}", userId, channelId);

            await Clients.Caller.SendAsync("JoinedChannel", channelId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "User {UserId} failed to join channel {ChannelId}", userId, channelId);
            await Clients.Caller.SendAsync("Error", $"Failed to join channel: {ex.Message}");
        }
    }

    /// <summary>
    /// Leave a channel
    /// </summary>
    public async Task LeaveChannel(string channelId)
    {
        var userId = GetUserId();

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, channelId);

        _logger.LogInformation("User {UserId} left channel {ChannelId}", userId, channelId);

        await Clients.Caller.SendAsync("LeftChannel", channelId);
    }

    /// <summary>
    /// Send a message to a channel. Fails with a HubException if the message was not saved.
    /// </summary>
    public async Task SendMessage(string channelId, CreateMessageDto dto)
    {
        var userId = GetUserId();

        MessageResponseDto message;
        try
        {
            message = await _messageService.CreateMessageAsync(Guid.Parse(channelId), userId, dto);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "User {UserId} failed to send message to channel {ChannelId}", userId, channelId);
            throw Rejection("Failed to send message", ex);
        }

        // The message is saved: do not fail the call from here on, or the client would send it again
        try
        {
            // Auto-mark channel as read for the sender (optional feature)
            try
            {
                await _readStateService.MarkChannelAsReadAsync(Guid.Parse(channelId), userId, message.Id);
            }
            catch (Exception ex)
            {
                // Log but don't fail the message send if read state update fails
                _logger.LogWarning(ex, "Failed to auto-update read state for user {UserId} in channel {ChannelId}",
                    userId, channelId);
            }

            // Broadcast to all users in the channel (including sender)
            await Clients.Group(channelId).SendAsync("ReceiveMessage", message);

            // Broadcast mentions to mentioned users
            try
            {
                var mentions = await _mentionService.GetMentionsByMessageIdAsync(message.Id);

                foreach (var mention in mentions)
                {
                    // Send UserMentioned event to the mentioned user
                    await Clients.User(mention.MentionedUserId.ToString()).SendAsync("UserMentioned", new
                    {
                        mentionId = mention.Id,
                        messageId = message.Id,
                        channelId = channelId,
                        authorId = userId,
                        content = dto.Content
                    });
                }

                if (mentions.Any())
                {
                    _logger.LogInformation("Sent {Count} mention notifications for message {MessageId}",
                        mentions.Count(), message.Id);
                }
            }
            catch (Exception ex)
            {
                // Log but don't fail message send if mention notification fails
                _logger.LogWarning(ex, "Failed to send mention notifications for message {MessageId}", message.Id);
            }

            _logger.LogInformation("User {UserId} sent message {MessageId} to channel {ChannelId}",
                userId, message.Id, channelId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to broadcast message {MessageId} to channel {ChannelId}", message.Id, channelId);
            await Clients.Caller.SendAsync("Error", "Failed to deliver message");
        }
    }

    /// <summary>
    /// Edit a message. Fails with a HubException if the change was not saved.
    /// </summary>
    public async Task EditMessage(string channelId, string messageId, UpdateMessageDto dto)
    {
        var userId = GetUserId();

        MessageResponseDto message;
        try
        {
            message = await _messageService.UpdateMessageAsync(Guid.Parse(messageId), userId, dto);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "User {UserId} failed to edit message {MessageId}", userId, messageId);
            throw Rejection("Failed to edit message", ex);
        }

        // Broadcast edit to all users in the channel
        await Clients.Group(channelId).SendAsync("MessageEdited", message);

        _logger.LogInformation("User {UserId} edited message {MessageId} in channel {ChannelId}",
            userId, messageId, channelId);
    }

    /// <summary>
    /// Delete a message
    /// </summary>
    public async Task DeleteMessage(string channelId, string messageId)
    {
        var userId = GetUserId();

        try
        {
            await _messageService.DeleteMessageAsync(Guid.Parse(messageId), userId);

            // Broadcast deletion to all users in the channel
            await Clients.Group(channelId).SendAsync("MessageDeleted", messageId);

            _logger.LogInformation("User {UserId} deleted message {MessageId} in channel {ChannelId}",
                userId, messageId, channelId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "User {UserId} failed to delete message {MessageId}", userId, messageId);
            await Clients.Caller.SendAsync("Error", $"Failed to delete message: {ex.Message}");
        }
    }

    /// <summary>
    /// Send typing indicator to a channel
    /// </summary>
    public async Task Typing(string channelId)
    {
        var userId = GetUserId();
        var username = Context.User?.FindFirstValue(ClaimTypes.Name)
            ?? Context.User?.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.UniqueName)
            ?? "Unknown";

        // Broadcast to others in the channel (not to self)
        await Clients.OthersInGroup(channelId).SendAsync("UserTyping", new { userId, username, channelId });

        _logger.LogDebug("User {UserId} is typing in channel {ChannelId}", userId, channelId);
    }

    /// <summary>
    /// Stop typing indicator for a channel
    /// </summary>
    public async Task StopTyping(string channelId)
    {
        var userId = GetUserId();

        // Broadcast to others in the channel (not to self)
        await Clients.OthersInGroup(channelId).SendAsync("UserStoppedTyping", new { userId, channelId });

        _logger.LogDebug("User {UserId} stopped typing in channel {ChannelId}", userId, channelId);
    }

    // ==================== REACTION METHODS ====================

    /// <summary>
    /// Add a reaction to a message
    /// </summary>
    public async Task AddReaction(string messageId, AddReactionDto dto)
    {
        var userId = GetUserId();

        try
        {
            var reaction = await _reactionService.AddReactionAsync(Guid.Parse(messageId), userId, dto);

            // Get message to find channel for broadcasting
            var message = await _messageService.GetMessageByIdAsync(Guid.Parse(messageId), userId);

            // Broadcast to all users in the channel
            await Clients.Group(message.ChannelId.ToString()).SendAsync("ReactionAdded", reaction);

            _logger.LogInformation("User {UserId} added reaction {Emoji} to message {MessageId}",
                userId, dto.Emoji, messageId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "User {UserId} failed to add reaction to message {MessageId}", userId, messageId);
            await Clients.Caller.SendAsync("Error", $"Failed to add reaction: {ex.Message}");
        }
    }

    /// <summary>
    /// Remove a reaction from a message
    /// </summary>
    public async Task RemoveReaction(string messageId, string emoji)
    {
        var userId = GetUserId();

        try
        {
            await _reactionService.RemoveReactionAsync(Guid.Parse(messageId), userId, emoji);

            // Get message to find channel for broadcasting
            var message = await _messageService.GetMessageByIdAsync(Guid.Parse(messageId), userId);

            // Broadcast to all users in the channel
            await Clients.Group(message.ChannelId.ToString()).SendAsync("ReactionRemoved", new
            {
                messageId = Guid.Parse(messageId),
                userId = userId.ToString(),
                emoji
            });

            _logger.LogInformation("User {UserId} removed reaction {Emoji} from message {MessageId}",
                userId, emoji, messageId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "User {UserId} failed to remove reaction from message {MessageId}", userId, messageId);
            await Clients.Caller.SendAsync("Error", $"Failed to remove reaction: {ex.Message}");
        }
    }

    // ==================== VOICE CHANNEL METHODS ====================

    /// <summary>
    /// Join a voice channel (shows user as active in voice, separate from text message subscription)
    /// Returns LiveKit token for WebRTC connection
    /// </summary>
    public async Task<VoiceJoinResponseDto> JoinVoiceChannel(string channelId)
    {
        var userId = GetUserId();
        var username = Context.User?.FindFirstValue(ClaimTypes.Name)
            ?? Context.User?.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.UniqueName)
            ?? "Unknown";
        var displayName = Context.User?.FindFirstValue("displayName") ?? username;

        try
        {
            var channelGuid = Guid.Parse(channelId);

            // Get user's status from database
            var user = await _context.Users.FindAsync(userId);
            var status = user?.Status ?? Models.Entities.UserStatus.Online;

            // Get channel to find guild ID for broadcasting
            var channel = await _channelService.GetChannelByIdAsync(channelGuid, userId);
            if (channel == null)
            {
                throw new Exception("Channel not found");
            }

            // Generate LiveKit token
            var tokenResponse = await _voiceService.GenerateTokenAsync(userId, username, channelGuid);

            // Add to voice-specific SignalR group
            await Groups.AddToGroupAsync(Context.ConnectionId, $"voice_{channelId}");

            _logger.LogInformation("User {UserId} joined voice channel {ChannelId} in guild {GuildId}",
                userId, channelId, channel.GuildId);

            // Prepare broadcast data with status field
            var joinData = new
            {
                userId = userId.ToString(),
                username,
                displayName,
                channelId,
                isMuted = false,
                isDeafened = false,
                status = (int)status
            };

            // Add user to in-memory tracking (thread-safe)
            lock (_voiceChannelUsers)
            {
                if (!_voiceChannelUsers.ContainsKey(channelId))
                {
                    _voiceChannelUsers[channelId] = new HashSet<VoiceChannelUserInfo>();
                }

                var userInfo = new VoiceChannelUserInfo
                {
                    UserId = userId.ToString(),
                    Username = username,
                    DisplayName = displayName,
                    IsMuted = false,
                    IsDeafened = false,
                    Status = (int)status,
                    GuildId = channel.GuildId.ToString()
                };

                _voiceChannelUsers[channelId].Remove(userInfo); // Remove if exists (update case)
                _voiceChannelUsers[channelId].Add(userInfo);
            }

            // Broadcast to voice group AND guild group so all guild members viewing sidebar receive the update
            await Clients.Group($"voice_{channelId}").SendAsync("UserJoinedVoiceChannel", joinData);
            await Clients.Group($"guild_{channel.GuildId}").SendAsync("UserJoinedVoiceChannel", joinData);

            return new VoiceJoinResponseDto
            {
                Success = true,
                ChannelId = channelId,
                LiveKitToken = tokenResponse.Token,
                LiveKitUrl = tokenResponse.Url,
                RoomName = tokenResponse.RoomName,
                VoiceUsers = new List<VoiceUserDto>() // Will be populated from frontend state
            };
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "User {UserId} failed to join voice channel {ChannelId}", userId, channelId);
            await Clients.Caller.SendAsync("Error", $"Failed to join voice channel: {ex.Message}");

            return new VoiceJoinResponseDto
            {
                Success = false,
                Error = ex.Message,
                ChannelId = channelId
            };
        }
    }

    /// <summary>
    /// Leave a voice channel
    /// </summary>
    public async Task LeaveVoiceChannel(string channelId)
    {
        var userId = GetUserId();

        try
        {
            // Get channel to find guild ID for broadcasting
            var channel = await _channelService.GetChannelByIdAsync(Guid.Parse(channelId), userId);

            _logger.LogInformation("User {UserId} left voice channel {ChannelId}", userId, channelId);

            var leaveData = new
            {
                userId = userId.ToString(),
                channelId
            };

            // Broadcast to voice group AND guild group so all guild members see the update
            // Note: Broadcast BEFORE removing from group so the leaving user also gets notified
            await Clients.Group($"voice_{channelId}").SendAsync("UserLeftVoiceChannel", leaveData);
            if (channel != null)
            {
                await Clients.Group($"guild_{channel.GuildId}").SendAsync("UserLeftVoiceChannel", leaveData);
            }

            // Remove user from in-memory tracking (thread-safe)
            lock (_voiceChannelUsers)
            {
                if (_voiceChannelUsers.ContainsKey(channelId))
                {
                    var userToRemove = new VoiceChannelUserInfo { UserId = userId.ToString() };
                    _voiceChannelUsers[channelId].Remove(userToRemove);

                    // Clean up empty channels
                    if (_voiceChannelUsers[channelId].Count == 0)
                    {
                        _voiceChannelUsers.Remove(channelId);
                    }
                }
            }

            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"voice_{channelId}");

            await Clients.Caller.SendAsync("LeftVoiceChannel", channelId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Error leaving voice channel {ChannelId}: {Error}", channelId, ex.Message);
            // Still try to remove from group even if there's an error
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"voice_{channelId}");
            await Clients.Caller.SendAsync("LeftVoiceChannel", channelId);
        }
    }

    /// <summary>
    /// Update voice state (mute/deafen status)
    /// </summary>
    public async Task UpdateVoiceState(string channelId, bool isMuted, bool isDeafened)
    {
        var userId = GetUserId();

        _logger.LogDebug("User {UserId} updated voice state in channel {ChannelId}: Muted={IsMuted}, Deafened={IsDeafened}",
            userId, channelId, isMuted, isDeafened);

        var stateData = new
        {
            userId = userId.ToString(),
            channelId,
            isMuted,
            isDeafened
        };

        // Update in-memory tracking (thread-safe)
        lock (_voiceChannelUsers)
        {
            if (_voiceChannelUsers.ContainsKey(channelId))
            {
                var userInfo = _voiceChannelUsers[channelId]
                    .FirstOrDefault(u => u.UserId == userId.ToString());

                if (userInfo != null)
                {
                    userInfo.IsMuted = isMuted;
                    userInfo.IsDeafened = isDeafened;
                }
            }
        }

        // Get channel to find guild ID for broadcasting
        var channel = await _channelService.GetChannelByIdAsync(Guid.Parse(channelId), userId);

        // Broadcast to voice group AND guild group so all guild members see the update
        await Clients.Group($"voice_{channelId}").SendAsync("UserVoiceStateChanged", stateData);
        if (channel != null)
        {
            await Clients.Group($"guild_{channel.GuildId}").SendAsync("UserVoiceStateChanged", stateData);
        }
    }

    /// <summary>
    /// Get all users currently active in a voice channel
    /// </summary>
    public async Task<List<object>> GetVoiceChannelUsers(string channelId)
    {
        var userId = GetUserId();

        _logger.LogDebug("User {UserId} requested active users in voice channel {ChannelId}", userId, channelId);

        // Throws if the user is not a member of the channel's guild
        await _channelService.GetChannelByIdAsync(Guid.Parse(channelId), userId);

        lock (_voiceChannelUsers)
        {
            if (!_voiceChannelUsers.ContainsKey(channelId))
            {
                return new List<object>();
            }

            var users = _voiceChannelUsers[channelId]
                .Select(u => new
                {
                    userId = u.UserId,
                    username = u.Username,
                    displayName = u.DisplayName,
                    isMuted = u.IsMuted,
                    isDeafened = u.IsDeafened,
                    status = u.Status
                })
                .Cast<object>()
                .ToList();

            return users;
        }
    }

    // ==================== DIRECT MESSAGE METHODS ====================

    /// <summary>
    /// Join a DM channel to receive messages
    /// </summary>
    public async Task JoinDM(string dmId)
    {
        var userId = GetUserId();

        try
        {
            // Verify user has access to the DM channel
            await _dmChannelService.GetDMByIdAsync(userId, Guid.Parse(dmId));

            // Add to DM SignalR group
            await Groups.AddToGroupAsync(Context.ConnectionId, $"dm_{dmId}");

            _logger.LogInformation("User {UserId} joined DM {DmId}", userId, dmId);

            await Clients.Caller.SendAsync("JoinedDM", dmId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "User {UserId} failed to join DM {DmId}", userId, dmId);
            await Clients.Caller.SendAsync("Error", $"Failed to join DM: {ex.Message}");
        }
    }

    /// <summary>
    /// Leave a DM channel
    /// </summary>
    public async Task LeaveDM(string dmId)
    {
        var userId = GetUserId();

        await Groups.RemoveFromGroupAsync(Context.ConnectionId, $"dm_{dmId}");

        _logger.LogInformation("User {UserId} left DM {DmId}", userId, dmId);

        await Clients.Caller.SendAsync("LeftDM", dmId);
    }

    /// <summary>
    /// Send typing indicator to a DM channel
    /// </summary>
    public async Task TypingInDM(string dmId)
    {
        var userId = GetUserId();
        var username = Context.User?.FindFirstValue(ClaimTypes.Name)
            ?? Context.User?.FindFirstValue(System.IdentityModel.Tokens.Jwt.JwtRegisteredClaimNames.UniqueName)
            ?? "Unknown";

        // Broadcast to the other user in the DM (not to self)
        await Clients.OthersInGroup($"dm_{dmId}").SendAsync("DMUserTyping", new { userId, username, dmId });

        _logger.LogDebug("User {UserId} is typing in DM {DmId}", userId, dmId);
    }

    /// <summary>
    /// Stop typing indicator for a DM channel
    /// </summary>
    public async Task StopTypingInDM(string dmId)
    {
        var userId = GetUserId();

        // Broadcast to the other user in the DM (not to self)
        await Clients.OthersInGroup($"dm_{dmId}").SendAsync("DMUserStoppedTyping", new { userId, dmId });

        _logger.LogDebug("User {UserId} stopped typing in DM {DmId}", userId, dmId);
    }

    // ==================== PIN METHODS ====================

    /// <summary>
    /// Pin a message in a channel
    /// </summary>
    public async Task PinMessage(string channelId, string messageId)
    {
        var userId = GetUserId();

        try
        {
            var message = await _messageService.PinMessageAsync(Guid.Parse(channelId), Guid.Parse(messageId), userId);

            // Broadcast to all users in the channel
            await Clients.Group(channelId).SendAsync("MessagePinned", message);

            _logger.LogInformation("User {UserId} pinned message {MessageId} in channel {ChannelId}",
                userId, messageId, channelId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "User {UserId} failed to pin message {MessageId}", userId, messageId);
            await Clients.Caller.SendAsync("Error", $"Failed to pin message: {ex.Message}");
        }
    }

    /// <summary>
    /// Unpin a message from a channel
    /// </summary>
    public async Task UnpinMessage(string channelId, string messageId)
    {
        var userId = GetUserId();

        try
        {
            await _messageService.UnpinMessageAsync(Guid.Parse(channelId), Guid.Parse(messageId), userId);

            // Broadcast to all users in the channel
            await Clients.Group(channelId).SendAsync("MessageUnpinned", new
            {
                messageId = Guid.Parse(messageId),
                channelId
            });

            _logger.LogInformation("User {UserId} unpinned message {MessageId} in channel {ChannelId}",
                userId, messageId, channelId);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "User {UserId} failed to unpin message {MessageId}", userId, messageId);
            await Clients.Caller.SendAsync("Error", $"Failed to unpin message: {ex.Message}");
        }
    }
}

