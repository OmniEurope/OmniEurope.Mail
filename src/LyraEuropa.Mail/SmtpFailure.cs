using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace LyraEuropa.Mail;

/// <summary>
/// A failure of the SMTP exchange, classified. <see cref="Transient"/> failures are retried;
/// <see cref="ConnectionLevel"/> failures close the session, and the next message reconnects. Only a failure
/// <see cref="AtConnect"/> means the connection itself cannot be made; a network failure while a message is sent is
/// connection level too, but the connection was made and the next message tries again.
/// </summary>
internal readonly record struct SmtpFailure(EmailSendStatus Status, string Detail, bool Transient, bool ConnectionLevel, int? SmtpStatusCode = null)
{
    /// <summary>Start of the detail of an <see cref="EmailSendStatus.DeliveryUnknown"/> result.</summary>
    public const string UnknownDeliveryDetail =
        "The end of the message was handed to the network but the server's answer was not received: it may have been delivered. ";

    /// <summary>The failure happened while connecting (network, TLS or authentication), not while a message was sent.</summary>
    public bool AtConnect { get; init; }

    /// <summary>Classifies a failure of the connection, the TLS negotiation or the authentication; <c>null</c> for an exception that is not an SMTP failure (it propagates).</summary>
    public static SmtpFailure? FromConnect(Exception exception, CancellationToken cancellationToken) =>
        ClassifyConnect(exception, cancellationToken) is { } failure ? failure with { AtConnect = true } : null;

    private static SmtpFailure? ClassifyConnect(Exception exception, CancellationToken cancellationToken) => exception switch
    {
        // MailKit keeps the server's reply as the inner exception: a 4xx one is a temporary refusal.
        AuthenticationException { InnerException: SmtpCommandException reply } =>
            new(EmailSendStatus.AuthenticationFailed, exception.Message, IsTemporary(reply), ConnectionLevel: true, (int)reply.StatusCode),
        AuthenticationException => new(EmailSendStatus.AuthenticationFailed, exception.Message, Transient: false, ConnectionLevel: true),
        // A cut or a silence during the handshake is a network failure, not a verdict on the certificate or protocol.
        SslHandshakeException { InnerException: { } cause } when FromNetwork(cause, cancellationToken) is { } network => network,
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
        // MailKit raises this one, and no SmtpCommandException, for a 530 reply to MAIL FROM or RCPT TO. It is neither
        // connection level nor a reason to stop the batch: the connection still works, and a server may demand
        // authentication for one sender or recipient (relaying) and accept the next message.
        ServiceNotAuthenticatedException => new(
            EmailSendStatus.AuthenticationFailed, exception.Message, Transient: false, ConnectionLevel: false, (int)MailKit.Net.Smtp.SmtpStatusCode.AuthenticationRequired),
        _ => FromNetwork(exception, cancellationToken),
    };

    /// <summary>
    /// Classifies a failure raised once the end of the message was handed to the network, when it means that the server's
    /// answer was not received, a cancellation included: the message may have been accepted, so it is never retried.
    /// <c>null</c> for any other exception, an explicit reply of the server among them.
    /// </summary>
    public static SmtpFailure? Unanswered(Exception exception) =>
        exception is OperationCanceledException or TimeoutException or SocketException or IOException or SmtpProtocolException or ServiceNotConnectedException
            ? new(EmailSendStatus.DeliveryUnknown, UnknownDeliveryDetail + exception.Message, Transient: false, ConnectionLevel: true)
            : null;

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
