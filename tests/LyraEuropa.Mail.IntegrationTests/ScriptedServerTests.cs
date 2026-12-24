using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using LyraEuropa.Mail.Tests;

namespace LyraEuropa.Mail.IntegrationTests;

/// <summary>The MailKit adapter against a scripted server, for the server behaviours Mailpit does not offer.</summary>
public sealed class ScriptedServerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_server_that_offers_no_authentication_refuses_the_credentials_as_an_authentication_failure()
    {
        await using var server = new ScriptedSmtpServer(resetOnQuit: false);
        var (provider, _) = Services(server, userName: "someone");
        await using var _ = provider;

        var test = await provider.GetRequiredService<ISmtpConnectionTester>().TestAsync(Ct);

        Assert.Equal(SmtpConnectionStatus.AuthenticationFailed, test.Status);
        Assert.Contains("offers no authentication", test.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain(server.Commands, command => command.StartsWith("AUTH", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task A_connection_reset_on_quit_leaves_the_result_unchanged()
    {
        await using var server = new ScriptedSmtpServer(resetOnQuit: true);
        var (provider, logs) = Services(server, userName: null);
        await using var _ = provider;

        var test = await provider.GetRequiredService<ISmtpConnectionTester>().TestAsync(Ct);

        Assert.Equal(new SmtpConnectionResult(SmtpConnectionStatus.Succeeded, null), test);
        Assert.Contains("QUIT", server.Commands);
        // MailKit swallows a failed QUIT itself: the guard of MailKitSmtpSession.DisposeAsync is not reached (it is
        // admitted in .config/coverage-exceptions.json). Should a later MailKit rethrow, the guard logs event 4.
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Warning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_message_whose_end_was_received_without_an_answer_is_sent_once_and_reported_unknown(bool cut)
    {
        await using var server = new ScriptedSmtpServer(script: line =>
            line == ScriptedSmtpServer.EndOfData ? (cut ? ScriptedReply.Cut : ScriptedReply.Silence) : null);
        var (provider, logs) = Services(server, userName: null, Retrying);
        await using var _ = provider;

        var result = await provider.GetRequiredService<IEmailSender>().SendAsync(Message("Alert"), Ct);

        Assert.Equal((EmailSendStatus.DeliveryUnknown, 1), (result.Status, result.Attempts));
        Assert.False(result.IsSuccess);
        Assert.Equal(1, server.Messages);
        Assert.Contains(logs.Entries, entry => entry.EventId == 6 && entry.Level == LogLevel.Warning);
    }

    [Theory]
    [InlineData("DATA")]
    [InlineData(ScriptedSmtpServer.EndOfData)]
    public async Task A_failure_the_message_certainly_survives_is_retried(string step)
    {
        // A cut before the message is transmitted, and an explicit temporary refusal after it: the server has not
        // accepted the message in either case.
        var failures = 1;
        await using var server = new ScriptedSmtpServer(script: line =>
            line == step && failures-- > 0 ? step == "DATA" ? ScriptedReply.Cut : new ScriptedReply("451 try again") : null);
        var (provider, _) = Services(server, userName: null, Retrying);
        await using var _ = provider;

        var result = await provider.GetRequiredService<IEmailSender>().SendAsync(Message("Alert"), Ct);

        Assert.Equal(new EmailSendResult(EmailSendStatus.Sent, null, 2), result);
    }

    [Theory]
    [InlineData("MAIL")]
    [InlineData("RCPT")]
    public async Task A_server_that_demands_authentication_gives_every_message_its_result(string verb)
    {
        await using var server = new ScriptedSmtpServer(script: line =>
            line.StartsWith(verb, StringComparison.Ordinal) ? new ScriptedReply("530 5.7.0 Authentication required") : null);
        var (provider, _) = Services(server, userName: null, Retrying);
        await using var _ = provider;

        var results = await provider.GetRequiredService<IEmailSender>().SendBatchAsync([Message("1"), Message("2")], Ct);

        Assert.Equal(2, results.Count);
        Assert.All(results, result => Assert.Equal(
            (EmailSendStatus.AuthenticationFailed, 1, (int?)530), (result.Status, result.Attempts, result.SmtpStatusCode)));
        Assert.Equal(0, server.Messages);
    }

    [Theory]
    [InlineData(true, EmailSendStatus.ConnectionFailed)]
    [InlineData(false, EmailSendStatus.TimedOut)]
    public async Task A_network_failure_during_the_tls_handshake_is_retried(bool cut, EmailSendStatus expected)
    {
        await using var server = new ScriptedSmtpServer(
            script: _ => cut ? ScriptedReply.Cut : ScriptedReply.Silence, clientSpeaksFirst: true);
        var (provider, _) = Services(server, userName: null, options =>
        {
            Retrying(options);
            options.Security = SmtpSecurity.SslOnConnect;
        });
        await using var _ = provider;

        var result = await provider.GetRequiredService<IEmailSender>().SendAsync(Message("Alert"), Ct);

        Assert.Equal((expected, 3), (result.Status, result.Attempts));
        Assert.Equal(3, server.Connections);
    }

    [Fact]
    public async Task A_cancellation_during_the_tls_handshake_is_a_cancellation()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        await using var server = new ScriptedSmtpServer(
            script: _ =>
            {
                cancel.Cancel();
                return ScriptedReply.Silence;
            },
            clientSpeaksFirst: true);
        var (provider, _) = Services(server, userName: null, options => options.Security = SmtpSecurity.SslOnConnect);
        await using var _ = provider;

        var exception = await Assert.ThrowsAsync<EmailSendCanceledException>(
            () => provider.GetRequiredService<IEmailSender>().SendBatchAsync([Message("1"), Message("2")], cancel.Token));

        Assert.Empty(exception.Results);
        Assert.Equal(cancel.Token, exception.CancellationToken);
    }

    [Fact]
    public async Task A_cancelled_batch_gives_the_results_of_the_messages_already_sent()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var senders = 0;
        await using var server = new ScriptedSmtpServer(script: line =>
        {
            if (!line.StartsWith("MAIL", StringComparison.Ordinal) || ++senders < 2)
            {
                return null;
            }

            cancel.Cancel();
            return ScriptedReply.Silence;
        });
        var (provider, _) = Services(server, userName: null, Retrying);
        await using var _ = provider;

        var exception = await Assert.ThrowsAsync<EmailSendCanceledException>(
            () => provider.GetRequiredService<IEmailSender>().SendBatchAsync([Message("1"), Message("2"), Message("3")], cancel.Token));

        Assert.Equal([new EmailSendResult(EmailSendStatus.Sent, null, 1)], exception.Results);
        Assert.Equal(1, server.Messages);
    }

    [Fact]
    public async Task A_batch_cancelled_after_a_message_is_transmitted_reports_that_one_unknown()
    {
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var received = 0;
        await using var server = new ScriptedSmtpServer(script: line =>
        {
            if (line != ScriptedSmtpServer.EndOfData || ++received < 2)
            {
                return null;
            }

            cancel.Cancel();
            return ScriptedReply.Silence;
        });
        var (provider, _) = Services(server, userName: null, Retrying);
        await using var _ = provider;

        var exception = await Assert.ThrowsAsync<EmailSendCanceledException>(
            () => provider.GetRequiredService<IEmailSender>().SendBatchAsync([Message("1"), Message("2"), Message("3")], cancel.Token));

        Assert.Equal([EmailSendStatus.Sent, EmailSendStatus.DeliveryUnknown], exception.Results.Select(result => result.Status));
        Assert.Equal(2, server.Messages);
    }

    [Theory]
    [InlineData("454 4.7.0 Temporary authentication failure", 454, 3)]
    [InlineData("535 5.7.8 Authentication credentials invalid", 535, 1)]
    public async Task Only_a_temporary_refusal_of_the_authentication_is_retried(string reply, int code, int attempts)
    {
        await using var server = new ScriptedSmtpServer(script: line => line.Split(' ')[0] switch
        {
            "EHLO" => new ScriptedReply("250-scripted.example.test\r\n250 AUTH PLAIN"),
            "AUTH" => new ScriptedReply(reply),
            _ => null,
        });
        var (provider, _) = Services(server, userName: "someone", Retrying);
        await using var _ = provider;

        var result = await provider.GetRequiredService<IEmailSender>().SendAsync(Message("Alert"), Ct);

        Assert.Equal(
            (EmailSendStatus.AuthenticationFailed, attempts, (int?)code), (result.Status, result.Attempts, result.SmtpStatusCode));
        Assert.Equal(attempts, server.Connections);
    }

    [Fact]
    public async Task A_servers_reply_stays_out_of_the_health_description()
    {
        await using var server = new ScriptedSmtpServer(script: line => line.Split(' ')[0] is "EHLO" or "HELO"
            ? new ScriptedReply("554 no service for private.person@example.test")
            : null);
        var (provider, logs) = Services(server, userName: null);
        await using var _ = provider;
        var tester = provider.GetRequiredService<ISmtpConnectionTester>();
        var check = new SmtpHealthCheck(tester);
        var context = new HealthCheckContext { Registration = new HealthCheckRegistration("smtp", check, HealthStatus.Unhealthy, tags: null) };

        var test = await tester.TestAsync(Ct);
        var health = await check.CheckHealthAsync(context, Ct);

        // A settings page still gets the reply.
        Assert.Contains("private.person", test.Detail, StringComparison.Ordinal);
        Assert.Equal((HealthStatus.Unhealthy, "SMTP connection test failed: ConnectionFailed."), (health.Status, health.Description));
        Assert.DoesNotContain("private.person", logs.AllText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_silent_server_is_given_up_after_the_configured_timeout()
    {
        await using var server = new ScriptedSmtpServer(script: line => line.StartsWith("EHLO", StringComparison.Ordinal) ? ScriptedReply.Silence : null);
        var (provider, _) = Services(server, userName: null, options => options.Timeout = TimeSpan.FromSeconds(1));
        await using var _ = provider;
        var clock = Stopwatch.StartNew();

        var result = await provider.GetRequiredService<IEmailSender>().SendAsync(Message("Alert"), Ct);

        Assert.Equal((EmailSendStatus.TimedOut, 1), (result.Status, result.Attempts));
        // Far under the two minutes MailKit allows each operation when the setting does not reach it.
        Assert.InRange(clock.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(30));
    }

    private static void Retrying(LyraMailOptions options)
    {
        options.Timeout = TimeSpan.FromSeconds(2);
        options.MaxRetries = 2;
        options.RetryDelay = TimeSpan.FromMilliseconds(10);
    }

    private static EmailMessage Message(string subject) => new()
    {
        Subject = subject,
        To = [new EmailAddress("someone@example.test")],
        TextBody = "The body of the message.",
    };

    private static (ServiceProvider Provider, CapturingLoggerProvider Logs) Services(
        ScriptedSmtpServer server, string? userName, Action<LyraMailOptions>? configure = null)
    {
        var logs = new CapturingLoggerProvider();
        var provider = new ServiceCollection()
            .AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs))
            .AddLyraMail(section: null, configure: options =>
            {
                options.Host = "127.0.0.1";
                options.Port = server.Port;
                options.Security = SmtpSecurity.None;
                options.FromAddress = "noreply@example.test";
                options.UserName = userName;
                options.Password = userName is null ? null : "not-sent";
                options.Timeout = TimeSpan.FromSeconds(5);
                options.MaxRetries = 0;
                configure?.Invoke(options);
            })
            .BuildServiceProvider();
        return (provider, logs);
    }
}
