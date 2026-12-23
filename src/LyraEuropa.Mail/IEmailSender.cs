namespace LyraEuropa.Mail;

/// <summary>Sends messages through the configured SMTP server.</summary>
public interface IEmailSender
{
    /// <summary>Sends one message.</summary>
    /// <returns>
    /// The outcome. An SMTP failure is reported in the result, never thrown: only a cancellation the caller asked for,
    /// a null argument or a programming error propagates. A cancellation that arrives once the end of the message is
    /// handed to the network does not throw: the result is <see cref="EmailSendStatus.DeliveryUnknown"/>, or the
    /// server's answer when it was received first.
    /// </returns>
    /// <exception cref="EmailSendCanceledException">
    /// The caller cancelled the send through <paramref name="cancellationToken"/> before the end of the message
    /// was handed to the network: it was not sent. It is an <see cref="OperationCanceledException"/>.
    /// </exception>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> is <see langword="null"/>.</exception>
    Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken = default);

    /// <summary>
    /// Sends several messages over one connection, in order. Each message gets its own result, at the same index.
    /// When the connection itself cannot be made (unreachable server, TLS, credentials), the remaining messages get
    /// that same failure without further attempts.
    /// </summary>
    /// <returns>
    /// One outcome per message, at the same index. An SMTP failure is reported in the results, never thrown: only a
    /// cancellation the caller asked for, a null argument or a programming error propagates.
    /// </returns>
    /// <exception cref="EmailSendCanceledException">
    /// The caller cancelled the batch through <paramref name="cancellationToken"/>. It is an
    /// <see cref="OperationCanceledException"/>; <see cref="EmailSendCanceledException.Results"/> holds the outcome of
    /// the messages already processed.
    /// </exception>
    /// <exception cref="ArgumentNullException"><paramref name="messages"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="messages"/> holds a <see langword="null"/> message.</exception>
    Task<IReadOnlyList<EmailSendResult>> SendBatchAsync(IReadOnlyList<EmailMessage> messages, CancellationToken cancellationToken = default);
}
