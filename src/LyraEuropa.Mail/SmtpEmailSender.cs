using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LyraEuropa.Mail;

/// <summary>The SMTP implementation of <see cref="IEmailSender"/> and <see cref="ISmtpConnectionTester"/>.</summary>
internal sealed class SmtpEmailSender(
    IOptionsMonitor<LyraMailOptions> options,
    ISmtpTransport transport,
    TimeProvider timeProvider,
    ILogger<SmtpEmailSender> logger) : IEmailSender, ISmtpConnectionTester
{
    internal const string NotConfiguredDetail = "SMTP is not configured: Smtp:Host and Smtp:FromAddress are required.";

    public async Task<EmailSendResult> SendAsync(EmailMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        var results = await SendBatchAsync([message], cancellationToken).ConfigureAwait(false);
        return results[0];
    }

    public async Task<IReadOnlyList<EmailSendResult>> SendBatchAsync(IReadOnlyList<EmailMessage> messages, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Any(message => message is null))
        {
            throw new ArgumentException("The batch holds a null message.", nameof(messages));
        }

        var settings = options.CurrentValue;
        var results = new EmailSendResult[messages.Count];
        var batch = new SmtpBatch(settings, transport, timeProvider, logger);
        await using (batch.ConfigureAwait(false))
        {
            for (var i = 0; i < messages.Count; i++)
            {
                try
                {
                    results[i] = await SendOneAsync(batch, settings, messages[i], cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException exception) when (cancellationToken.IsCancellationRequested)
                {
                    // The messages already processed keep their results: the caller must know which ones were sent.
                    throw new EmailSendCanceledException(results[..i], cancellationToken, exception);
                }

                Log(messages[i], results[i]);
            }
        }

        return results;
    }

    public Task<SmtpConnectionResult> TestAsync(CancellationToken cancellationToken = default) => TestAsync(options.CurrentValue, cancellationToken);

    public async Task<SmtpConnectionResult> TestAsync(LyraMailOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var result = await TestCoreAsync(options, cancellationToken).ConfigureAwait(false);
        // Running without SMTP is a supported mode, not a problem worth a warning at every health probe.
        if (result.Status is not (SmtpConnectionStatus.Succeeded or SmtpConnectionStatus.NotConfigured))
        {
            LyraMailLog.TestFailed(logger, result.Status, LyraMailLog.OneLine(options.Host), options.Port);
        }

        return result;
    }

    private async Task<SmtpConnectionResult> TestCoreAsync(LyraMailOptions settings, CancellationToken cancellationToken)
    {
        var errors = LyraMailOptionsValidator.Check(settings);
        if (errors.Count > 0)
        {
            return new(SmtpConnectionStatus.InvalidSettings, string.Join(" ", errors));
        }

        if (!settings.IsConfigured)
        {
            return new(SmtpConnectionStatus.NotConfigured, NotConfiguredDetail);
        }

        try
        {
            var session = await transport.ConnectAsync(settings, cancellationToken).ConfigureAwait(false);
            await session.DisposeAsync().ConfigureAwait(false);
            return new(SmtpConnectionStatus.Succeeded, null);
        }
        catch (Exception exception) when (SmtpFailure.FromConnect(exception, cancellationToken) is { } failure)
        {
            return new(ToConnectionStatus(failure.Status), failure.Detail);
        }
    }

    private static async Task<EmailSendResult> SendOneAsync(SmtpBatch batch, LyraMailOptions settings, EmailMessage message, CancellationToken cancellationToken)
    {
        if (!settings.IsConfigured)
        {
            return new(EmailSendStatus.NotConfigured, NotConfiguredDetail, 0);
        }

        var mime = EmailMimeBuilder.TryBuild(message, settings, out var error);
        if (mime is null)
        {
            return new(EmailSendStatus.InvalidMessage, error, 0);
        }

        using (mime)
        {
            return await batch.SendAsync(mime, cancellationToken).ConfigureAwait(false);
        }
    }

    private void Log(EmailMessage message, EmailSendResult result)
    {
        var subject = LyraMailLog.OneLine(message.Subject);
        var recipients = LyraMailLog.MaskRecipients(message);
        if (result.IsSuccess)
        {
            LyraMailLog.Sent(logger, subject, recipients, result.Attempts);
        }
        else if (result.Status == EmailSendStatus.DeliveryUnknown)
        {
            LyraMailLog.DeliveryUnknown(logger, subject, recipients, result.Attempts);
        }
        else
        {
            LyraMailLog.NotSent(logger, result.Status, subject, recipients, result.Attempts, result.SmtpStatusCode);
        }
    }

    internal static SmtpConnectionStatus ToConnectionStatus(EmailSendStatus status) => status switch
    {
        EmailSendStatus.ConnectionFailed => SmtpConnectionStatus.ConnectionFailed,
        EmailSendStatus.TimedOut => SmtpConnectionStatus.TimedOut,
        EmailSendStatus.TlsFailed => SmtpConnectionStatus.TlsFailed,
        EmailSendStatus.AuthenticationFailed => SmtpConnectionStatus.AuthenticationFailed,
        _ => throw new UnreachableException($"A connection failure cannot have the status {status}."),
    };
}
