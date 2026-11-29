using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OmniEurope.Mail.Tests;

namespace OmniEurope.Mail.IntegrationTests;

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

    private static (ServiceProvider Provider, CapturingLoggerProvider Logs) Services(ScriptedSmtpServer server, string? userName)
    {
        var logs = new CapturingLoggerProvider();
        var provider = new ServiceCollection()
            .AddLogging(builder => builder.SetMinimumLevel(LogLevel.Trace).AddProvider(logs))
            .AddOmniMail(section: null, configure: options =>
            {
                options.Host = "127.0.0.1";
                options.Port = server.Port;
                options.Security = SmtpSecurity.None;
                options.FromAddress = "noreply@example.test";
                options.UserName = userName;
                options.Password = userName is null ? null : "not-sent";
                options.Timeout = TimeSpan.FromSeconds(5);
                options.MaxRetries = 0;
            })
            .BuildServiceProvider();
        return (provider, logs);
    }
}
