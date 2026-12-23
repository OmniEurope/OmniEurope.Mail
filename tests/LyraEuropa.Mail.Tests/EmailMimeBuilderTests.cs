using MimeKit;

namespace LyraEuropa.Mail.Tests;

public sealed class EmailMimeBuilderTests
{
    private static readonly LyraMailOptions Options = SenderFactory.Configured(o => o.MaxAttachmentBytes = 10);

    [Fact]
    public void Text_and_html_make_a_multipart_alternative_with_every_header()
    {
        var message = new EmailMessage
        {
            Subject = "Report",
            To = [new EmailAddress("to@example.test", "To Person")],
            Cc = [new EmailAddress("cc@example.test")],
            Bcc = [new EmailAddress("bcc@example.test")],
            ReplyTo = [new EmailAddress("reply@example.test")],
            TextBody = "Plain",
            HtmlBody = "<p>Rich</p>",
        };

        using var mime = Build(message);

        Assert.Equal("Report", mime.Subject);
        var from = Assert.IsType<MailboxAddress>(Assert.Single(mime.From));
        Assert.Equal(("Example", "noreply@example.test"), (from.Name, from.Address));
        var to = Assert.IsType<MailboxAddress>(Assert.Single(mime.To));
        Assert.Equal(("To Person", "to@example.test"), (to.Name, to.Address));
        Assert.Equal("cc@example.test", Assert.IsType<MailboxAddress>(Assert.Single(mime.Cc)).Address);
        Assert.Equal("bcc@example.test", Assert.IsType<MailboxAddress>(Assert.Single(mime.Bcc)).Address);
        Assert.Equal("reply@example.test", Assert.IsType<MailboxAddress>(Assert.Single(mime.ReplyTo)).Address);
        Assert.Equal("multipart/alternative", Assert.IsType<MultipartAlternative>(mime.Body).ContentType.MimeType);
        Assert.Equal("Plain", mime.TextBody);
        Assert.Equal("<p>Rich</p>", mime.HtmlBody);
    }

    [Fact]
    public void A_text_only_message_has_a_single_text_part()
    {
        using var mime = Build(SenderFactory.Message());

        Assert.Equal("text/plain", Assert.IsType<TextPart>(mime.Body).ContentType.MimeType);
        Assert.Null(mime.HtmlBody);
    }

    [Fact]
    public void An_html_only_message_has_a_single_html_part()
    {
        using var mime = Build(new EmailMessage { Subject = "S", Bcc = [new EmailAddress("b@example.test")], HtmlBody = "<b>x</b>" });

        Assert.Equal("text/html", Assert.IsType<TextPart>(mime.Body).ContentType.MimeType);
    }

    [Fact]
    public void Attachments_are_attached_with_their_name_type_and_bytes()
    {
        var message = new EmailMessage
        {
            Subject = "S",
            To = [new EmailAddress("a@example.test")],
            TextBody = "See attached.",
            Attachments = [new EmailAttachment("report.pdf", "application/pdf", new byte[] { 1, 2, 3, 4, 5 }), new EmailAttachment("a.txt", "text/plain", "hello"u8.ToArray())],
        };

        using var mime = Build(message);

        var attachments = mime.Attachments.Cast<MimePart>().ToList();
        Assert.Equal(["report.pdf", "a.txt"], attachments.Select(a => a.FileName));
        Assert.Equal("application/pdf", attachments[0].ContentType.MimeType);
        using var content = new MemoryStream();
        var part = attachments[0].Content;
        Assert.NotNull(part);
        part.DecodeTo(content, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, content.ToArray());
    }

    [Theory]
    [MemberData(nameof(InvalidMessages))]
    public void An_unusable_message_is_refused_with_its_reason(EmailMessage message, string expected)
    {
        var mime = EmailMimeBuilder.TryBuild(message, Options, out var error);

        Assert.Null(mime);
        Assert.Equal(expected, error);
    }

    public static TheoryData<EmailMessage, string> InvalidMessages()
    {
        EmailAddress[] to = [new("a@example.test")];
        return new()
        {
            { new EmailMessage { Subject = " ", To = to, TextBody = "b" }, "The subject is empty or spans several lines." },
            { new EmailMessage { Subject = "Line\r\nBcc: injected@example.test", To = to, TextBody = "b" }, "The subject is empty or spans several lines." },
            { new EmailMessage { Subject = "S", TextBody = "b" }, "The message has no recipient." },
            { new EmailMessage { Subject = "S", To = to }, "The message has neither a text nor an HTML body." },
            { new EmailMessage { Subject = "S", To = [new("not an address")], TextBody = "b" }, "1 address(es) of the message are not valid." },
            { new EmailMessage { Subject = "S", To = [new("nodomain")], TextBody = "b" }, "1 address(es) of the message are not valid." },
            { new EmailMessage { Subject = "S", To = [new("a@example.test", "Name\nBcc: x@example.test")], TextBody = "b" }, "1 address(es) of the message are not valid." },
            { new EmailMessage { Subject = "S", To = [new("a@example.test\r\nBcc: x@example.test")], TextBody = "b" }, "1 address(es) of the message are not valid." },
            { new EmailMessage { Subject = "S", To = to, ReplyTo = [new("")], TextBody = "b" }, "1 address(es) of the message are not valid." },
            { new EmailMessage { Subject = "S", To = to, TextBody = "b", Attachments = [new("big.bin", "application/octet-stream", new byte[11])] }, "The attachments weigh 11 bytes, over the limit of 10." },
            { new EmailMessage { Subject = "S", To = to, TextBody = "b", Attachments = [new(" ", "text/plain", new byte[1])] }, "An attachment has no file name or no valid content type." },
            { new EmailMessage { Subject = "S", To = to, TextBody = "b", Attachments = [new("a.txt", "not a type", new byte[1])] }, "An attachment has no file name or no valid content type." },
            { new EmailMessage { Subject = "S", To = to, TextBody = "b", Attachments = [new("a\r\n.txt", "text/plain", new byte[1])] }, "An attachment has no file name or no valid content type." },
            { new EmailMessage { Subject = "S", To = to, TextBody = "b", Attachments = [new("empty.eml", "message/rfc822", Array.Empty<byte>())] }, "An attachment declared message/rfc822 does not hold a readable message." },
            { new EmailMessage { Subject = "S", To = to, TextBody = "b", Attachments = [new("junk.eml", "message/rfc822", "no header"u8.ToArray())] }, "An attachment declared message/rfc822 does not hold a readable message." },
        };
    }

    [Fact]
    public void Attachments_exactly_at_the_limit_are_accepted()
    {
        var message = new EmailMessage { Subject = "S", To = [new EmailAddress("a@example.test")], TextBody = "b", Attachments = [new EmailAttachment("a.bin", "application/octet-stream", new byte[10])] };

        using var mime = Build(message);

        Assert.Single(mime.Attachments);
    }

    [Fact]
    public void An_attached_message_is_carried_as_a_message()
    {
        var message = new EmailMessage { Subject = "S", To = [new EmailAddress("a@example.test")], TextBody = "b", Attachments = [new EmailAttachment("a.eml", "message/rfc822", "To: a@b\n\n"u8.ToArray())] };

        using var mime = Build(message);

        Assert.IsType<MessagePart>(Assert.Single(mime.Attachments));
    }

    [Fact]
    public void A_null_message_is_refused() =>
        Assert.Throws<ArgumentNullException>(() => EmailMimeBuilder.TryBuild(null!, Options, out _));

    private static MimeMessage Build(EmailMessage message)
    {
        var mime = EmailMimeBuilder.TryBuild(message, Options, out var error);
        Assert.Null(error);
        return Assert.IsType<MimeMessage>(mime);
    }
}
