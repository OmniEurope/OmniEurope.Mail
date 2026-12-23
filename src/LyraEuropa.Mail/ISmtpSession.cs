using MimeKit;

namespace LyraEuropa.Mail;

/// <summary>An open SMTP session; disposing it ends the session politely.</summary>
internal interface ISmtpSession : IAsyncDisposable
{
    /// <summary>False once the connection is lost.</summary>
    bool IsConnected { get; }

    /// <summary>
    /// Sends one message over the session, under the token of <paramref name="transmission"/>, which learns when the end
    /// of the message is handed to the network.
    /// </summary>
    Task SendAsync(MimeMessage message, BodyTransmission transmission);
}
