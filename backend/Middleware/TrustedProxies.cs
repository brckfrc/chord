using Microsoft.AspNetCore.HttpOverrides;

namespace ChordAPI.Middleware;

/// <summary>
/// Which peers may tell us the client's address with X-Forwarded-For.
/// </summary>
public static class TrustedProxies
{
    // Loopback and private networks: a reverse proxy on the Docker host reaches the
    // container from the gateway address of the Docker network.
    private static readonly string[] DefaultNetworks =
        ["127.0.0.0/8", "::1/128", "10.0.0.0/8", "172.16.0.0/12", "192.168.0.0/16", "fc00::/7"];

    /// <param name="networks">Comma separated CIDR list, empty for the default networks</param>
    public static ForwardedHeadersOptions CreateOptions(string? networks)
    {
        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor,
            // Only the last entry is written by our own proxy, clients can make up the ones before it.
            // Clients that reach the API port directly from a trusted network can still make it up,
            // so the port should not be open to the outside.
            ForwardLimit = 1
        };
        options.KnownProxies.Clear();
        options.KnownIPNetworks.Clear();

        var configured = (networks ?? string.Empty).Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var network in configured.Length > 0 ? configured : DefaultNetworks)
        {
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
        }

        return options;
    }
}
