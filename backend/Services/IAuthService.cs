using ChordAPI.Models.DTOs;

namespace ChordAPI.Services;

public interface IAuthService
{
    Task<TokenResponseDto> RegisterAsync(RegisterDto dto);
    Task<TokenResponseDto> LoginAsync(LoginDto dto);
    Task<TokenResponseDto> RefreshTokenAsync(string refreshToken);

    /// <summary>
    /// End the session this refresh token belongs to. Unknown tokens are ignored.
    /// </summary>
    Task LogoutAsync(string? refreshToken);
    Task<UserDto?> GetCurrentUserAsync(Guid userId);
    Task<UserDto> UpdateStatusAsync(Guid userId, UpdateStatusDto dto);
}

