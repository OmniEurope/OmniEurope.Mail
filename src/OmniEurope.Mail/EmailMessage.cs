namespace OmniEurope.Mail;

/// <summary>
/// A message to send. It needs at least one recipient (<see cref="To"/>, <see cref="Cc"/> or <see cref="Bcc"/>) and
/// a text or HTML body; with both bodies, mail clients choose (multipart/alternative).
/// </summary>
public sealed class EmailMessage
{
    /// <summary>The subject, on one line.</summary>
    public required string Subject { get; init; }

    /// <summary>Main recipients.</summary>
    public IReadOnlyList<EmailAddress> To { get; init; } = [];

    /// <summary>Copy recipients.</summary>
    public IReadOnlyList<EmailAddress> Cc { get; init; } = [];

    /// <summary>Hidden copy recipients.</summary>
    public IReadOnlyList<EmailAddress> Bcc { get; init; } = [];

    /// <summary>Where replies go, instead of the sender.</summary>
    public IReadOnlyList<EmailAddress> ReplyTo { get; init; } = [];

    /// <summary>Plain text body.</summary>
    public string? TextBody { get; init; }

    /// <summary>HTML body.</summary>
    public string? HtmlBody { get; init; }

    /// <summary>Attached files, capped in total by <see cref="OmniMailOptions.MaxAttachmentBytes"/>.</summary>
    public IReadOnlyList<EmailAttachment> Attachments { get; init; } = [];
}
