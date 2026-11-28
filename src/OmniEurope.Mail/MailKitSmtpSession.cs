using MailKit;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Logging;
using MimeKit;

namespace OmniEurope.Mail;

/// <summary>An open MailKit session.</summary>
internal sealed class MailKitSmtpSession(SmtpClient client, ILogger logger) : ISmtpSession
{
    public bool IsConnected => client.IsConnected;

    public async Task SendAsync(MimeMessage message, CancellationToken cancellationToken) =>
        await client.SendAsync(message, cancellationToken).ConfigureAwait(false);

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
            OmniMailLog.QuitFailed(logger, exception.GetType().Name);
        }
        finally
        {
            client.Dispose();
        }
    }
}
