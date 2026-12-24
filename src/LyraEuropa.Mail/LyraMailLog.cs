using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;

namespace LyraEuropa.Mail;

/// <summary>
/// The package's log messages. They carry the subject and masked recipients, never a body, a password, a full
/// address or the server's reply (which may quote an address). The text a caller or a settings page wrote is passed
/// through <see cref="OneLine"/> first.
/// </summary>
internal static partial class LyraMailLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "Email sent: \"{Subject}\" to {Recipients} (attempt {Attempts}).")]
    public static partial void Sent(ILogger logger, string subject, string recipients, int attempts);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Email not sent ({Status}): \"{Subject}\" to {Recipients} after {Attempts} attempt(s), SMTP code {SmtpStatusCode}.")]
    public static partial void NotSent(ILogger logger, EmailSendStatus status, string subject, string recipients, int attempts, int? smtpStatusCode);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "Transient SMTP failure ({Status}), retry {Retry} of {MaxRetries} in {Delay}.")]
    public static partial void Retrying(ILogger logger, EmailSendStatus status, int retry, int maxRetries, TimeSpan delay);

    [LoggerMessage(EventId = 4, Level = LogLevel.Debug, Message = "Closing the SMTP session failed ({ExceptionType}); every message already has its result.")]
    public static partial void QuitFailed(ILogger logger, string exceptionType);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "SMTP connection test failed ({Status}) for {Host}:{Port}.")]
    public static partial void TestFailed(ILogger logger, SmtpConnectionStatus status, string? host, int port);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "Email delivery unknown: \"{Subject}\" to {Recipients} after {Attempts} attempt(s), not retried.")]
    public static partial void DeliveryUnknown(ILogger logger, string subject, string recipients, int attempts);

    /// <summary><c>someone@example.com</c> becomes <c>s***@example.com</c>; a value without a domain becomes <c>***</c>.</summary>
    public static string Mask(string address)
    {
        var at = address.LastIndexOf('@');
        return at <= 0 ? "***" : string.Concat(address.AsSpan(0, 1), "***", address.AsSpan(at));
    }

    /// <summary>Every recipient of the message, masked, comma separated.</summary>
    public static string MaskRecipients(EmailMessage message) =>
        OneLine(string.Join(", ", message.To.Concat(message.Cc).Concat(message.Bcc).Select(a => Mask(a.Address))));

    /// <summary>
    /// The text with a space in place of every control character and line or paragraph separator, so that it can never
    /// start a new line in a log.
    /// </summary>
    [return: NotNullIfNotNull(nameof(text))]
    public static string? OneLine(string? text) =>
        text is null ? null : new string([.. text.Select(c => char.IsControl(c) || c is '\u2028' or '\u2029' ? ' ' : c)]);
}
