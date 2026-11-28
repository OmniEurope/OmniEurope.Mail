namespace OmniEurope.Mail;

/// <summary>Sends messages through the configured SMTP server.</summary>
public interface IEmailSender
{
    /// <summary>Sends one message.</summary>
    /// <returns>The outcome; a failure is reported in the result, an exception only for a cancellation.</returns>
    Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends several messages over one connection, in order. Each message gets its own result, at the same index.
    /// When the connection itself cannot be made (unreachable server, TLS, credentials), the remaining messages get
    /// that same failure without further attempts.
    /// </summary>
    Task<IReadOnlyList<EmailSendResult>> SendBatchAsync(IReadOnlyList<EmailMessage> messages, CancellationToken cancellationToken = default);
}
