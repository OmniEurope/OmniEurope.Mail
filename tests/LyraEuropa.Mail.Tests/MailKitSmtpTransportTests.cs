using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging.Abstractions;

namespace LyraEuropa.Mail.Tests;

/// <summary>Why the transport could not open its connection.</summary>
public sealed class MailKitSmtpTransportTests
{
    private readonly MailKitSmtpTransport _transport = new(NullLogger<MailKitSmtpTransport>.Instance);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_connection_that_takes_longer_than_the_timeout_is_a_timeout()
    {
        // A timeout of zero has expired before the connection starts.
        var options = new LyraMailOptions { Host = "127.0.0.1", Port = 9, Timeout = TimeSpan.Zero };

        await Assert.ThrowsAsync<TimeoutException>(() => _transport.ConnectAsync(options, Ct));
    }

    [Fact]
    public async Task A_refused_connection_keeps_its_socket_error()
    {
        // The port is taken but nobody listens on it.
        using var taken = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        taken.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var options = new LyraMailOptions { Host = "127.0.0.1", Port = ((IPEndPoint)taken.LocalEndPoint!).Port };

        var exception = await Assert.ThrowsAsync<SocketException>(() => _transport.ConnectAsync(options, Ct));

        Assert.Equal(SocketError.ConnectionRefused, exception.SocketErrorCode);
    }

    [Fact]
    public async Task A_cancellation_while_connecting_is_a_cancellation()
    {
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _transport.ConnectAsync(new LyraMailOptions { Host = "127.0.0.1", Port = 9 }, cancelled.Token));
    }
}
