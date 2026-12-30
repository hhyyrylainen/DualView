using System.Net;
using System.Net.Sockets;
using DualView.Client.Services;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.Logging.Abstractions;

namespace DualView.Client.Tests;

/// <summary>
///   Connecting again after stopping, against a server that doesn't work
/// </summary>
[TestFixture]
public class SignalRServiceTests
{
    // This is less than the shortest delay between attempts
    private static readonly TimeSpan ShortTime = TimeSpan.FromSeconds(1);

    [Test]
    public async Task ConnectsImmediatelyAfterStoppingDuringRetryDelay()
    {
        using var listener = StartListener();
        await using var service = CreateService(listener);
        var failed = new TaskCompletionSource();
        service.OnConnectionStatusChanged += _ => throw new InvalidOperationException("Broken listener");
        service.OnConnectionStatusChanged += _ => failed.TrySetResult();

        var first = service.StartConnectionAsync();
        using (var connection = await AcceptAsync(listener))
        {
            // HttpClient tries again by itself if there is no response at all
            var stream = connection.GetStream();
            _ = await stream.ReadAsync(new byte[4096]);
            await stream.WriteAsync("HTTP/1.1 503 Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8
                .ToArray());
        }

        // The first listener throwing doesn't prevent anything
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.That(first.IsCompleted, Is.False);

        await service.StopConnectionAsync();
        await first.WaitAsync(ShortTime);

        _ = service.StartConnectionAsync();
        (await AcceptAsync(listener).WaitAsync(ShortTime)).Dispose();
    }

    [Test]
    public async Task ConnectsAgainAfterStoppingDuringConnecting()
    {
        using var listener = StartListener();
        await using var service = CreateService(listener);
        var statusChanges = 0;
        service.OnConnectionStatusChanged += _ => ++statusChanges;

        // This connection is left without an answer
        var first = service.StartConnectionAsync();
        using var unanswered = await AcceptAsync(listener);

        var stop = service.StopConnectionAsync();
        _ = service.StartConnectionAsync();
        await stop.WaitAsync(ShortTime);
        await first.WaitAsync(ShortTime);
        using var second = await AcceptAsync(listener).WaitAsync(ShortTime);
        Assert.That(statusChanges, Is.Zero);
    }

    private static TcpListener StartListener()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return listener;
    }

    private static Task<TcpClient> AcceptAsync(TcpListener listener)
    {
        return listener.AcceptTcpClientAsync().WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static SignalRService CreateService(TcpListener listener)
    {
        return new SignalRService(NullLogger<SignalRService>.Instance,
            new FixedNavigationManager($"http://{listener.LocalEndpoint}/"));
    }

    private class FixedNavigationManager : NavigationManager
    {
        public FixedNavigationManager(string address)
        {
            Initialize(address, address);
        }
    }
}
