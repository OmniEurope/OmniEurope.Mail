using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace LyraEuropa.Mail.Tests;

public sealed class SmtpEmailSenderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<IReadOnlyList<EmailSendResult>> SendTwoMessagesWithOneRetryAsync(FakeTransport transport)
    {
        var sender = SenderFactory.Create(transport, SenderFactory.Configured(o => o.MaxRetries = 1));
        return await sender.SendBatchAsync([SenderFactory.Message(), SenderFactory.Message()], Ct);
    }

    private static async Task<(EmailSendResult Result, FakeTransport Transport)> SendOneMessageAfterOneSendFailureAsync(Exception failure)
    {
        var transport = new FakeTransport().ScriptSends(failure);
        var sender = SenderFactory.Create(transport, SenderFactory.Configured());
        return (await sender.SendAsync(SenderFactory.Message(), Ct), transport);
    }

    [Fact]
    public async Task A_message_is_sent_over_one_connection_and_reported_sent()
    {
        var transport = new FakeTransport();
        var sender = SenderFactory.Create(transport, SenderFactory.Configured());

        var result = await sender.SendAsync(SenderFactory.Message(), Ct);

        Assert.Equal(new EmailSendResult(EmailSendStatus.Sent, null, 1), result);
        Assert.True(result.IsSuccess);
        Assert.Equal(1, transport.Connections);
        var sent = Assert.Single(transport.Sent);
        Assert.Equal("Hello", sent.Subject);
        Assert.Equal("noreply@example.test", Assert.IsType<MailboxAddress>(Assert.Single(sent.From)).Address);
        Assert.True(Assert.Single(transport.Sessions).Disposed);
    }

    [Fact]
    public async Task Without_settings_nothing_is_attempted_and_every_message_says_not_configured()
    {
        var transport = new FakeTransport();
        var sender = SenderFactory.Create(transport, new LyraMailOptions());

        var results = await sender.SendBatchAsync([SenderFactory.Message(), SenderFactory.Message()], Ct);

        Assert.All(results, r => Assert.Equal(new EmailSendResult(EmailSendStatus.NotConfigured, SmtpEmailSender.NotConfiguredDetail, 0), r));
        Assert.False(results[0].IsSuccess);
        Assert.Equal(0, transport.Connections);
    }

    [Fact]
    public async Task An_invalid_message_is_refused_without_connecting_and_the_next_one_is_sent()
    {
        var transport = new FakeTransport();
        var sender = SenderFactory.Create(transport, SenderFactory.Configured());
        var invalid = new EmailMessage { Subject = "No recipient", TextBody = "Body" };

        var results = await sender.SendBatchAsync([invalid, SenderFactory.Message()], Ct);

        Assert.Equal(EmailSendStatus.InvalidMessage, results[0].Status);
        Assert.Equal("The message has no recipient.", results[0].Detail);
        Assert.Equal(0, results[0].Attempts);
        Assert.Equal(EmailSendStatus.Sent, results[1].Status);
        Assert.Equal(1, transport.Connections);
    }

    [Fact]
    public async Task A_batch_shares_one_connection()
    {
        var transport = new FakeTransport();
        var sender = SenderFactory.Create(transport, SenderFactory.Configured());

        var results = await sender.SendBatchAsync([SenderFactory.Message("1"), SenderFactory.Message("2"), SenderFactory.Message("3")], Ct);

        Assert.All(results, r => Assert.Equal(EmailSendStatus.Sent, r.Status));
        Assert.Equal(1, transport.Connections);
        Assert.Equal(["1", "2", "3"], transport.Sent.Select(m => m.Subject));
    }

    [Fact]
    public async Task An_empty_batch_returns_no_result_and_never_connects()
    {
        var transport = new FakeTransport();
        var sender = SenderFactory.Create(transport, SenderFactory.Configured());

        var results = await sender.SendBatchAsync([], Ct);

        Assert.Empty(results);
        Assert.Equal(0, transport.Connections);
    }

    [Fact]
    public async Task A_transient_connection_failure_is_retried_with_a_doubling_delay()
    {
        var transport = new FakeTransport().FailConnect(new IOException("reset"), new IOException("reset"));
        var time = new ImmediateTimeProvider();
        var sender = SenderFactory.Create(transport, SenderFactory.Configured(o => o.MaxRetries = 2), time: time);

        var result = await sender.SendAsync(SenderFactory.Message(), Ct);

        Assert.Equal(new EmailSendResult(EmailSendStatus.Sent, null, 3), result);
        Assert.Equal(3, transport.Connections);
        Assert.Equal([TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2)], time.Delays);
    }

    [Fact]
    public async Task Once_retries_are_exhausted_the_connection_failure_is_reported_and_the_rest_of_the_batch_is_not_attempted()
    {
        var transport = new FakeTransport().FailConnect(new IOException("refused"), new IOException("refused"));

        var results = await SendTwoMessagesWithOneRetryAsync(transport);

        Assert.Equal(new EmailSendResult(EmailSendStatus.ConnectionFailed, "refused", 2), results[0]);
        Assert.Equal(new EmailSendResult(EmailSendStatus.ConnectionFailed, "refused", 0), results[1]);
        Assert.Equal(2, transport.Connections);
    }

    [Theory]
    [MemberData(nameof(SendFailures))]
    public async Task A_send_failure_that_outlasts_the_retries_fails_that_message_only_and_the_next_one_is_sent(Exception failure, EmailSendStatus expected)
    {
        var transport = new FakeTransport().ScriptSends(failure, failure);
        var sender = SenderFactory.Create(transport, SenderFactory.Configured(o => o.MaxRetries = 1));

        var results = await sender.SendBatchAsync([SenderFactory.Message("1"), SenderFactory.Message("2")], Ct);

        Assert.Equal(new EmailSendResult(expected, failure.Message, 2), results[0]);
        Assert.Equal(new EmailSendResult(EmailSendStatus.Sent, null, 1), results[1]);
        Assert.Equal("2", Assert.Single(transport.Sent).Subject);
        Assert.Equal(3, transport.Connections);
    }

    [Fact]
    public async Task When_reconnecting_after_a_send_failure_fails_the_rest_of_the_batch_is_not_attempted()
    {
        var transport = new FakeTransport()
            .ScriptSends(new IOException("connection reset"))
            .FailConnect(null, new AuthenticationException("535 Authentication failed"));
        var sender = SenderFactory.Create(transport, SenderFactory.Configured(o => o.MaxRetries = 0));

        var results = await sender.SendBatchAsync([SenderFactory.Message("1"), SenderFactory.Message("2"), SenderFactory.Message("3")], Ct);

        Assert.Equal(new EmailSendResult(EmailSendStatus.ConnectionFailed, "connection reset", 1), results[0]);
        Assert.Equal(new EmailSendResult(EmailSendStatus.AuthenticationFailed, "535 Authentication failed", 1), results[1]);
        Assert.Equal(new EmailSendResult(EmailSendStatus.AuthenticationFailed, "535 Authentication failed", 0), results[2]);
        Assert.Empty(transport.Sent);
        Assert.Equal(2, transport.Connections);
    }

    public static TheoryData<Exception, EmailSendStatus> SendFailures() => new()
    {
        { new IOException("connection reset"), EmailSendStatus.ConnectionFailed },
        { new TimeoutException("timed out"), EmailSendStatus.TimedOut },
    };

    [Fact]
    public async Task Refused_credentials_are_not_retried_and_fail_the_whole_batch()
    {
        var transport = new FakeTransport().FailConnect(new AuthenticationException("535 Authentication failed"));
        var time = new ImmediateTimeProvider();
        var sender = SenderFactory.Create(transport, SenderFactory.Configured(), time: time);

        var results = await sender.SendBatchAsync([SenderFactory.Message(), SenderFactory.Message()], Ct);

        Assert.Equal(new EmailSendResult(EmailSendStatus.AuthenticationFailed, "535 Authentication failed", 1), results[0]);
        Assert.Equal(EmailSendStatus.AuthenticationFailed, results[1].Status);
        Assert.Equal(0, results[1].Attempts);
        Assert.Equal(1, transport.Connections);
        Assert.Empty(time.Delays);
    }

    [Fact]
    public async Task A_rejected_recipient_fails_that_message_only_and_keeps_the_connection()
    {
        var rejection = new SmtpCommandException(SmtpErrorCode.RecipientNotAccepted, SmtpStatusCode.MailboxUnavailable, new MailboxAddress(null, "nobody@example.test"), "550 No such user");
        var transport = new FakeTransport().ScriptSends(rejection);
        var sender = SenderFactory.Create(transport, SenderFactory.Configured());

        var results = await sender.SendBatchAsync([SenderFactory.Message("1"), SenderFactory.Message("2")], Ct);

        Assert.Equal(new EmailSendResult(EmailSendStatus.RecipientRejected, "550 No such user", 1, 550), results[0]);
        Assert.Equal(EmailSendStatus.Sent, results[1].Status);
        Assert.Equal(1, transport.Connections);
    }

    [Theory]
    [InlineData(SmtpErrorCode.SenderNotAccepted, SmtpStatusCode.MailboxNameNotAllowed, EmailSendStatus.SenderRejected)]
    [InlineData(SmtpErrorCode.MessageNotAccepted, SmtpStatusCode.TransactionFailed, EmailSendStatus.MessageRejected)]
    [InlineData(SmtpErrorCode.UnexpectedStatusCode, SmtpStatusCode.ExceededStorageAllocation, EmailSendStatus.MessageRejected)]
    public async Task A_permanent_refusal_is_reported_with_its_status_and_code(SmtpErrorCode code, SmtpStatusCode smtpStatus, EmailSendStatus expected)
    {
        var transport = new FakeTransport().ScriptSends(new SmtpCommandException(code, smtpStatus, "refused"));
        var time = new ImmediateTimeProvider();
        var sender = SenderFactory.Create(transport, SenderFactory.Configured(), time: time);

        var result = await sender.SendAsync(SenderFactory.Message(), Ct);

        Assert.Equal(new EmailSendResult(expected, "refused", 1, (int)smtpStatus), result);
        Assert.Empty(time.Delays);
    }

    [Fact]
    public async Task A_temporary_refusal_is_retried_on_the_same_connection()
    {
        var (result, transport) = await SendOneMessageAfterOneSendFailureAsync(new SmtpCommandException(SmtpErrorCode.MessageNotAccepted, SmtpStatusCode.MailboxBusy, "450 Try again later"));

        Assert.Equal(new EmailSendResult(EmailSendStatus.Sent, null, 2), result);
        Assert.Equal(1, transport.Connections);
    }

    [Fact]
    public async Task A_temporary_refusal_that_lasts_is_reported_after_the_retries()
    {
        var busy = new SmtpCommandException(SmtpErrorCode.MessageNotAccepted, SmtpStatusCode.MailboxBusy, "450 Busy");
        var transport = new FakeTransport().ScriptSends(busy, busy);

        var results = await SendTwoMessagesWithOneRetryAsync(transport);

        Assert.Equal(new EmailSendResult(EmailSendStatus.MessageRejected, "450 Busy", 2, 450), results[0]);
        Assert.Equal(EmailSendStatus.Sent, results[1].Status);
    }

    [Fact]
    public async Task A_connection_lost_during_a_send_reconnects_for_the_retry()
    {
        var (result, transport) = await SendOneMessageAfterOneSendFailureAsync(new IOException("connection reset"));

        Assert.Equal(new EmailSendResult(EmailSendStatus.Sent, null, 2), result);
        Assert.Equal(2, transport.Connections);
        Assert.All(transport.Sessions, s => Assert.True(s.Disposed));
    }

    [Theory]
    [MemberData(nameof(UnansweredFailures))]
    public async Task Once_the_end_of_the_message_is_handed_over_a_missing_answer_is_never_retried(Exception failure)
    {
        var transport = new FakeTransport { WritesWholeMessage = true }.ScriptSends(failure);
        var time = new ImmediateTimeProvider();
        var logs = new CapturingLoggerProvider();
        var sender = SenderFactory.Create(transport, SenderFactory.Configured(), logs, time);

        var results = await sender.SendBatchAsync([SenderFactory.Message("1"), SenderFactory.Message("2")], Ct);

        Assert.Equal(
            new EmailSendResult(EmailSendStatus.DeliveryUnknown, SmtpFailure.UnknownDeliveryDetail + failure.Message, 1), results[0]);
        Assert.Equal(new EmailSendResult(EmailSendStatus.Sent, null, 1), results[1]);
        Assert.Empty(time.Delays);
        Assert.Equal(2, transport.Connections);
        Assert.Contains(logs.Entries, e => e.EventId == 6 && e.Level == LogLevel.Warning);
        Assert.DoesNotContain(logs.Entries, e => e.EventId == 2);
    }

    public static TheoryData<Exception> UnansweredFailures() => new()
    {
        new IOException("connection reset"),
        new TimeoutException("timed out"),
        new OperationCanceledException("MailKit timeout"),
        new SmtpProtocolException("unexpectedly disconnected"),
        new System.Net.Sockets.SocketException((int)System.Net.Sockets.SocketError.ConnectionReset),
        new MailKit.ServiceNotConnectedException("closed"),
    };

    [Fact]
    public async Task A_temporary_refusal_of_a_transmitted_message_is_retried()
    {
        var transport = new FakeTransport { WritesWholeMessage = true }
            .ScriptSends(new SmtpCommandException(SmtpErrorCode.MessageNotAccepted, SmtpStatusCode.ErrorInProcessing, "451 Try again"));
        var sender = SenderFactory.Create(transport, SenderFactory.Configured());

        var result = await sender.SendAsync(SenderFactory.Message(), Ct);

        Assert.Equal(new EmailSendResult(EmailSendStatus.Sent, null, 2), result);
    }

    [Fact]
    public async Task With_no_retry_allowed_a_transient_failure_is_reported_at_once()
    {
        var transport = new FakeTransport().FailConnect(new TimeoutException("timed out"));
        var sender = SenderFactory.Create(transport, SenderFactory.Configured(o => o.MaxRetries = 0));

        var result = await sender.SendAsync(SenderFactory.Message(), Ct);

        Assert.Equal(new EmailSendResult(EmailSendStatus.TimedOut, "timed out", 1), result);
    }

    [Fact]
    public async Task A_cancellation_asked_by_the_caller_propagates()
    {
        var transport = new FakeTransport();
        var sender = SenderFactory.Create(transport, SenderFactory.Configured());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.SendAsync(SenderFactory.Message(), cancelled.Token));
    }

    [Fact]
    public async Task An_exception_that_is_not_an_smtp_failure_propagates()
    {
        var transport = new FakeTransport().FailConnect(new InvalidOperationException("bug"));
        var sender = SenderFactory.Create(transport, SenderFactory.Configured());

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => sender.SendAsync(SenderFactory.Message(), Ct));
        Assert.Equal("bug", exception.Message);
    }

    [Fact]
    public async Task Null_arguments_are_refused()
    {
        var sender = SenderFactory.Create(new FakeTransport(), SenderFactory.Configured());

        await Assert.ThrowsAsync<ArgumentNullException>(() => sender.SendAsync(null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => sender.SendBatchAsync(null!, Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => sender.SendBatchAsync([SenderFactory.Message(), null!], Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => sender.TestAsync(null!, Ct));
    }

    [Fact]
    public async Task The_connection_test_succeeds_without_sending_and_closes_the_session()
    {
        var transport = new FakeTransport();
        var sender = SenderFactory.Create(transport, SenderFactory.Configured());

        var result = await sender.TestAsync(Ct);

        Assert.Equal(new SmtpConnectionResult(SmtpConnectionStatus.Succeeded, null), result);
        Assert.True(result.IsSuccess);
        Assert.Empty(transport.Sent);
        Assert.True(Assert.Single(transport.Sessions).Disposed);
    }

    [Fact]
    public async Task The_connection_test_uses_the_settings_it_is_given()
    {
        var transport = new FakeTransport();
        var sender = SenderFactory.Create(transport, new LyraMailOptions());
        var candidate = SenderFactory.Configured(o => o.Host = "candidate.example.test");

        var result = await sender.TestAsync(candidate, Ct);

        Assert.True(result.IsSuccess);
        Assert.Same(candidate, transport.LastOptions);
    }

    [Theory]
    [MemberData(nameof(ConnectionFailures))]
    public async Task The_connection_test_reports_why_the_connection_failed(Exception failure, SmtpConnectionStatus expected)
    {
        var transport = new FakeTransport().FailConnect(failure);
        var logs = new CapturingLoggerProvider();
        var sender = SenderFactory.Create(transport, SenderFactory.Configured(), logs);

        var result = await sender.TestAsync(Ct);

        Assert.Equal(new SmtpConnectionResult(expected, failure.Message), result);
        Assert.Equal(1, transport.Connections);
        Assert.Contains(logs.Entries, e => e.EventId == 5 && e.Level == LogLevel.Warning && e.Message.Contains(expected.ToString(), StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_connection_test_without_settings_logs_no_warning()
    {
        var logs = new CapturingLoggerProvider();
        var sender = SenderFactory.Create(new FakeTransport(), new LyraMailOptions(), logs);

        var result = await sender.TestAsync(Ct);

        Assert.Equal(SmtpConnectionStatus.NotConfigured, result.Status);
        Assert.DoesNotContain(logs.Entries, e => e.Level >= LogLevel.Warning);
    }

    public static TheoryData<Exception, SmtpConnectionStatus> ConnectionFailures() => new()
    {
        { new IOException("refused"), SmtpConnectionStatus.ConnectionFailed },
        { new TimeoutException("slow"), SmtpConnectionStatus.TimedOut },
        { new SslHandshakeException("untrusted"), SmtpConnectionStatus.TlsFailed },
        { new AuthenticationException("bad password"), SmtpConnectionStatus.AuthenticationFailed },
    };

    [Fact]
    public async Task The_connection_test_without_settings_says_not_configured()
    {
        var transport = new FakeTransport();
        var sender = SenderFactory.Create(transport, new LyraMailOptions());

        var result = await sender.TestAsync(Ct);

        Assert.Equal(new SmtpConnectionResult(SmtpConnectionStatus.NotConfigured, SmtpEmailSender.NotConfiguredDetail), result);
        Assert.Equal(0, transport.Connections);
    }

    [Fact]
    public async Task The_connection_test_refuses_unusable_settings_without_connecting()
    {
        var transport = new FakeTransport();
        var sender = SenderFactory.Create(transport, new LyraMailOptions());

        var result = await sender.TestAsync(SenderFactory.Configured(o => o.Port = 0), Ct);

        Assert.Equal(SmtpConnectionStatus.InvalidSettings, result.Status);
        Assert.Equal("Smtp:Port must be between 1 and 65535, not 0.", result.Detail);
        Assert.Equal(0, transport.Connections);
    }

    [Fact]
    public async Task An_unreadable_attached_message_fails_its_own_message_only()
    {
        var transport = new FakeTransport();
        var sender = SenderFactory.Create(transport, SenderFactory.Configured());
        var unreadable = new EmailMessage
        {
            Subject = "Forward",
            To = [new EmailAddress("someone@example.test")],
            TextBody = "See attached.",
            Attachments = [new EmailAttachment("original.eml", "message/rfc822", Array.Empty<byte>())],
        };

        var results = await sender.SendBatchAsync([unreadable, SenderFactory.Message()], Ct);

        Assert.Equal((EmailSendStatus.InvalidMessage, 0), (results[0].Status, results[0].Attempts));
        Assert.Equal(EmailSendStatus.Sent, results[1].Status);
        Assert.Single(transport.Sent);
    }

    [Fact]
    public void A_status_that_is_not_a_connection_failure_cannot_become_a_connection_status() =>
        Assert.Throws<System.Diagnostics.UnreachableException>(() => SmtpEmailSender.ToConnectionStatus(EmailSendStatus.RecipientRejected));
}
