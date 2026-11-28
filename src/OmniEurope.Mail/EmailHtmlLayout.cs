using System.Net;

namespace OmniEurope.Mail;

/// <summary>
/// A minimal HTML document around a body: a header with the title, the body, an optional footer. No theme and no
/// stylesheet, only the few inline rules mail clients need to stay readable.
/// </summary>
public static class EmailHtmlLayout
{
    /// <summary>Wraps a body in the common layout.</summary>
    /// <param name="title">The title, shown in the header; it is HTML-encoded.</param>
    /// <param name="bodyHtml">The body, already HTML (for example from <see cref="EmailTemplate.FillHtml"/>).</param>
    /// <param name="footerHtml">An optional footer, already HTML.</param>
    /// <param name="language">The document language, <c>en</c> by default.</param>
    public static string Wrap(string title, string bodyHtml, string? footerHtml = null, string language = "en")
    {
        ArgumentNullException.ThrowIfNull(title);
        ArgumentNullException.ThrowIfNull(bodyHtml);
        var encodedTitle = WebUtility.HtmlEncode(title);
        var footer = string.IsNullOrEmpty(footerHtml)
            ? string.Empty
            : $"<footer style=\"margin-top:24px;font-size:12px;color:#555\">{footerHtml}</footer>";
        return $"""
            <!DOCTYPE html>
            <html lang="{WebUtility.HtmlEncode(language)}">
            <head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{encodedTitle}</title></head>
            <body style="margin:0;padding:24px;font-family:sans-serif;font-size:14px;line-height:1.5;color:#1a1a1a">
            <div style="max-width:600px;margin:0 auto">
            <header><h1 style="font-size:20px;margin:0 0 16px">{encodedTitle}</h1></header>
            <main>{bodyHtml}</main>
            {footer}
            </div>
            </body>
            </html>
            """;
    }
}
