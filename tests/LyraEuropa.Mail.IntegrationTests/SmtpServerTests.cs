using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using LyraEuropa.Mail.Tests;

namespace LyraEuropa.Mail.IntegrationTests;

/// <summary>The package against real SMTP servers: what the server received is read back from its API.</summary>
public sealed class SmtpServerTests(MailpitFixture mailpit)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_text_message_goes_through_starttls_with_authentication()
    {
        await mailpit.StartTls.ClearAsync(Ct);
        await using var services = Services(mailpit.Options(mailpit.StartTls));

        var result = await services.Sender.SendAsync(new EmailMessage
        {
            Subject = "Plain text over STARTTLS",
            To = [new EmailAddress("first@example.test", "First Person")],
            TextBody = "Hello from the integration test.",
        }, Ct);

        Assert.Equal(new EmailSendResult(EmailSendStatus.Sent, null, 1), result);
        var received = await SingleMessageAsync(mailpit.StartTls);
        Assert.Equal("Plain text over STARTTLS", received.GetProperty("Subject").GetString());
        Assert.Equal("first@example.test", received.GetProperty("To")[0].GetProperty("Address").GetString());
        Assert.Equal("noreply@example.test", received.GetProperty("From").GetProperty("Address").GetString());
        Assert.Equal("Hello from the integration test.", received.GetProperty("Text").GetString()!.Trim());
        Assert.Equal(string.Empty, received.GetProperty("HTML").GetString());
    }

    [Fact]
    public async Task An_html_message_with_an_attachment_arrives_whole()
    {
        await mailpit.StartTls.ClearAsync(Ct);
        await using var services = Services(mailpit.Options(mailpit.StartTls));
        var pdf = Enumerable.Range(0, 3000).Select(i => (byte)(i % 251)).ToArray();
        var html = EmailHtmlLayout.Wrap("Monthly report", EmailTemplate.FillHtml("<p>Hello {{Name}}</p>", new Dictionary<string, string?> { ["Name"] = "Ada & co" }));

        var result = await services.Sender.SendAsync(new EmailMessage
        {
            Subject = "HTML with attachment",
            To = [new EmailAddress("first@example.test")],
            Cc = [new EmailAddress("copy@example.test")],
            ReplyTo = [new EmailAddress("replies@example.test")],
            TextBody = "Hello Ada & co",
            HtmlBody = html,
            Attachments = [new EmailAttachment("report.pdf", "application/pdf", pdf)],
        }, Ct);

        Assert.True(result.IsSuccess, result.Detail);
        var received = await SingleMessageAsync(mailpit.StartTls);
        Assert.Contains("<p>Hello Ada &amp; co</p>", received.GetProperty("HTML").GetString(), StringComparison.Ordinal);
        Assert.Equal("Hello Ada & co", received.GetProperty("Text").GetString()!.Trim());
        Assert.Equal("copy@example.test", received.GetProperty("Cc")[0].GetProperty("Address").GetString());
        Assert.Equal("replies@example.test", received.GetProperty("ReplyTo")[0].GetProperty("Address").GetString());
        var attachment = Assert.Single(received.GetProperty("Attachments").EnumerateArray());
        Assert.Equal("report.pdf", attachment.GetProperty("FileName").GetString());
        Assert.Equal("application/pdf", attachment.GetProperty("ContentType").GetString());
        var bytes = await mailpit.StartTls.PartAsync(received.GetProperty("ID").GetString()!, attachment.GetProperty("PartID").GetString()!, Ct);
        Assert.Equal(pdf, bytes);
    }

    [Fact]
    public async Task A_batch_delivers_every_message_and_reports_a_refused_recipient_alone()
    {
        await mailpit.StartTls.ClearAsync(Ct);
        await using var services = Services(mailpit.Options(mailpit.StartTls));
        EmailMessage Message(string subject, string to) => new() { Subject = subject, To = [new EmailAddress(to)], TextBody = subject };

        var results = await services.Sender.SendBatchAsync(
            [Message("one", "a@example.test"), Message("refused", "someone@blocked.test"), Message("three", "c@example.test")], Ct);

        Assert.Equal(EmailSendStatus.Sent, results[0].Status);
        Assert.Equal(EmailSendStatus.RecipientRejected, results[1].Status);
        Assert.Equal(550, results[1].SmtpStatusCode);
        Assert.Equal(EmailSendStatus.Sent, results[2].Status);
        var subjects = (await mailpit.StartTls.MessagesAsync(Ct)).Select(m => m.GetProperty("Subject").GetString()).Order();
        Assert.Equal(["one", "three"], subjects);
    }

    [Fact]
    public async Task One_refused_recipient_among_several_leaves_the_whole_message_undelivered()
    {
        await mailpit.StartTls.ClearAsync(Ct);
        await using var services = Services(mailpit.Options(mailpit.StartTls));
        var partlyRefused = new EmailMessage
        {
            Subject = "partly refused",
            To = [new EmailAddress("accepted@example.test")],
            Bcc = [new EmailAddress("someone@blocked.test")],
            TextBody = "x",
        };

        var results = await services.Sender.SendBatchAsync(
            [partlyRefused, new EmailMessage { Subject = "after", To = [new EmailAddress("accepted@example.test")], TextBody = "x" }], Ct);

        Assert.Equal((EmailSendStatus.RecipientRejected, (int?)550, 1), (results[0].Status, results[0].SmtpStatusCode, results[0].Attempts));
        Assert.Equal(EmailSendStatus.Sent, results[1].Status);
        Assert.Equal(["after"], (await mailpit.StartTls.MessagesAsync(Ct)).Select(m => m.GetProperty("Subject").GetString()));
    }

    [Fact]
    public async Task Implicit_tls_on_connect_delivers_too()
    {
        await mailpit.ImplicitTls.ClearAsync(Ct);
        await using var services = Services(mailpit.Options(mailpit.ImplicitTls));

        var result = await services.Sender.SendAsync(new EmailMessage { Subject = "Implicit TLS", To = [new EmailAddress("a@example.test")], TextBody = "x" }, Ct);

        Assert.True(result.IsSuccess, result.Detail);
        Assert.Equal("Implicit TLS", (await SingleMessageAsync(mailpit.ImplicitTls)).GetProperty("Subject").GetString());
    }

    [Fact]
    public async Task A_wrong_password_is_reported_as_an_authentication_failure_and_nothing_arrives()
    {
        await mailpit.StartTls.ClearAsync(Ct);
        await using var services = Services(mailpit.Options(mailpit.StartTls, o => o.Password = "wrong-password"));

        var result = await services.Sender.SendAsync(new EmailMessage { Subject = "Never", To = [new EmailAddress("a@example.test")], TextBody = "x" }, Ct);
        var test = await services.Tester.TestAsync(Ct);

        Assert.Equal(EmailSendStatus.AuthenticationFailed, result.Status);
        Assert.Equal(1, result.Attempts);
        Assert.Equal(SmtpConnectionStatus.AuthenticationFailed, test.Status);
        Assert.Empty(await mailpit.StartTls.MessagesAsync(Ct));
    }

    [Fact]
    public async Task A_user_name_without_a_password_authenticates_with_an_empty_one_and_is_refused()
    {
        await using var services = Services(mailpit.Options(mailpit.StartTls, o => o.Password = null));

        var test = await services.Tester.TestAsync(Ct);

        Assert.Equal(SmtpConnectionStatus.AuthenticationFailed, test.Status);
    }

    [Fact]
    public async Task An_untrusted_certificate_is_reported_as_a_tls_failure()
    {
        await using var services = Services(mailpit.Options(mailpit.StartTls, o => o.TrustedCertificateFingerprints.Clear()));

        var result = await services.Sender.SendAsync(new EmailMessage { Subject = "Never", To = [new EmailAddress("a@example.test")], TextBody = "x" }, Ct);

        Assert.Equal(EmailSendStatus.TlsFailed, result.Status);
    }

    [Fact]
    public async Task Authentication_on_a_connection_left_unsecured_is_refused_as_an_authentication_failure()
    {
        await using var services = Services(mailpit.Options(mailpit.StartTls, o => o.Security = SmtpSecurity.None));

        var test = await services.Tester.TestAsync(Ct);

        Assert.Equal(SmtpConnectionStatus.AuthenticationFailed, test.Status);
        Assert.Contains("STARTTLS", test.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_closed_port_is_reported_as_a_connection_failure_after_the_retries()
    {
        await using var services = Services(mailpit.Options(mailpit.StartTls, o =>
        {
            o.Port = ClosedPort();
            o.MaxRetries = 1;
            o.RetryDelay = TimeSpan.FromMilliseconds(50);
        }));

        var result = await services.Sender.SendAsync(new EmailMessage { Subject = "Never", To = [new EmailAddress("a@example.test")], TextBody = "x" }, Ct);

        Assert.Equal(EmailSendStatus.ConnectionFailed, result.Status);
        Assert.Equal(2, result.Attempts);
    }

    [Fact]
    public async Task The_connection_test_and_the_health_check_succeed_against_a_working_server()
    {
        await mailpit.StartTls.ClearAsync(Ct);
        await using var services = Services(mailpit.Options(mailpit.StartTls));
        var check = new SmtpHealthCheck(services.Tester);
        var context = new HealthCheckContext { Registration = new HealthCheckRegistration("smtp", check, HealthStatus.Unhealthy, tags: null) };

        var test = await services.Tester.TestAsync(Ct);
        var health = await check.CheckHealthAsync(context, Ct);

        Assert.Equal(new SmtpConnectionResult(SmtpConnectionStatus.Succeeded, null), test);
        Assert.Equal(HealthStatus.Healthy, health.Status);
        Assert.Empty(await mailpit.StartTls.MessagesAsync(Ct));
    }

    [Fact]
    public async Task Neither_the_password_nor_a_body_nor_a_full_address_reaches_the_logs()
    {
        await using var services = Services(mailpit.Options(mailpit.StartTls));
        await using var refused = Services(mailpit.Options(mailpit.StartTls, o => o.Password = "Refused-Pa55word"));
        var message = new EmailMessage
        {
            Subject = "Log check",
            To = [new EmailAddress("private.person@example.test")],
            Bcc = [new EmailAddress("hidden.person@blocked.test")],
            TextBody = "Secret text body",
            HtmlBody = "<p>Secret html body</p>",
        };

        await services.Sender.SendAsync(message, Ct);
        await refused.Sender.SendAsync(message, Ct);
        await refused.Tester.TestAsync(Ct);

        var text = services.Logs.AllText + refused.Logs.AllText;
        Assert.Contains("Log check", text, StringComparison.Ordinal);
        Assert.Contains("p***@example.test", text, StringComparison.Ordinal);
        foreach (var secret in new[] { MailpitFixture.Password, "Refused-Pa55word", "Secret", "private.person", "hidden.person" })
        {
            Assert.DoesNotContain(secret, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    private static async Task<JsonElement> SingleMessageAsync(MailpitServer server)
    {
        var summary = Assert.Single(await server.MessagesAsync(Ct));
        return await server.MessageAsync(summary.GetProperty("ID").GetString()!, Ct);
    }

    private static int ClosedPort()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static MailServices Services(LyraMailOptions options)
    {
        var logs = new CapturingLoggerProvider();
        var provider = new ServiceCollection()
            .AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs))
            .AddLyraMail(section: null, configure: target => Copy(options, target))
            .BuildServiceProvider();
        return new MailServices(provider, logs);
    }

    private static void Copy(LyraMailOptions source, LyraMailOptions target)
    {
        target.Host = source.Host;
        target.Port = source.Port;
        target.Security = source.Security;
        target.FromAddress = source.FromAddress;
        target.FromName = source.FromName;
        target.UserName = source.UserName;
        target.Password = source.Password;
        target.Timeout = source.Timeout;
        target.MaxRetries = source.MaxRetries;
        target.RetryDelay = source.RetryDelay;
        foreach (var fingerprint in source.TrustedCertificateFingerprints)
        {
            target.TrustedCertificateFingerprints.Add(fingerprint);
        }
    }

    private sealed class MailServices(ServiceProvider provider, CapturingLoggerProvider logs) : IAsyncDisposable
    {
        public IEmailSender Sender => provider.GetRequiredService<IEmailSender>();

        public ISmtpConnectionTester Tester => provider.GetRequiredService<ISmtpConnectionTester>();

        public CapturingLoggerProvider Logs => logs;

        public ValueTask DisposeAsync() => provider.DisposeAsync();
    }
}
