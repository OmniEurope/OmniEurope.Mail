using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace OmniEurope.Mail;

/// <summary>
/// Says whether the SMTP server answers and accepts the credentials, without sending anything. Register it with
/// <c>services.AddHealthChecks().AddCheck&lt;SmtpHealthCheck&gt;("smtp")</c>. An application without SMTP settings
/// is reported degraded, a failing server with the registration's failure status.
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
            SmtpConnectionStatus.NotConfigured => HealthCheckResult.Degraded(result.Detail, data: data),
            _ => new HealthCheckResult(context.Registration.FailureStatus, $"SMTP {result.Status}: {result.Detail}", data: data),
        };
    }
}
