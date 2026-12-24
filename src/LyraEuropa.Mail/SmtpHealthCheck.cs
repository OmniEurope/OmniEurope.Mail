using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace LyraEuropa.Mail;

/// <summary>
/// Says whether the SMTP server answers and accepts the credentials, without sending anything. Register it with
/// <c>services.AddHealthChecks().AddCheck&lt;SmtpHealthCheck&gt;("smtp")</c>. An application without SMTP settings
/// is healthy, its <c>status</c> data saying <c>NotConfigured</c>: running without mail is supported, and .NET logs a
/// warning at every probe of a check that is not healthy. A failure takes the registration's failure status. The
/// description, which .NET writes to the logs, never quotes the server's reply: <see cref="ISmtpConnectionTester"/>
/// gives it.
/// </summary>
public sealed class SmtpHealthCheck(ISmtpConnectionTester tester) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        var result = await tester.TestAsync(cancellationToken).ConfigureAwait(false);
        var data = new Dictionary<string, object> { ["status"] = result.Status.ToString() };
        return result.Status switch
        {
            SmtpConnectionStatus.Succeeded => HealthCheckResult.Healthy("The SMTP server answers.", data),
            SmtpConnectionStatus.NotConfigured => HealthCheckResult.Healthy(result.Detail, data),
            // The package's own validation wrote this detail: no server has answered anything.
            SmtpConnectionStatus.InvalidSettings => new HealthCheckResult(context.Registration.FailureStatus, $"SMTP settings refused: {result.Detail}", data: data),
            _ => new HealthCheckResult(context.Registration.FailureStatus, $"SMTP connection test failed: {result.Status}.", data: data),
        };
    }
}
