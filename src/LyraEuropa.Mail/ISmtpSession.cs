using MailKit;
using MimeKit;

namespace LyraEuropa.Mail;

/// <summary>An open SMTP session; disposing it ends the session politely.</summary>
internal interface ISmtpSession : IAsyncDisposable
{
    /// <summary>False once the connection is lost.</summary>
    bool IsConnected { get; }

    /// <summary>Sends one message over the session, reporting to <paramref name="progress"/> what is written of it.</summary>
    Task SendAsync(MimeMessage message, ITransferProgress progress, CancellationToken cancellationToken);
}
