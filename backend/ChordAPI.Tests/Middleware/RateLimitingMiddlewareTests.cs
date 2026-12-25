using System.Net;
using System.Security.Claims;
using ChordAPI.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace ChordAPI.Tests.Middleware;

public class RateLimitingMiddlewareTests
{
    private const string Ip = "203.0.113.10";
    private const string OtherIp = "203.0.113.20";

    private readonly RateLimitingMiddleware _middleware = new(
        _ => Task.CompletedTask,
        new Mock<ILogger<RateLimitingMiddleware>>().Object,
        new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RateLimiting:RequestLimit"] = "3",
                ["RateLimiting:AuthRequestLimit"] = "2"
            })
            .Build());

    [Fact]
    public async Task SignedInUsers_BehindTheSameIp_AreCountedSeparately()
    {
        var (alice, bob) = (Guid.NewGuid(), Guid.NewGuid());

        Assert.Equal(new[] { 200, 200, 200, 429 }, await SendAsync(4, "GET", "/api/guilds", Ip, alice));
        Assert.Equal(new[] { 200 }, await SendAsync(1, "GET", "/api/guilds", Ip, bob));
        Assert.Equal(new[] { 429 }, await SendAsync(1, "GET", "/api/guilds", OtherIp, alice));
    }

    [Fact]
    public async Task SignedOutClients_AreCountedByIp()
    {
        Assert.Equal(new[] { 200, 200, 200, 429 }, await SendAsync(4, "POST", "/api/auth/refresh", Ip));
        Assert.Equal(new[] { 200 }, await SendAsync(1, "POST", "/api/auth/refresh", OtherIp));
    }

    [Fact]
    public async Task LoginAndRegister_ShareTheLowerLimit()
    {
        Assert.Equal(new[] { 200 }, await SendAsync(1, "POST", "/api/auth/register", Ip));
        Assert.Equal(new[] { 200, 429 }, await SendAsync(2, "POST", "/api/Auth/login", Ip));
        Assert.Equal(new[] { 200 }, await SendAsync(1, "POST", "/api/auth/login", OtherIp));
        // Other requests have their own count
        Assert.Equal(new[] { 200 }, await SendAsync(1, "POST", "/api/auth/refresh", Ip));
    }

    [Fact]
    public async Task Login_WithAnAccount_IsStillCountedByIp()
    {
        Assert.Equal(new[] { 200, 200 }, await SendAsync(2, "POST", "/api/auth/login", Ip, Guid.NewGuid()));
        Assert.Equal(new[] { 429 }, await SendAsync(1, "POST", "/api/auth/login", Ip, Guid.NewGuid()));
    }

    [Fact]
    public async Task OverTheLimit_SetsRetryAfter()
    {
        await SendAsync(3, "GET", "/api/guilds", Ip);
        var context = CreateContext("GET", "/api/guilds", Ip, null);

        await _middleware.InvokeAsync(context);

        Assert.Equal(429, context.Response.StatusCode);
        Assert.InRange(int.Parse(context.Response.Headers["Retry-After"].ToString()), 1, 60);
    }

    private async Task<List<int>> SendAsync(int count, string method, string path, string ip, Guid? userId = null)
    {
        var statusCodes = new List<int>();
        for (var i = 0; i < count; i++)
        {
            var context = CreateContext(method, path, ip, userId);
            await _middleware.InvokeAsync(context);
            statusCodes.Add(context.Response.StatusCode);
        }

        return statusCodes;
    }

    private static DefaultHttpContext CreateContext(string method, string path, string ip, Guid? userId)
    {
        var context = new DefaultHttpContext
        {
            RequestServices = new ServiceCollection().BuildServiceProvider()
        };
        context.Request.Method = method;
        context.Request.Path = path;
        context.Connection.RemoteIpAddress = IPAddress.Parse(ip);
        if (userId != null)
        {
            context.User = new ClaimsPrincipal(new ClaimsIdentity(
                new[] { new Claim(ClaimTypes.NameIdentifier, userId.Value.ToString()) }, "Test"));
        }

        return context;
    }
}
