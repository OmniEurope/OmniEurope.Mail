using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MimeKit;
using MimeKit.IO;
using LyraEuropa.Mail.Tests;

namespace LyraEuropa.Mail.IntegrationTests;

/// <summary>
/// MailKit against a scripted server, interrupted on each side of the end of a message. The interruption happens at an
/// exact byte: while MailKit, which has received the 354 reply, reads the message to write it.
/// </summary>
public sealed class EndOfMessageTests
{
    private const string Plain = "A line of the message.\r\n";
    private const string Dotted = ".\r\n";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The line of the body, how many precede the interruption, how many follow it, and TLS or not.</summary>
    public static TheoryData<string, int, int, bool> Bodies() => new()
    {
        { Plain, 1, 1, false },
        { Plain, 1, 1, true },
        // More doubled dots before the interruption than bytes after it: the size without them is passed too early.
        { Dotted, 2000, 1, false },
        { Dotted, 2000, 1, true },
        { Plain, 20_000, 1, false },
        { Plain, 1, 200_000, false },
    };

    [Theory]
    [MemberData(nameof(Bodies))]
    public async Task A_connection_reset_before_the_end_of_the_message_is_retried(string line, int before, int after, bool tls)
    {
        using var certificate = tls ? Certificate() : null;
        await using var server = new ScriptedSmtpServer(certificate: certificate);
        var body = new InterruptedBody(line, before, after, server, () => server.ResetLatestConnectionAsync(Ct));
        await using var provider = Services(server, certificate, message => message.Body = body.ToPart());

        var result = await provider.GetRequiredService<IEmailSender>().SendAsync(Message("Alert"), Ct);

        Assert.True(body.Interrupted);
        Assert.Equal(new EmailSendResult(EmailSendStatus.Sent, null, 2), result);
        Assert.Equal((2, 1), (server.Connections, server.Messages));
        Assert.Single(server.Interruptions);
    }

    [Theory]
    [MemberData(nameof(Bodies))]
    public async Task A_cancellation_before_the_end_of_the_message_leaves_it_not_sent(string line, int before, int after, bool tls)
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        using var certificate = tls ? Certificate() : null;
        await using var server = new ScriptedSmtpServer(certificate: certificate);
        var body = new InterruptedBody(line, before, after, server, cancel.CancelAsync);
        await using var provider = Services(server, certificate, message => message.Body = body.ToPart());

        var exception = await Assert.ThrowsAsync<EmailSendCanceledException>(
            () => provider.GetRequiredService<IEmailSender>().SendAsync(Message("Alert"), cancel.Token));

        Assert.True(body.Interrupted);
        Assert.Empty(exception.Results);
        await server.DisposeAsync();
        Assert.Equal(0, server.Messages);
    }

    [Theory]
    [InlineData(Plain, 1, false)]
    [InlineData(Plain, 1, true)]
    [InlineData(Plain, 20_000, false)]
    [InlineData(Dotted, 2000, false)]
    [InlineData(Dotted, 2000, true)]
    public async Task A_connection_reset_after_the_end_of_the_message_leaves_its_delivery_unknown(string line, int lines, bool tls)
    {
        using var certificate = tls ? Certificate() : null;
        await using var server = new ScriptedSmtpServer(
            script: command => command == ScriptedSmtpServer.EndOfData ? ScriptedReply.Reset : null, certificate: certificate);
        await using var provider = Services(server, certificate);

        var result = await provider.GetRequiredService<IEmailSender>().SendAsync(
            Message("Alert", string.Concat(Enumerable.Repeat(line, lines))), Ct);

        Assert.Equal((EmailSendStatus.DeliveryUnknown, 1), (result.Status, result.Attempts));
        Assert.Equal((1, 1), (server.Connections, server.Messages));
    }

    [Fact]
    public async Task Each_message_of_a_connection_has_its_own_end()
    {
        // The first message is complete when the second one is interrupted before its end, and the third after it.
        var ends = 0;
        await using var server = new ScriptedSmtpServer(
            script: command => command == ScriptedSmtpServer.EndOfData && ++ends == 3 ? ScriptedReply.Reset : null);
        var body = new InterruptedBody(Plain, 1, 1, server, () => server.ResetLatestConnectionAsync(Ct));
        await using var provider = Services(server, certificate: null, message =>
        {
            if (message.Subject == "2")
            {
                message.Body = body.ToPart();
            }
        });

        var results = await provider.GetRequiredService<IEmailSender>().SendBatchAsync(
            [Message("1"), Message("2"), Message("3"), Message("4")], Ct);

        Assert.Equal(
            [(EmailSendStatus.Sent, 1), (EmailSendStatus.Sent, 2), (EmailSendStatus.DeliveryUnknown, 1), (EmailSendStatus.Sent, 1)],
            results.Select(result => (result.Status, result.Attempts)));
        Assert.Equal((3, 4), (server.Connections, server.Messages));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public async Task The_end_is_recognised_wherever_the_buffer_of_mailkit_splits_it(int missing)
    {
        // The message fills two buffers of 4096 bytes but for a few bytes, so its end marker straddles them or not. The
        // answer never comes: only a client that saw the marker leave lets the cancellation interrupt the wait.
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var server = new ScriptedSmtpServer(script: command =>
        {
            if (command != ScriptedSmtpServer.EndOfData)
            {
                return null;
            }

            cancel.Cancel();
            return ScriptedReply.Silence;
        });
        await using var provider = Services(server, certificate: null, message => FillTo(message, 8192 - missing));

        var result = await provider.GetRequiredService<IEmailSender>().SendAsync(Message("Alert"), cancel.Token);

        Assert.Equal((EmailSendStatus.DeliveryUnknown, 1), (result.Status, result.Attempts));
        Assert.DoesNotContain("timed out", result.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, server.Messages);
    }

    [Fact]
    public async Task A_binary_message_is_sent_with_data_even_when_the_server_offers_chunking()
    {
        await using var server = new ScriptedSmtpServer(script: command => command.StartsWith("EHLO", StringComparison.Ordinal)
            ? new ScriptedReply("250-scripted.example.test\r\n250-PIPELINING\r\n250-8BITMIME\r\n250-CHUNKING\r\n250 BINARYMIME")
            : null);
        await using var provider = Services(server, certificate: null, message => message.Body = new MimePart("application", "octet-stream")
        {
            Content = new MimeContent(new MemoryStream([0, 1, 2, 200, 255])),
            ContentTransferEncoding = ContentEncoding.Binary,
        });

        var result = await provider.GetRequiredService<IEmailSender>().SendAsync(Message("Alert"), Ct);

        Assert.Equal(new EmailSendResult(EmailSendStatus.Sent, null, 1), result);
        Assert.Contains("DATA", server.Commands);
        Assert.DoesNotContain(server.Commands, command => command.StartsWith("BDAT", StringComparison.Ordinal));
        Assert.Equal(1, server.Messages);
    }

    private static EmailMessage Message(string subject, string body = "The body of the message.") => new()
    {
        Subject = subject,
        To = [new EmailAddress("someone@example.test")],
        TextBody = body,
    };

    private static X509Certificate2 Certificate()
    {
        using var key = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=127.0.0.1", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        // Windows only serves TLS with a key it has imported.
        return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), password: null);
    }

    /// <summary>Gives the message a body of dashes such that it takes exactly this many bytes on the network.</summary>
    private static void FillTo(MimeMessage message, int size)
    {
        var format = FormatOptions.Default.Clone();
        format.NewLineFormat = NewLineFormat.Dos;
        format.EnsureNewLine = true;
        message.Body = Part(new MemoryStream(Encoding.ASCII.GetBytes("\r\n")));
        using var measure = new MeasuringStream();
        message.WriteTo(format, measure, Ct);
        var line = new string('-', 62) + "\r\n";
        var missing = size - (int)measure.Length;
        var body = string.Concat(Enumerable.Repeat(line, missing / line.Length)) + new string('-', missing % line.Length) + "\r\n";
        message.Body = Part(new MemoryStream(Encoding.ASCII.GetBytes(body)));
    }

    private static MimePart Part(Stream content) => new("text", "plain")
    {
        Content = new MimeContent(content),
        ContentTransferEncoding = ContentEncoding.SevenBit,
    };

    private static ServiceProvider Services(ScriptedSmtpServer server, X509Certificate2? certificate, Action<MimeMessage>? prepare = null) =>
        new ServiceCollection()
            .AddLogging()
            .AddSingleton<ISmtpTransport>(provider => new PreparingTransport(
                new MailKitSmtpTransport(provider.GetRequiredService<ILogger<MailKitSmtpTransport>>()), prepare ?? (static _ => { })))
            .AddLyraMail(section: null, configure: options =>
            {
                options.Host = "127.0.0.1";
                options.Port = server.Port;
                options.Security = certificate is null ? SmtpSecurity.None : SmtpSecurity.SslOnConnect;
                options.FromAddress = "noreply@example.test";
                options.Timeout = TimeSpan.FromSeconds(20);
                options.MaxRetries = 2;
                options.RetryDelay = TimeSpan.FromMilliseconds(10);
                if (certificate is not null)
                {
                    options.TrustedCertificateFingerprints.Add(Convert.ToHexString(SHA256.HashData(certificate.RawData)));
                }
            })
            .BuildServiceProvider();

    /// <summary>The real transport, given messages the test has changed.</summary>
    private sealed class PreparingTransport(ISmtpTransport inner, Action<MimeMessage> prepare) : ISmtpTransport
    {
        public async Task<ISmtpSession> ConnectAsync(LyraMailOptions options, CancellationToken cancellationToken) =>
            new Session(await inner.ConnectAsync(options, cancellationToken), prepare);

        private sealed class Session(ISmtpSession inner, Action<MimeMessage> prepare) : ISmtpSession
        {
            public bool IsConnected => inner.IsConnected;

            public Task SendAsync(MimeMessage message, BodyTransmission transmission)
            {
                prepare(message);
                return inner.SendAsync(message, transmission);
            }

            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    /// <summary>A body that runs an action once, between two of its lines, when it is read to be written after DATA.</summary>
    private sealed class InterruptedBody(string line, int before, int after, ScriptedSmtpServer server, Func<Task> interrupt)
    {
        private readonly byte[] _bytes = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat(line, before + after)));

        public bool Interrupted { get; private set; }

        public MimePart ToPart() => Part(new Content(this));

        private sealed class Content(InterruptedBody body) : MemoryStream(body._bytes, writable: false)
        {
            private readonly int _at = body._bytes.Length / (body.Lines) * body.Before;

            public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
                Read(buffer, offset, await LimitAsync(count));

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                var limit = await LimitAsync(buffer.Length);
                return Read(buffer.Span[..limit]);
            }

            /// <summary>Stops a read at the interruption point, and interrupts there.</summary>
            private async Task<int> LimitAsync(int count)
            {
                if (Position < _at)
                {
                    return (int)Math.Min(count, _at - Position);
                }

                // The message is also read to be measured: it is written only once the server waits for its content.
                if (Position == _at && !body.Interrupted && body.Server.Commands.Count(command => command == "DATA") > body.Server.Messages)
                {
                    body.Interrupted = true;
                    await body.InterruptAsync();
                }

                return count;
            }
        }

        private int Lines => before + after;

        private int Before => before;

        private ScriptedSmtpServer Server => server;

        private Task InterruptAsync() => interrupt();
    }
}
