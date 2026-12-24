using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;

namespace LyraEuropa.Mail.Tests;

public sealed class LoggingAndFailureTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Logs_carry_the_subject_and_masked_recipients_never_the_body_the_password_or_an_address()
    {
        var logs = new CapturingLoggerProvider();
        var rejection = new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxUnavailable, "550 <second.person@example.test> unknown");
        var transport = new FakeTransport().ScriptSends(null, rejection);
        var options = SenderFactory.Configured();
        var sender = SenderFactory.Create(transport, options, logs);
        var message = new EmailMessage
        {
            Subject = "Weekly report",
            To = [new EmailAddress("first.person@example.test")],
            Cc = [new EmailAddress("copy.person@example.test")],
            TextBody = "Confidential body text",
            HtmlBody = "<p>Confidential html</p>",
        };

        await sender.SendBatchAsync([message, SenderFactory.Message("Second", "second.person@example.test")], Ct);

        var text = logs.AllText;
        Assert.Contains("Weekly report", text, StringComparison.Ordinal);
        Assert.Contains("f***@example.test, c***@example.test", text, StringComparison.Ordinal);
        Assert.Contains("s***@example.test", text, StringComparison.Ordinal);
        foreach (var secret in new[] { options.Password!, "Confidential", "first.person", "copy.person", "second.person" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains(logs.Entries, e => e.EventId == 1 && e.Level == LogLevel.Information);
        Assert.Contains(logs.Entries, e => e.EventId == 2 && e.Level == LogLevel.Warning && e.Message.Contains("RecipientRejected", StringComparison.Ordinal) && e.Message.Contains("550", StringComparison.Ordinal));
    }

    [Fact]
    public async Task No_text_of_a_caller_can_start_a_new_log_line()
    {
        var logs = new CapturingLoggerProvider();
        var sender = SenderFactory.Create(new FakeTransport().FailConnect(new SocketException()), SenderFactory.Configured(o => o.MaxRetries = 0), logs);
        var candidate = SenderFactory.Configured(o => o.Host = "smtp.example.test\r\nforged host line");

        // The connection test fails, then: a subject refused for its line break, an address refused for its own, and a
        // subject that is accepted, whose separator and bell are neither CR nor LF.
        await sender.TestAsync(candidate, Ct);
        await sender.SendBatchAsync(
            [
                SenderFactory.Message("Alert\r\nEmail sent: forged"),
                SenderFactory.Message("Hello", "someone@example.test\r\nforged line"),
                SenderFactory.Message("One\u2028two\u0007"),
            ],
            Ct);

        Assert.Equal(4, logs.Entries.Count);
        Assert.All(logs.Entries, entry => Assert.DoesNotContain(
            entry.Message + string.Concat(entry.Values.Select(value => value.Value)),
            (char c) => char.IsControl(c) || c is '\u2028' or '\u2029'));
        Assert.Contains("\"Alert  Email sent: forged\"", logs.AllText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_retry_is_logged()
    {
        var logs = new CapturingLoggerProvider();
        var sender = SenderFactory.Create(new FakeTransport().FailConnect(new SocketException()), SenderFactory.Configured(), logs);

        await sender.SendAsync(SenderFactory.Message(), Ct);

        Assert.Contains(logs.Entries, e => e.EventId == 3 && e.Message.Contains("retry 1 of 2", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("someone@example.test", "s***@example.test")]
    [InlineData("a@b", "a***@b")]
    [InlineData("nodomain", "***")]
    [InlineData("@example.test", "***")]
    [InlineData("", "***")]
    public void An_address_is_masked_down_to_its_first_letter_and_domain(string address, string expected) =>
        Assert.Equal(expected, LyraMailLog.Mask(address));

    [Theory]
    [InlineData(null, null)]
    [InlineData("Disk almost full: caf\u00e9", "Disk almost full: caf\u00e9")]
    [InlineData("a\r\nb\tc\u2028d\u2029e", "a  b c d e")]
    public void A_text_is_written_on_one_line(string? text, string? expected) => Assert.Equal(expected, LyraMailLog.OneLine(text));

    [Theory]
    [MemberData(nameof(ConnectFailures))]
    public void Connection_failures_are_classified(Exception exception, EmailSendStatus status, bool transient)
    {
        var failure = Assert.NotNull(SmtpFailure.FromConnect(exception, CancellationToken.None));

        Assert.Equal((status, transient, true), (failure.Status, failure.Transient, failure.ConnectionLevel));
    }

    public static TheoryData<Exception, EmailSendStatus, bool> ConnectFailures() => new()
    {
        { new AuthenticationException("no"), EmailSendStatus.AuthenticationFailed, false },
        { new SslHandshakeException("no"), EmailSendStatus.TlsFailed, false },
        { new SslHandshakeException("refused", new System.Security.Authentication.AuthenticationException("certificate")), EmailSendStatus.TlsFailed, false },
        { new SslHandshakeException("cut", new IOException("unexpected EOF")), EmailSendStatus.ConnectionFailed, true },
        { new SslHandshakeException("slow", new TimeoutException("slow")), EmailSendStatus.TimedOut, true },
        { new AuthenticationException("454", new SmtpCommandException(SmtpErrorCode.UnexpectedStatusCode, SmtpStatusCode.TemporaryAuthenticationFailure, "454 later")), EmailSendStatus.AuthenticationFailed, true },
        { new AuthenticationException("535", new SmtpCommandException(SmtpErrorCode.UnexpectedStatusCode, SmtpStatusCode.AuthenticationInvalidCredentials, "535 no")), EmailSendStatus.AuthenticationFailed, false },
        { new NotSupportedException("The SMTP server does not support the STARTTLS extension."), EmailSendStatus.TlsFailed, false },
        { new SmtpCommandException(SmtpErrorCode.UnexpectedStatusCode, SmtpStatusCode.ServiceNotAvailable, "421 busy"), EmailSendStatus.ConnectionFailed, true },
        { new SmtpCommandException(SmtpErrorCode.UnexpectedStatusCode, SmtpStatusCode.TransactionFailed, "554 go away"), EmailSendStatus.ConnectionFailed, false },
        // A reply below 400 where another was expected is not a temporary refusal either.
        { new SmtpCommandException(SmtpErrorCode.UnexpectedStatusCode, SmtpStatusCode.StartMailInput, "354 out of place"), EmailSendStatus.ConnectionFailed, false },
        { new SocketException((int)SocketError.ConnectionRefused), EmailSendStatus.ConnectionFailed, true },
        { new SmtpProtocolException("garbage"), EmailSendStatus.ConnectionFailed, true },
        { new ServiceNotConnectedException("closed"), EmailSendStatus.ConnectionFailed, true },
        { new TimeoutException("slow"), EmailSendStatus.TimedOut, true },
        { new OperationCanceledException("MailKit timeout"), EmailSendStatus.TimedOut, true },
        { new IOException("slow", new SocketException((int)SocketError.TimedOut)), EmailSendStatus.TimedOut, true },
        { new SocketException((int)SocketError.TimedOut), EmailSendStatus.TimedOut, true },
    };

    [Fact]
    public void A_cancellation_the_caller_asked_for_and_foreign_exceptions_are_not_smtp_failures()
    {
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        Assert.Null(SmtpFailure.FromConnect(new OperationCanceledException(cancelled.Token), cancelled.Token));
        Assert.Null(SmtpFailure.FromSend(new OperationCanceledException(cancelled.Token), cancelled.Token));
        Assert.Null(SmtpFailure.FromConnect(new ArgumentException("bug"), CancellationToken.None));
        Assert.Null(SmtpFailure.FromSend(new NotSupportedException("bug"), CancellationToken.None));
    }

    [Fact]
    public void A_server_that_demands_authentication_during_a_send_is_a_permanent_authentication_failure()
    {
        var failure = Assert.NotNull(SmtpFailure.FromSend(new ServiceNotAuthenticatedException("530 Authentication required"), CancellationToken.None));

        Assert.Equal((EmailSendStatus.AuthenticationFailed, false, (int?)530), (failure.Status, failure.Transient, failure.SmtpStatusCode));
    }

    [Fact]
    public void Security_maps_to_the_mailkit_socket_options()
    {
        Assert.Equal(SecureSocketOptions.None, MailKitSmtpTransport.ToSocketOptions(SmtpSecurity.None));
        Assert.Equal(SecureSocketOptions.StartTls, MailKitSmtpTransport.ToSocketOptions(SmtpSecurity.StartTls));
        Assert.Equal(SecureSocketOptions.SslOnConnect, MailKitSmtpTransport.ToSocketOptions(SmtpSecurity.SslOnConnect));
    }

    [Fact]
    public void A_certificate_is_trusted_when_it_validates_or_its_fingerprint_is_pinned()
    {
        using var key = RSA.Create(2048);
        using var certificate = new CertificateRequest("CN=smtp.example.test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        var pinned = new HashSet<string>(StringComparer.Ordinal) { Convert.ToHexString(SHA256.HashData(certificate.RawData)) };
        var empty = new HashSet<string>(StringComparer.Ordinal);

        Assert.True(MailKitSmtpTransport.IsTrusted(certificate, SslPolicyErrors.None, empty));
        Assert.True(MailKitSmtpTransport.IsTrusted(certificate, SslPolicyErrors.RemoteCertificateChainErrors, pinned));
        Assert.False(MailKitSmtpTransport.IsTrusted(certificate, SslPolicyErrors.RemoteCertificateChainErrors, empty));
        Assert.False(MailKitSmtpTransport.IsTrusted(null, SslPolicyErrors.RemoteCertificateNotAvailable, pinned));
    }
}
