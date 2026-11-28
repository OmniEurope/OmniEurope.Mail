namespace OmniEurope.Mail.Tests;

public sealed class TemplateAndLayoutTests
{
    private static readonly Dictionary<string, string?> Fields = new() { ["Name"] = "Ada <admin>", ["Count"] = "3", ["Empty"] = null };

    [Fact]
    public void Fields_are_replaced_as_they_are_in_text()
    {
        Assert.Equal("Hello Ada <admin>, 3 new items.", EmailTemplate.Fill("Hello {{Name}}, {{ Count }} new items.", Fields));
        Assert.Equal("[]", EmailTemplate.Fill("[{{Empty}}]", Fields));
        Assert.Equal("No field here", EmailTemplate.Fill("No field here", Fields));
        Assert.Equal(string.Empty, EmailTemplate.Fill(string.Empty, Fields));
    }

    [Fact]
    public void Fields_are_html_encoded_in_html_but_the_template_is_not() =>
        Assert.Equal("<p>Hello Ada &lt;admin&gt;</p>", EmailTemplate.FillHtml("<p>Hello {{Name}}</p>", Fields));

    [Fact]
    public void A_field_without_a_value_is_an_error()
    {
        var exception = Assert.Throws<KeyNotFoundException>(() => EmailTemplate.Fill("Hi {{Missing}}", Fields));
        Assert.Equal("The template uses the field 'Missing', which has no value.", exception.Message);
    }

    [Fact]
    public void A_field_never_closed_is_an_error() =>
        Assert.Throws<FormatException>(() => EmailTemplate.FillHtml("Hi {{Name", Fields));

    [Fact]
    public void Null_arguments_are_refused()
    {
        Assert.Throws<ArgumentNullException>(() => EmailTemplate.Fill(null!, Fields));
        Assert.Throws<ArgumentNullException>(() => EmailTemplate.Fill("x", null!));
    }

    [Fact]
    public void The_layout_wraps_the_body_with_an_encoded_title_and_a_footer()
    {
        var html = EmailHtmlLayout.Wrap("Alerts & <news>", "<p>Body</p>", "<small>Footer</small>", "fr");

        Assert.StartsWith("<!DOCTYPE html>", html, StringComparison.Ordinal);
        Assert.Contains("<html lang=\"fr\">", html, StringComparison.Ordinal);
        Assert.Contains("<title>Alerts &amp; &lt;news&gt;</title>", html, StringComparison.Ordinal);
        Assert.Contains("<main><p>Body</p></main>", html, StringComparison.Ordinal);
        Assert.Contains(">Footer</small></footer>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<link", html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_layout_without_a_footer_has_no_footer_element()
    {
        var html = EmailHtmlLayout.Wrap("T", "<p>B</p>");

        Assert.DoesNotContain("<footer", html, StringComparison.Ordinal);
        Assert.Contains("<html lang=\"en\">", html, StringComparison.Ordinal);
    }

    [Fact]
    public void The_layout_refuses_null_arguments()
    {
        Assert.Throws<ArgumentNullException>(() => EmailHtmlLayout.Wrap(null!, "b"));
        Assert.Throws<ArgumentNullException>(() => EmailHtmlLayout.Wrap("t", null!));
    }
}
