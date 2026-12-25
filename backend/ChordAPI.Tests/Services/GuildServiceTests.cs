using ChordAPI.Data;
using ChordAPI.Hubs;
using ChordAPI.Models.DTOs;
using ChordAPI.Models.Entities;
using ChordAPI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace ChordAPI.Tests.Services;

public class GuildServiceTests : IDisposable
{
    private readonly AppDbContext _context;
    private readonly Mock<ILogger<GuildService>> _loggerMock;
    private readonly Mock<IChannelService> _channelServiceMock;
    private readonly Mock<IRoleService> _roleServiceMock;
    private readonly Mock<IAuditLogService> _auditLogServiceMock;
    private readonly GuildService _guildService;

    public GuildServiceTests()
    {
        // Setup InMemory database
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options;
        _context = new AppDbContext(options);

        // Setup mocks
        _loggerMock = new Mock<ILogger<GuildService>>();
        _channelServiceMock = new Mock<IChannelService>();
        _roleServiceMock = new Mock<IRoleService>();
        _auditLogServiceMock = new Mock<IAuditLogService>();
        
        // Setup audit log mock
        _auditLogServiceMock.Setup(x => x.LogActionAsync(
            It.IsAny<Guid>(), It.IsAny<AuditAction>(), It.IsAny<string>(),
            It.IsAny<Guid?>(), It.IsAny<object?>(), It.IsAny<Guid?>(),
            It.IsAny<string?>(), It.IsAny<string?>()))
            .Returns(Task.CompletedTask);

        // Create service
        _guildService = new GuildService(
            _context,
            _loggerMock.Object,
            _channelServiceMock.Object,
            _roleServiceMock.Object,
            _auditLogServiceMock.Object
        );
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    [Fact]
    public async Task CreateGuildAsync_ValidGuild_ReturnsGuildResponseDto()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var createDto = new CreateGuildDto
        {
            Name = "Test Guild",
            Description = "Test Description",
            IconUrl = "https://example.com/icon.png"
        };

        var user = new User
        {
            Id = userId,
            Username = "testuser",
            Email = "test@example.com",
            PasswordHash = "hash",
            CreatedAt = DateTime.UtcNow
        };
        _context.Users.Add(user);
        await _context.SaveChangesAsync();

        // Act
        var result = await _guildService.CreateGuildAsync(userId, createDto);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(createDto.Name, result.Name);
        Assert.Equal(createDto.Description, result.Description);
        Assert.Equal(userId, result.OwnerId);

        // Verify guild was added to database
        var guildInDb = await _context.Guilds.FirstOrDefaultAsync(g => g.Name == createDto.Name);
        Assert.NotNull(guildInDb);

        // Verify owner was added as member
        var memberInDb = await _context.GuildMembers
            .FirstOrDefaultAsync(m => m.GuildId == guildInDb.Id && m.UserId == userId);
        Assert.NotNull(memberInDb);
    }

    [Fact]
    public async Task GetUserGuildsAsync_UserWithGuilds_ReturnsGuildList()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Username = "testuser",
            Email = "test@example.com",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("password"),
            DisplayName = "Test User",
            CreatedAt = DateTime.UtcNow
        };
        _context.Users.Add(user);

        var guild1 = new Guild
        {
            Id = Guid.NewGuid(),
            Name = "Guild 1",
            OwnerId = userId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        var guild2 = new Guild
        {
            Id = Guid.NewGuid(),
            Name = "Guild 2",
            OwnerId = userId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _context.Guilds.AddRange(guild1, guild2);
        _context.GuildMembers.AddRange(
            new GuildMember { GuildId = guild1.Id, UserId = userId, JoinedAt = DateTime.UtcNow },
            new GuildMember { GuildId = guild2.Id, UserId = userId, JoinedAt = DateTime.UtcNow }
        );
        await _context.SaveChangesAsync();

        // Act
        var result = await _guildService.GetUserGuildsAsync(userId);

        // Assert
        Assert.NotNull(result);
        var guilds = result.ToList();
        Assert.Equal(2, guilds.Count);
        Assert.Contains(guilds, g => g.Name == "Guild 1");
        Assert.Contains(guilds, g => g.Name == "Guild 2");
    }

    [Fact]
    public async Task GetUserGuildsAsync_UserWithoutGuilds_ReturnsEmptyList()
    {
        // Arrange
        var userId = Guid.NewGuid();

        // Act
        var result = await _guildService.GetUserGuildsAsync(userId);

        // Assert
        Assert.NotNull(result);
        Assert.Empty(result);
    }

    [Fact]
    public async Task GetGuildByIdAsync_ExistingGuild_ReturnsGuildResponseDto()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var guildId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Username = "testuser",
            Email = "test@example.com",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("password"),
            DisplayName = "Test User",
            CreatedAt = DateTime.UtcNow
        };
        _context.Users.Add(user);

        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = userId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _context.Guilds.Add(guild);
        _context.GuildMembers.Add(new GuildMember
        {
            GuildId = guildId,
            UserId = userId,
            JoinedAt = DateTime.UtcNow
        });
        await _context.SaveChangesAsync();

        // Act
        var result = await _guildService.GetGuildByIdAsync(guildId, userId);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(guildId, result.Id);
        Assert.Equal("Test Guild", result.Name);
    }

    [Fact]
    public async Task GetGuildByIdAsync_NonExistentGuild_ThrowsUnauthorizedAccessException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var nonExistentGuildId = Guid.NewGuid();

        // Act & Assert
        // Service checks membership first, so UnauthorizedAccessException is thrown
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _guildService.GetGuildByIdAsync(nonExistentGuildId, userId)
        );
    }

    [Fact]
    public async Task GetGuildByIdAsync_UnauthorizedUser_ThrowsUnauthorizedAccessException()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var unauthorizedUserId = Guid.NewGuid();
        var guildId = Guid.NewGuid();
        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = ownerId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };

        _context.Guilds.Add(guild);
        _context.GuildMembers.Add(new GuildMember
        {
            GuildId = guildId,
            UserId = ownerId,
            JoinedAt = DateTime.UtcNow
        });
        await _context.SaveChangesAsync();

        // Act & Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _guildService.GetGuildByIdAsync(guildId, unauthorizedUserId)
        );
    }

    [Fact]
    public async Task UpdateGuildAsync_OwnerUpdate_UpdatesGuild()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var user = new User
        {
            Id = userId,
            Username = "owner",
            Email = "owner@example.com",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("password"),
            DisplayName = "Owner",
            CreatedAt = DateTime.UtcNow
        };
        _context.Users.Add(user);

        var guildId = Guid.NewGuid();
        var guild = new Guild
        {
            Id = guildId,
            Name = "Old Name",
            Description = "Old Description",
            OwnerId = userId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Guilds.Add(guild);
        await _context.SaveChangesAsync();

        var updateDto = new UpdateGuildDto
        {
            Name = "New Name",
            Description = "New Description",
            IconUrl = "http://example.com/icon.png"
        };

        // Act
        var result = await _guildService.UpdateGuildAsync(guildId, userId, updateDto);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("New Name", result.Name);
        Assert.Equal("New Description", result.Description);
        Assert.Equal("http://example.com/icon.png", result.IconUrl);

        var updatedGuild = await _context.Guilds.FindAsync(guildId);
        Assert.Equal("New Name", updatedGuild!.Name);
    }

    [Fact]
    public async Task UpdateGuildAsync_GuildNotFound_ThrowsKeyNotFoundException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var nonExistentGuildId = Guid.NewGuid();
        var updateDto = new UpdateGuildDto
        {
            Name = "New Name",
            Description = "New Description"
        };

        // Act & Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => _guildService.UpdateGuildAsync(nonExistentGuildId, userId, updateDto)
        );
    }

    [Fact]
    public async Task UpdateGuildAsync_NonOwnerUpdate_ThrowsUnauthorizedAccessException()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var guildId = Guid.NewGuid();

        var owner = new User
        {
            Id = ownerId,
            Username = "owner",
            Email = "owner@example.com",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("password"),
            DisplayName = "Owner",
            CreatedAt = DateTime.UtcNow
        };
        _context.Users.Add(owner);

        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = ownerId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Guilds.Add(guild);
        await _context.SaveChangesAsync();

        var updateDto = new UpdateGuildDto
        {
            Name = "New Name",
            Description = "New Description"
        };

        // Act & Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _guildService.UpdateGuildAsync(guildId, otherUserId, updateDto)
        );
    }

    [Fact]
    public async Task DeleteGuildAsync_OwnerDelete_DeletesGuild()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var guildId = Guid.NewGuid();
        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = userId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Guilds.Add(guild);
        await _context.SaveChangesAsync();

        // Act
        await _guildService.DeleteGuildAsync(guildId, userId);

        // Assert
        var deletedGuild = await _context.Guilds.FindAsync(guildId);
        Assert.Null(deletedGuild);
    }

    [Fact]
    public async Task DeleteGuildAsync_GuildNotFound_ThrowsKeyNotFoundException()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var nonExistentGuildId = Guid.NewGuid();

        // Act & Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => _guildService.DeleteGuildAsync(nonExistentGuildId, userId)
        );
    }

    [Fact]
    public async Task DeleteGuildAsync_NonOwnerDelete_ThrowsUnauthorizedAccessException()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var guildId = Guid.NewGuid();
        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = ownerId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Guilds.Add(guild);
        await _context.SaveChangesAsync();

        // Act & Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _guildService.DeleteGuildAsync(guildId, otherUserId)
        );
    }

    [Fact]
    public async Task AddMemberAsync_ValidMember_AddsMember()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var newUserId = Guid.NewGuid();
        var guildId = Guid.NewGuid();

        var owner = new User
        {
            Id = ownerId,
            Username = "owner",
            Email = "owner@example.com",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("password"),
            DisplayName = "Owner",
            CreatedAt = DateTime.UtcNow
        };
        var newUser = new User
        {
            Id = newUserId,
            Username = "newuser",
            Email = "newuser@example.com",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("password"),
            DisplayName = "New User",
            CreatedAt = DateTime.UtcNow
        };
        _context.Users.AddRange(owner, newUser);

        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = ownerId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Guilds.Add(guild);
        await _context.SaveChangesAsync();

        _roleServiceMock
            .Setup(x => x.AssignGeneralRoleAsync(It.IsAny<Guid>(), It.IsAny<Guid>()))
            .Returns(Task.CompletedTask);

        // Act
        var result = await _guildService.AddMemberAsync(guildId, ownerId, newUserId);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(newUserId, result.UserId);
        Assert.Equal(guildId, result.GuildId);
        Assert.Equal("Member", result.Role);

        var member = await _context.GuildMembers
            .FirstOrDefaultAsync(gm => gm.GuildId == guildId && gm.UserId == newUserId);
        Assert.NotNull(member);
    }

    [Fact]
    public async Task AddMemberAsync_GuildNotFound_ThrowsKeyNotFoundException()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var userIdToAdd = Guid.NewGuid();
        var nonExistentGuildId = Guid.NewGuid();

        // Act & Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => _guildService.AddMemberAsync(nonExistentGuildId, ownerId, userIdToAdd)
        );
    }

    [Fact]
    public async Task AddMemberAsync_NotOwner_ThrowsUnauthorizedAccessException()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var nonOwnerId = Guid.NewGuid();
        var userIdToAdd = Guid.NewGuid();
        var guildId = Guid.NewGuid();
        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = ownerId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Guilds.Add(guild);
        await _context.SaveChangesAsync();

        // Act & Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _guildService.AddMemberAsync(guildId, nonOwnerId, userIdToAdd)
        );
    }

    [Fact]
    public async Task AddMemberAsync_AlreadyMember_ThrowsInvalidOperationException()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var existingUserId = Guid.NewGuid();
        var guildId = Guid.NewGuid();

        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = ownerId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Guilds.Add(guild);

        var existingMember = new GuildMember
        {
            GuildId = guildId,
            UserId = existingUserId,
            JoinedAt = DateTime.UtcNow
        };
        _context.GuildMembers.Add(existingMember);
        await _context.SaveChangesAsync();

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _guildService.AddMemberAsync(guildId, ownerId, existingUserId)
        );
    }

    [Fact]
    public async Task RemoveMemberAsync_OwnerRemovesMember_RemovesMember()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var guildId = Guid.NewGuid();

        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = ownerId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Guilds.Add(guild);

        var member = new GuildMember
        {
            GuildId = guildId,
            UserId = memberId,
            JoinedAt = DateTime.UtcNow
        };
        _context.GuildMembers.Add(member);
        await _context.SaveChangesAsync();

        // Act
        await _guildService.RemoveMemberAsync(guildId, ownerId, memberId);

        // Assert
        var removedMember = await _context.GuildMembers
            .FirstOrDefaultAsync(gm => gm.GuildId == guildId && gm.UserId == memberId);
        Assert.Null(removedMember);
    }

    [Fact]
    public async Task RemoveMemberAsync_Unauthorized_ThrowsUnauthorizedAccessException()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var otherUserId = Guid.NewGuid();
        var guildId = Guid.NewGuid();

        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = ownerId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Guilds.Add(guild);

        var member = new GuildMember
        {
            GuildId = guildId,
            UserId = memberId,
            JoinedAt = DateTime.UtcNow
        };
        _context.GuildMembers.Add(member);
        await _context.SaveChangesAsync();

        // Act & Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _guildService.RemoveMemberAsync(guildId, otherUserId, memberId)
        );
    }

    [Fact]
    public async Task RemoveMemberAsync_MemberNotFound_ThrowsKeyNotFoundException()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var nonExistentMemberId = Guid.NewGuid();
        var guildId = Guid.NewGuid();
        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = ownerId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Guilds.Add(guild);
        await _context.SaveChangesAsync();

        // Act & Assert
        await Assert.ThrowsAsync<KeyNotFoundException>(
            () => _guildService.RemoveMemberAsync(guildId, ownerId, nonExistentMemberId)
        );
    }

    [Fact]
    public async Task RemoveMemberAsync_OwnerRemovesSelf_ThrowsInvalidOperationException()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var guildId = Guid.NewGuid();

        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = ownerId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Guilds.Add(guild);
        await _context.SaveChangesAsync();

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _guildService.RemoveMemberAsync(guildId, ownerId, ownerId)
        );
    }

    [Fact]
    public async Task GetGuildMembersAsync_GuildWithMembers_ReturnsMemberList()
    {
        // Arrange
        var userId = Guid.NewGuid();
        var guildId = Guid.NewGuid();

        var user1 = new User
        {
            Id = userId,
            Username = "user1",
            Email = "user1@example.com",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("password"),
            DisplayName = "User 1",
            CreatedAt = DateTime.UtcNow
        };
        var user2Id = Guid.NewGuid();
        var user2 = new User
        {
            Id = user2Id,
            Username = "user2",
            Email = "user2@example.com",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("password"),
            DisplayName = "User 2",
            CreatedAt = DateTime.UtcNow
        };
        _context.Users.AddRange(user1, user2);

        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = userId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Guilds.Add(guild);

        _context.GuildMembers.AddRange(
            new GuildMember { GuildId = guildId, UserId = userId, JoinedAt = DateTime.UtcNow },
            new GuildMember { GuildId = guildId, UserId = user2Id, JoinedAt = DateTime.UtcNow }
        );
        await _context.SaveChangesAsync();

        // Act
        var result = await _guildService.GetGuildMembersAsync(guildId, userId);

        // Assert
        Assert.NotNull(result);
        var members = result.ToList();
        Assert.Equal(2, members.Count);
    }

    [Fact]
    public async Task GetGuildMembersAsync_FillsRoleFromOwnershipAndPermissions()
    {
        // Arrange
        var guildId = Guid.NewGuid();
        var otherGuildId = Guid.NewGuid();
        var ownerId = Guid.NewGuid();
        var adminId = Guid.NewGuid();
        var moderatorId = Guid.NewGuid();
        var plainId = Guid.NewGuid();

        _context.Users.AddRange(
            CreateUser(ownerId, "owner"),
            CreateUser(adminId, "admin"),
            CreateUser(moderatorId, "moderator"),
            CreateUser(plainId, "plain"));

        // The moderator owns another guild: that must not affect the role in this one
        _context.Guilds.AddRange(
            new Guild { Id = guildId, Name = "Test Guild", OwnerId = ownerId },
            new Guild { Id = otherGuildId, Name = "Other Guild", OwnerId = moderatorId });

        _context.GuildMembers.AddRange(
            new GuildMember { GuildId = guildId, UserId = ownerId },
            new GuildMember { GuildId = guildId, UserId = adminId },
            new GuildMember { GuildId = guildId, UserId = moderatorId },
            new GuildMember { GuildId = guildId, UserId = plainId },
            new GuildMember { GuildId = otherGuildId, UserId = moderatorId });

        var ownerRole = CreateRole(guildId, Role.OwnerRoleName, Role.OwnerPermissions);
        var generalRole = CreateRole(guildId, Role.GeneralRoleName, Role.DefaultGeneralPermissions);
        var adminRole = CreateRole(guildId, "admins",
            (long)(GuildPermission.Administrator | GuildPermission.ManageGuild));
        var moderatorRole = CreateRole(guildId, "moderators",
            (long)(GuildPermission.ManageMessages | GuildPermission.KickMembers));
        var otherOwnerRole = CreateRole(otherGuildId, Role.OwnerRoleName, Role.OwnerPermissions);
        _context.Roles.AddRange(ownerRole, generalRole, adminRole, moderatorRole, otherOwnerRole);

        _context.GuildMemberRoles.AddRange(
            new GuildMemberRole { GuildId = guildId, UserId = ownerId, RoleId = ownerRole.Id },
            new GuildMemberRole { GuildId = guildId, UserId = adminId, RoleId = generalRole.Id },
            new GuildMemberRole { GuildId = guildId, UserId = adminId, RoleId = adminRole.Id },
            new GuildMemberRole { GuildId = guildId, UserId = moderatorId, RoleId = moderatorRole.Id },
            new GuildMemberRole { GuildId = otherGuildId, UserId = moderatorId, RoleId = otherOwnerRole.Id });
        await _context.SaveChangesAsync();
        _context.ChangeTracker.Clear();

        // Act
        var members = (await _guildService.GetGuildMembersAsync(guildId, plainId)).ToList();

        // Assert
        Assert.Equal(4, members.Count);
        Assert.All(members, m => Assert.NotNull(m.User));
        var roles = members.ToDictionary(m => m.UserId, m => m.Role);
        Assert.Equal("Owner", roles[ownerId]);
        Assert.Equal("Admin", roles[adminId]);
        Assert.Equal("Member", roles[moderatorId]);
        Assert.Equal("Member", roles[plainId]);
    }

    private static User CreateUser(Guid id, string username) => new()
    {
        Id = id,
        Username = username,
        Email = $"{username}@example.com",
        PasswordHash = "hash",
        DisplayName = username
    };

    private static Role CreateRole(Guid guildId, string name, long permissions) => new()
    {
        Id = Guid.NewGuid(),
        GuildId = guildId,
        Name = name,
        Permissions = permissions
    };

    [Fact]
    public async Task GetGuildMembersAsync_ShowsOnlyConnectedUsersAsOnline()
    {
        var guildId = Guid.NewGuid();
        var users = new[] { "requester", "connected", "disconnected" }
            .Select(name => CreateUser(Guid.NewGuid(), name)).ToList();
        users.ForEach(u => u.Status = UserStatus.Idle);
        _context.Users.AddRange(users);
        _context.Guilds.Add(new Guild { Id = guildId, Name = "Test Guild", OwnerId = users[0].Id });
        _context.GuildMembers.AddRange(users.Select(u => new GuildMember { GuildId = guildId, UserId = u.Id }));
        await _context.SaveChangesAsync();
        ConnectedUsers.Add(users[1].Id);

        var members = (await _guildService.GetGuildMembersAsync(guildId, users[0].Id))
            .ToDictionary(m => m.UserId, m => m.User!.Status);

        Assert.Equal(UserStatus.Idle, members[users[0].Id]);
        Assert.Equal(UserStatus.Idle, members[users[1].Id]);
        Assert.Equal(UserStatus.Offline, members[users[2].Id]);
    }

    [Fact]
    public async Task GetGuildMembersAsync_UnauthorizedUser_ThrowsUnauthorizedAccessException()
    {
        // Arrange
        var ownerId = Guid.NewGuid();
        var unauthorizedUserId = Guid.NewGuid();
        var guildId = Guid.NewGuid();

        var guild = new Guild
        {
            Id = guildId,
            Name = "Test Guild",
            OwnerId = ownerId,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _context.Guilds.Add(guild);
        _context.GuildMembers.Add(new GuildMember
        {
            GuildId = guildId,
            UserId = ownerId,
            JoinedAt = DateTime.UtcNow
        });
        await _context.SaveChangesAsync();

        // Act & Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _guildService.GetGuildMembersAsync(guildId, unauthorizedUserId)
        );
    }
}
