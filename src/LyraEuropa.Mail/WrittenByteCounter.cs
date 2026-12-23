using MailKit;

namespace LyraEuropa.Mail;

/// <summary>
/// Tells the message being sent how many bytes the network has taken: MailKit calls <see cref="LogClient"/> after each
/// successful write. MailKit also passes the bytes themselves, credentials included during the authentication; this class
/// never reads the buffers, keeps nothing of them and writes no log.
/// </summary>
internal sealed class WrittenByteCounter : IProtocolLogger
{
    /// <summary>The message being sent, <c>null</c> between messages and during the authentication.</summary>
    public BodyTransmission? Message { get; set; }

    /// <summary>MailKit offers a detector that locates the secrets to mask in a log: nothing is logged, so it is not kept.</summary>
    public IAuthenticationSecretDetector? AuthenticationSecretDetector
    {
        get => null;
        set { }
    }

    public void LogConnect(Uri uri)
    {
        // Only the bytes written during a message matter.
    }

    public void LogClient(byte[] buffer, int offset, int count) => Message?.Written(count);

    public void LogServer(byte[] buffer, int offset, int count) => Message?.ServerReplied();

    public void Dispose()
    {
        // Nothing is held.
    }
}
