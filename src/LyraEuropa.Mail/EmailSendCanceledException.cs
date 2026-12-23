namespace LyraEuropa.Mail;

/// <summary>
/// The caller cancelled a send. <see cref="Results"/> holds what was already decided: one result for each of the first
/// messages of the batch, in order, including those sent. A message without a result was not sent; a message whose
/// fate is not known has the result <see cref="EmailSendStatus.DeliveryUnknown"/>.
/// </summary>
/// <param name="results">The results of the first messages of the batch, at the same indexes.</param>
/// <param name="cancellationToken">The token the caller cancelled.</param>
/// <param name="innerException">The exception the cancelled operation raised.</param>
public sealed class EmailSendCanceledException(
    IReadOnlyList<EmailSendResult> results,
    CancellationToken cancellationToken,
    Exception? innerException = null)
    : OperationCanceledException("The send was cancelled; Results holds the outcome of the messages already processed.", innerException, cancellationToken)
{
    /// <summary>One result for each of the first messages of the batch, at the same indexes; empty when none was processed.</summary>
    public IReadOnlyList<EmailSendResult> Results { get; } = results ?? throw new ArgumentNullException(nameof(results));
}
