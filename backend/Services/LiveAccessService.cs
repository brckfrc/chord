using ChordAPI.Data;
using ChordAPI.Hubs;
using ChordAPI.Models.Entities;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;

namespace ChordAPI.Services;

/// <inheritdoc />
public class LiveAccessService : ILiveAccessService
{
    private readonly AppDbContext _context;
    private readonly IHubContext<ChatHub> _chatHub;
    private readonly IVoiceService _voiceService;

    public LiveAccessService(AppDbContext context, IHubContext<ChatHub> chatHub, IVoiceService voiceService)
    {
        _context = context;
        _chatHub = chatHub;
        _voiceService = voiceService;
    }

    /// <inheritdoc />
    public async Task EndGuildAccessAsync(Guid guildId, Guid userId)
    {
        var channels = await _context.Channels
            .Where(c => c.GuildId == guildId)
            .Select(c => new { c.Id, c.Type })
            .ToListAsync();

        // SignalR checks membership only when a connection joins a group
        var groups = channels
            .SelectMany(c => new[] { c.Id.ToString(), $"voice_{c.Id}" })
            .Append($"guild_{guildId}")
            .ToList();
        foreach (var connectionId in ChatHub.GetConnectionIds(userId))
        {
            await Task.WhenAll(groups.Select(g => _chatHub.Groups.RemoveFromGroupAsync(connectionId, g)));
        }

        await Task.WhenAll(channels
            .Where(c => c.Type == ChannelType.Voice)
            .Select(c => _voiceService.RemoveParticipantAsync(userId, c.Id)));
    }
}
