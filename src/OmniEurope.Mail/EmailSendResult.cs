namespace OmniEurope.Mail;

/// <summary>The outcome of sending one message. A failure is always reported, never swallowed.</summary>
/// <param name="Status">What happened.</param>
/// <param name="Detail">Why it failed, from the validation or the server's reply; <c>null</c> when sent.</param>
/// <param name="Attempts">How many times sending was attempted: 0 when nothing was attempted.</param>
/// <param name="SmtpStatusCode">The SMTP reply code of a refusal, when the server gave one.</param>
public sealed record EmailSendResult(EmailSendStatus Status, string? Detail, int Attempts, int? SmtpStatusCode = null)
{
    /// <summary>True when the server accepted the message.</summary>
    public bool IsSuccess => Status == EmailSendStatus.Sent;
}
