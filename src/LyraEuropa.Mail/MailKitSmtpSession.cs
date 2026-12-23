using System.Net.Sockets;
using MailKit;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace LyraEuropa.Mail;

/// <summary>An open MailKit session over <paramref name="socket"/>, which <paramref name="client"/> owns.</summary>
internal sealed class MailKitSmtpSession(MeasuredSmtpClient client, Socket socket, ILogger logger) : ISmtpSession
{
    public bool IsConnected => client.IsConnected;

    public Task SendAsync(MimeMessage message, BodyTransmission transmission)
    {
        transmission.ConnectionLost = IsClosedByServer;
        return client.SendAsync(message, transmission);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (client.IsConnected)
            {
                await client.DisconnectAsync(true, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is IOException or SmtpProtocolException or SmtpCommandException or ServiceNotConnectedException or TimeoutException)
        {
            // Every message of the session already has its result: a failed QUIT changes none of them.
            LyraMailLog.QuitFailed(logger, exception.GetType().Name);
        }
        finally
        {
            client.Dispose();
        }
    }

    /// <summary>A socket that is readable without a byte to read was closed or reset by the other side.</summary>
    private bool IsClosedByServer() => socket.Poll(0, SelectMode.SelectRead) && socket.Available == 0;
}
