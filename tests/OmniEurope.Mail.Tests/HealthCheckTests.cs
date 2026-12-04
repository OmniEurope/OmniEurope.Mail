using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace OmniEurope.Mail.Tests;

public sealed class HealthCheckTests
{
    [Theory]
    [InlineData(SmtpConnectionStatus.Succeeded, HealthStatus.Healthy)]
    [InlineData(SmtpConnectionStatus.NotConfigured, HealthStatus.Degraded)]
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
        Assert.Equal("SMTP TlsFailed: untrusted certificate", result.Description);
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

        public Task<SmtpConnectionResult> TestAsync(OmniMailOptions options, CancellationToken cancellationToken = default) => Task.FromResult(result);
    }
}
