namespace OmniEurope.Mail;

/// <summary>The outcome of <see cref="ISmtpConnectionTester.TestAsync(System.Threading.CancellationToken)"/>.</summary>
/// <param name="Status">What happened.</param>
/// <param name="Detail">Why it failed; <c>null</c> on success.</param>
public sealed record SmtpConnectionResult(SmtpConnectionStatus Status, string? Detail)
{
    /// <summary>True when the server could be used to send.</summary>
    public bool IsSuccess => Status == SmtpConnectionStatus.Succeeded;
}
