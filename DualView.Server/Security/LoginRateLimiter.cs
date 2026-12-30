using System.Net;
using System.Net.Sockets;
using DualView.Server.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace DualView.Server.Security;

/// <summary>
///   Limits login attempts for each address, and for everyone together as the address of the browser is not reliable if
///   a proxy is configured incorrectly.
/// </summary>
/// <remarks>
///   <para>
///     The rate limiter of ASP.NET is not used as it keeps data for each address, even for rejected attempts. This only
///     stores addresses of accepted attempts of the current time window, so the total limit also limits memory use.
///   </para>
/// </remarks>
public class LoginRateLimiter
{
    public const int AttemptsPerAddress = 10;
    public const int TotalAttempts = 100;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly TimeProvider timeProvider;
    private readonly Lock attemptsLock = new();
    private readonly Dictionary<string, int> attempts = new();

    private long windowStart;
    private int total;

    public LoginRateLimiter(TimeProvider timeProvider)
    {
        this.timeProvider = timeProvider;
        windowStart = timeProvider.GetTimestamp();
    }

    /// <summary>
    ///   Records a login attempt
    /// </summary>
    /// <returns>False if there are too many attempts, and this one must be rejected</returns>
    public bool TryAcquire(IPAddress? address)
    {
        var key = GetKey(address);

        lock (attemptsLock)
        {
            if (timeProvider.GetElapsedTime(windowStart) >= Window)
            {
                windowStart = timeProvider.GetTimestamp();
                total = 0;
                attempts.Clear();
            }

            var previous = attempts.GetValueOrDefault(key);

            // Rejected attempts don't use the total limit, so a single address can't prevent others from logging in
            if (total >= TotalAttempts || previous >= AttemptsPerAddress)
                return false;

            ++total;
            attempts[key] = previous + 1;
            return true;
        }
    }

    private static string GetKey(IPAddress? address)
    {
        if (address == null)
            return string.Empty;

        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
            return address.ToString();

        // A single device usually has a whole /64 network of addresses to use
        return Convert.ToHexString(address.GetAddressBytes().AsSpan(0, 8));
    }
}

/// <summary>
///   Applies <see cref="LoginRateLimiter"/> before the content of the request is read
/// </summary>
public class LoginRateLimitFilter : IResourceFilter
{
    private readonly LoginRateLimiter limiter;
    private readonly IServerConfigurationService configuration;

    public LoginRateLimitFilter(LoginRateLimiter limiter, IServerConfigurationService configuration)
    {
        this.limiter = limiter;
        this.configuration = configuration;
    }

    public void OnResourceExecuting(ResourceExecutingContext context)
    {
        var address = ProxyHeaders.GetClientAddress(context.HttpContext, !configuration.AlwaysRequireLogin);

        if (!limiter.TryAcquire(address))
            context.Result = new StatusCodeResult(StatusCodes.Status429TooManyRequests);
    }

    public void OnResourceExecuted(ResourceExecutedContext context)
    {
    }
}
