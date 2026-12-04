using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace OmniEurope.Mail;

/// <summary>
/// A failure of the SMTP exchange, classified. <see cref="Transient"/> failures are retried;
/// <see cref="ConnectionLevel"/> failures close the session, and the next message reconnects. Only a failure
/// <see cref="AtConnect"/> means the connection itself cannot be made; a network failure while a message is sent is
/// connection level too, but the connection was made and the next message tries again.
/// </summary>
internal readonly record struct SmtpFailure(EmailSendStatus Status, string Detail, bool Transient, bool ConnectionLevel, int? SmtpStatusCode = null)
{
    /// <summary>The failure happened while connecting (network, TLS or authentication), not while a message was sent.</summary>
    public bool AtConnect { get; init; }

    /// <summary>Classifies a failure of the connection, the TLS negotiation or the authentication; <c>null</c> for an exception that is not an SMTP failure (it propagates).</summary>
    public static SmtpFailure? FromConnect(Exception exception, CancellationToken cancellationToken) =>
        ClassifyConnect(exception, cancellationToken) is { } failure ? failure with { AtConnect = true } : null;

    private static SmtpFailure? ClassifyConnect(Exception exception, CancellationToken cancellationToken) => exception switch
    {
        AuthenticationException => new(EmailSendStatus.AuthenticationFailed, exception.Message, Transient: false, ConnectionLevel: true),
        SslHandshakeException => new(EmailSendStatus.TlsFailed, exception.Message, Transient: false, ConnectionLevel: true),
        // MailKit refuses with NotSupportedException a STARTTLS the server does not offer.
        NotSupportedException => new(EmailSendStatus.TlsFailed, exception.Message, Transient: false, ConnectionLevel: true),
        SmtpCommandException command => new(EmailSendStatus.ConnectionFailed, exception.Message, IsTemporary(command), ConnectionLevel: true, (int)command.StatusCode),
        _ => FromNetwork(exception, cancellationToken),
    };

    /// <summary>Classifies a failure while a message is sent; <c>null</c> for an exception that is not an SMTP failure (it propagates).</summary>
    public static SmtpFailure? FromSend(Exception exception, CancellationToken cancellationToken) => exception switch
    {
        SmtpCommandException command => new(StatusOf(command), exception.Message, IsTemporary(command), ConnectionLevel: false, (int)command.StatusCode),
        _ => FromNetwork(exception, cancellationToken),
    };

    private static SmtpFailure? FromNetwork(Exception exception, CancellationToken cancellationToken)
    {
        if (IsTimeout(exception, cancellationToken))
        {
            return new(EmailSendStatus.TimedOut, exception.Message, Transient: true, ConnectionLevel: true);
        }

        return exception is SocketException or IOException or SmtpProtocolException or ServiceNotConnectedException
            ? new(EmailSendStatus.ConnectionFailed, exception.Message, Transient: true, ConnectionLevel: true)
            : null;
    }

    private static bool IsTimeout(Exception exception, CancellationToken cancellationToken) => exception switch
    {
        TimeoutException => true,
        // A cancellation the caller did not ask for is MailKit's own timeout.
        OperationCanceledException => !cancellationToken.IsCancellationRequested,
        IOException { InnerException: SocketException { SocketErrorCode: SocketError.TimedOut } } => true,
        SocketException { SocketErrorCode: SocketError.TimedOut } => true,
        _ => false,
    };

    private static bool IsTemporary(SmtpCommandException command) => (int)command.StatusCode is >= 400 and < 500;

    private static EmailSendStatus StatusOf(SmtpCommandException command) => command.ErrorCode switch
    {
        SmtpErrorCode.RecipientNotAccepted => EmailSendStatus.RecipientRejected,
        SmtpErrorCode.SenderNotAccepted => EmailSendStatus.SenderRejected,
        _ => EmailSendStatus.MessageRejected,
    };
}
