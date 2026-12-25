using System.Collections.Concurrent;
using System.Net;

namespace ChordAPI.Middleware;

public class RateLimitingMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<RateLimitingMiddleware> _logger;
    private readonly ConcurrentDictionary<string, ClientRequestInfo> _clients = new();
    private readonly int _requestLimit;
    private readonly int _authRequestLimit;
    private readonly TimeSpan _timeWindow;
    private readonly bool _allowLoadTestBypass;

    public RateLimitingMiddleware(
        RequestDelegate next,
        ILogger<RateLimitingMiddleware> logger,
        IConfiguration configuration)
    {
        _next = next;
        _logger = logger;
        
        // Default: 100 requests per minute
        _requestLimit = configuration.GetValue<int>("RateLimiting:RequestLimit", 100);
        // Login and register, per IP address
        _authRequestLimit = configuration.GetValue<int>("RateLimiting:AuthRequestLimit", 10);
        _timeWindow = TimeSpan.FromSeconds(configuration.GetValue<int>("RateLimiting:TimeWindowSeconds", 60));
        _allowLoadTestBypass = configuration.GetValue<bool>("RateLimiting:AllowLoadTestBypass", false);
    }

    public async Task InvokeAsync(HttpContext context)
    {
        // Skip rate limiting for health checks
        if (context.Request.Path.StartsWithSegments("/health"))
        {
            await _next(context);
            return;
        }

        // Skip rate limiting for load tests if bypass is enabled
        if (_allowLoadTestBypass && ShouldBypassRateLimit(context))
        {
            _logger.LogDebug("Rate limiting bypassed for load test request from {ClientId}", GetClientIdentifier(context));
            await _next(context);
            return;
        }

        // Guessing passwords must not get easier with an account, so login and register always count per IP
        var isAuthAttempt = IsAuthAttempt(context.Request);
        var clientId = isAuthAttempt ? $"auth:{GetIpAddress(context)}" : GetClientIdentifier(context);
        var retryAfter = CountRequest(clientId, isAuthAttempt ? _authRequestLimit : _requestLimit);

        if (retryAfter != null)
        {
            _logger.LogWarning("Rate limit exceeded for client: {ClientId}", clientId);

            context.Response.StatusCode = (int)HttpStatusCode.TooManyRequests;
            context.Response.Headers["Retry-After"] = retryAfter.ToString();

            await context.Response.WriteAsJsonAsync(new
            {
                statusCode = 429,
                message = "Too many requests. Please try again later.",
                retryAfter
            });
            return;
        }

        await _next(context);
    }

    /// <summary>
    /// Counts the request, or returns the seconds to wait if the client is over the limit
    /// </summary>
    private int? CountRequest(string clientId, int limit)
    {
        if (_clients.Count > 1000)
        {
            CleanupOldClients();
        }

        var clientInfo = _clients.GetOrAdd(clientId, _ => new ClientRequestInfo());
        lock (clientInfo)
        {
            var now = DateTime.UtcNow;

            // Remove old requests outside the time window
            clientInfo.RequestTimestamps.RemoveAll(timestamp => now - timestamp > _timeWindow);

            if (clientInfo.RequestTimestamps.Count >= limit)
            {
                return (int)Math.Ceiling((_timeWindow - (now - clientInfo.RequestTimestamps[0])).TotalSeconds);
            }

            clientInfo.RequestTimestamps.Add(now);
            return null;
        }
    }

    private static bool IsAuthAttempt(HttpRequest request) =>
        HttpMethods.IsPost(request.Method)
        && (request.Path.StartsWithSegments("/api/auth/login")
            || request.Path.StartsWithSegments("/api/auth/register"));

    private string GetClientIdentifier(HttpContext context)
    {
        // Try to get user ID from claims (authenticated users)
        var userId = context.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (!string.IsNullOrEmpty(userId))
        {
            return $"user:{userId}";
        }

        // Fall back to IP address
        return $"ip:{GetIpAddress(context)}";
    }

    // The client's address, UseForwardedHeaders has already replaced the proxy's
    private static string GetIpAddress(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    private void CleanupOldClients()
    {
        var now = DateTime.UtcNow;
        foreach (var (key, clientInfo) in _clients)
        {
            bool isIdle;
            lock (clientInfo)
            {
                isIdle = clientInfo.RequestTimestamps.All(ts => now - ts > _timeWindow);
            }

            if (isIdle)
            {
                _clients.TryRemove(key, out _);
            }
        }
    }

    private bool ShouldBypassRateLimit(HttpContext context)
    {
        // Check for X-Load-Test header
        if (context.Request.Headers.TryGetValue("X-Load-Test", out var loadTestHeader))
        {
            if (loadTestHeader.ToString().Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        // Check request body for loadtest user prefix (for register/login endpoints)
        if (context.Request.Method == "POST" && 
            (context.Request.Path.StartsWithSegments("/api/auth/register") || 
             context.Request.Path.StartsWithSegments("/api/auth/login")))
        {
            // Note: Reading request body here would consume the stream
            // Instead, we'll check the username/email after the request is processed
            // This is handled by checking the user prefix in the request body parsing
            // For now, we rely on the X-Load-Test header
        }

        return false;
    }
}

public class ClientRequestInfo
{
    public List<DateTime> RequestTimestamps { get; set; } = new();
}

