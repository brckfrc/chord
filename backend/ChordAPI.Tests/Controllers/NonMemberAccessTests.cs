using System.Security.Claims;
using ChordAPI.Controllers;
using ChordAPI.Models.DTOs;
using ChordAPI.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace ChordAPI.Tests.Controllers;

public class NonMemberAccessTests
{
    private readonly Guid _guildId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Mock<IRoleService> _roleServiceMock = new();
    private readonly Mock<IGuildService> _guildServiceMock = new();
    private readonly Mock<IInviteService> _inviteServiceMock = new();
    private readonly Mock<IAuditLogService> _auditLogServiceMock = new();

    [Fact]
    public async Task GetGuildRoles_NonMember_Returns403()
    {
        DenyGuildAccess();

        AssertForbidden(await CreateRolesController().GetGuildRoles(_guildId));
    }

    [Fact]
    public async Task GetRole_NonMember_Returns403()
    {
        DenyGuildAccess();
        var role = SetupRole();

        AssertForbidden(await CreateRolesController().GetRole(_guildId, role.Id));
    }

    [Fact]
    public async Task GetRole_Member_ReturnsRole()
    {
        _guildServiceMock.Setup(s => s.GetGuildByIdAsync(_guildId, _userId))
            .ReturnsAsync(new GuildResponseDto { Id = _guildId });
        var role = SetupRole();

        var result = Assert.IsType<OkObjectResult>(await CreateRolesController().GetRole(_guildId, role.Id));

        Assert.Same(role, result.Value);
    }

    [Fact]
    public async Task GetGuildAuditLogs_NotOwner_Returns403()
    {
        _auditLogServiceMock.Setup(s => s.GetGuildAuditLogsAsync(_guildId, _userId, 50, 1))
            .ThrowsAsync(new UnauthorizedAccessException("denied"));
        var controller = WithUser(new AuditLogsController(
            _auditLogServiceMock.Object, new Mock<ILogger<AuditLogsController>>().Object));

        AssertForbidden((await controller.GetGuildAuditLogs(_guildId)).Result);
    }

    [Fact]
    public async Task InviteActions_NonMember_Return403()
    {
        var inviteId = Guid.NewGuid();
        var dto = new CreateInviteDto();
        var denied = new UnauthorizedAccessException("denied");
        _inviteServiceMock.Setup(s => s.CreateInviteAsync(_guildId, _userId, dto)).ThrowsAsync(denied);
        _inviteServiceMock.Setup(s => s.GetGuildInvitesAsync(_guildId, _userId)).ThrowsAsync(denied);
        _inviteServiceMock.Setup(s => s.RevokeInviteAsync(inviteId, _userId)).ThrowsAsync(denied);
        var controller = WithUser(new InvitesController(
            _inviteServiceMock.Object, new Mock<ILogger<InvitesController>>().Object));

        AssertForbidden((await controller.CreateInvite(_guildId, dto)).Result);
        AssertForbidden((await controller.GetGuildInvites(_guildId)).Result);
        AssertForbidden(await controller.RevokeInvite(inviteId));
    }

    private void DenyGuildAccess() =>
        _guildServiceMock.Setup(s => s.GetGuildByIdAsync(_guildId, _userId))
            .ThrowsAsync(new UnauthorizedAccessException("denied"));

    private RoleDto SetupRole()
    {
        var role = new RoleDto { Id = Guid.NewGuid(), GuildId = _guildId, Name = "mods" };
        _roleServiceMock.Setup(s => s.GetRoleByIdAsync(role.Id)).ReturnsAsync(role);
        return role;
    }

    private RolesController CreateRolesController() => WithUser(new RolesController(
        _roleServiceMock.Object, _guildServiceMock.Object, new Mock<ILogger<RolesController>>().Object));

    private T WithUser<T>(T controller) where T : ControllerBase
    {
        var identity = new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, _userId.ToString()) }, "Test");
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };
        return controller;
    }

    private static void AssertForbidden(IActionResult? result) =>
        Assert.Equal(StatusCodes.Status403Forbidden, Assert.IsType<ObjectResult>(result).StatusCode);
}
