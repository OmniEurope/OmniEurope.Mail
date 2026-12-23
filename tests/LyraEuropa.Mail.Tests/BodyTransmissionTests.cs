using System.Reflection;
using System.Text;

namespace LyraEuropa.Mail.Tests;

/// <summary>The moment from which a message may have been accepted, and what a cancellation does on each side of it.</summary>
public sealed class BodyTransmissionTests
{
    [Fact]
    public void The_end_is_handed_over_at_the_encoded_size_not_at_the_total_mailkit_reports()
    {
        using var transmission = new BodyTransmission(CancellationToken.None);
        transmission.Expect(110);

        transmission.Report(100, 100);
        transmission.Report(109, 100);
        Assert.False(transmission.EndHandedOver);

        transmission.Report(110, 100);
        Assert.True(transmission.EndHandedOver);
    }

    [Fact]
    public void Without_an_expected_size_the_delivery_counts_as_unknown_from_the_first_report()
    {
        using var transmission = new BodyTransmission(CancellationToken.None);

        transmission.Report(1);

        Assert.True(transmission.EndHandedOver);
    }

    [Fact]
    public void A_connection_already_lost_stops_the_send_before_its_end()
    {
        using var transmission = new BodyTransmission(CancellationToken.None) { ConnectionLost = () => true };
        transmission.Expect(10);

        Assert.Throws<IOException>(() => transmission.Report(10, 10));

        Assert.False(transmission.EndHandedOver);
    }

    [Fact]
    public void A_cancellation_before_the_end_applies_at_once_and_the_end_is_never_handed_over()
    {
        using var caller = new CancellationTokenSource();
        using var transmission = new BodyTransmission(caller.Token);
        transmission.Expect(10);

        caller.Cancel();

        Assert.True(transmission.Token.IsCancellationRequested);
        var exception = Assert.Throws<OperationCanceledException>(() => transmission.Report(10, 10));
        Assert.Equal(caller.Token, exception.CancellationToken);
        Assert.False(transmission.EndHandedOver);
    }

    [Fact]
    public void A_cancellation_while_the_end_is_written_waits_for_the_whole_marker()
    {
        using var caller = new CancellationTokenSource();
        using var transmission = new BodyTransmission(caller.Token);
        transmission.Expect(4095);
        transmission.Written(200);
        transmission.ServerReplied();
        transmission.Report(4095, 4095);

        caller.Cancel();
        Assert.False(transmission.Token.IsCancellationRequested);

        // A full buffer splits the marker: its first byte leaves with the message, the two others follow.
        transmission.Written(4096);
        Assert.False(transmission.Token.IsCancellationRequested);

        transmission.Written(2);
        Assert.True(transmission.Token.IsCancellationRequested);
    }

    [Fact]
    public void A_cancellation_while_the_answer_is_awaited_applies_at_once()
    {
        using var caller = new CancellationTokenSource();
        using var transmission = new BodyTransmission(caller.Token);
        transmission.Expect(10);
        transmission.Report(10, 10);
        transmission.Written(13);
        Assert.False(transmission.Token.IsCancellationRequested);

        caller.Cancel();

        Assert.True(transmission.Token.IsCancellationRequested);
        Assert.True(transmission.EndHandedOver);
    }

    [Fact]
    public void The_counter_never_reads_nor_keeps_the_bytes_mailkit_shows_it()
    {
        using var transmission = new BodyTransmission(CancellationToken.None);
        using var counter = new WrittenByteCounter { AuthenticationSecretDetector = new NoSecrets() };
        var secret = Encoding.ASCII.GetBytes("AUTH PLAIN c2VjcmV0");
        counter.LogConnect(new Uri("smtp://user:password@smtp.example.test"));
        counter.LogClient(secret, 0, secret.Length);

        // No buffer at all: a class that read a single byte of it would throw.
        counter.LogClient(null!, 0, 40);
        counter.LogServer(null!, 0, 40);
        counter.Message = transmission;
        counter.LogClient(null!, 0, 40);
        counter.LogServer(null!, 0, 40);

        Assert.Null(counter.AuthenticationSecretDetector);
        // All it can hold is the message being sent, which itself has no field for bytes or text.
        var held = Assert.Single(typeof(WrittenByteCounter).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public));
        Assert.Equal(typeof(BodyTransmission), held.FieldType);
        Assert.DoesNotContain(
            typeof(BodyTransmission).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public),
            field => field.FieldType == typeof(string) || field.FieldType == typeof(object) || typeof(System.Collections.IEnumerable).IsAssignableFrom(field.FieldType));
        Assert.Empty(typeof(WrittenByteCounter).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public));
    }

    [Fact]
    public async Task A_connection_that_takes_longer_than_the_timeout_is_a_timeout()
    {
        using var logs = Microsoft.Extensions.Logging.LoggerFactory.Create(static _ => { });
        var transport = new MailKitSmtpTransport(new Microsoft.Extensions.Logging.Logger<MailKitSmtpTransport>(logs));

        // A timeout of zero has expired before the connection starts.
        await Assert.ThrowsAsync<TimeoutException>(() => transport.ConnectAsync(
            new LyraMailOptions { Host = "127.0.0.1", Port = 9, Timeout = TimeSpan.Zero }, TestContext.Current.CancellationToken));
    }

    private sealed class NoSecrets : MailKit.IAuthenticationSecretDetector
    {
        public IList<MailKit.AuthenticationSecret> DetectSecrets(byte[] buffer, int offset, int count) => [];
    }
}
