using System.Net;
using ChordAPI.Middleware;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace ChordAPI.Tests.Middleware;

public class TrustedProxiesTests
{
    [Theory]
    // Docker gateway, also as the IPv4-mapped address that a dual-stack socket reports
    [InlineData("172.18.0.1", "198.51.100.7", "198.51.100.7")]
    [InlineData("::ffff:172.18.0.1", "198.51.100.7", "198.51.100.7")]
    // Only the last entry counts, the client can send the others
    [InlineData("172.18.0.1", "1.1.1.1, 198.51.100.7", "198.51.100.7")]
    [InlineData("172.18.0.1", "1.1.1.1, 10.0.0.5", "10.0.0.5")]
    // A direct connection from the internet cannot choose its address
    [InlineData("203.0.113.10", "198.51.100.7", "203.0.113.10")]
    public async Task DefaultNetworks(string peer, string forwardedFor, string expected)
    {
        Assert.Equal(expected, await GetClientIpAsync(null, peer, forwardedFor));
    }

    [Theory]
    [InlineData("203.0.113.10", "198.51.100.7")]
    [InlineData("172.18.0.1", "172.18.0.1")]
    public async Task ConfiguredNetworks_ReplaceTheDefaults(string peer, string expected)
    {
        Assert.Equal(expected, await GetClientIpAsync("203.0.113.0/24, 2001:db8::/32", peer, "198.51.100.7"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" , ")]
    public void EmptySetting_DoesNotTrustEveryone(string networks)
    {
        // An empty list would switch the check off
        Assert.NotEmpty(TrustedProxies.CreateOptions(networks).KnownIPNetworks);
    }

    private static async Task<string?> GetClientIpAsync(string? networks, string peer, string forwardedFor)
    {
        var context = new DefaultHttpContext();
        context.Connection.RemoteIpAddress = IPAddress.Parse(peer);
        context.Request.Headers["X-Forwarded-For"] = forwardedFor;

        var middleware = new ForwardedHeadersMiddleware(
            _ => Task.CompletedTask,
            NullLoggerFactory.Instance,
            Options.Create(TrustedProxies.CreateOptions(networks)));
        await middleware.Invoke(context);

        return context.Connection.RemoteIpAddress?.ToString();
    }
}
