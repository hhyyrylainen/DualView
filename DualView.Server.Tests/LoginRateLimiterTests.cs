using System.Net;
using DualView.Server.Security;

namespace DualView.Server.Tests;

public class LoginRateLimiterTests
{
    private readonly AdjustableTime time = new();
    private readonly LoginRateLimiter limiter;

    public LoginRateLimiterTests()
    {
        limiter = new LoginRateLimiter(time);
    }

    [Fact]
    public void Attempts_AreAllowedAgainInNextWindow()
    {
        var address = IPAddress.Parse("192.0.2.1");
        Assert.Equal(LoginRateLimiter.AttemptsPerAddress, CountAccepted(_ => address));

        time.Now += LoginRateLimiter.Window - TimeSpan.FromSeconds(1);
        Assert.False(limiter.TryAcquire(address));

        time.Now += TimeSpan.FromSeconds(1);
        Assert.Equal(LoginRateLimiter.AttemptsPerAddress, CountAccepted(_ => address));
    }

    [Fact]
    public void RejectedAttempts_DoNotPreventOthers()
    {
        CountAccepted(_ => IPAddress.Parse("192.0.2.1"));
        Assert.True(limiter.TryAcquire(IPAddress.Parse("192.0.2.2")));
    }

    [Fact]
    public void TotalLimit_AppliesToDifferentAddresses()
    {
        Assert.Equal(LoginRateLimiter.TotalAttempts,
            CountAccepted(i => new IPAddress([10, 0, (byte)(i / 256), (byte)i])));
    }

    [Fact]
    public void MappedAddress_IsSameAsOriginal()
    {
        CountAccepted(_ => IPAddress.Parse("192.0.2.1"));
        Assert.False(limiter.TryAcquire(IPAddress.Parse("::ffff:192.0.2.1")));
    }

    private int CountAccepted(Func<int, IPAddress> getAddress)
    {
        return Enumerable.Range(0, 1000).Count(i => limiter.TryAcquire(getAddress(i)));
    }

    private class AdjustableTime : TimeProvider
    {
        public TimeSpan Now { get; set; }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp()
        {
            return Now.Ticks;
        }
    }
}
