using MailKit;

namespace LyraEuropa.Mail;

/// <summary>
/// Follows one attempt at writing a message to the server. The end-of-data marker follows the last byte of the message:
/// before <see cref="Completed"/> the server cannot have accepted the message, after it the server may have, even when
/// its answer never arrives.
/// </summary>
internal sealed class BodyTransmission : ITransferProgress
{
    /// <summary>Every byte of the message has been written to the connection.</summary>
    public bool Completed { get; private set; }

    public void Report(long bytesTransferred, long totalSize) => Completed |= bytesTransferred >= totalSize;

    public void Report(long bytesTransferred)
    {
        // MailKit uses this form only when it does not know the size, which it always computes when it is given a
        // progress: a count without a total cannot say that the message is complete.
    }
}
