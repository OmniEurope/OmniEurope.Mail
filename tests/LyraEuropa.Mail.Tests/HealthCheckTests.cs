using MailKit.Net.Smtp;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace LyraEuropa.Mail.Tests;

public sealed class HealthCheckTests
{
    [Theory]
    [InlineData(SmtpConnectionStatus.Succeeded, HealthStatus.Healthy)]
    [InlineData(SmtpConnectionStatus.NotConfigured, HealthStatus.Healthy)]
    [InlineData(SmtpConnectionStatus.AuthenticationFailed, HealthStatus.Unhealthy)]
    [InlineData(SmtpConnectionStatus.ConnectionFailed, HealthStatus.Unhealthy)]
    public async Task The_health_follows_the_connection_test(SmtpConnectionStatus status, HealthStatus expected)
    {
        var check = new SmtpHealthCheck(new StubTester(new SmtpConnectionResult(status, status == SmtpConnectionStatus.Succeeded ? null : "why")));

        var result = await check.CheckHealthAsync(Context(HealthStatus.Unhealthy), TestContext.Current.CancellationToken);

        Assert.Equal(expected, result.Status);
        Assert.Equal(status.ToString(), result.Data["status"]);
    }

    [Fact]
    public async Task A_failure_takes_the_failure_status_of_the_registration()
    {
        var check = new SmtpHealthCheck(new StubTester(new SmtpConnectionResult(SmtpConnectionStatus.TlsFailed, "untrusted certificate")));

        var result = await check.CheckHealthAsync(Context(HealthStatus.Degraded), TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.Equal("SMTP connection test failed: TlsFailed.", result.Description);
    }

    [Fact]
    public async Task Refused_settings_are_named_in_the_description()
    {
        var check = new SmtpHealthCheck(new StubTester(new SmtpConnectionResult(SmtpConnectionStatus.InvalidSettings, "Smtp:Port must be between 1 and 65535, not 0.")));

        var result = await check.CheckHealthAsync(Context(HealthStatus.Unhealthy), TestContext.Current.CancellationToken);

        // The package writes this text itself: no server has answered anything.
        Assert.Equal("SMTP settings refused: Smtp:Port must be between 1 and 65535, not 0.", result.Description);
    }

    [Fact]
    public async Task Without_a_mail_server_the_health_service_logs_no_warning()
    {
        var (provider, logs) = Application(new FakeTransport(), _ => { });
        await using var _ = provider;
        var health = provider.GetRequiredService<HealthCheckService>();

        var first = await health.CheckHealthAsync(TestContext.Current.CancellationToken);
        var second = await health.CheckHealthAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Warning);
        Assert.All([first, second], report => Assert.Equal(HealthStatus.Healthy, report.Status));
        Assert.Equal("NotConfigured", first.Entries["smtp"].Data["status"]);
        Assert.Equal(SmtpEmailSender.NotConfiguredDetail, first.Entries["smtp"].Description);
    }

    [Fact]
    public async Task The_servers_reply_reaches_neither_the_health_report_nor_the_logs()
    {
        var reply = new SmtpCommandException(
            SmtpErrorCode.UnexpectedStatusCode, SmtpStatusCode.TransactionFailed, "554 no service for private.person@example.test");
        var (provider, logs) = Application(new FakeTransport().FailConnect(reply), options =>
        {
            options.Host = "smtp.example.test";
            options.FromAddress = "noreply@example.test";
        });
        await using var _ = provider;

        var report = await provider.GetRequiredService<HealthCheckService>().CheckHealthAsync(TestContext.Current.CancellationToken);

        // The health service did log the failure, without the reply.
        Assert.Contains(logs.Entries, entry => entry.Level == LogLevel.Error);
        Assert.DoesNotContain("private.person", logs.AllText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("SMTP connection test failed: ConnectionFailed.", report.Entries["smtp"].Description);
        Assert.Null(report.Entries["smtp"].Exception);
    }

    /// <summary>An application with the package and its health check, over a transport driven by the test.</summary>
    private static (ServiceProvider Provider, CapturingLoggerProvider Logs) Application(FakeTransport transport, Action<LyraMailOptions> configure)
    {
        var logs = new CapturingLoggerProvider();
        var services = new ServiceCollection()
            .AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs))
            .AddSingleton<ISmtpTransport>(transport)
            .AddLyraMail(section: null, configure);
        services.AddHealthChecks().AddCheck<SmtpHealthCheck>("smtp");
        return (services.BuildServiceProvider(), logs);
    }

    [Fact]
    public async Task A_null_context_is_refused() =>
        await Assert.ThrowsAsync<ArgumentNullException>(() => new SmtpHealthCheck(new StubTester(new(SmtpConnectionStatus.Succeeded, null))).CheckHealthAsync(null!, TestContext.Current.CancellationToken));

    [Fact]
    public async Task The_cancellation_token_reaches_the_connection_test()
    {
        var tester = new StubTester(new(SmtpConnectionStatus.Succeeded, null));
        using var source = new CancellationTokenSource();

        await new SmtpHealthCheck(tester).CheckHealthAsync(Context(HealthStatus.Unhealthy), source.Token);

        Assert.Equal(source.Token, tester.LastToken);
    }

    private static HealthCheckContext Context(HealthStatus failureStatus) => new()
    {
        Registration = new HealthCheckRegistration("smtp", _ => throw new InvalidOperationException("not used"), failureStatus, tags: null),
    };

    private sealed class StubTester(SmtpConnectionResult result) : ISmtpConnectionTester
    {
        public CancellationToken LastToken { get; private set; }

        public Task<SmtpConnectionResult> TestAsync(CancellationToken cancellationToken = default)
        {
            LastToken = cancellationToken;
            return Task.FromResult(result);
        }

        public Task<SmtpConnectionResult> TestAsync(LyraMailOptions options, CancellationToken cancellationToken = default) => Task.FromResult(result);
    }
}
