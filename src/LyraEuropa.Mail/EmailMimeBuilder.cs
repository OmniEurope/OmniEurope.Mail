using MimeKit;

namespace LyraEuropa.Mail;

/// <summary>Turns an <see cref="EmailMessage"/> into a MIME message, or says why it cannot.</summary>
internal static class EmailMimeBuilder
{
    // MimeKit's own defaults refuse a bare address without a domain. Its mutable ParserOptions.Default is not used:
    // an application could have loosened it for the mail it reads.
    private static readonly ParserOptions StrictAddresses = new();

    /// <summary>Builds the message; on failure returns <c>null</c> and the reason in <paramref name="error"/>.</summary>
    public static MimeMessage? TryBuild(EmailMessage message, LyraMailOptions options, out string? error)
    {
        ArgumentNullException.ThrowIfNull(message);
        error = Validate(message, options);
        if (error is not null)
        {
            return null;
        }

        if (TryBuildBody(message) is not { } body)
        {
            error = "An attachment declared message/rfc822 does not hold a readable message.";
            return null;
        }

        var mime = new MimeMessage { Subject = message.Subject };
        TryParseMailbox(options.FromAddress!, options.FromName, out var from);
        mime.From.Add(from!);
        AddAll(mime.To, message.To);
        AddAll(mime.Cc, message.Cc);
        AddAll(mime.Bcc, message.Bcc);
        AddAll(mime.ReplyTo, message.ReplyTo);
        mime.Body = body;
        return mime;
    }

    /// <summary>Parses one address; refuses a bare one without a domain and a display name with a line break.</summary>
    public static bool TryParseMailbox(string address, string? displayName, out MailboxAddress? mailbox)
    {
        mailbox = null;
        if (string.IsNullOrWhiteSpace(address) || HasLineBreak(displayName) || HasLineBreak(address)
            || !MailboxAddress.TryParse(StrictAddresses, address.Trim(), out var parsed))
        {
            return false;
        }

        parsed.Name = displayName;
        mailbox = parsed;
        return true;
    }

    private static string? Validate(EmailMessage message, LyraMailOptions options)
    {
        if (string.IsNullOrWhiteSpace(message.Subject) || HasLineBreak(message.Subject))
        {
            return "The subject is empty or spans several lines.";
        }

        if (message.To.Count + message.Cc.Count + message.Bcc.Count == 0)
        {
            return "The message has no recipient.";
        }

        if (string.IsNullOrEmpty(message.TextBody) && string.IsNullOrEmpty(message.HtmlBody))
        {
            return "The message has neither a text nor an HTML body.";
        }

        var invalid = message.To.Concat(message.Cc).Concat(message.Bcc).Concat(message.ReplyTo)
            .Count(address => !TryParseMailbox(address.Address, address.DisplayName, out _));
        if (invalid > 0)
        {
            return $"{invalid} address(es) of the message are not valid.";
        }

        return ValidateAttachments(message.Attachments, options.MaxAttachmentBytes);
    }

    private static string? ValidateAttachments(IReadOnlyList<EmailAttachment> attachments, long maxBytes)
    {
        if (attachments.Any(a => string.IsNullOrWhiteSpace(a.FileName) || HasLineBreak(a.FileName) || !ContentType.TryParse(a.ContentType, out _)))
        {
            return "An attachment has no file name or no valid content type.";
        }

        var total = attachments.Sum(a => (long)a.Content.Length);
        return total > maxBytes ? $"The attachments weigh {total} bytes, over the limit of {maxBytes}." : null;
    }

    /// <summary>The bodies and the attachments; <c>null</c> when MimeKit cannot read an attachment.</summary>
    private static MimeEntity? TryBuildBody(EmailMessage message)
    {
        var body = new BodyBuilder { TextBody = message.TextBody, HtmlBody = message.HtmlBody };
        try
        {
            foreach (var attachment in message.Attachments)
            {
                body.Attachments.Add(attachment.FileName, attachment.Content.ToArray(), ContentType.Parse(attachment.ContentType));
            }
        }
        catch (FormatException)
        {
            // MimeKit reads an attachment declared message/rfc822 as a message, and refuses what is not one.
            return null;
        }

        return body.ToMessageBody();
    }

    private static void AddAll(InternetAddressList list, IReadOnlyList<EmailAddress> addresses)
    {
        foreach (var address in addresses)
        {
            TryParseMailbox(address.Address, address.DisplayName, out var mailbox);
            list.Add(mailbox!);
        }
    }

    /// <summary>Whether the text holds a carriage return or a line feed, which would split a header in two.</summary>
    public static bool HasLineBreak(string? text) => text is not null && text.AsSpan().IndexOfAny('\r', '\n') >= 0;
}
