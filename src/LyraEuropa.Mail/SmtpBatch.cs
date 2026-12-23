using Microsoft.Extensions.Logging;
using MimeKit;

namespace LyraEuropa.Mail;

/// <summary>
/// One SMTP session shared by the messages of a batch: it connects on the first message, reconnects after a lost
/// connection, retries transient failures and, once connecting has failed for good, gives every later message that
/// same failure without trying again. A failure while a message is sent fails that message only, even when it lost
/// the connection: the next message reconnects and is tried. A message whose end was handed to the network and whose
/// answer was not received is not retried, and no message is started once the caller has cancelled.
/// </summary>
internal sealed class SmtpBatch(LyraMailOptions settings, ISmtpTransport transport, TimeProvider timeProvider, ILogger logger) : IAsyncDisposable
{
    private ISmtpSession? _session;
    private SmtpFailure? _broken;

    public async Task<EmailSendResult> SendAsync(MimeMessage message, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (_broken is { } broken)
        {
            return new(broken.Status, broken.Detail, 0, broken.SmtpStatusCode);
        }

        for (var attempt = 1; ; attempt++)
        {
            if (await TrySendAsync(message, cancellationToken).ConfigureAwait(false) is not { } failure)
            {
                return new(EmailSendStatus.Sent, null, attempt);
            }

            if (failure.ConnectionLevel)
            {
                await CloseAsync().ConfigureAwait(false);
            }

            if (failure.Transient && attempt <= settings.MaxRetries)
            {
                var delay = settings.RetryDelay * Math.Pow(2, attempt - 1);
                LyraMailLog.Retrying(logger, failure.Status, attempt, settings.MaxRetries, delay);
                await Task.Delay(delay, timeProvider, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (failure.AtConnect)
            {
                _broken = failure;
            }

            return new(failure.Status, failure.Detail, attempt, failure.SmtpStatusCode);
        }
    }

    public ValueTask DisposeAsync() => CloseAsync();

    private async Task<SmtpFailure?> TrySendAsync(MimeMessage message, CancellationToken cancellationToken)
    {
        if (_session is not { IsConnected: true })
        {
            await CloseAsync().ConfigureAwait(false);
            try
            {
                _session = await transport.ConnectAsync(settings, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (SmtpFailure.FromConnect(exception, cancellationToken) is { } failure)
            {
                return failure;
            }
        }

        using var transmission = new BodyTransmission(cancellationToken);
        try
        {
            await _session.SendAsync(message, transmission).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception) when (transmission.EndHandedOver && SmtpFailure.Unanswered(exception) is { } unanswered)
        {
            return unanswered;
        }
        catch (Exception exception) when (SmtpFailure.FromSend(exception, cancellationToken) is { } failure)
        {
            return failure;
        }
    }

    private async ValueTask CloseAsync()
    {
        if (_session is { } session)
        {
            _session = null;
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }
}
