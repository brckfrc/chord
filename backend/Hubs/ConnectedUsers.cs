using System.Collections.Concurrent;
using ChordAPI.Models.DTOs;
using ChordAPI.Models.Entities;

namespace ChordAPI.Hubs;

/// <summary>
/// Users with an open PresenceHub connection. The status in the database is the one the user
/// chose and survives a disconnect, so it does not tell whether the user is online.
/// </summary>
// In-memory like the voice channel users in ChatHub.
// TODO: Migrate to Redis when scaling to multiple instances
public static class ConnectedUsers
{
    // userId -> open connections (one per tab or device)
    private static readonly ConcurrentDictionary<Guid, int> _connections = new();

    public static void Add(Guid userId) => _connections.AddOrUpdate(userId, 1, (_, count) => count + 1);

    /// <summary>
    /// Returns true if this was the user's last connection
    /// </summary>
    public static bool Remove(Guid userId)
    {
        var remaining = _connections.AddOrUpdate(userId, 0, (_, count) => Math.Max(0, count - 1));
        // Removes the entry only if it is still 0, the user may be reconnecting right now
        _connections.TryRemove(new KeyValuePair<Guid, int>(userId, 0));
        return remaining == 0;
    }

    public static bool Contains(Guid userId) => _connections.TryGetValue(userId, out var count) && count > 0;

    /// <summary>
    /// Shows the user as offline unless connected
    /// </summary>
    public static PublicUserDto WithCurrentStatus(this PublicUserDto user)
    {
        if (!Contains(user.Id))
        {
            user.Status = UserStatus.Offline;
        }

        return user;
    }
}
