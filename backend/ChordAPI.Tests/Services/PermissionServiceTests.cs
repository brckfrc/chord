using ChordAPI.Data;
using ChordAPI.Models.Entities;
using ChordAPI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace ChordAPI.Tests.Services;

public class PermissionServiceTests : IDisposable
{
    private readonly Guid _guildId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly AppDbContext _context;
    private readonly PermissionService _permissionService;

    public PermissionServiceTests()
    {
        _context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options);
        _permissionService = new PermissionService(_context, new Mock<ILogger<PermissionService>>().Object);

        _context.Guilds.Add(new Guild { Id = _guildId, Name = "Guild", OwnerId = Guid.NewGuid() });
        _context.GuildMembers.Add(new GuildMember { GuildId = _guildId, UserId = _userId });
        _context.SaveChanges();
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    [Fact]
    public async Task GetHighestRolePositionAsync_NoRoles_ReturnsGeneralPosition()
    {
        Assert.Equal(Role.GeneralPosition, await _permissionService.GetHighestRolePositionAsync(_guildId, _userId));
    }

    [Fact]
    public async Task GetHighestRolePositionAsync_ReturnsLowestNumber()
    {
        AddRole(5, assign: true);
        AddRole(2, assign: true);
        AddRole(1, assign: false);

        Assert.Equal(2, await _permissionService.GetHighestRolePositionAsync(_guildId, _userId));
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task CanManageRoleAsync_OnlyBelowOwnRole(int targetPosition, bool expected)
    {
        AddRole(2, assign: true, GuildPermission.ManageRoles);
        var target = AddRole(targetPosition, assign: false);

        Assert.Equal(expected, await _permissionService.CanManageRoleAsync(_guildId, _userId, target.Id));
    }

    private Role AddRole(int position, bool assign, GuildPermission permissions = GuildPermission.None)
    {
        var role = new Role
        {
            Id = Guid.NewGuid(),
            GuildId = _guildId,
            Name = $"role-{Guid.NewGuid()}",
            Position = position,
            Permissions = (long)permissions
        };
        _context.Roles.Add(role);
        if (assign)
        {
            _context.GuildMemberRoles.Add(new GuildMemberRole
            {
                GuildId = _guildId,
                UserId = _userId,
                RoleId = role.Id
            });
        }

        _context.SaveChanges();
        return role;
    }
}
