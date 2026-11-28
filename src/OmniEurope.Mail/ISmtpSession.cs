using MimeKit;

namespace OmniEurope.Mail;

/// <summary>An open SMTP session; disposing it ends the session politely.</summary>
internal interface ISmtpSession : IAsyncDisposable
{
    /// <summary>False once the connection is lost.</summary>
    bool IsConnected { get; }

    /// <summary>Sends one message over the session.</summary>
    Task SendAsync(MimeMessage message, CancellationToken cancellationToken);
}
