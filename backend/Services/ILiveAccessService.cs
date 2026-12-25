namespace ChordAPI.Services;

/// <summary>
/// Ends the live connections (messages, voice) a user got through a guild membership
/// </summary>
public interface ILiveAccessService
{
    Task EndGuildAccessAsync(Guid guildId, Guid userId);
}
