namespace OmniEurope.Mail;

/// <summary>A file attached to a message.</summary>
/// <param name="FileName">The name the recipient sees.</param>
/// <param name="ContentType">The MIME type, for example <c>application/pdf</c>.</param>
/// <param name="Content">The bytes of the file.</param>
public sealed record EmailAttachment(string FileName, string ContentType, ReadOnlyMemory<byte> Content);
