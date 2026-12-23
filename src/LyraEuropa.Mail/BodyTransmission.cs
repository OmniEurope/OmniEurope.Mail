using MailKit;

namespace LyraEuropa.Mail;

/// <summary>
/// Follows one attempt at sending a message up to its end-of-data marker, without which the server cannot accept it.
/// <para>
/// MailKit reports the progress of a message once it is in MailKit's own buffer, before the end marker and often before
/// a single byte is on the network. The last report therefore comes at a moment when the message has certainly not been
/// accepted: a cancellation or a connection already lost stops the send there. Past that point only the write that
/// carries the end marker remains, and its failure does not say whether the bytes left. So <see cref="EndHandedOver"/>
/// is set just before it, and a cancellation waits for that write to finish, at most the network timeout: MailKit
/// would otherwise report as cancelled a write the network had already taken. When a full buffer splits the marker over
/// two writes, a failure of the first one already counts as an unknown delivery: the doubt never says "not sent".
/// </para>
/// </summary>
internal sealed class BodyTransmission : ITransferProgress, IDisposable
{
    /// <summary>The length of the line with a single dot that MailKit writes after the message.</summary>
    internal const int EndMarkerLength = 3;

    private readonly Lock _gate = new();
    private readonly CancellationTokenSource _network = new();
    private readonly CancellationToken _caller;
    private readonly CancellationTokenRegistration _registration;
    private long _encodedSize;
    private long _written;
    private bool _writingEnd;
    private bool _cancelRequested;

    /// <param name="cancellationToken">The caller's token.</param>
    public BodyTransmission(CancellationToken cancellationToken)
    {
        _caller = cancellationToken;
        _registration = cancellationToken.Register(Cancel);
    }

    /// <summary>The token of the network operations: the caller's cancellation, held back while the end is written.</summary>
    public CancellationToken Token => _network.Token;

    /// <summary>
    /// The end of the message is being written to the network, or has been: the server may have accepted the message.
    /// While false, it cannot have.
    /// </summary>
    public bool EndHandedOver { get; private set; }

    /// <summary>Tells whether the server has already closed the connection; asked once, before the end is written.</summary>
    public Func<bool> ConnectionLost { get; set; } = static () => false;

    /// <summary>
    /// Gives the size of the message as it is written, the dots that double a leading dot included. The total MailKit
    /// reports leaves them out, so it is reached too early. Without this call every report counts as the last one.
    /// </summary>
    public void Expect(long encodedSize) => _encodedSize = encodedSize;

    public void Report(long bytesTransferred, long totalSize) => Report(bytesTransferred);

    public void Report(long bytesTransferred)
    {
        if (bytesTransferred < _encodedSize)
        {
            return;
        }

        if (ConnectionLost())
        {
            throw new IOException("The server closed the connection before the end of the message was sent.");
        }

        lock (_gate)
        {
            if (_cancelRequested)
            {
                throw new OperationCanceledException(_caller);
            }

            _writingEnd = true;
        }

        EndHandedOver = true;
    }

    /// <summary>The server's replies end a count of written bytes: the one to DATA comes just before the message.</summary>
    public void ServerReplied() => _written = 0;

    /// <summary>Counts bytes the network has taken; once the end marker is among them, a held back cancellation applies.</summary>
    public void Written(int count)
    {
        _written += count;
        if (!EndHandedOver || _written < _encodedSize + EndMarkerLength)
        {
            return;
        }

        bool cancel;
        lock (_gate)
        {
            _writingEnd = false;
            cancel = _cancelRequested;
        }

        if (cancel)
        {
            _network.Cancel();
        }
    }

    public void Dispose()
    {
        _registration.Dispose();
        _network.Dispose();
    }

    private void Cancel()
    {
        lock (_gate)
        {
            _cancelRequested = true;
            if (_writingEnd)
            {
                return;
            }
        }

        _network.Cancel();
    }
}
