using ChordAPI.Models.Entities;

namespace ChordAPI.Models.DTOs;

/// <summary>
/// User information that other users may see. UserDto is for the user's own account.
/// </summary>
public class PublicUserDto
{
    public Guid Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public string? DisplayName { get; set; }

    /// <summary>
    /// Always empty. Installed mobile clients require the field to be present.
    /// </summary>
    public string Email => string.Empty;

    public string? AvatarUrl { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastSeenAt { get; set; }
    public UserStatus Status { get; set; }
    public string? CustomStatus { get; set; }
}
