using System.Reflection;
using System.Text.Json;
using ChordAPI.Mappings;
using ChordAPI.Models.DTOs;
using ChordAPI.Models.Entities;
using Xunit;

namespace ChordAPI.Tests.Mappings;

public class ChordMapperTests
{
    private const string Email = "someone@example.com";

    private static readonly User Someone = new()
    {
        Id = Guid.NewGuid(),
        Username = "someone",
        Email = Email,
        DisplayName = "Some One",
        Status = UserStatus.Idle
    };

    [Fact]
    public void ToDto_OwnAccount_ContainsEmail()
    {
        Assert.Equal(Email, Someone.ToDto().Email);
    }

    [Fact]
    public void ToPublicDto_KeepsProfileWithoutEmail()
    {
        var dto = Someone.ToPublicDto();

        Assert.Equal(Someone.Id, dto.Id);
        Assert.Equal("someone", dto.Username);
        Assert.Equal("Some One", dto.DisplayName);
        Assert.Equal(UserStatus.Idle, dto.Status);
        Assert.Equal(string.Empty, dto.Email);
        Assert.DoesNotContain(Email, JsonSerializer.Serialize(dto));
    }

    [Fact]
    public void NestedUsers_DoNotContainEmail()
    {
        var guild = new Guild { Id = Guid.NewGuid(), Name = "Guild", OwnerId = Someone.Id, Owner = Someone };
        var member = new GuildMember { GuildId = guild.Id, UserId = Someone.Id, User = Someone };
        var message = new Message { Id = Guid.NewGuid(), AuthorId = Someone.Id, Author = Someone, Content = "hi" };
        var mention = new MessageMention
        {
            Id = Guid.NewGuid(),
            MessageId = message.Id,
            Message = message,
            MentionedUserId = Someone.Id,
            MentionedUser = Someone
        };

        foreach (var dto in new object[] { guild.ToDto(), member.ToDto(), message.ToDto(), mention.ToDto() })
        {
            var json = JsonSerializer.Serialize(dto);
            Assert.Contains("someone", json);
            Assert.DoesNotContain(Email, json);
        }
    }

    [Fact]
    public void OnlyTokenResponse_EmbedsTheOwnAccountDto()
    {
        var owners = typeof(UserDto).Assembly.GetTypes()
            .Where(t => t.Namespace == typeof(UserDto).Namespace)
            .Where(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Any(p => p.PropertyType == typeof(UserDto)))
            .ToList();

        Assert.Equal(typeof(TokenResponseDto), Assert.Single(owners));
    }
}
