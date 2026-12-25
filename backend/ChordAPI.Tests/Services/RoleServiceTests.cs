using ChordAPI.Data;
using ChordAPI.Models.DTOs;
using ChordAPI.Models.Entities;
using ChordAPI.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace ChordAPI.Tests.Services;

public class RoleServiceTests : IDisposable
{
    private const long ManageRoles = (long)GuildPermission.ManageRoles;
    private const long ManageChannels = (long)GuildPermission.ManageChannels;
    private const long Administrator = (long)GuildPermission.Administrator;
    private const int ManagerPosition = 2;

    private readonly Guid _guildId = Guid.NewGuid();
    private readonly Guid _requesterId = Guid.NewGuid();
    private readonly Mock<IPermissionService> _permissionServiceMock = new();
    private readonly AppDbContext _context;
    private readonly RoleService _roleService;

    public RoleServiceTests()
    {
        _context = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
            .UseInMemoryDatabase(databaseName: Guid.NewGuid().ToString())
            .Options);
        _roleService = new RoleService(
            _context, _permissionServiceMock.Object, new Mock<ILogger<RoleService>>().Object);
    }

    public void Dispose()
    {
        _context.Database.EnsureDeleted();
        _context.Dispose();
    }

    [Theory]
    [InlineData(Administrator)]
    [InlineData(ManageRoles | ManageChannels)]
    public async Task CreateRoleAsync_PermissionNotHeld_Throws(long permissions)
    {
        SetupManager();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _roleService.CreateRoleAsync(
            _guildId, _requesterId, new CreateRoleDto { Name = "new", Permissions = permissions }));

        Assert.Equal(0, _context.Roles.Count());
    }

    [Fact]
    public async Task CreateRoleAsync_PermissionHeld_CreatesRole()
    {
        SetupManager();

        var role = await _roleService.CreateRoleAsync(
            _guildId, _requesterId, new CreateRoleDto { Name = "new", Permissions = ManageRoles });

        Assert.Equal(ManageRoles, role.Permissions);
    }

    [Fact]
    public async Task CreateRoleAsync_Owner_CanGrantEverything()
    {
        SetupOwner();

        var role = await _roleService.CreateRoleAsync(
            _guildId, _requesterId, new CreateRoleDto { Name = "admins", Permissions = Administrator });

        Assert.Equal(Administrator, role.Permissions);
    }

    [Fact]
    public async Task UpdateRoleAsync_AddsPermissionNotHeld_Throws()
    {
        SetupManager();
        var role = await AddRoleAsync(3, ManageRoles);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _roleService.UpdateRoleAsync(
            role.Id, _requesterId, new UpdateRoleDto { Permissions = ManageRoles | ManageChannels }));

        Assert.Equal(ManageRoles, await StoredAsync(role.Id, r => r.Permissions));
    }

    [Fact]
    public async Task UpdateRoleAsync_KeepsExistingPermissionNotHeld_Succeeds()
    {
        SetupManager();
        var role = await AddRoleAsync(3, ManageChannels);

        await _roleService.UpdateRoleAsync(
            role.Id, _requesterId, new UpdateRoleDto { Name = "renamed", Permissions = ManageChannels });

        Assert.Equal("renamed", await StoredAsync(role.Id, r => r.Name));
    }

    [Fact]
    public async Task AssignRoleToMemberAsync_PermissionNotHeld_Throws()
    {
        SetupManager();
        var role = await AddRoleAsync(3, ManageChannels);
        await AddMemberAsync();

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => _roleService.AssignRoleToMemberAsync(_guildId, _requesterId, role.Id, _requesterId));

        Assert.Equal(0, _context.GuildMemberRoles.Count());
    }

    [Fact]
    public async Task AssignRoleToMemberAsync_PermissionHeld_Assigns()
    {
        SetupManager();
        var role = await AddRoleAsync(3, ManageRoles);
        await AddMemberAsync();

        await _roleService.AssignRoleToMemberAsync(_guildId, _requesterId, role.Id, _requesterId);

        Assert.Equal(1, _context.GuildMemberRoles.Count());
    }

    [Fact]
    public async Task ReorderRolesAsync_LowerRoles_StayBelowRequester()
    {
        SetupManager();
        var top = await AddRoleAsync(1);
        var own = await AddRoleAsync(ManagerPosition);
        var third = await AddRoleAsync(3);
        var fourth = await AddRoleAsync(4);

        await _roleService.ReorderRolesAsync(_guildId, _requesterId, new List<Guid> { fourth.Id, third.Id });

        Assert.Equal(1, await StoredAsync(top.Id, r => r.Position));
        Assert.Equal(ManagerPosition, await StoredAsync(own.Id, r => r.Position));
        Assert.Equal(3, await StoredAsync(fourth.Id, r => r.Position));
        Assert.Equal(4, await StoredAsync(third.Id, r => r.Position));
    }

    [Fact]
    public async Task ReorderRolesAsync_IncludesOwnRole_Throws()
    {
        SetupManager();
        var own = await AddRoleAsync(ManagerPosition);
        var third = await AddRoleAsync(3);

        await Assert.ThrowsAsync<UnauthorizedAccessException>(() => _roleService.ReorderRolesAsync(
            _guildId, _requesterId, new List<Guid> { third.Id, own.Id }));

        Assert.Equal(3, await StoredAsync(third.Id, r => r.Position));
    }

    [Fact]
    public async Task ReorderRolesAsync_DuplicateRole_Throws()
    {
        SetupManager();
        var third = await AddRoleAsync(3);

        await Assert.ThrowsAsync<ArgumentException>(() => _roleService.ReorderRolesAsync(
            _guildId, _requesterId, new List<Guid> { third.Id, third.Id }));
    }

    [Fact]
    public async Task ReorderRolesAsync_Owner_NumbersFromOne()
    {
        SetupOwner();
        var first = await AddRoleAsync(1);
        var second = await AddRoleAsync(2);

        await _roleService.ReorderRolesAsync(_guildId, _requesterId, new List<Guid> { second.Id, first.Id });

        Assert.Equal(1, await StoredAsync(second.Id, r => r.Position));
        Assert.Equal(2, await StoredAsync(first.Id, r => r.Position));
    }

    private void SetupManager()
    {
        _permissionServiceMock.Setup(s => s.IsOwnerAsync(_guildId, _requesterId)).ReturnsAsync(false);
        _permissionServiceMock.Setup(s => s.GetUserPermissionsAsync(_guildId, _requesterId))
            .ReturnsAsync(GuildPermission.ManageRoles);
        _permissionServiceMock.Setup(s => s.GetHighestRolePositionAsync(_guildId, _requesterId))
            .ReturnsAsync(ManagerPosition);
        _permissionServiceMock.Setup(s => s.CanManageRoleAsync(_guildId, _requesterId, It.IsAny<Guid>()))
            .ReturnsAsync(true);
    }

    private void SetupOwner()
    {
        _permissionServiceMock.Setup(s => s.IsOwnerAsync(_guildId, _requesterId)).ReturnsAsync(true);
        _permissionServiceMock.Setup(s => s.GetUserPermissionsAsync(_guildId, _requesterId))
            .ReturnsAsync(GuildPermission.Administrator);
    }

    private async Task<Role> AddRoleAsync(int position, long permissions = 0)
    {
        var role = new Role
        {
            Id = Guid.NewGuid(),
            GuildId = _guildId,
            Name = $"role-{position}",
            Position = position,
            Permissions = permissions
        };
        _context.Roles.Add(role);
        await _context.SaveChangesAsync();
        return role;
    }

    private async Task AddMemberAsync()
    {
        _context.GuildMembers.Add(new GuildMember { GuildId = _guildId, UserId = _requesterId });
        await _context.SaveChangesAsync();
    }

    // Reads the saved value, not the tracked entity
    private Task<T> StoredAsync<T>(Guid roleId, System.Linq.Expressions.Expression<Func<Role, T>> value) =>
        _context.Roles.AsNoTracking().Where(r => r.Id == roleId).Select(value).SingleAsync();
}
