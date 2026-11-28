using System.Net;
using System.Text;

namespace OmniEurope.Mail;

/// <summary>
/// Field substitution: <c>{{Name}}</c> is replaced by the value of the field <c>Name</c>. A field the template uses
/// and the values lack is an error, never an empty string.
/// </summary>
public static class EmailTemplate
{
    /// <summary>Fills a subject or a text body; values are inserted as they are.</summary>
    /// <exception cref="KeyNotFoundException">The template uses a field <paramref name="fields"/> lacks.</exception>
    /// <exception cref="FormatException">A <c>{{</c> is never closed.</exception>
    public static string Fill(string template, IReadOnlyDictionary<string, string?> fields) => Render(template, fields, encodeHtml: false);

    /// <summary>Fills an HTML body; values are HTML-encoded, the template is not.</summary>
    /// <exception cref="KeyNotFoundException">The template uses a field <paramref name="fields"/> lacks.</exception>
    /// <exception cref="FormatException">A <c>{{</c> is never closed.</exception>
    public static string FillHtml(string template, IReadOnlyDictionary<string, string?> fields) => Render(template, fields, encodeHtml: true);

    private static string Render(string template, IReadOnlyDictionary<string, string?> fields, bool encodeHtml)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(fields);
        var output = new StringBuilder(template.Length);
        var position = 0;
        while (position < template.Length)
        {
            var open = template.IndexOf("{{", position, StringComparison.Ordinal);
            if (open < 0)
            {
                output.Append(template, position, template.Length - position);
                break;
            }

            var close = template.IndexOf("}}", open + 2, StringComparison.Ordinal);
            if (close < 0)
            {
                throw new FormatException($"The field opened at position {open} is never closed.");
            }

            var name = template[(open + 2)..close].Trim();
            if (!fields.TryGetValue(name, out var value))
            {
                throw new KeyNotFoundException($"The template uses the field '{name}', which has no value.");
            }

            output.Append(template, position, open - position);
            output.Append(encodeHtml ? WebUtility.HtmlEncode(value) : value);
            position = close + 2;
        }

        return output.ToString();
    }
}
