namespace LyraEuropa.Mail;

/// <summary>What happened to one message.</summary>
public enum EmailSendStatus
{
    /// <summary>The server accepted the message.</summary>
    Sent,

    /// <summary>No host or sender address is configured: nothing was attempted.</summary>
    NotConfigured,

    /// <summary>The message itself is unusable (no recipient, no body, a malformed address, attachments too large...): nothing was attempted.</summary>
    InvalidMessage,

    /// <summary>The server could not be reached, or the connection was lost.</summary>
    ConnectionFailed,

    /// <summary>A network operation took longer than <see cref="LyraMailOptions.Timeout"/>.</summary>
    TimedOut,

    /// <summary>The TLS negotiation failed: STARTTLS not offered, untrusted certificate, handshake refused.</summary>
    TlsFailed,

    /// <summary>The server refused the user name or the password, or demands an authentication that was not made.</summary>
    AuthenticationFailed,

    /// <summary>The server refused the sender address.</summary>
    SenderRejected,

    /// <summary>The server refused a recipient.</summary>
    RecipientRejected,

    /// <summary>The server refused the message (size, content, policy) or answered with another error.</summary>
    MessageRejected,

    /// <summary>
    /// The end of the message was handed to the network but the server's answer was not received (timeout, lost
    /// connection, cancellation): the server may or may not have accepted the message, or even received it. The package
    /// never retries it, and sending it again can deliver it twice. An interruption before that point has another status,
    /// or is a cancellation: the server cannot have accepted the message.
    /// </summary>
    DeliveryUnknown,
}
