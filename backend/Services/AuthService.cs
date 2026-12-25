using System.Security.Cryptography;
using System.Text;
using ChordAPI.Data;
using ChordAPI.Models.DTOs;
using ChordAPI.Models.Entities;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using ChordAPI.Hubs;
using ChordAPI.Mappings;

namespace ChordAPI.Services;

public class AuthService : IAuthService
{
    private readonly AppDbContext _context;
    private readonly IJwtService _jwtService;
    private readonly IHubContext<PresenceHub> _presenceHub;
    private readonly ILogger<AuthService> _logger;

    public AuthService(
        AppDbContext context,
        IJwtService jwtService,
        IHubContext<PresenceHub> presenceHub,
        ILogger<AuthService> logger)
    {
        _context = context;
        _jwtService = jwtService;
        _presenceHub = presenceHub;
        _logger = logger;
    }

    public async Task<TokenResponseDto> RegisterAsync(RegisterDto dto)
    {
        // Check if username already exists
        if (await _context.Users.AnyAsync(u => u.Username.ToLower() == dto.Username.ToLower()))
        {
            throw new InvalidOperationException("Username already exists");
        }

        // Check if email already exists
        if (await _context.Users.AnyAsync(u => u.Email.ToLower() == dto.Email.ToLower()))
        {
            throw new InvalidOperationException("Email already exists");
        }

        // Hash password
        var passwordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password);

        // Create user
        var user = new User
        {
            Id = Guid.NewGuid(),
            Username = dto.Username,
            Email = dto.Email.ToLower(),
            PasswordHash = passwordHash,
            DisplayName = dto.DisplayName ?? dto.Username,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _context.Users.Add(user);
        await _context.SaveChangesAsync();

        _logger.LogInformation("New user registered: {Username} ({UserId})", user.Username, user.Id);

        // Generate tokens
        return await GenerateTokenResponseAsync(user);
    }

    public async Task<TokenResponseDto> LoginAsync(LoginDto dto)
    {
        // Find user by email or username
        var user = await _context.Users
            .FirstOrDefaultAsync(u => 
                u.Email.ToLower() == dto.EmailOrUsername.ToLower() || 
                u.Username.ToLower() == dto.EmailOrUsername.ToLower());

        if (user == null)
        {
            throw new UnauthorizedAccessException("Invalid credentials");
        }

        // Verify password
        if (!BCrypt.Net.BCrypt.Verify(dto.Password, user.PasswordHash))
        {
            throw new UnauthorizedAccessException("Invalid credentials");
        }

        // Update last seen
        user.LastSeenAt = DateTime.UtcNow;
        await _context.SaveChangesAsync();

        _logger.LogInformation("User logged in: {Username} ({UserId})", user.Username, user.Id);

        // Generate tokens
        return await GenerateTokenResponseAsync(user);
    }

    public async Task<TokenResponseDto> RefreshTokenAsync(string refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            throw new UnauthorizedAccessException("Invalid refresh token");
        }

        var user = await FindByRefreshTokenAsync(refreshToken);

        if (user == null)
        {
            throw new UnauthorizedAccessException("Invalid refresh token");
        }

        // Check if refresh token is expired
        if (user.RefreshTokenExpiresAt == null || user.RefreshTokenExpiresAt < DateTime.UtcNow)
        {
            throw new UnauthorizedAccessException("Refresh token expired");
        }

        _logger.LogInformation("Token refreshed for user: {Username} ({UserId})", user.Username, user.Id);

        // Generate new tokens
        return await GenerateTokenResponseAsync(user);
    }

    public async Task LogoutAsync(string? refreshToken)
    {
        if (string.IsNullOrWhiteSpace(refreshToken))
        {
            return;
        }

        var user = await FindByRefreshTokenAsync(refreshToken);

        // Not found: already logged out, or another device has signed in since
        if (user == null)
        {
            return;
        }

        user.RefreshToken = null;
        user.RefreshTokenExpiresAt = null;
        await _context.SaveChangesAsync();

        _logger.LogInformation("User logged out: {Username} ({UserId})", user.Username, user.Id);
    }

    public async Task<UserDto?> GetCurrentUserAsync(Guid userId)
    {
        var user = await _context.Users.FindAsync(userId);
        
        if (user == null)
        {
            return null;
        }

        // Update last seen
        user.LastSeenAt = DateTime.UtcNow;
        
        // DON'T change status here - let PresenceHub handle it
        // Status should only be changed by:
        // 1. User explicitly setting it (UpdateStatusAsync)
        // 2. PresenceHub.OnConnectedAsync (when user connects - only Offline -> Online)
        // 3. PresenceHub.OnDisconnectedAsync (when user disconnects - but we preserve it now)
        // This prevents race conditions and ensures status is only managed in one place
        
        await _context.SaveChangesAsync();

        return user.ToDto();
    }

    public async Task<UserDto> UpdateStatusAsync(Guid userId, UpdateStatusDto dto)
    {
        var user = await _context.Users.FindAsync(userId);
        
        if (user == null)
        {
            throw new KeyNotFoundException("User not found");
        }

        user.Status = dto.Status;
        user.CustomStatus = dto.CustomStatus;
        user.UpdatedAt = DateTime.UtcNow;

        await _context.SaveChangesAsync();

        _logger.LogInformation("User {UserId} updated status to {Status} with custom status: {CustomStatus}",
            userId, dto.Status, dto.CustomStatus);

        // Broadcast status change via SignalR
        await _presenceHub.Clients.All.SendAsync("UserStatusChanged", new
        {
            userId = userId.ToString(),
            status = (int)dto.Status,
            customStatus = dto.CustomStatus
        });

        return user.ToDto();
    }

    private async Task<TokenResponseDto> GenerateTokenResponseAsync(User user)
    {
        var accessToken = _jwtService.GenerateAccessToken(user);
        var refreshToken = _jwtService.GenerateRefreshToken();

        var expiryMinutes = int.Parse(Environment.GetEnvironmentVariable("JWT_EXPIRY_MINUTES") ?? "60");
        var refreshExpiryDays = int.Parse(Environment.GetEnvironmentVariable("JWT_REFRESH_TOKEN_EXPIRY_DAYS") ?? "7");

        // Save the refresh token's hash to the database
        user.RefreshToken = HashRefreshToken(refreshToken);
        user.RefreshTokenExpiresAt = DateTime.UtcNow.AddDays(refreshExpiryDays);
        await _context.SaveChangesAsync();

        return new TokenResponseDto
        {
            AccessToken = accessToken,
            RefreshToken = refreshToken,
            ExpiresAt = DateTime.UtcNow.AddMinutes(expiryMinutes),
            User = user.ToDto()
        };
    }

    // Only a hash of the refresh token is stored. The prefix tells it apart from tokens saved
    // before hashing, which keep working until their next refresh.
    private const string RefreshTokenHashPrefix = "sha256:";

    private static string HashRefreshToken(string refreshToken)
    {
        return RefreshTokenHashPrefix + Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(refreshToken)));
    }

    private async Task<User?> FindByRefreshTokenAsync(string refreshToken)
    {
        // A stored hash is not a token
        if (refreshToken.StartsWith(RefreshTokenHashPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var hash = HashRefreshToken(refreshToken);
        return await _context.Users
            .FirstOrDefaultAsync(u => u.RefreshToken == hash || u.RefreshToken == refreshToken);
    }
}
