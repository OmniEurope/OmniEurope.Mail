namespace OmniEurope.Mail;

/// <summary>Connects and authenticates without sending anything, for a settings page or a health check.</summary>
public interface ISmtpConnectionTester
{
    /// <summary>Tests the configured settings.</summary>
    Task<SmtpConnectionResult> TestAsync(CancellationToken cancellationToken = default);

    /// <summary>Tests the given settings, for example the values a settings page has not saved yet.</summary>
    Task<SmtpConnectionResult> TestAsync(OmniMailOptions options, CancellationToken cancellationToken = default);
}
