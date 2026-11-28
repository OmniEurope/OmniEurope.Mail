namespace OmniEurope.Mail;

/// <summary>Opens authenticated SMTP sessions. The seam between the sending logic and MailKit.</summary>
internal interface ISmtpTransport
{
    /// <summary>Connects, secures the connection as configured and authenticates when a user name is set.</summary>
    Task<ISmtpSession> ConnectAsync(OmniMailOptions options, CancellationToken cancellationToken);
}
